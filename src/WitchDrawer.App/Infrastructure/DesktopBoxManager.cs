using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows;
using CommunityToolkit.Mvvm.Messaging;
using PaperTodo;
using WitchDrawer.App.Messages;
using WitchDrawer.App.ViewModels;
using WitchDrawer.App.Views;
using WitchDrawer.Core.Abstractions;
using WitchDrawer.Core.Logging;
using WitchDrawer.Core.Models;
using WitchDrawer.Core.Services;
using WitchDrawer.Native.Windows;

namespace WitchDrawer.App.Infrastructure;

public sealed class DesktopBoxManager
{
    private const string BoxPositionSettingPrefix = "BoxPosition:";
    private const string ProjectLinkedBoxManualPositionSettingPrefix =
        "ProjectLinkedBoxManualPosition:";
    private const string ProjectLinkedPaperManualPositionSettingPrefix =
        "ProjectLinkedPaperManualPosition:";
    private const char PositionSeparator = ',';
    private const double ProjectAttachmentDropMargin = 16;
    private const double ProjectAttachmentGap = 12;
    private const double ProjectAttachmentStackGap = 8;

    private readonly DrawerService _drawerService;
    private readonly TodoService _todoService;
    private readonly ProjectService _projectService;
    private readonly ProjectFolderService _projectFolderService;
    private readonly IFileLauncher _launcher;
    private readonly IAppLogger _logger;
    private readonly BoxVisualStyleStore _boxVisualStyleStore;
    private readonly BoxPositionLockStateStore _boxPositionLockStateStore;
    private readonly Func<DrawerItemViewModel, bool> _confirmItemDeletion;
    private readonly PaperTodoHost? _paperTodoHost;
    private readonly Dictionary<Guid, DesktopBoxWindow> _windows = [];
    private readonly Dictionary<Guid, Point> _lastWindowOrigins = [];
    private readonly Dictionary<Guid, LiveProjectAttachmentState> _liveProjectAttachments = [];
    private readonly Dictionary<Guid, BoundFolderWatcher> _boundFolderWatchers = [];
    private readonly Dictionary<Guid, Dictionary<string, BoundFolderWatcher>> _mappingFolderWatchers = [];
    private readonly SemaphoreSlim _mappingWatcherSyncGate = new(1, 1);
    private readonly HashSet<Guid> _groupHiddenProjectIds = [];
    private readonly HashSet<Guid> _openedGroupedProjectIds = [];
    private readonly HashSet<Guid> _temporarilyHiddenProjectFolderIds = [];
    private readonly ForegroundWindowMonitor _foregroundWindowMonitor;
    private readonly GlobalMouseButtonMonitor _mouseButtonMonitor;
    private readonly HashSet<Guid> _overlapResolutionBoxIds = [];
    private bool _closing;
    private int _closeAllStarted;
    private bool _desktopIsForeground;
    private CancellationTokenSource? _foregroundChangeCts;
    private GuideLineWindow? _verticalGuide;
    private GuideLineWindow? _horizontalGuide;
    private bool _isAdjustingPosition;
    private bool _isApplyingProjectLayout;
    private int _projectLayoutRefreshQueued;
    private int _dragFeedbackRefreshQueued;
    private DesktopBoxWindow? _pendingDragFeedbackWindow;

    private sealed class LiveProjectAttachmentState
    {
        public HashSet<Guid> LinkedBoxIds { get; } = [];

        public HashSet<string> LinkedPaperIds { get; } = new(StringComparer.Ordinal);
    }

    public DesktopBoxManager(
        DrawerService drawerService,
        TodoService todoService,
        IFileLauncher launcher,
        IAppLogger logger,
        BoxVisualStyleStore boxVisualStyleStore,
        BoxPositionLockStateStore boxPositionLockStateStore,
        ProjectService? projectService = null,
        PaperTodoHost? paperTodoHost = null,
        Func<DrawerItemViewModel, bool>? confirmItemDeletion = null)
    {
        _drawerService = drawerService;
        _todoService = todoService;
        _projectService = projectService ?? new ProjectService(todoService.Repository);
        _projectFolderService = new ProjectFolderService(todoService.Repository);
        _launcher = launcher;
        _logger = logger;
        _boxVisualStyleStore = boxVisualStyleStore;
        _boxPositionLockStateStore = boxPositionLockStateStore;
        _confirmItemDeletion = confirmItemDeletion ?? (_ => true);
        _paperTodoHost = paperTodoHost;
        if (_paperTodoHost is not null)
        {
            _paperTodoHost.PaperDragCompleted += OnPaperDragCompleted;
            _paperTodoHost.PaperRemoved += OnPaperRemoved;
            _paperTodoHost.TodoCountChanged += OnTodoCountChanged;
        }
        _foregroundWindowMonitor = new ForegroundWindowMonitor();
        _foregroundWindowMonitor.ForegroundWindowChanged += OnForegroundWindowChanged;
        _desktopIsForeground = ForegroundWindowMonitor.IsDesktopWindow(
            ForegroundWindowMonitor.GetCurrentForegroundWindow());
        if (!_foregroundWindowMonitor.IsActive)
        {
            _logger.Info("Foreground window monitoring is unavailable; Show Desktop layering may be limited.");
        }

        // 盒子带 WS_EX_NOACTIVATE，点击不激活窗口，桌面点击不会产生 Deactivated
        // 事件，选中框无法自动清除。全局鼠标钩子补上"外部点击"信号。
        _mouseButtonMonitor = new GlobalMouseButtonMonitor();
        _mouseButtonMonitor.MouseButtonDown += OnGlobalMouseButtonDown;
        if (!_mouseButtonMonitor.IsActive)
        {
            _logger.Info("Global mouse monitoring is unavailable; outside clicks will not clear box selection.");
        }

        WeakReferenceMessenger.Default.Register<DesktopBoxManager, BoxLayoutPresetChangedMessage>(
            this,
            static (recipient, message) => recipient.ApplyBoxLayoutPreset(message));
        WeakReferenceMessenger.Default.Register<DesktopBoxManager, BoxPositionLockStateChangedMessage>(
            this,
            static (recipient, message) => recipient.ApplyBoxPositionLockState(message));
        WeakReferenceMessenger.Default.Register<DesktopBoxManager, BoxTitleVisibilityChangedMessage>(
            this,
            static (recipient, message) => recipient.ApplyTitleVisibility(message));
        WeakReferenceMessenger.Default.Register<DesktopBoxManager, BoxFileNameVisibilityChangedMessage>(
            this,
            static (recipient, message) => recipient.ApplyFileNameVisibility(message));
        WeakReferenceMessenger.Default.Register<DesktopBoxManager, DrawerSortModeChangedMessage>(
            this,
            static (recipient, message) => recipient.ApplyDrawerSortMode(message));
    }

    public event EventHandler<BoxItemsChangedEventArgs>? ItemsChanged;

    private int _refreshVersion;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);

    public async Task RefreshAsync()
    {
        if (_closing)
        {
            return;
        }

        var version = Interlocked.Increment(ref _refreshVersion);
        await _refreshGate.WaitAsync();
        try
        {
            if (_closing || version != Volatile.Read(ref _refreshVersion))
            {
                return;
            }

            // Todo/note papers are now rendered by the embedded official PaperTodo engine.
            // Do not create the retired generic-box surfaces for any unmigrated legacy rows.
            var boxes = (await _drawerService.GetBoxesAsync())
                .Where(box => box.Type is not BoxType.Todo and not BoxType.Note)
                .ToArray();
            var groupedProjectIds = await _projectFolderService.GetGroupedProjectIdsAsync();
            _groupHiddenProjectIds.UnionWith(groupedProjectIds);
            if (_closing || version != Volatile.Read(ref _refreshVersion))
            {
                return;
            }

            SyncBoundFolderWatchers(boxes);
            await SyncMappingFolderWatchersAsync(boxes);

            var boxIds = boxes.Select(box => box.Id).ToHashSet();

            // 每次刷新重新标记哪些窗口参与重叠消解：只有本次新放置（无存档位置）
            // 或落位时被工作区钳制过（分辨率/显示器变化）的窗口才可被挪动。
            _overlapResolutionBoxIds.Clear();

            foreach (var removedId in _windows.Keys.Where(id => !boxIds.Contains(id)).ToArray())
            {
                var win = _windows[removedId];
                win.LocationChanged -= OnWindowLocationChanged;
                win.PreviewMouseLeftButtonUp -= OnWindowMouseUp;
                win.IsVisibleChanged -= OnWindowIsVisibleChanged;
                win.ViewModel.ProjectLinksChanged -= OnDesktopProjectLinksChanged;
                win.ViewModel.ProjectFolderChanged -= OnDesktopProjectFolderChanged;
                win.ViewModel.ProjectFolderMemberOpenRequested -= OnProjectFolderMemberOpenRequested;
                win.ForceClose();
                _windows.Remove(removedId);
                _lastWindowOrigins.Remove(removedId);
                _liveProjectAttachments.Remove(removedId);
            }

            for (var index = 0; index < boxes.Length; index++)
            {
                if (_closing || version != Volatile.Read(ref _refreshVersion))
                {
                    return;
                }

                var box = boxes[index];
                var visualStyle = await _boxVisualStyleStore.LoadAsync(box);
                var isPositionLocked =
                    await _boxPositionLockStateStore.LoadAsync(box.Id);
                if (!_windows.TryGetValue(box.Id, out var window))
                {
                    var layoutSettings = new DesktopBoxLayoutSettings(
                        box.Type == WitchDrawer.Core.Models.BoxType.Drawer);
                    var savedPreset = await _drawerService.GetSettingAsync(
                        BoxViewModel.GetLayoutPresetSettingKey(box.Id));
                    layoutSettings.ApplyPresetWithoutCallback(savedPreset);

                    var viewModel = new DesktopBoxViewModel(
                        box,
                        _drawerService,
                        _todoService,
                        _launcher,
                        _logger,
                        visualStyle,
                        layoutSettings,
                        _projectService,
                        projectFolderService: _projectFolderService,
                        projectTodoCountProvider: _paperTodoHost,
                        confirmItemDeletion: _confirmItemDeletion);
                    await viewModel.LoadDrawerCoverSizeAsync();
                    await viewModel.LoadTitleVisibilityAsync();
                    await viewModel.LoadFileNameVisibilityAsync();
                    await viewModel.LoadSortModeAsync();
                    await viewModel.LoadNoteCollapsedAsync();
                    viewModel.ItemsChanged += (_, _) =>
                    {
                        ItemsChanged?.Invoke(
                            this,
                            new BoxItemsChangedEventArgs(viewModel.BoxId));
                        if (viewModel.IsMappingBox)
                        {
                            _ = SyncMappingFolderWatchersAsync();
                        }
                    };
                    viewModel.ProjectLinksChanged += OnDesktopProjectLinksChanged;
                    viewModel.ProjectFolderChanged += OnDesktopProjectFolderChanged;
                    viewModel.ProjectFolderMemberOpenRequested += OnProjectFolderMemberOpenRequested;

                    window = new DesktopBoxWindow(viewModel);
                    var savedWindowSize = BoxWindowSizeState.Parse(
                        await _drawerService.GetSettingAsync(
                            BoxViewModel.GetWindowSizeSettingKey(box.Id)));
                    window.ApplySavedWindowSize(savedWindowSize);
                    window.SetProjectBoxActionsCallbacks(
                        RenameDesktopBoxAsync,
                        ToggleDesktopBoxPositionLockAsync,
                        ToggleDesktopBoxTitleVisibilityAsync,
                        DeleteDesktopBoxAsync);
                    window.SetReturnProjectToFolderCallback(ReturnProjectToFolderAsync);
                    window.SetProjectFolderMemberDraggedOutCallback(
                        RemoveProjectFolderMemberAfterDragAsync);
                    window.SetProjectFolderMemberReorderedCallback(
                        ReorderProjectFolderMembersAsync);
                    if (await PlaceWindowAsync(window, box.Id, index))
                    {
                        _overlapResolutionBoxIds.Add(box.Id);
                    }

                    _windows.Add(box.Id, window);
                    _lastWindowOrigins[box.Id] = new Point(window.Left, window.Top);
                    window.SetWindowSizeChangedCallback(SaveWindowSizeAsync);

                    window.LocationChanged += OnWindowLocationChanged;
                    window.PreviewMouseLeftButtonUp += OnWindowMouseUp;
                    window.IsVisibleChanged += OnWindowIsVisibleChanged;
                    window.SetPositionChangedCallback(async (
                        id,
                        dropPoint,
                        isExplicitProjectUnlinkRequested) =>
                    {
                        _isAdjustingPosition = true;
                        try
                        {
                            PerformSnappingAndAlignment(window, applySnap: true);
                        }
                        finally
                        {
                            _isAdjustingPosition = false;
                        }
                        HideGuides();
                        ClearProjectAttachmentDropPreviews();
                        await SavePositionAsync(id);
                        if (window.ViewModel.IsProjectBox)
                        {
                            await TryGroupDroppedProjectAsync(window, dropPoint);
                        }
                        else if (!window.ViewModel.IsProjectFolder)
                        {
                            await TryAttachDroppedBoxToProjectAsync(
                                window,
                                dropPoint,
                                isExplicitProjectUnlinkRequested);
                        }
                    });

                    var shouldStartHidden =
                        (box.Type == BoxType.Project
                         && groupedProjectIds.Contains(box.Id)
                         && !_openedGroupedProjectIds.Contains(box.Id))
                        || (box.Type == BoxType.ProjectFolder
                            && _temporarilyHiddenProjectFolderIds.Contains(box.Id));

                    // 先创建句柄并加载内容：OnSourceInitialized 里完成挂桌面 + 沉底，
                    // 内容就绪后再一次性显示，避免先空窗弹出、再隐藏或反复重排造成启动闪烁。
                    new System.Windows.Interop.WindowInteropHelper(window).EnsureHandle();
                    window.SetPositionLocked(isPositionLocked);
                    window.SetDesktopForeground(_desktopIsForeground);
                    await window.ViewModel.LoadAsync();
                    if (!shouldStartHidden)
                    {
                        window.Show();
                        // Explorer may keep an owned desktop-layer window hidden when its
                        // owner is restored during app startup. Restore without activation
                        // after the initial show so the box is actually visible on launch.
                        window.RestoreWithoutActivation();
                        window.QueueSendToBottom();
                        // 首次布局的测量约束来自初始 HWND 尺寸，内容稳定后强制重测一次，
                        // 否则窗口会一直停在错误的初始宽度（折叠抽屉盒封面两侧突出）。
                        window.ResyncSizeToContent();
                    }
                }
                else
                {
                    window.ViewModel.UpdateBox(box, visualStyle);
                    window.SetPositionLocked(isPositionLocked);
                    if (box.Type is BoxType.Project or BoxType.ProjectFolder)
                    {
                        await window.ViewModel.LoadAsync();
                    }

                    window.ResyncSizeToContent();
                }


                if (box.Type == BoxType.Project && groupedProjectIds.Contains(box.Id))
                {
                    if (_openedGroupedProjectIds.Contains(box.Id))
                    {
                        if (!window.IsVisible)
                        {
                            window.Show();
                            window.RestoreWithoutActivation();
                        }
                    }
                    else if (window.IsVisible)
                    {
                        window.Hide();
                    }
                }
                else if (box.Type == BoxType.Project && _groupHiddenProjectIds.Remove(box.Id))
                {
                    if (!window.IsVisible)
                    {
                        window.Show();
                        window.RestoreWithoutActivation();
                    }
                }

                if (box.Type == BoxType.ProjectFolder
                    && _temporarilyHiddenProjectFolderIds.Contains(box.Id)
                    && window.IsVisible)
                {
                    window.Hide();
                }

                if (window.IsVisible)
                {
                    window.SetDesktopForeground(_desktopIsForeground);
                }
            }

            ResolveWindowOverlaps();
            foreach (var projectBox in boxes.Where(box => box.Type == BoxType.Project))
            {
                if (_windows.TryGetValue(projectBox.Id, out var projectWindow))
                {
                    await projectWindow.ViewModel.RefreshProjectLinksAsync();
                }
            }

            await ApplyProjectLinkedLayoutsAsync(boxes);
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    /// <summary>
    /// Reloads item lists for existing desktop windows without recreating them.
    /// </summary>
    public async Task RefreshItemsAsync(Guid? affectedBoxId = null)
    {
        if (_closing)
        {
            return;
        }

        await _refreshGate.WaitAsync();
        try
        {
            if (_closing)
            {
                return;
            }

            if (affectedBoxId is Guid boxId)
            {
                if (_windows.TryGetValue(boxId, out var affectedWindow)
                    && affectedWindow.IsVisible)
                {
                    await affectedWindow.ViewModel.LoadAsync();
                    affectedWindow.ResyncSizeToContent();
                }

                await SyncMappingFolderWatchersAsync();

                return;
            }

            foreach (var window in _windows.Values.Where(window => window.IsVisible).ToArray())
            {
                await window.ViewModel.LoadAsync();
                window.ResyncSizeToContent();
            }

            await ApplyProjectLinkedLayoutsAsync();
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    public async Task SaveAllPositionsAsync()
    {
        foreach (var (boxId, window) in _windows)
        {
            var key = BoxPositionSettingPrefix + boxId.ToString("N");
            var value = SerializePosition(window.Left, window.Top);
            await _drawerService.SetSettingAsync(key, value);
        }

        await SaveAllWindowSizesAsync();
    }

    public async Task SaveAllWindowSizesAsync()
    {
        foreach (var (boxId, window) in _windows)
        {
            var size = window.GetManualWindowSizeState();
            if (size is not null)
            {
                await SaveWindowSizeAsync(boxId, size);
            }
        }
    }

    /// <summary>
    /// Reattaches desktop boxes after Explorer recreates the Shell desktop.
    /// If Explorer destroyed an owned HWND, remove the stale WPF window and let
    /// the normal refresh path recreate it from persisted box data.
    /// </summary>
    public async Task RecoverDesktopHostsAsync()
    {
        if (_closing)
        {
            return;
        }

        // TaskbarCreated is broadcast as Explorer comes back. Give Progman a
        // short window to finish creating before resolving the new owner HWND.
        await Task.Delay(350);
        if (_closing)
        {
            return;
        }

        var recreateRequired = false;
        foreach (var (boxId, window) in _windows.ToArray())
        {
            if (window.IsNativeWindowAlive)
            {
                window.RefreshDesktopHost();
                window.QueueSendToBottom();
                continue;
            }

            window.LocationChanged -= OnWindowLocationChanged;
            window.PreviewMouseLeftButtonUp -= OnWindowMouseUp;
            window.IsVisibleChanged -= OnWindowIsVisibleChanged;
            window.ViewModel.ProjectLinksChanged -= OnDesktopProjectLinksChanged;
            window.ViewModel.ProjectFolderChanged -= OnDesktopProjectFolderChanged;
            window.ViewModel.ProjectFolderMemberOpenRequested -= OnProjectFolderMemberOpenRequested;
            // 外部（Explorer 重建桌面）销毁 HWND 不会触发 WPF Closed，必须显式 ForceClose
            // 让 OnClosed 里的退订/清理执行，否则整棵窗口对象图被静态事件永久引用（僵尸泄漏）。
            window.ForceClose();
            _windows.Remove(boxId);
            _lastWindowOrigins.Remove(boxId);
            _liveProjectAttachments.Remove(boxId);
            recreateRequired = true;
        }

        if (recreateRequired)
        {
            await RefreshAsync();
        }
    }

    /// <summary>
    /// Reopens the desktop window for a box that was hidden via its close (X)
    /// button. If the window still exists in memory it is simply shown again;
    /// otherwise a full refresh is triggered so it gets recreated.
    /// </summary>
    /// <returns><see langword="true"/> if a window was shown; <see langword="false"/> otherwise.</returns>
    public async Task<bool> ShowAsync(Guid boxId)
    {
        if (_closing)
        {
            return false;
        }

        if (_windows.TryGetValue(boxId, out var window))
        {
            if (!window.IsVisible)
            {
                await window.ViewModel.LoadAsync();
                window.Show();
            }

            window.QueueSendToBottom();
            await ApplyProjectLinkedLayoutsAsync();
            return true;
        }

        // Window was destroyed (e.g. fully closed) or never created this session:
        // refresh so the box window is recreated for the current box set.
        await RefreshAsync();
        return _windows.TryGetValue(boxId, out var refreshed) && refreshed.IsVisible;
    }

    public async Task ShowAllAsync()
    {
        if (_closing)
        {
            return;
        }

        await _refreshGate.WaitAsync();
        try
        {
            if (_closing)
            {
                return;
            }

            var hiddenWindows = SnapshotHiddenWindows(
                _windows.Values,
                static window => window.IsVisible);
            foreach (var window in hiddenWindows)
            {
                await window.ViewModel.LoadAsync();
                if (_closing)
                {
                    return;
                }

                window.Show();
                window.QueueSendToBottom();
            }
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    internal static TWindow[] SnapshotHiddenWindows<TWindow>(
        IEnumerable<TWindow> windows,
        Func<TWindow, bool> isVisible)
    {
        ArgumentNullException.ThrowIfNull(windows);
        ArgumentNullException.ThrowIfNull(isVisible);
        return windows.Where(window => !isVisible(window)).ToArray();
    }

    public async Task SavePositionAsync(Guid boxId)
    {
        if (!_windows.TryGetValue(boxId, out var window))
        {
            return;
        }

        var key = BoxPositionSettingPrefix + boxId.ToString("N");
        var value = SerializePosition(window.Left, window.Top);
        await _drawerService.SetSettingAsync(key, value);
    }

    private async Task SaveWindowSizeAsync(Guid boxId, BoxWindowSizeState size)
    {
        try
        {
            await _drawerService.SetSettingAsync(
                BoxViewModel.GetWindowSizeSettingKey(boxId),
                BoxWindowSizeState.Normalize(size.Width, size.Height).Serialize());
        }
        catch (Exception exception)
        {
            _logger.Error(exception, $"Failed to save window size for desktop box {boxId:N}.");
        }
    }

    private async Task RenameDesktopBoxAsync(Guid boxId, string newName)
    {
        await _drawerService.RenameBoxAsync(boxId, newName);
        var updatedBox = (await _drawerService.GetBoxesAsync())
            .FirstOrDefault(box => box.Id == boxId);
        if (updatedBox is not null && _windows.TryGetValue(boxId, out var window))
        {
            var visualStyle = await _boxVisualStyleStore.LoadAsync(updatedBox);
            window.ViewModel.UpdateBox(updatedBox, visualStyle);
        }

        if (updatedBox?.Type == BoxType.Project)
        {
            await RefreshContainingProjectFolderAsync(boxId);
        }

        WeakReferenceMessenger.Default.Send(new BoxCollectionChangedMessage());
    }

    private async Task ToggleDesktopBoxPositionLockAsync(Guid boxId)
    {
        if (!_windows.TryGetValue(boxId, out var window))
        {
            return;
        }

        var isPositionLocked = !window.ViewModel.IsPositionLocked;
        await _boxPositionLockStateStore.SaveAsync(boxId, isPositionLocked);
        WeakReferenceMessenger.Default.Send(
            new BoxPositionLockStateChangedMessage(boxId, isPositionLocked));
        WeakReferenceMessenger.Default.Send(new BoxCollectionChangedMessage());
    }

    private async Task ToggleDesktopBoxTitleVisibilityAsync(Guid boxId)
    {
        if (!_windows.TryGetValue(boxId, out var window))
        {
            return;
        }

        var isVisible = !window.ViewModel.IsTitleVisible;
        await _drawerService.SetSettingAsync(
            DesktopBoxViewModel.GetTitleVisibilitySettingKey(boxId),
            isVisible.ToString());
        WeakReferenceMessenger.Default.Send(
            new BoxTitleVisibilityChangedMessage(boxId, isVisible));
        WeakReferenceMessenger.Default.Send(new BoxCollectionChangedMessage());
    }

    private async Task DeleteDesktopBoxAsync(Guid boxId)
    {
        await _drawerService.DeleteBoxAsync(boxId);
        await RefreshAsync();
        WeakReferenceMessenger.Default.Send(new BoxCollectionChangedMessage());
    }

    public async Task CloseAllAsync()
    {
        if (Interlocked.Exchange(ref _closeAllStarted, 1) != 0)
        {
            return;
        }

        _closing = true;

        // Release global hooks first so shutdown can never leave a WH_MOUSE_LL hook
        // installed while saving positions or closing windows.
        _mouseButtonMonitor.MouseButtonDown -= OnGlobalMouseButtonDown;
        _mouseButtonMonitor.Dispose();
        _foregroundWindowMonitor.ForegroundWindowChanged -= OnForegroundWindowChanged;
        _foregroundWindowMonitor.Dispose();
        var foregroundChangeCts = Interlocked.Exchange(ref _foregroundChangeCts, null);
        foregroundChangeCts?.Cancel();
        foregroundChangeCts?.Dispose();

        try
        {
            await SaveAllPositionsAsync();
        }
        catch (Exception exception)
        {
            _logger.Error(exception, "Failed to save desktop box positions during shutdown.");
        }

        foreach (var window in _windows.Values)
        {
            window.LocationChanged -= OnWindowLocationChanged;
            window.PreviewMouseLeftButtonUp -= OnWindowMouseUp;
            window.IsVisibleChanged -= OnWindowIsVisibleChanged;
            window.ViewModel.ProjectLinksChanged -= OnDesktopProjectLinksChanged;
            window.ViewModel.ProjectFolderChanged -= OnDesktopProjectFolderChanged;
            window.ViewModel.ProjectFolderMemberOpenRequested -= OnProjectFolderMemberOpenRequested;
            window.ForceClose();
        }

        _windows.Clear();
        _lastWindowOrigins.Clear();
        _liveProjectAttachments.Clear();
        foreach (var watcher in _boundFolderWatchers.Values)
        {
            watcher.Dispose();
        }

        _boundFolderWatchers.Clear();
        await _mappingWatcherSyncGate.WaitAsync();
        try
        {
            foreach (var watchers in _mappingFolderWatchers.Values)
            {
                foreach (var watcher in watchers.Values)
                {
                    watcher.Dispose();
                }
            }

            _mappingFolderWatchers.Clear();
        }
        finally
        {
            _mappingWatcherSyncGate.Release();
        }
        if (_paperTodoHost is not null)
        {
            _paperTodoHost.PaperDragCompleted -= OnPaperDragCompleted;
            _paperTodoHost.PaperRemoved -= OnPaperRemoved;
            _paperTodoHost.TodoCountChanged -= OnTodoCountChanged;
        }

        _verticalGuide?.Close();
        _verticalGuide = null;
        _horizontalGuide?.Close();
        _horizontalGuide = null;
        WeakReferenceMessenger.Default.UnregisterAll(this);
    }

    private void SyncBoundFolderWatchers(IReadOnlyList<WitchDrawer.Core.Models.Box> boxes)
    {
        var boundBoxes = boxes
            .Where(box => (box.Type is WitchDrawer.Core.Models.BoxType.Normal
                    or WitchDrawer.Core.Models.BoxType.Pixel
                    or WitchDrawer.Core.Models.BoxType.Drawer
                    or WitchDrawer.Core.Models.BoxType.Bound)
                && !string.IsNullOrWhiteSpace(box.StoragePath))
            .ToDictionary(box => box.Id);

        foreach (var removedId in _boundFolderWatchers.Keys
                     .Where(id => !boundBoxes.ContainsKey(id))
                     .ToArray())
        {
            _boundFolderWatchers[removedId].Dispose();
            _boundFolderWatchers.Remove(removedId);
        }

        foreach (var box in boundBoxes.Values)
        {
            if (_boundFolderWatchers.ContainsKey(box.Id))
            {
                continue;
            }

            try
            {
                var watcher = new BoundFolderWatcher(box.StoragePath!);
                watcher.Changed += (_, _) => QueueBoundFolderRefresh(box.Id);
                watcher.Renamed += (_, eventArgs) =>
                    QueueStorageFolderRename(box.Id, eventArgs);
                _boundFolderWatchers.Add(box.Id, watcher);
            }
            catch (Exception exception)
            {
                _logger.Error(
                    exception,
                    $"Failed to watch storage folder for box {box.Id:N}: {box.StoragePath}");
            }
        }
    }

    private async Task SyncMappingFolderWatchersAsync(
        IReadOnlyList<WitchDrawer.Core.Models.Box>? boxes = null)
    {
        if (_closing)
        {
            return;
        }

        await _mappingWatcherSyncGate.WaitAsync();
        try
        {
            if (_closing)
            {
                return;
            }

            boxes ??= await _drawerService.GetBoxesAsync();
            var mappingBoxes = boxes
                .Where(box => box.Type == WitchDrawer.Core.Models.BoxType.Mapping)
                .ToDictionary(box => box.Id);

            foreach (var removedBoxId in _mappingFolderWatchers.Keys
                         .Where(boxId => !mappingBoxes.ContainsKey(boxId))
                         .ToArray())
            {
                foreach (var watcher in _mappingFolderWatchers[removedBoxId].Values)
                {
                    watcher.Dispose();
                }

                _mappingFolderWatchers.Remove(removedBoxId);
            }

            foreach (var box in mappingBoxes.Values)
            {
                var items = await _drawerService.GetItemsAsync(box.Id);
                var expectedDirectories = GetMappingWatchDirectories(items)
                    .Where(Directory.Exists)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (!_mappingFolderWatchers.TryGetValue(box.Id, out var watchers))
                {
                    watchers = new Dictionary<string, BoundFolderWatcher>(
                        StringComparer.OrdinalIgnoreCase);
                    _mappingFolderWatchers.Add(box.Id, watchers);
                }

                foreach (var removedDirectory in watchers.Keys
                             .Where(directory => !expectedDirectories.Contains(directory))
                             .ToArray())
                {
                    watchers[removedDirectory].Dispose();
                    watchers.Remove(removedDirectory);
                }

                foreach (var directory in expectedDirectories.Where(directory => !watchers.ContainsKey(directory)))
                {
                    try
                    {
                        var watcher = new BoundFolderWatcher(directory);
                        watcher.Changed += (_, _) => QueueBoundFolderRefresh(box.Id);
                        watcher.Renamed += (_, eventArgs) =>
                            QueueStorageFolderRename(box.Id, eventArgs);
                        watchers.Add(directory, watcher);
                    }
                    catch (Exception exception)
                    {
                        _logger.Error(
                            exception,
                            $"Failed to watch mapping references for box {box.Id:N}: {directory}");
                    }
                }
            }
        }
        catch (Exception exception)
        {
            _logger.Error(exception, "Failed to synchronize mapping reference watchers.");
        }
        finally
        {
            _mappingWatcherSyncGate.Release();
        }
    }

    internal static IReadOnlyList<string> GetMappingWatchDirectories(
        IEnumerable<WitchDrawer.Core.Models.DrawerItem> items)
    {
        var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            if (string.IsNullOrWhiteSpace(item.SourcePath))
            {
                continue;
            }

            try
            {
                var directory = Path.GetDirectoryName(Path.GetFullPath(item.SourcePath));
                if (!string.IsNullOrWhiteSpace(directory))
                {
                    directories.Add(directory);
                }
            }
            catch (Exception exception) when (exception is ArgumentException
                                               or NotSupportedException
                                               or PathTooLongException)
            {
            }
        }

        return directories.ToArray();
    }

    private void QueueBoundFolderRefresh(Guid boxId)
    {
        if (_closing)
        {
            return;
        }

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null)
        {
            return;
        }

        dispatcher.BeginInvoke(
            new Action(async () =>
            {
                if (_closing)
                {
                    return;
                }

                try
                {
                    await RefreshItemsAsync(boxId);
                    ItemsChanged?.Invoke(this, new BoxItemsChangedEventArgs(boxId));
                }
                catch (Exception exception)
                {
                    _logger.Error(exception, $"Failed to refresh storage folder box {boxId:N}.");
                }
            }));
    }

    private void QueueStorageFolderRename(
        Guid boxId,
        StorageFolderRenamedEventArgs eventArgs)
    {
        if (_closing)
        {
            return;
        }

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null)
        {
            return;
        }

        dispatcher.BeginInvoke(
            new Action(async () =>
            {
                try
                {
                    await _drawerService.SynchronizeExternalRenameAsync(
                        boxId,
                        eventArgs.OldPath,
                        eventArgs.NewPath);
                }
                catch (Exception exception)
                {
                    _logger.Error(
                        exception,
                        $"Failed to synchronize external rename for box {boxId:N}.");
                }
            }));
    }

    private void OnDesktopProjectLinksChanged(object? sender, EventArgs e)
    {
        QueueProjectLinkedLayoutRefresh();
        if (sender is DesktopBoxViewModel { IsProjectBox: true } project)
        {
            _ = RefreshContainingProjectFolderAsync(project.BoxId);
        }
    }

    private void OnDesktopProjectFolderChanged(object? sender, EventArgs e)
    {
        if (sender is not DesktopBoxViewModel { IsProjectBox: true } project)
        {
            return;
        }

        _ = RefreshContainingProjectFolderAsync(project.BoxId);
    }

    private void OnProjectFolderMemberOpenRequested(Guid projectBoxId)
    {
        _ = OpenProjectFolderMemberAsync(projectBoxId);
    }

    private async Task RefreshContainingProjectFolderAsync(Guid projectBoxId)
    {
        var folderId = await _projectFolderService.GetFolderForProjectAsync(projectBoxId);
        if (folderId is Guid id && _windows.TryGetValue(id, out var folderWindow))
        {
            await folderWindow.ViewModel.LoadAsync();
            folderWindow.ResyncSizeToContent();
        }
    }

    private async Task OpenProjectFolderMemberAsync(Guid projectBoxId)
    {
        var folderId = await _projectFolderService.GetFolderForProjectAsync(projectBoxId);
        if (folderId is not Guid containingFolderId
            || !_windows.TryGetValue(containingFolderId, out var folderWindow)
            || !_windows.TryGetValue(projectBoxId, out var projectWindow))
        {
            return;
        }

        var clickAction = ProjectFolderInteraction.GetMemberClickAction(
            _openedGroupedProjectIds.Contains(projectBoxId),
            projectWindow.IsVisible);
        if (clickAction == ProjectFolderMemberClickAction.Hide)
        {
            _openedGroupedProjectIds.Remove(projectBoxId);
            SetProjectWindowVisibilityWithoutLayoutRefresh(projectWindow, isVisible: false);
            await ApplyProjectLinkedLayoutsAsync(
                refreshScope: ProjectAttachmentLayoutScope.ForProject(projectBoxId));
            return;
        }

        var folderBounds = folderWindow.GetVisibleBounds();
        _openedGroupedProjectIds.Add(projectBoxId);
        await projectWindow.ViewModel.LoadAsync();
        if (!projectWindow.IsVisible)
        {
            SetProjectWindowVisibilityWithoutLayoutRefresh(projectWindow, isVisible: true);
        }

        // Reveal and place this member's visible attachments first so its complete
        // four-direction footprint participates in folder placement.
        var refreshScope = ProjectAttachmentLayoutScope.ForProject(projectBoxId);
        await ApplyProjectLinkedLayoutsAsync(refreshScope: refreshScope);
        var workArea = projectWindow.GetWorkAreaDip();
        var projectBounds = projectWindow.GetVisibleBounds();
        var memberFootprint = await CreateVisibleProjectMemberFootprintAsync(
            projectBoxId,
            projectWindow);
        var memberProjectIds = (await _projectFolderService.GetMembersAsync(containingFolderId))
            .Select(member => member.ProjectBoxId)
            .ToHashSet();
        var occupiedMemberBounds = new List<Rect>();
        foreach (var memberProjectId in _openedGroupedProjectIds.Where(
                     id => id != projectBoxId && memberProjectIds.Contains(id)))
        {
            if (!_windows.TryGetValue(memberProjectId, out var memberWindow)
                || !memberWindow.IsVisible)
            {
                continue;
            }

            var occupiedFootprint = await CreateVisibleProjectMemberFootprintAsync(
                memberProjectId,
                memberWindow);
            var occupiedBounds = occupiedFootprint.RelativeBounds;
            var occupiedProjectBounds = memberWindow.GetVisibleBounds();
            occupiedBounds.Offset(
                occupiedProjectBounds.Left,
                occupiedProjectBounds.Top);
            occupiedMemberBounds.Add(occupiedBounds);
        }

        var placement = ProjectFolderInteraction.GetOpenedProjectPlacement(
            folderBounds,
            memberFootprint,
            workArea,
            occupiedMemberBounds);

        projectWindow.MoveToVisibleOrigin(
            placement.Left,
            placement.Top);
        projectWindow.QueueSendToBottom();
        await ApplyProjectLinkedLayoutsAsync(refreshScope: refreshScope);
    }

    private void SetProjectWindowVisibilityWithoutLayoutRefresh(
        DesktopBoxWindow projectWindow,
        bool isVisible)
    {
        var wasApplyingProjectLayout = _isApplyingProjectLayout;
        _isApplyingProjectLayout = true;
        try
        {
            if (isVisible)
            {
                projectWindow.Show();
                projectWindow.RestoreWithoutActivation();
            }
            else
            {
                projectWindow.Hide();
            }
        }
        finally
        {
            _isApplyingProjectLayout = wasApplyingProjectLayout;
        }
    }

    private async Task<ProjectFolderMemberFootprint> CreateVisibleProjectMemberFootprintAsync(
        Guid projectBoxId,
        DesktopBoxWindow projectWindow)
    {
        var attachmentBounds = new List<Rect>();
        var linkedBoxes = await _projectService.GetLinkedBoxesAsync(projectBoxId);
        foreach (var link in linkedBoxes)
        {
            if (link.IsVisible
                && projectWindow.ViewModel.IsProjectAttachmentSideVisible(link.AttachmentSide)
                && _windows.TryGetValue(link.LinkedBoxId, out var linkedWindow)
                && linkedWindow.IsVisible)
            {
                attachmentBounds.Add(linkedWindow.GetVisibleBounds());
            }
        }

        if (_paperTodoHost is not null)
        {
            var linkedPapers = await _projectService.GetLinkedPapersAsync(projectBoxId);
            foreach (var link in linkedPapers)
            {
                if (link.IsVisible
                    && projectWindow.ViewModel.IsProjectAttachmentSideVisible(link.AttachmentSide)
                    && _paperTodoHost.TryGetPaperBounds(link.PaperId, out var paperBounds))
                {
                    attachmentBounds.Add(paperBounds);
                }
            }
        }

        return ProjectFolderInteraction.CreateMemberFootprint(
            projectWindow.GetVisibleBounds(),
            attachmentBounds);
    }

    private async Task ReturnProjectToFolderAsync(Guid projectBoxId)
    {
        var folderId = await _projectFolderService.GetFolderForProjectAsync(projectBoxId);
        if (folderId is not Guid containingFolderId)
        {
            return;
        }

        _openedGroupedProjectIds.Remove(projectBoxId);
        _temporarilyHiddenProjectFolderIds.Remove(containingFolderId);
        if (_windows.TryGetValue(projectBoxId, out var projectWindow))
        {
            SetProjectWindowVisibilityWithoutLayoutRefresh(projectWindow, isVisible: false);
        }

        if (_windows.TryGetValue(containingFolderId, out var folderWindow))
        {
            await folderWindow.ViewModel.LoadAsync();
            if (!folderWindow.IsVisible)
            {
                folderWindow.Show();
                folderWindow.RestoreWithoutActivation();
            }

            folderWindow.QueueSendToBottom();
        }

        await ApplyProjectLinkedLayoutsAsync(
            refreshScope: ProjectAttachmentLayoutScope.ForProject(projectBoxId));
    }

    private async Task RemoveProjectFolderMemberAfterDragAsync(
        Guid projectBoxId,
        ProjectFolderDragOutcome outcome)
    {
        try
        {
            var folderId = await _projectFolderService.GetFolderForProjectAsync(projectBoxId);
            if (folderId is not Guid containingFolderId)
            {
                return;
            }

            await _projectFolderService.RemoveProjectAsync(projectBoxId);
            _openedGroupedProjectIds.Remove(projectBoxId);
            _temporarilyHiddenProjectFolderIds.Remove(containingFolderId);
            await RefreshAsync();

            if (outcome == ProjectFolderDragOutcome.DetachAndShowProject
                && _windows.TryGetValue(projectBoxId, out var projectWindow)
                && !projectWindow.IsVisible)
            {
                projectWindow.Show();
                projectWindow.RestoreWithoutActivation();
                projectWindow.QueueSendToBottom();
            }
        }
        catch (Exception exception)
        {
            _logger.Error(exception, "Failed to remove a dragged project from its folder.");
        }
    }

    private async Task<bool> ReorderProjectFolderMembersAsync(
        Guid folderBoxId,
        IReadOnlyList<Guid> orderedProjectBoxIds)
    {
        try
        {
            await _projectFolderService.ReorderMembersAsync(
                folderBoxId,
                orderedProjectBoxIds);
            return true;
        }
        catch (Exception exception)
        {
            _logger.Error(exception, "Failed to reorder project folder members.");
            return false;
        }
    }

    private void OnPaperDragCompleted(object? sender, PaperDragCompletedEventArgs e)
    {
        if (_closing || _isApplyingProjectLayout || e.Bounds.IsEmpty)
        {
            return;
        }

        _ = TryAttachDroppedPaperToProjectAsync(e);
    }

    private void OnPaperRemoved(object? sender, PaperRemovedEventArgs e)
    {
        if (_closing || string.IsNullOrWhiteSpace(e.PaperId))
        {
            return;
        }

        _ = UnlinkDeletedPaperAsync(e.PaperId);
    }

    private void OnTodoCountChanged(object? sender, ProjectTodoCountChangedEventArgs e)
    {
        if (!_closing && !string.IsNullOrWhiteSpace(e.PaperId))
        {
            _ = RefreshProjectFolderForLinkedPaperAsync(e.PaperId);
        }
    }

    private async Task RefreshProjectFolderForLinkedPaperAsync(string paperId)
    {
        try
        {
            var projectBoxId = await _projectService.GetProjectBoxForLinkedPaperAsync(paperId);
            if (projectBoxId is Guid id)
            {
                await RefreshContainingProjectFolderAsync(id);
            }
        }
        catch (Exception exception)
        {
            _logger.Error(exception, "Failed to refresh a project folder todo badge.");
        }
    }

    private void OnWindowIsVisibleChanged(
        object sender,
        System.Windows.DependencyPropertyChangedEventArgs e)
    {
        if (_closing || _isApplyingProjectLayout)
        {
            return;
        }

        QueueProjectLinkedLayoutRefresh();
    }

    private void QueueProjectLinkedLayoutRefresh()
    {
        if (_closing || Interlocked.Exchange(ref _projectLayoutRefreshQueued, 1) == 1)
        {
            return;
        }

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted)
        {
            Interlocked.Exchange(ref _projectLayoutRefreshQueued, 0);
            return;
        }

        dispatcher.BeginInvoke(
            new Action(async () =>
            {
                try
                {
                    await ApplyProjectLinkedLayoutsAsync();
                }
                catch (Exception exception)
                {
                    _logger.Error(exception, "Failed to apply project linked box layout.");
                }
                finally
                {
                    Interlocked.Exchange(ref _projectLayoutRefreshQueued, 0);
                }
            }));
    }

    private async Task ApplyProjectLinkedLayoutsAsync(
        IReadOnlyList<Box>? knownBoxes = null,
        ProjectAttachmentLayoutScope? refreshScope = null)
    {
        if (_closing || _isApplyingProjectLayout)
        {
            return;
        }

        var boxes = (knownBoxes ?? (await _drawerService.GetBoxesAsync()).ToArray())
            .Where(box => box.Type is not BoxType.Todo and not BoxType.Note)
            .ToArray();
        _isApplyingProjectLayout = true;
        try
        {
            var effectiveScope = refreshScope ?? ProjectAttachmentLayoutScope.All;
            if (effectiveScope.ProjectBoxId is Guid scopedProjectBoxId)
            {
                _liveProjectAttachments.Remove(scopedProjectBoxId);
            }

            var liveProjectIds = boxes
                .Where(effectiveScope.Includes)
                .Select(projectBox => projectBox.Id)
                .ToHashSet();
            if (effectiveScope.ProjectBoxId is null)
            {
                foreach (var staleProjectId in _liveProjectAttachments.Keys
                             .Where(projectId => !liveProjectIds.Contains(projectId))
                             .ToArray())
                {
                    _liveProjectAttachments.Remove(staleProjectId);
                }
            }

            foreach (var projectBox in boxes.Where(effectiveScope.Includes))
            {
                if (!_windows.TryGetValue(projectBox.Id, out var projectWindow))
                {
                    continue;
                }

                var liveAttachments = new LiveProjectAttachmentState();
                _liveProjectAttachments[projectBox.Id] = liveAttachments;
                var attachmentIndices = new Dictionary<ProjectAttachmentSide, int>();
                var occupiedAttachmentBounds = new Dictionary<ProjectAttachmentSide, List<Rect>>();
                var links = await _projectService.GetLinkedBoxesAsync(projectBox.Id);
                foreach (var link in links)
                {
                    if (!_windows.TryGetValue(link.LinkedBoxId, out var linkedWindow))
                    {
                        continue;
                    }

                    if (!projectWindow.IsVisible
                        || !projectWindow.ViewModel.IsProjectAttachmentSideVisible(
                            link.AttachmentSide)
                        || !link.IsVisible)
                    {
                        if (linkedWindow.IsVisible)
                        {
                            linkedWindow.Hide();
                        }

                        continue;
                    }

                    if (!linkedWindow.IsVisible)
                    {
                        await linkedWindow.ViewModel.EnsureLoadedAsync();
                        linkedWindow.Show();
                        linkedWindow.RestoreWithoutActivation();
                    }

                    if (!ShouldAutoPlaceProjectAttachment(
                            await IsProjectLinkedBoxManuallyPositionedAsync(link.LinkedBoxId)))
                    {
                        linkedWindow.QueueSendToBottom();
                        continue;
                    }

                    liveAttachments.LinkedBoxIds.Add(link.LinkedBoxId);

                    var occupiedBounds = GetProjectAttachmentOccupiedBounds(
                        occupiedAttachmentBounds,
                        link.AttachmentSide);
                    var placement = PlaceLinkedWindowAtProjectSide(
                        projectWindow,
                        linkedWindow,
                        link.AttachmentSide,
                        NextAttachmentIndex(attachmentIndices, link.AttachmentSide),
                        occupiedBounds);
                    occupiedBounds.Add(placement);
                    linkedWindow.QueueSendToBottom();
                }

                if (_paperTodoHost is null)
                {
                    continue;
                }

                var paperLinks = await _projectService.GetLinkedPapersAsync(projectBox.Id);
                foreach (var link in paperLinks)
                {
                    var shouldShow = projectWindow.IsVisible
                        && projectWindow.ViewModel.IsProjectAttachmentSideVisible(
                            link.AttachmentSide)
                        && link.IsVisible;
                    if (!shouldShow)
                    {
                        _paperTodoHost.TrySetProjectAttachmentPresentation(
                            link.PaperId,
                            Rect.Empty,
                            isVisible: false);
                        continue;
                    }

                    if (!_paperTodoHost.TryGetPaperBounds(link.PaperId, out var paperBounds))
                    {
                        continue;
                    }

                    if (!ShouldAutoPlaceProjectAttachment(
                            await IsProjectLinkedPaperManuallyPositionedAsync(link.PaperId)))
                    {
                        _paperTodoHost.TrySetProjectAttachmentPresentation(
                            link.PaperId,
                            paperBounds,
                            isVisible: true);
                        continue;
                    }

                    liveAttachments.LinkedPaperIds.Add(link.PaperId);

                    var occupiedBounds = GetProjectAttachmentOccupiedBounds(
                        occupiedAttachmentBounds,
                        link.AttachmentSide);
                    var placement = GetProjectAttachmentPlacement(
                        projectWindow.GetVisibleBounds(),
                        paperBounds.Size,
                        link.AttachmentSide,
                        NextAttachmentIndex(attachmentIndices, link.AttachmentSide),
                        projectWindow.GetWorkAreaDip(),
                        occupiedBounds);
                    _paperTodoHost.TrySetProjectAttachmentPresentation(
                        link.PaperId,
                        placement,
                        isVisible: true);
                    occupiedBounds.Add(placement);
                }
            }
        }
        finally
        {
            _isApplyingProjectLayout = false;
        }
    }

    private static Rect PlaceLinkedWindowAtProjectSide(
        DesktopBoxWindow projectWindow,
        DesktopBoxWindow linkedWindow,
        ProjectAttachmentSide side,
        int visibleIndex,
        IReadOnlyList<Rect> occupiedBounds)
    {
        // A manual-size window already has its native client bounds. Measuring it
        // with an unbounded constraint can arrange the WPF root at its content
        // size (even while the HWND and Width/Height stay at the saved size), so
        // linked placement must only measure content-driven windows.
        if (linkedWindow.GetManualWindowSizeState() is null)
        {
            linkedWindow.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        }

        var linkedBounds = linkedWindow.GetVisibleBounds();
        var linkedWidth = linkedBounds.Width > 1
            ? linkedBounds.Width
            : Math.Max(180, linkedWindow.DesiredSize.Width - 12);
        var linkedHeight = linkedBounds.Height > 1
            ? linkedBounds.Height
            : Math.Max(100, linkedWindow.DesiredSize.Height - 12);
        var placement = GetProjectAttachmentPlacement(
            projectWindow.GetVisibleBounds(),
            new Size(linkedWidth, linkedHeight),
            side,
            visibleIndex,
            projectWindow.GetWorkAreaDip(),
            occupiedBounds);
        linkedWindow.MoveToVisibleOrigin(placement.Left, placement.Top);
        return placement;
    }

    private static List<Rect> GetProjectAttachmentOccupiedBounds(
        IDictionary<ProjectAttachmentSide, List<Rect>> occupiedAttachmentBounds,
        ProjectAttachmentSide side)
    {
        var normalizedSide = ProjectAttachmentSideCatalog.Normalize(side);
        if (!occupiedAttachmentBounds.TryGetValue(normalizedSide, out var bounds))
        {
            bounds = [];
            occupiedAttachmentBounds[normalizedSide] = bounds;
        }

        return bounds;
    }

    internal static ProjectAttachmentSide DetermineProjectAttachmentSide(
        Rect projectBounds,
        Rect droppedBounds)
    {
        var horizontalDistance =
            (droppedBounds.Left + (droppedBounds.Width / 2)) -
            (projectBounds.Left + (projectBounds.Width / 2));
        var verticalDistance =
            (droppedBounds.Top + (droppedBounds.Height / 2)) -
            (projectBounds.Top + (projectBounds.Height / 2));

        if (Math.Abs(horizontalDistance) >= Math.Abs(verticalDistance))
        {
            return horizontalDistance < 0
                ? ProjectAttachmentSide.Left
                : ProjectAttachmentSide.Right;
        }

        return verticalDistance < 0
            ? ProjectAttachmentSide.Top
            : ProjectAttachmentSide.Bottom;
    }

    internal static bool IsProjectAttachmentDropCandidate(
        Rect projectBounds,
        Rect droppedBounds)
    {
        if (projectBounds.IsEmpty || droppedBounds.IsEmpty)
        {
            return false;
        }

        projectBounds.Inflate(ProjectAttachmentDropMargin, ProjectAttachmentDropMargin);
        return projectBounds.IntersectsWith(droppedBounds);
    }

    internal static bool ShouldUnlinkProjectAttachment(
        bool hasProjectDropTarget,
        bool isExplicitUnlinkRequested) =>
        !hasProjectDropTarget && isExplicitUnlinkRequested;

    internal static bool ShouldAutoPlaceProjectAttachment(bool isManuallyPositioned) =>
        !isManuallyPositioned;

    internal static Rect GetProjectAttachmentPlacement(
        Rect projectBounds,
        Size attachmentSize,
        ProjectAttachmentSide side,
        int stackIndex,
        Rect workArea,
        IReadOnlyList<Rect>? occupiedBounds = null)
    {
        var normalizedSide = ProjectAttachmentSideCatalog.Normalize(side);
        var width = Math.Min(Math.Max(attachmentSize.Width, 1), Math.Max(workArea.Width, 1));
        var height = Math.Min(Math.Max(attachmentSize.Height, 1), Math.Max(workArea.Height, 1));
        var index = Math.Max(0, stackIndex);
        var horizontalCapacity = Math.Max(
            1,
            (int)Math.Floor(
                (Math.Max(workArea.Right - projectBounds.Left, width) + ProjectAttachmentStackGap) /
                (width + ProjectAttachmentStackGap)));
        var verticalCapacity = Math.Max(
            1,
            (int)Math.Floor(
                (Math.Max(workArea.Bottom - projectBounds.Top, height) + ProjectAttachmentStackGap) /
                (height + ProjectAttachmentStackGap)));
        var left = projectBounds.Right + ProjectAttachmentGap;
        var top = projectBounds.Top;

        switch (normalizedSide)
        {
            case ProjectAttachmentSide.Left:
            {
                var row = index % verticalCapacity;
                var column = index / verticalCapacity;
                var leftColumnCapacity = Math.Max(
                    0,
                    (int)Math.Floor(
                        Math.Max(0, projectBounds.Left - workArea.Left - ProjectAttachmentGap
                            + ProjectAttachmentStackGap) /
                        (width + ProjectAttachmentStackGap)));
                left = column < leftColumnCapacity
                    ? projectBounds.Left - width - ProjectAttachmentGap
                        - column * (width + ProjectAttachmentStackGap)
                    : projectBounds.Right + ProjectAttachmentGap
                        + (column - leftColumnCapacity) * (width + ProjectAttachmentStackGap);
                top = projectBounds.Top + row * (height + ProjectAttachmentStackGap);
                break;
            }
            case ProjectAttachmentSide.Top:
            {
                var column = index % horizontalCapacity;
                var row = index / horizontalCapacity;
                var topRowCapacity = Math.Max(
                    0,
                    (int)Math.Floor(
                        Math.Max(0, projectBounds.Top - workArea.Top - ProjectAttachmentGap
                            + ProjectAttachmentStackGap) /
                        (height + ProjectAttachmentStackGap)));
                left = projectBounds.Left + column * (width + ProjectAttachmentStackGap);
                top = row < topRowCapacity
                    ? projectBounds.Top - height - ProjectAttachmentGap
                        - row * (height + ProjectAttachmentStackGap)
                    : projectBounds.Bottom + ProjectAttachmentGap
                        + (row - topRowCapacity) * (height + ProjectAttachmentStackGap);
                break;
            }
            case ProjectAttachmentSide.Bottom:
            {
                var column = index % horizontalCapacity;
                var row = index / horizontalCapacity;
                var bottomRowCapacity = Math.Max(
                    0,
                    (int)Math.Floor(
                        Math.Max(0, workArea.Bottom - projectBounds.Bottom - ProjectAttachmentGap
                            + ProjectAttachmentStackGap) /
                        (height + ProjectAttachmentStackGap)));
                left = projectBounds.Left + column * (width + ProjectAttachmentStackGap);
                top = row < bottomRowCapacity
                    ? projectBounds.Bottom + ProjectAttachmentGap
                        + row * (height + ProjectAttachmentStackGap)
                    : projectBounds.Top - height - ProjectAttachmentGap
                        - (row - bottomRowCapacity) * (height + ProjectAttachmentStackGap);
                break;
            }
            default:
            {
                var row = index % verticalCapacity;
                var column = index / verticalCapacity;
                var rightColumnCapacity = Math.Max(
                    0,
                    (int)Math.Floor(
                        Math.Max(0, workArea.Right - projectBounds.Right - ProjectAttachmentGap
                            + ProjectAttachmentStackGap) /
                        (width + ProjectAttachmentStackGap)));
                left = column < rightColumnCapacity
                    ? projectBounds.Right + ProjectAttachmentGap
                        + column * (width + ProjectAttachmentStackGap)
                    : projectBounds.Left - width - ProjectAttachmentGap
                        - (column - rightColumnCapacity) * (width + ProjectAttachmentStackGap);
                top = projectBounds.Top + row * (height + ProjectAttachmentStackGap);
                break;
            }
        }

        var maxLeft = Math.Max(workArea.Left, workArea.Right - width);
        var maxTop = Math.Max(workArea.Top, workArea.Bottom - height);
        var placement = new Rect(
            Math.Clamp(left, workArea.Left, maxLeft),
            Math.Clamp(top, workArea.Top, maxTop),
            width,
            height);
        return ResolveProjectAttachmentPlacementOverlap(
            placement,
            normalizedSide,
            workArea,
            occupiedBounds);
    }

    private static Rect ResolveProjectAttachmentPlacementOverlap(
        Rect placement,
        ProjectAttachmentSide side,
        Rect workArea,
        IReadOnlyList<Rect>? occupiedBounds)
    {
        if (occupiedBounds is null || occupiedBounds.Count == 0)
        {
            return placement;
        }

        var candidate = placement;
        for (var attempt = 0; attempt <= occupiedBounds.Count; attempt++)
        {
            var blockingBounds = occupiedBounds
                .Where(bounds => candidate.IntersectsWith(bounds))
                .ToArray();
            if (blockingBounds.Length == 0)
            {
                return candidate;
            }

            if (side is ProjectAttachmentSide.Left or ProjectAttachmentSide.Right)
            {
                var nextTop = blockingBounds.Max(bounds => bounds.Bottom) + ProjectAttachmentStackGap;
                if (nextTop + candidate.Height > workArea.Bottom)
                {
                    return placement;
                }

                candidate = new Rect(
                    candidate.Left,
                    nextTop,
                    candidate.Width,
                    candidate.Height);
            }
            else
            {
                var nextLeft = blockingBounds.Max(bounds => bounds.Right) + ProjectAttachmentStackGap;
                if (nextLeft + candidate.Width > workArea.Right)
                {
                    return placement;
                }

                candidate = new Rect(
                    nextLeft,
                    candidate.Top,
                    candidate.Width,
                    candidate.Height);
            }
        }

        return placement;
    }

    private static int NextAttachmentIndex(
        IDictionary<ProjectAttachmentSide, int> indices,
        ProjectAttachmentSide side)
    {
        var normalizedSide = ProjectAttachmentSideCatalog.Normalize(side);
        var index = indices.TryGetValue(normalizedSide, out var existing) ? existing : 0;
        indices[normalizedSide] = index + 1;
        return index;
    }

    private async Task TryGroupDroppedProjectAsync(
        DesktopBoxWindow droppedWindow,
        Point? dropPoint)
    {
        if (_closing || _isApplyingProjectLayout || !droppedWindow.ViewModel.IsProjectBox)
        {
            return;
        }

        try
        {
            var projectId = droppedWindow.ViewModel.BoxId;
            var droppedBounds = droppedWindow.GetVisibleBounds();
            var dropBounds = ResolveProjectAttachmentDropBounds(droppedBounds, dropPoint);
            var target = FindProjectGroupingTarget(dropBounds, projectId);
            var previousFolderId = await _projectFolderService.GetFolderForProjectAsync(projectId);

            if (previousFolderId is Guid memberFolderId)
            {
                var folderBounds = _windows.TryGetValue(memberFolderId, out var memberFolderWindow)
                    ? memberFolderWindow.GetVisibleBounds()
                    : Rect.Empty;
                var releasePoint = dropPoint ?? Center(droppedBounds);
                if (!ProjectFolderInteraction.ShouldDetachMember(
                        ProjectFolderDragOrigin.ProjectWindow,
                        folderBounds,
                        releasePoint))
                {
                    return;
                }
            }

            if (target is null)
            {
                if (previousFolderId is Guid oldFolderId
                    && _openedGroupedProjectIds.Contains(projectId))
                {
                    await _projectFolderService.RemoveProjectAsync(projectId);
                    _openedGroupedProjectIds.Remove(projectId);
                    _groupHiddenProjectIds.Remove(projectId);
                    _temporarilyHiddenProjectFolderIds.Remove(oldFolderId);
                    await RefreshAsync();
                }

                return;
            }

            var targetBounds = target.GetVisibleBounds();
            Guid folderId;
            if (target.ViewModel.IsProjectFolder)
            {
                folderId = target.ViewModel.BoxId;
                await _projectFolderService.AddProjectAsync(folderId, projectId);
            }
            else
            {
                var targetProjectId = target.ViewModel.BoxId;
                var targetFolderId = await _projectFolderService.GetFolderForProjectAsync(targetProjectId);
                if (targetFolderId is Guid existingFolderId)
                {
                    folderId = existingFolderId;
                    await _projectFolderService.AddProjectAsync(folderId, projectId);
                }
                else
                {
                    if (previousFolderId is Guid oldFolderId)
                    {
                        await _projectFolderService.RemoveProjectAsync(projectId);
                        _temporarilyHiddenProjectFolderIds.Remove(oldFolderId);
                    }

                    var folder = await _projectFolderService.CreateAsync(
                        "项目文件夹",
                        [targetProjectId, projectId]);
                    folderId = folder.Id;
                }
            }

            _openedGroupedProjectIds.Remove(projectId);
            _groupHiddenProjectIds.Add(projectId);
            _temporarilyHiddenProjectFolderIds.Remove(folderId);
            await RefreshAsync();
            if (_windows.TryGetValue(folderId, out var folderWindow))
            {
                folderWindow.MoveToVisibleOrigin(targetBounds.Left, targetBounds.Top);
                if (!folderWindow.IsVisible)
                {
                    folderWindow.Show();
                    folderWindow.RestoreWithoutActivation();
                }

                await SavePositionAsync(folderId);
                folderWindow.QueueSendToBottom();
            }
        }
        catch (Exception exception)
        {
            _logger.Error(exception, "Failed to update a project folder after drag.");
        }
    }

    private DesktopBoxWindow? FindProjectGroupingTarget(Rect dropBounds, Guid excludedProjectId)
    {
        return _windows.Values
            .Where(window => window.IsVisible
                && window.ViewModel.BoxId != excludedProjectId
                && (window.ViewModel.IsProjectBox || window.ViewModel.IsProjectFolder)
                && IsProjectAttachmentDropCandidate(window.GetVisibleBounds(), dropBounds))
            .OrderBy(window => DistanceSquared(
                Center(window.GetVisibleBounds()),
                Center(dropBounds)))
            .FirstOrDefault();
    }

    private static Point Center(Rect bounds) =>
        new(bounds.Left + (bounds.Width / 2), bounds.Top + (bounds.Height / 2));

    private static double DistanceSquared(Point first, Point second)
    {
        var x = first.X - second.X;
        var y = first.Y - second.Y;
        return (x * x) + (y * y);
    }

    private async Task TryAttachDroppedBoxToProjectAsync(
        DesktopBoxWindow droppedWindow,
        Point? dropPoint,
        bool isExplicitUnlinkRequested)
    {
        if (_closing || _isApplyingProjectLayout || droppedWindow.ViewModel.IsProjectBox)
        {
            return;
        }

        try
        {
            var droppedBounds = droppedWindow.GetVisibleBounds();
            var dropBounds = ResolveProjectAttachmentDropBounds(droppedBounds, dropPoint);
            var target = FindProjectDropTarget(
                droppedBounds,
                dropBounds,
                droppedWindow.ViewModel.BoxId);
            var linkedProjectId = await _projectService.GetProjectBoxForLinkedBoxAsync(
                droppedWindow.ViewModel.BoxId);
            if (target is null)
            {
                if (ShouldUnlinkProjectAttachment(
                        hasProjectDropTarget: false,
                        isExplicitUnlinkRequested)
                    && linkedProjectId is Guid detachedProjectId)
                {
                    await SetProjectLinkedBoxManuallyPositionedAsync(
                        droppedWindow.ViewModel.BoxId,
                        isManuallyPositioned: false);
                    await _projectService.UnlinkBoxAsync(
                        detachedProjectId,
                        droppedWindow.ViewModel.BoxId);
                    await RefreshProjectLinkStateAsync(
                        detachedProjectId,
                        "已取消文件收纳盒关联");
                    QueueProjectLinkedLayoutRefresh();
                }
                else if (linkedProjectId is Guid retainedProjectId)
                {
                    await SetProjectLinkedBoxManuallyPositionedAsync(
                        droppedWindow.ViewModel.BoxId,
                        isManuallyPositioned: true);
                    await RefreshProjectLinkStateAsync(
                        retainedProjectId,
                        "已移动文件收纳盒，仍保持关联");
                }

                return;
            }

            if (linkedProjectId is Guid existingProjectId
                && existingProjectId != target.ViewModel.BoxId)
            {
                var targetSide = DetermineProjectAttachmentSide(
                    target.GetVisibleBounds(),
                    dropBounds);
                var wasManualBeforeTransfer = await IsProjectLinkedBoxManuallyPositionedAsync(
                    droppedWindow.ViewModel.BoxId);
                await SetProjectLinkedBoxManuallyPositionedAsync(
                    droppedWindow.ViewModel.BoxId,
                    isManuallyPositioned: false);
                if (await target.ViewModel.MoveProjectBoxHereAtSideAsync(
                        droppedWindow.ViewModel.BoxId,
                        targetSide))
                {
                    await RefreshProjectLinkStateAsync(
                        existingProjectId,
                        "文件收纳盒已移到其他项目");
                    QueueProjectLinkedLayoutRefresh();
                }
                else if (wasManualBeforeTransfer)
                {
                    await SetProjectLinkedBoxManuallyPositionedAsync(
                        droppedWindow.ViewModel.BoxId,
                        isManuallyPositioned: true);
                }

                return;
            }

            var side = DetermineProjectAttachmentSide(
                target.GetVisibleBounds(),
                dropBounds);
            var wasManuallyPositioned = linkedProjectId is not null
                && await IsProjectLinkedBoxManuallyPositionedAsync(
                    droppedWindow.ViewModel.BoxId);
            await SetProjectLinkedBoxManuallyPositionedAsync(
                droppedWindow.ViewModel.BoxId,
                isManuallyPositioned: false);
            if (await target.ViewModel.LinkProjectBoxAtSideAsync(
                    droppedWindow.ViewModel.BoxId,
                    side))
            {
                QueueProjectLinkedLayoutRefresh();
            }
            else if (wasManuallyPositioned)
            {
                await SetProjectLinkedBoxManuallyPositionedAsync(
                    droppedWindow.ViewModel.BoxId,
                    isManuallyPositioned: true);
            }
        }
        catch (Exception exception)
        {
            _logger.Error(exception, "Failed to update a project file-box attachment after drag.");
        }
    }

    private async Task TryAttachDroppedPaperToProjectAsync(PaperDragCompletedEventArgs geometry)
    {
        if (_closing || _isApplyingProjectLayout || _paperTodoHost is null)
        {
            return;
        }

        try
        {
            var dropBounds = ResolveProjectAttachmentDropBounds(
                geometry.Bounds,
                geometry.DropPoint);
            var target = FindProjectDropTarget(geometry.Bounds, dropBounds, excludedBoxId: null);
            var linkedProjectId = await _projectService.GetProjectBoxForLinkedPaperAsync(geometry.PaperId);
            if (target is null)
            {
                if (ShouldUnlinkProjectAttachment(
                        hasProjectDropTarget: false,
                        geometry.IsExplicitProjectUnlinkRequested)
                    && linkedProjectId is Guid detachedProjectId)
                {
                    await SetProjectLinkedPaperManuallyPositionedAsync(
                        geometry.PaperId,
                        isManuallyPositioned: false);
                    await _projectService.UnlinkPaperAsync(detachedProjectId, geometry.PaperId);
                    await RefreshProjectLinkStateAsync(
                        detachedProjectId,
                        "已取消桌面便签关联");
                    QueueProjectLinkedLayoutRefresh();
                }
                else if (linkedProjectId is Guid retainedProjectId)
                {
                    await SetProjectLinkedPaperManuallyPositionedAsync(
                        geometry.PaperId,
                        isManuallyPositioned: true);
                    await RefreshProjectLinkStateAsync(
                        retainedProjectId,
                        "已移动桌面便签，仍保持关联");
                }

                return;
            }

            if (linkedProjectId is Guid existingProjectId
                && existingProjectId != target.ViewModel.BoxId)
            {
                await _projectService.UnlinkPaperAsync(existingProjectId, geometry.PaperId);
                await RefreshProjectLinkStateAsync(
                    existingProjectId,
                    "桌面便签已移到其他项目");
            }

            var side = DetermineProjectAttachmentSide(
                target.GetVisibleBounds(),
                dropBounds);
            var wasManuallyPositioned = linkedProjectId is not null
                && await IsProjectLinkedPaperManuallyPositionedAsync(geometry.PaperId);
            await SetProjectLinkedPaperManuallyPositionedAsync(
                geometry.PaperId,
                isManuallyPositioned: false);
            if (await target.ViewModel.LinkProjectPaperAtSideAsync(geometry.PaperId, side))
            {
                QueueProjectLinkedLayoutRefresh();
            }
            else if (wasManuallyPositioned)
            {
                await SetProjectLinkedPaperManuallyPositionedAsync(
                    geometry.PaperId,
                    isManuallyPositioned: true);
            }
        }
        catch (Exception exception)
        {
            _logger.Error(exception, "Failed to update a PaperTodo attachment after drag.");
        }
    }

    private async Task UnlinkDeletedPaperAsync(string paperId)
    {
        try
        {
            var linkedProjectId = await _projectService.GetProjectBoxForLinkedPaperAsync(paperId);
            if (linkedProjectId is not Guid projectBoxId)
            {
                return;
            }

            await _projectService.UnlinkPaperAsync(projectBoxId, paperId);
            await RefreshProjectLinkStateAsync(projectBoxId, "已删除桌面便签并取消关联");
            QueueProjectLinkedLayoutRefresh();
        }
        catch (Exception exception)
        {
            _logger.Error(exception, "Failed to remove a deleted PaperTodo paper from its project attachment.");
        }
    }

    private DesktopBoxWindow? FindProjectDropTarget(
        Rect droppedBounds,
        Rect dropPoint,
        Guid? excludedBoxId)
    {
        return _windows.Values
            .Where(window => window.IsVisible
                && window.ViewModel.IsProjectBox
                && window.ViewModel.BoxId != excludedBoxId
                && (window.GetVisibleBounds().Contains(dropPoint)
                    || IsProjectAttachmentDropCandidate(window.GetVisibleBounds(), droppedBounds)))
            .OrderBy(window => DistanceBetweenCenters(window.GetVisibleBounds(), dropPoint))
            .FirstOrDefault();
    }

    private async Task RefreshProjectLinkStateAsync(
        Guid projectBoxId,
        string? associationMessage = null)
    {
        if (_windows.TryGetValue(projectBoxId, out var projectWindow)
            && projectWindow.ViewModel.IsProjectBox)
        {
            await projectWindow.ViewModel.RefreshProjectLinksAsync();
            if (!string.IsNullOrWhiteSpace(associationMessage))
            {
                projectWindow.ViewModel.SetProjectAssociationMessage(associationMessage);
            }
        }
    }

    private async Task<bool> IsProjectLinkedBoxManuallyPositionedAsync(Guid linkedBoxId) =>
        await IsProjectAttachmentManuallyPositionedAsync(
            GetProjectLinkedBoxManualPositionSettingKey(linkedBoxId));

    private async Task<bool> IsProjectLinkedPaperManuallyPositionedAsync(string paperId) =>
        await IsProjectAttachmentManuallyPositionedAsync(
            GetProjectLinkedPaperManualPositionSettingKey(paperId));

    private async Task<bool> IsProjectAttachmentManuallyPositionedAsync(string settingKey)
    {
        var raw = await _drawerService.GetSettingAsync(settingKey);
        return bool.TryParse(raw, out var isManuallyPositioned) && isManuallyPositioned;
    }

    private Task SetProjectLinkedBoxManuallyPositionedAsync(
        Guid linkedBoxId,
        bool isManuallyPositioned) =>
        SetProjectAttachmentManuallyPositionedAsync(
            GetProjectLinkedBoxManualPositionSettingKey(linkedBoxId),
            isManuallyPositioned);

    private Task SetProjectLinkedPaperManuallyPositionedAsync(
        string paperId,
        bool isManuallyPositioned) =>
        SetProjectAttachmentManuallyPositionedAsync(
            GetProjectLinkedPaperManualPositionSettingKey(paperId),
            isManuallyPositioned);

    private Task SetProjectAttachmentManuallyPositionedAsync(
        string settingKey,
        bool isManuallyPositioned) =>
        _drawerService.SetSettingAsync(settingKey, isManuallyPositioned.ToString());

    private static string GetProjectLinkedBoxManualPositionSettingKey(Guid linkedBoxId) =>
        $"{ProjectLinkedBoxManualPositionSettingPrefix}{linkedBoxId:N}";

    private static string GetProjectLinkedPaperManualPositionSettingKey(string paperId) =>
        $"{ProjectLinkedPaperManualPositionSettingPrefix}{Uri.EscapeDataString(paperId)}";

    internal static Rect ResolveProjectAttachmentDropBounds(
        Rect droppedBounds,
        Point? capturedDropPoint) =>
        capturedDropPoint is Point dropPoint
            ? new Rect(dropPoint, new Size(1, 1))
            : droppedBounds;

    private static double DistanceBetweenCenters(Rect first, Rect second)
    {
        var horizontal = (first.Left + (first.Width / 2)) - (second.Left + (second.Width / 2));
        var vertical = (first.Top + (first.Height / 2)) - (second.Top + (second.Height / 2));
        return (horizontal * horizontal) + (vertical * vertical);
    }

    /// <summary>
    /// 盒子带 WS_EX_NOACTIVATE：点击盒子不激活任何窗口，随后点击桌面时
    /// Window/Application.Deactivated 都不会触发，选中框（蓝框）会一直残留。
    /// 全局鼠标钩子在每次按键时命中测试光标下的窗口：命中点不在某个盒子的
    /// 窗口上，就清掉那个盒子的选中态。命中本盒子时保留——本盒子自己的鼠标
    /// 处理（点空白清空/点项目改选）会接着处理这次点击。
    /// </summary>
    internal static bool ShouldClearSelectionOnOutsideClick(nint clickedHandle, nint boxHandle) =>
        clickedHandle != boxHandle;

    private void OnGlobalMouseButtonDown(int screenX, int screenY)
    {
        if (Application.Current?.Dispatcher is { } dispatcher
            && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(new Action(() => OnGlobalMouseButtonDown(screenX, screenY)));
            return;
        }

        if (_closing)
        {
            return;
        }

        var clickedHandle = GlobalMouseButtonMonitor.HitTestWindowHandle(screenX, screenY);
        foreach (var window in _windows.Values)
        {
            window.CloseDesktopActionsMenuIfOutside(clickedHandle);
            if (ShouldClearSelectionOnOutsideClick(clickedHandle, window.NativeHandle)
                && !window.IsOwnedInteractiveWindow(clickedHandle))
            {
                window.ClearSelectionFromOutside();
            }
        }
    }

    private void OnForegroundWindowChanged(nint windowHandle)
    {
        if (_closing)
        {
            return;
        }

        // Win+D emits a short burst of foreground changes (for example Progman,
        // WorkerW and transient shell windows). Applying every intermediate handle
        // moves all boxes up and down several times and produces a visible flash.
        var next = new CancellationTokenSource();
        var previous = Interlocked.Exchange(ref _foregroundChangeCts, next);
        previous?.Cancel();
        previous?.Dispose();
        _ = ApplyForegroundWindowAfterSettlingAsync(next);
    }

    private async Task ApplyForegroundWindowAfterSettlingAsync(CancellationTokenSource changeCts)
    {
        var cancellationToken = changeCts.Token;
        try
        {
            await Task.Delay(80, cancellationToken).ConfigureAwait(false);
            if (cancellationToken.IsCancellationRequested || Volatile.Read(ref _closing))
            {
                return;
            }

            var windowHandle = ForegroundWindowMonitor.GetCurrentForegroundWindow();
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher is null || dispatcher.HasShutdownStarted)
            {
                return;
            }

            await dispatcher.InvokeAsync(
                () =>
                {
                    if (!cancellationToken.IsCancellationRequested)
                    {
                        ApplyForegroundWindow(windowHandle);
                    }
                },
                System.Windows.Threading.DispatcherPriority.Background,
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (ReferenceEquals(
                    Interlocked.CompareExchange(ref _foregroundChangeCts, null, changeCts),
                    changeCts))
            {
                changeCts.Dispose();
            }
        }
    }

    private void ApplyForegroundWindow(nint windowHandle)
    {
        if (_closing || windowHandle == nint.Zero)
        {
            return;
        }

        var isDesktopWindow = ForegroundWindowMonitor.IsDesktopWindow(windowHandle);
        var isDesktopBoxWindow = _windows.Values.Any(
            window => window.NativeHandle == windowHandle);
        SetDesktopForeground(ResolveDesktopForegroundState(
            isDesktopWindow,
            isDesktopBoxWindow));
    }


    internal static bool ResolveDesktopForegroundState(
        bool isDesktopWindow,
        bool isDesktopBoxWindow) =>
        isDesktopWindow && !isDesktopBoxWindow;

    private void SetDesktopForeground(bool isForeground)
    {
        if (_desktopIsForeground == isForeground)
        {
            return;
        }

        _desktopIsForeground = isForeground;
        foreach (var window in _windows.Values)
        {
            window.SetDesktopForeground(isForeground);
        }
    }

    private void ApplyBoxLayoutPreset(BoxLayoutPresetChangedMessage message)
    {
        if (!_windows.TryGetValue(message.BoxId, out var window))
        {
            return;
        }

        window.ViewModel.LayoutSettings.ApplyPresetWithoutCallback(message.Preset);
        window.ResyncSizeToContent();
    }

    private void ApplyBoxPositionLockState(
        BoxPositionLockStateChangedMessage message)
    {
        if (!_windows.TryGetValue(message.BoxId, out var window))
        {
            return;
        }

        window.SetPositionLocked(message.IsPositionLocked);
        _logger.Info(
            $"Applied position lock state {message.IsPositionLocked} "
            + $"to desktop box {message.BoxId:N}.");
    }

    private void ApplyTitleVisibility(
        BoxTitleVisibilityChangedMessage message)
    {
        if (_windows.TryGetValue(message.BoxId, out var window))
        {
            window.ViewModel.ApplyTitleVisibility(message.IsVisible);
        }
    }

    private void ApplyFileNameVisibility(
        BoxFileNameVisibilityChangedMessage message)
    {
        if (_windows.TryGetValue(message.BoxId, out var window))
        {
            window.ViewModel.ApplyFileNameVisibility(message.IsVisible);
        }
    }

    private void ApplyDrawerSortMode(DrawerSortModeChangedMessage message)
    {
        if (_windows.TryGetValue(message.BoxId, out var window)
            && window.ViewModel.ApplyDrawerSortMode(message.SortMode))
        {
            // 排序模式变化：重排盒内显示（自由模式则从 DB 恢复记忆布局）。
            _ = window.ViewModel.LoadAsync();
        }
    }

    /// <summary>
    /// 恢复窗口位置。返回 <see langword="true"/> 表示该窗口需要参与重叠消解：
    /// 没有存档位置的新盒子（按级联位落位，可能压住已有盒子），或存档位置被
    /// 工作区钳制过（分辨率/显示器变化导致多个盒子挤到同一边缘）。原样还原的
    /// 盒子返回 <see langword="false"/>——保持用户摆好的相对关系，哪怕彼此重叠。
    /// </summary>
    private async Task<bool> PlaceWindowAsync(DesktopBoxWindow window, Guid boxId, int fallbackIndex)
    {
        // SizeToContent windows report NaN for Width/Height before they are shown; measure
        // first and use DesiredSize so saved positions are restored correctly.
        window.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));

        var savedPosition = await _drawerService.GetSettingAsync(BoxPositionSettingPrefix + boxId.ToString("N"));
        if (TryParsePosition(savedPosition, out var left, out var top))
        {
            // 先按存档位置落位并创建句柄，确保取到目标位置所在显示器的工作区再钳制；
            // SystemParameters.WorkArea 只有主屏，会把副屏上的存档位置错钳回主屏。
            window.Left = left;
            window.Top = top;
            new System.Windows.Interop.WindowInteropHelper(window).EnsureHandle();
            var workArea = window.GetWorkAreaDip();
            var clampedLeft = Math.Max(workArea.Left, Math.Min(left, workArea.Right - window.DesiredSize.Width));
            var clampedTop = Math.Max(workArea.Top, Math.Min(top, workArea.Bottom - window.DesiredSize.Height));
            window.Left = clampedLeft;
            window.Top = clampedTop;
            return Math.Abs(clampedLeft - left) > 0.5 || Math.Abs(clampedTop - top) > 0.5;
        }

        PlaceNewWindow(window, fallbackIndex);
        return true;
    }

    internal static string SerializePosition(double left, double top) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"{left:R}{PositionSeparator}{top:R}");

    internal static bool TryParsePosition(string? raw, out double left, out double top)
    {
        left = 0;
        top = 0;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var parts = raw.Split(PositionSeparator, StringSplitOptions.TrimEntries);
        if (parts.Length != 2
            || !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out left)
            || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out top))
        {
            left = 0;
            top = 0;
            return false;
        }

        return double.IsFinite(left) && double.IsFinite(top);
    }

    private static void PlaceNewWindow(Window window, int index)
    {
        const double margin = 18;
        const double gap = 12;
        const double topPadding = 84;

        var workArea = SystemParameters.WorkArea;
        var centerX = workArea.Left + (workArea.Width - window.DesiredSize.Width) / 2;
        var centerY = workArea.Top + (workArea.Height - window.DesiredSize.Height) / 2;

        var offset = index * (window.DesiredSize.Width + gap);
        window.Left = Math.Max(workArea.Left + margin, Math.Min(centerX + offset, workArea.Right - window.DesiredSize.Width - margin));
        window.Top = Math.Max(workArea.Top + margin, Math.Min(centerY + topPadding * 0.5, workArea.Bottom - window.DesiredSize.Height - margin));
    }

    /// <summary>
    /// Nudges apart windows that were placed without a usable saved position this
    /// refresh (new boxes, or saved positions clamped by a resolution/monitor
    /// change). Windows restored from an intact saved position keep their exact
    /// spot — the user's arrangement is authoritative even when boxes overlap —
    /// but still count as obstacles so movable windows cascade around them.
    /// </summary>
    private void ResolveWindowOverlaps()
    {
        var entries = _windows.Values
            .Where(window => window.IsVisible)
            .OfType<DesktopBoxWindow>()
            .Select(window => (Window: window, Bounds: window.GetVisibleBounds()))
            .Where(entry => entry.Bounds.Width > 0 && entry.Bounds.Height > 0)
            .ToArray();

        // Restored positions are authoritative obstacles regardless of database order.
        var placed = entries
            .Where(entry => !_overlapResolutionBoxIds.Contains(entry.Window.ViewModel.BoxId))
            .Select(entry => entry.Bounds)
            .ToList();

        foreach (var entry in entries.Where(entry => _overlapResolutionBoxIds.Contains(entry.Window.ViewModel.BoxId)))
        {
            var bounds = entry.Bounds;
            var resolved = ResolveOverlapCascade(
                bounds,
                placed,
                entry.Window.GetWorkAreaDip());

            if (Math.Abs(bounds.Left - resolved.Left) > 0.5
                || Math.Abs(bounds.Top - resolved.Top) > 0.5)
            {
                entry.Window.MoveToVisibleOrigin(resolved.Left, resolved.Top);
            }

            placed.Add(resolved);
        }
    }

    /// <summary>
    /// Cascades <paramref name="bounds"/> below/right of every rect in
    /// <paramref name="placed"/> until no overlap remains, then clamps the result
    /// into <paramref name="workArea"/>. Pure math kept separate from the window
    /// loop above so the collision rules stay unit-testable.
    /// </summary>
    internal static Rect ResolveOverlapCascade(
        Rect bounds,
        IReadOnlyList<Rect> placed,
        Rect workArea)
    {
        const double cascadeStep = 12;

        var moved = true;
        var guard = 0;
        while (moved && guard++ < 200)
        {
            moved = false;
            foreach (var other in placed)
            {
                if (!bounds.IntersectsWith(other))
                {
                    continue;
                }

                var nextLeft = bounds.Left;
                var nextTop = other.Bottom + cascadeStep;
                if (nextTop + bounds.Height > workArea.Bottom)
                {
                    // No room below; wrap to the right of the blocking box and
                    // restart from the top so the cascade stays on screen.
                    nextLeft = other.Right + cascadeStep;
                    nextTop = workArea.Top;
                }

                bounds = new Rect(nextLeft, nextTop, bounds.Width, bounds.Height);
                moved = true;
            }
        }

        // Clamp back into the work area so a wrapped cascade never leaves the box
        // hanging off the right/bottom edge.
        var clampedLeft = Math.Max(workArea.Left, Math.Min(bounds.Left, workArea.Right - bounds.Width));
        var clampedTop = Math.Max(workArea.Top, Math.Min(bounds.Top, workArea.Bottom - bounds.Height));
        if (Math.Abs(clampedLeft - bounds.Left) > 0.5
            || Math.Abs(clampedTop - bounds.Top) > 0.5)
        {
            bounds = new Rect(clampedLeft, clampedTop, bounds.Width, bounds.Height);
        }

        return bounds;
    }

    private void OnWindowLocationChanged(object? sender, EventArgs e)
    {
        if (sender is not DesktopBoxWindow draggedWindow)
        {
            return;
        }

        var currentOrigin = new Point(draggedWindow.Left, draggedWindow.Top);
        var previousOrigin = _lastWindowOrigins.TryGetValue(
            draggedWindow.ViewModel.BoxId,
            out var lastOrigin)
            ? lastOrigin
            : currentOrigin;
        _lastWindowOrigins[draggedWindow.ViewModel.BoxId] = currentOrigin;

        if (_isAdjustingPosition || _closing)
        {
            return;
        }

        if (System.Windows.Input.Mouse.LeftButton != System.Windows.Input.MouseButtonState.Pressed)
        {
            HideGuides();
            ClearProjectAttachmentDropPreviews();
            if (draggedWindow.ViewModel.IsProjectBox)
            {
                QueueProjectLinkedLayoutRefresh();
            }

            return;
        }

        if (draggedWindow.ViewModel.IsProjectBox)
        {
            ApplyLiveProjectLinkedDelta(
                draggedWindow,
                currentOrigin.X - previousOrigin.X,
                currentOrigin.Y - previousOrigin.Y);
        }

        QueueDragFeedbackRefresh(draggedWindow);
    }

    private void ApplyLiveProjectLinkedDelta(
        DesktopBoxWindow projectWindow,
        double deltaLeft,
        double deltaTop)
    {
        if ((Math.Abs(deltaLeft) <= double.Epsilon && Math.Abs(deltaTop) <= double.Epsilon)
            || !_liveProjectAttachments.TryGetValue(
                projectWindow.ViewModel.BoxId,
                out var liveAttachments))
        {
            return;
        }

        var wasAdjustingPosition = _isAdjustingPosition;
        _isAdjustingPosition = true;
        try
        {
            foreach (var linkedBoxId in liveAttachments.LinkedBoxIds)
            {
                if (_windows.TryGetValue(linkedBoxId, out var linkedWindow)
                    && linkedWindow.IsVisible)
                {
                    linkedWindow.Left += deltaLeft;
                    linkedWindow.Top += deltaTop;
                }
            }

            if (_paperTodoHost is null)
            {
                return;
            }

            foreach (var paperId in liveAttachments.LinkedPaperIds)
            {
                _paperTodoHost.TryOffsetProjectAttachmentPresentation(
                    paperId,
                    deltaLeft,
                    deltaTop);
            }
        }
        finally
        {
            _isAdjustingPosition = wasAdjustingPosition;
        }
    }

    private void QueueDragFeedbackRefresh(DesktopBoxWindow draggedWindow)
    {
        _pendingDragFeedbackWindow = draggedWindow;
        if (Interlocked.Exchange(ref _dragFeedbackRefreshQueued, 1) == 1)
        {
            return;
        }

        draggedWindow.Dispatcher.BeginInvoke(
            new Action(() =>
            {
                Interlocked.Exchange(ref _dragFeedbackRefreshQueued, 0);
                var pendingWindow = _pendingDragFeedbackWindow;
                _pendingDragFeedbackWindow = null;
                if (_closing
                    || pendingWindow is null
                    || !pendingWindow.IsVisible
                    || System.Windows.Input.Mouse.LeftButton
                        != System.Windows.Input.MouseButtonState.Pressed)
                {
                    return;
                }

                UpdateProjectAttachmentDropPreviews(pendingWindow);
                _isAdjustingPosition = true;
                try
                {
                    PerformSnappingAndAlignment(pendingWindow, applySnap: false);
                }
                finally
                {
                    _isAdjustingPosition = false;
                }

            }),
            System.Windows.Threading.DispatcherPriority.Background);
    }

    private void OnWindowMouseUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        HideGuides();
        ClearProjectAttachmentDropPreviews();
        if (sender is DesktopBoxWindow window)
        {
            _ = SavePositionAsync(window.ViewModel.BoxId);
            // Linked file boxes decide whether they remain attached, move sides, or detach
            // in their position callback. Refreshing here would snap a box back before that
            // callback has persisted the user's drop result.
            if (window.ViewModel.IsProjectBox)
            {
                QueueProjectLinkedLayoutRefresh();
            }
        }
    }

    private void UpdateProjectAttachmentDropPreviews(DesktopBoxWindow draggedWindow)
    {
        var draggedBounds = draggedWindow.GetVisibleBounds();
        foreach (var window in _windows.Values)
        {
            if (!window.IsVisible
                || window.ViewModel.BoxId == draggedWindow.ViewModel.BoxId)
            {
                continue;
            }

            var targetIsProject = window.ViewModel.IsProjectBox;
            var targetIsProjectFolder = window.ViewModel.IsProjectFolder;
            if (!targetIsProject && !targetIsProjectFolder)
            {
                continue;
            }

            var showsAttachmentPreview = targetIsProject
                && !draggedWindow.ViewModel.IsProjectBox
                && !draggedWindow.ViewModel.IsProjectFolder;
            var showsGroupingPreview = (targetIsProject || targetIsProjectFolder)
                && draggedWindow.ViewModel.IsProjectBox;
            if (!showsAttachmentPreview && !showsGroupingPreview)
            {
                window.ViewModel.IsProjectAttachmentDropPreviewVisible = false;
                window.ViewModel.IsProjectGroupingDropPreviewVisible = false;
                continue;
            }

            var isCandidate = IsProjectAttachmentDropCandidate(
                window.GetVisibleBounds(),
                draggedBounds);
            window.ViewModel.IsProjectAttachmentDropPreviewVisible =
                showsAttachmentPreview && isCandidate;
            window.ViewModel.IsProjectGroupingDropPreviewVisible =
                showsGroupingPreview && isCandidate;
        }
    }

    private void ClearProjectAttachmentDropPreviews()
    {
        foreach (var window in _windows.Values)
        {
            window.ViewModel.IsProjectAttachmentDropPreviewVisible = false;
            window.ViewModel.IsProjectGroupingDropPreviewVisible = false;
        }
    }

    private void HideGuides()
    {
        HideVerticalGuide();
        HideHorizontalGuide();
    }

    private void ShowVerticalGuide(double x, double yStart, double height)
    {
        if (_verticalGuide == null)
        {
            _verticalGuide = new GuideLineWindow(true);
        }
        _verticalGuide.UpdateLine(x, yStart, x, yStart + height);
        if (!_verticalGuide.IsVisible)
        {
            _verticalGuide.Show();
        }
    }

    private void HideVerticalGuide()
    {
        _verticalGuide?.Hide();
    }

    private void ShowHorizontalGuide(double y, double xStart, double width)
    {
        if (_horizontalGuide == null)
        {
            _horizontalGuide = new GuideLineWindow(false);
        }
        _horizontalGuide.UpdateLine(xStart, y, xStart + width, y);
        if (!_horizontalGuide.IsVisible)
        {
            _horizontalGuide.Show();
        }
    }

    private void HideHorizontalGuide()
    {
        _horizontalGuide?.Hide();
    }

    private void PerformSnappingAndAlignment(DesktopBoxWindow draggedWindow, bool applySnap = true)
    {
        const double snapThreshold = 10.0;
        const double visualGap = 8.0;

        var boundsA = draggedWindow.GetVisibleBounds();
        double currentLeft = boundsA.Left;
        double currentTop = boundsA.Top;
        double width = boundsA.Width;
        double height = boundsA.Height;
        double rightA = boundsA.Right;
        double bottomA = boundsA.Bottom;
        double hCenterA = currentLeft + width / 2.0;
        double vCenterA = currentTop + height / 2.0;
        double leftInset = boundsA.Left - draggedWindow.Left;
        double topInset = boundsA.Top - draggedWindow.Top;

        double? bestSnappedVisibleLeft = null;
        double? bestSnappedVisibleTop = null;

        double? verticalGuideX = null;
        double verticalGuideYMin = double.MaxValue;
        double verticalGuideYMax = double.MinValue;

        double? horizontalGuideY = null;
        double horizontalGuideXMin = double.MaxValue;
        double horizontalGuideXMax = double.MinValue;

        foreach (var pair in _windows)
        {
            var otherWindow = pair.Value;
            if (otherWindow == draggedWindow || !otherWindow.IsVisible)
            {
                continue;
            }

            var boundsB = otherWindow.GetVisibleBounds();
            double leftB = boundsB.Left;
            double topB = boundsB.Top;
            double widthB = boundsB.Width;
            double heightB = boundsB.Height;
            double rightB = boundsB.Right;
            double bottomB = boundsB.Bottom;
            double hCenterB = leftB + widthB / 2.0;
            double vCenterB = topB + heightB / 2.0;

            // 1. Vertical snapping
            if (Math.Abs(currentLeft - leftB) <= snapThreshold)
            {
                bestSnappedVisibleLeft = leftB;
                verticalGuideX = leftB;
                verticalGuideYMin = Math.Min(verticalGuideYMin, Math.Min(currentTop, topB));
                verticalGuideYMax = Math.Max(verticalGuideYMax, Math.Max(bottomA, bottomB));
            }
            else if (Math.Abs(rightA - rightB) <= snapThreshold)
            {
                bestSnappedVisibleLeft = rightB - width;
                verticalGuideX = rightB;
                verticalGuideYMin = Math.Min(verticalGuideYMin, Math.Min(currentTop, topB));
                verticalGuideYMax = Math.Max(verticalGuideYMax, Math.Max(bottomA, bottomB));
            }
            else if (Math.Abs(currentLeft - (rightB + visualGap)) <= snapThreshold)
            {
                bestSnappedVisibleLeft = rightB + visualGap;
                verticalGuideX = rightB + visualGap / 2.0;
                verticalGuideYMin = Math.Min(verticalGuideYMin, Math.Min(currentTop, topB));
                verticalGuideYMax = Math.Max(verticalGuideYMax, Math.Max(bottomA, bottomB));
            }
            else if (Math.Abs(rightA - (leftB - visualGap)) <= snapThreshold)
            {
                bestSnappedVisibleLeft = leftB - visualGap - width;
                verticalGuideX = leftB - visualGap / 2.0;
                verticalGuideYMin = Math.Min(verticalGuideYMin, Math.Min(currentTop, topB));
                verticalGuideYMax = Math.Max(verticalGuideYMax, Math.Max(bottomA, bottomB));
            }
            else if (Math.Abs(hCenterA - hCenterB) <= snapThreshold)
            {
                bestSnappedVisibleLeft = hCenterB - width / 2.0;
                verticalGuideX = hCenterB;
                verticalGuideYMin = Math.Min(verticalGuideYMin, Math.Min(currentTop, topB));
                verticalGuideYMax = Math.Max(verticalGuideYMax, Math.Max(bottomA, bottomB));
            }

            // 2. Horizontal snapping
            if (Math.Abs(currentTop - topB) <= snapThreshold)
            {
                bestSnappedVisibleTop = topB;
                horizontalGuideY = topB;
                horizontalGuideXMin = Math.Min(horizontalGuideXMin, Math.Min(currentLeft, leftB));
                horizontalGuideXMax = Math.Max(horizontalGuideXMax, Math.Max(rightA, rightB));
            }
            else if (Math.Abs(bottomA - bottomB) <= snapThreshold)
            {
                bestSnappedVisibleTop = bottomB - height;
                horizontalGuideY = bottomB;
                horizontalGuideXMin = Math.Min(horizontalGuideXMin, Math.Min(currentLeft, leftB));
                horizontalGuideXMax = Math.Max(horizontalGuideXMax, Math.Max(rightA, rightB));
            }
            else if (Math.Abs(currentTop - (bottomB + visualGap)) <= snapThreshold)
            {
                bestSnappedVisibleTop = bottomB + visualGap;
                horizontalGuideY = bottomB + visualGap / 2.0;
                horizontalGuideXMin = Math.Min(horizontalGuideXMin, Math.Min(currentLeft, leftB));
                horizontalGuideXMax = Math.Max(horizontalGuideXMax, Math.Max(rightA, rightB));
            }
            else if (Math.Abs(bottomA - (topB - visualGap)) <= snapThreshold)
            {
                bestSnappedVisibleTop = topB - visualGap - height;
                horizontalGuideY = topB - visualGap / 2.0;
                horizontalGuideXMin = Math.Min(horizontalGuideXMin, Math.Min(currentLeft, leftB));
                horizontalGuideXMax = Math.Max(horizontalGuideXMax, Math.Max(rightA, rightB));
            }
            else if (Math.Abs(vCenterA - vCenterB) <= snapThreshold)
            {
                bestSnappedVisibleTop = vCenterB - height / 2.0;
                horizontalGuideY = vCenterB;
                horizontalGuideXMin = Math.Min(horizontalGuideXMin, Math.Min(currentLeft, leftB));
                horizontalGuideXMax = Math.Max(horizontalGuideXMax, Math.Max(rightA, rightB));
            }
        }

        if (applySnap)
        {
            if (bestSnappedVisibleLeft.HasValue)
            {
                draggedWindow.Left = bestSnappedVisibleLeft.Value - leftInset;
            }
            if (bestSnappedVisibleTop.HasValue)
            {
                draggedWindow.Top = bestSnappedVisibleTop.Value - topInset;
            }
        }

        if (verticalGuideX.HasValue && verticalGuideYMax > verticalGuideYMin)
        {
            ShowVerticalGuide(verticalGuideX.Value, verticalGuideYMin, verticalGuideYMax - verticalGuideYMin);
        }
        else
        {
            HideVerticalGuide();
        }

        if (horizontalGuideY.HasValue && horizontalGuideXMax > horizontalGuideXMin)
        {
            ShowHorizontalGuide(horizontalGuideY.Value, horizontalGuideXMin, horizontalGuideXMax - horizontalGuideXMin);
        }
        else
        {
            HideHorizontalGuide();
        }
    }

}
