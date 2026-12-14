using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using WitchDrawer.App.Infrastructure;
using WitchDrawer.App.ViewModels;
using WitchDrawer.App.Views;
using WitchDrawer.Core.Logging;
using WitchDrawer.Native.HotKeys;
using WitchDrawer.Native.Windows;

namespace WitchDrawer.App;

public partial class MainWindow : Window
{
    private const string InternalDrawerItemDragFormat = "WitchDrawer.DesktopBoxItem";
    private const string BoxListDragFormat = "WitchDrawer.BoxListOrder";
    private const int WmHotKey = 0x0312;
    private const int QuickPanelHotKeyId = 0x5744;

    private readonly QuickPanelWindow _quickPanel;
    private readonly PaperTodoHost _paperTodoHost;
    private readonly IAppLogger _logger;
    private DesktopPaperManagerWindow? _desktopPaperManagerWindow;
    private SystemMonitorWidgetWindow? _systemMonitorWindow;
    private WeeklyPlanService? _weeklyPlanService;
    private WeeklyPlanWindow? _weeklyPlanWindow;
    private Task? _weeklyPlanInitialization;
    private readonly QuickPanelHotKeySettingsStore _hotKeySettings;
    private QuickPanelHotKey _quickPanelHotKey;
    private NativeHotKey? _hotKey;
    private bool _isHotKeyRegistered;
    private bool _isCapturingHotKey;
    private bool _isApplyingHotKey;
    private HwndSource? _source;
    private Point? _boxDragStart;
    private BoxViewModel? _boxDragSource;
    private ListBoxItem? _boxDropTarget;
    private bool _isBoxVisualStylePageOpen;
    private bool _isBoxVisualStyleTransitioning;
    private VisualTransition? _boxControlsTransition;
    public event EventHandler? WindowHidden;
    public event EventHandler? WindowClosing;
    public event EventHandler? DesktopShellRestarted;

    /// <summary>
    /// Raised when the user asks to reopen a desktop box window (e.g. by
    /// double-clicking its entry in the sidebar list). Carries the box id.
    /// </summary>
    public event EventHandler<Guid>? ReopenBoxRequested;

    internal MainWindow(
        MainViewModel viewModel,
        QuickPanelWindow quickPanel,
        IAppLogger logger,
        QuickPanelHotKeySettingsStore hotKeySettings,
        QuickPanelHotKey quickPanelHotKey,
        PaperTodoHost paperTodoHost)
    {
        DataContext = viewModel;
        _quickPanel = quickPanel;
        _paperTodoHost = paperTodoHost;
        _logger = logger;
        _hotKeySettings = hotKeySettings;
        _quickPanelHotKey = quickPanelHotKey;
        InitializeComponent();
        ConfigureBoxControlsTransition();
        UpdateHotKeyUi("点击按钮可修改");
        Loaded += OnLoaded;
        DpiChanged += OnDpiChanged;
        AppThemeManager.ThemeChanged += OnThemeChanged;
        viewModel.SystemMonitorVisibilityRequested += OnSystemMonitorVisibilityRequested;
    }

    private bool _forceClosing;

    public void MinimizeToTray()
    {
        Hide();
        WindowHidden?.Invoke(this, EventArgs.Empty);
    }

    public void RestoreFromTray()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    public void OpenCreateBoxMenu()
    {
        RestoreFromTray();
        _ = Dispatcher.BeginInvoke(
            () =>
            {
                BtnCreateBox.BringIntoView();
                CreateBoxPopup.IsOpen = true;
            },
            System.Windows.Threading.DispatcherPriority.Loaded);
    }

    public void OpenDesktopPaperManager()
    {
        if (_desktopPaperManagerWindow is { IsVisible: true } existingWindow)
        {
            existingWindow.Activate();
            existingWindow.Topmost = true;
            existingWindow.Topmost = false;
            return;
        }

        var window = new DesktopPaperManagerWindow(
            new DesktopPaperManagerViewModel(_paperTodoHost))
        {
            Owner = this
        };
        window.Closed += OnDesktopPaperManagerClosed;
        _desktopPaperManagerWindow = window;
        window.Show();
        window.Activate();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (_forceClosing)
        {
            base.OnClosing(e);
            return;
        }

        e.Cancel = true;
        MinimizeToTray();
    }

    public void ForceClose()
    {
        _forceClosing = true;
        Close();
    }

    public MainViewModel ViewModel => (MainViewModel)DataContext;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        try
        {
            var handle = new WindowInteropHelper(this).Handle;
            _source = HwndSource.FromHwnd(handle);
            _source?.AddHook(WndProc);

            _hotKey = new NativeHotKey(handle, QuickPanelHotKeyId);
            RegisterInitialHotKey();
        }
        catch (Exception exception)
        {
            _logger.Error(exception, "Failed to register quick panel hotkey.");
            _isHotKeyRegistered = false;
            UpdateHotKeyUi(GetHotKeyErrorText(exception));
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        ViewModel.SystemMonitorVisibilityRequested -= OnSystemMonitorVisibilityRequested;
        _systemMonitorWindow?.ForceClose();
        _systemMonitorWindow = null;
        _weeklyPlanWindow?.ForceClose();
        _weeklyPlanService?.Dispose();
        Loaded -= OnLoaded;
        DpiChanged -= OnDpiChanged;
        AppThemeManager.ThemeChanged -= OnThemeChanged;
        _source?.RemoveHook(WndProc);
        _hotKey?.Dispose();
        _quickPanel.ForceClose();
        WindowClosing?.Invoke(this, EventArgs.Empty);
        base.OnClosed(e);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        UpdateIconDisplayMetrics(VisualTreeHelper.GetDpi(this));
        AppThemeManager.ApplyToWindow(this, WindowBackdropKind.MainWindow);
        WindowMotion.PopIn(this, 0.985, 160);
    }

    internal async Task InitializeWeeklyPlanAsync()
    {
        try { await EnsureWeeklyPlanAsync(); }
        catch (Exception ex) { _logger.Error(ex, "Failed to restore weekly plan."); }
    }

    protected override async void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        if (!ViewModel.IsWeeklyPlanPage || _weeklyPlanService is null) return;
        try { await _weeklyPlanService.RefreshProjectsAsync(); }
        catch (Exception ex) { _logger.Error(ex, "Failed to refresh weekly plan project links."); }
    }

    private Task EnsureWeeklyPlanAsync() => _weeklyPlanInitialization ??= CreateWeeklyPlanAsync();

    private async Task CreateWeeklyPlanAsync()
    {
        _weeklyPlanService ??= ViewModel.CreateWeeklyPlanService(_paperTodoHost);
        await _weeklyPlanService.InitializeAsync();
        var view = new WeeklyPlanView(_weeklyPlanService);
        view.DesktopRequested += (_, _) => ShowWeeklyPlanDesktop();
        WeeklyPlanPageHost.Content = view;
        if (_weeklyPlanService.State.IsVisible) ShowWeeklyPlanDesktop();
    }

    private async void OnWeeklyPlanClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            await EnsureWeeklyPlanAsync();
            await _weeklyPlanService!.RefreshProjectsAsync();
            ViewModel.ShowWeeklyPlan();
        }
        catch (Exception ex) { AppDialog.Warn(this, ex.Message, "周计划"); }
    }

    private void ShowWeeklyPlanDesktop()
    {
        if (_weeklyPlanWindow is null)
        {
            _weeklyPlanWindow = new WeeklyPlanWindow(_weeklyPlanService!);
            _weeklyPlanWindow.Closed += (_, _) => _weeklyPlanWindow = null;
        }
        _weeklyPlanWindow.Show();
        _weeklyPlanWindow.Activate();
    }

    internal async Task FlushWeeklyPlanAsync()
    {
        if (_weeklyPlanService is not null) await _weeklyPlanService.WaitForPendingChangesAsync();
        if (_weeklyPlanWindow is not null) await _weeklyPlanWindow.FlushAsync();
    }

    internal async Task InitializeSystemMonitorWidgetAsync()
    {
        try
        {
            var state = await ViewModel.SystemMonitorWidgetStateStore.LoadAsync();
            if (state.IsVisible)
            {
                ShowSystemMonitorWidget(state);
            }
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Failed to restore system monitor widget.");
        }
    }

    internal void RecoverSystemMonitorWidgetHost()
    {
        _systemMonitorWindow?.RecoverDesktopHost();
    }

    internal async Task FlushSystemMonitorWidgetAsync()
    {
        if (_systemMonitorWindow is not null)
        {
            await _systemMonitorWindow.FlushAsync();
        }
    }

    private async void OnSystemMonitorVisibilityRequested(object? sender, bool isVisible)
    {
        if (!isVisible)
        {
            _systemMonitorWindow?.ForceClose();
            _systemMonitorWindow = null;
            return;
        }

        try
        {
            var state = await ViewModel.SystemMonitorWidgetStateStore.LoadAsync();
            ShowSystemMonitorWidget(state with { IsVisible = true });
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Failed to open system monitor widget.");
        }
    }

    private void ShowSystemMonitorWidget(SystemMonitorWidgetState state)
    {
        if (_systemMonitorWindow is null)
        {
            var widget = new SystemMonitorWidgetWindow(
                ViewModel.SystemMonitorWidgetStateStore,
                state,
                _logger);
            widget.Closed += (_, _) =>
            {
                if (ReferenceEquals(_systemMonitorWindow, widget))
                {
                    _systemMonitorWindow = null;
                }
            };
            _systemMonitorWindow = widget;
        }

        _systemMonitorWindow.Show();
        if (_systemMonitorWindow.ViewModel.IsTopmost)
        {
            _systemMonitorWindow.Activate();
        }
    }

    private void ConfigureBoxControlsTransition()
    {
        foreach (var groupValue in VisualStateManager.GetVisualStateGroups(BoxControlsPageHost))
        {
            if (groupValue is not VisualStateGroup group)
            {
                continue;
            }

            if (!string.Equals(group.Name, "BoxControlsPageStates", StringComparison.Ordinal))
            {
                continue;
            }

            _boxControlsTransition = group.Transitions.Count > 0
                ? group.Transitions[0] as VisualTransition
                : null;

            if (_boxControlsTransition is null)
            {
                _boxControlsTransition = new VisualTransition
                {
                    GeneratedEasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                group.Transitions.Add(_boxControlsTransition);
            }

            UpdateBoxControlsTransitionDuration();
            return;
        }
    }

    private void UpdateBoxControlsTransitionDuration()
    {
        if (_boxControlsTransition is null)
        {
            return;
        }

        _boxControlsTransition.GeneratedDuration = TryFindResource("MotionDuration") is Duration duration
            ? duration
            : new Duration();
    }

    private void OnDpiChanged(object sender, DpiChangedEventArgs e)
    {
        UpdateIconDisplayMetrics(e.NewDpi);
    }

    private void OnMainWindowSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (HeaderStatusPill is null)
        {
            return;
        }

        // Keep transient status quiet at compact widths without disturbing commands or bindings.
        HeaderStatusPill.Visibility = e.NewSize.Width >= 900 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateIconDisplayMetrics(DpiScale dpi)
    {
        ViewModel.UpdateIconDisplayMetrics(dpi.DpiScaleX, dpi.DpiScaleY);
    }

    private void OnThemeChanged(object? sender, AppTheme theme)
    {
        AppThemeManager.ApplyToWindow(this, WindowBackdropKind.MainWindow);
    }

    private void RegisterInitialHotKey()
    {
        if (_hotKey is null)
        {
            return;
        }

        try
        {
            _hotKey.Register(_quickPanelHotKey.RegistrationModifiers, _quickPanelHotKey.VirtualKey);
            _isHotKeyRegistered = true;
            UpdateHotKeyUi("已启用，点击按钮可修改");
        }
        catch (Exception exception)
        {
            _isHotKeyRegistered = false;
            _logger.Error(exception, "Failed to register configured quick panel hotkey.");
            UpdateHotKeyUi(GetHotKeyErrorText(exception));
        }
    }

    private void OnQuickPanelHotKeyButtonClick(object sender, RoutedEventArgs e)
    {
        if (_isApplyingHotKey)
        {
            return;
        }

        _isCapturingHotKey = true;
        QuickPanelHotKeyButton.Content = "请按新快捷键…";
        QuickPanelHotKeyStatusText.Text = "需包含 Ctrl、Alt 或 Win；Esc 取消";
        QuickPanelHotKeyButton.Focus();
        Keyboard.Focus(QuickPanelHotKeyButton);
    }

    private async void OnChangeDataDirectoryClick(object sender, RoutedEventArgs e)
    {
        var viewModel = ViewModel;
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "选择新的数据存储文件夹（请使用空文件夹）"
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        var targetDirectory = dialog.FolderName;
        if (string.Equals(
                Path.GetFullPath(targetDirectory),
                Path.GetFullPath(viewModel.CurrentDataDirectory),
                StringComparison.OrdinalIgnoreCase))
        {
            AppDialog.Info(
                this,
                "所选文件夹就是当前数据目录，无需迁移。",
                "数据存储位置");
            return;
        }

        if (!AppDialog.Show(
                this,
                $"将把数据从\n{viewModel.CurrentDataDirectory}\n\n迁移到\n{targetDirectory}\n\n迁移完成后需要重启应用才会使用新目录，是否继续？",
                "迁移数据存储位置",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Question))
        {
            return;
        }

        try
        {
            await viewModel.MigrateDataDirectoryAsync(targetDirectory);
        }
        catch (Exception exception)
        {
            _logger.Error(exception, "Data directory migration failed.");
            AppDialog.Error(
                this,
                "数据迁移失败：\n" + exception.Message,
                "数据存储位置");
            return;
        }

        if (!AppDialog.Confirm(
                this,
                "数据已迁移完成。是否立即重启 WitchDrawer 以使用新目录？\n注意：若不立即重启，此后对盒子内容的修改在重启后不会保留。\n（原目录会保留作为备份，可稍后手动删除）",
                "迁移完成"))
        {
            return;
        }

        // 交给 App 统一编排：布置"等本进程退出后再启动"的辅助进程，然后走完整关闭流程。
        if (Application.Current is App app)
        {
            app.RestartApplication();
            return;
        }

        _forceClosing = true;
        Application.Current.Shutdown();
    }

    private async void OnQuickPanelHotKeyPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_isCapturingHotKey)
        {
            return;
        }

        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape)
        {
            CancelHotKeyCapture("已取消修改");
            return;
        }

        if (IsModifierKey(key))
        {
            QuickPanelHotKeyStatusText.Text = "继续按下一个非修饰键";
            return;
        }

        var modifiers = GetHotKeyModifiers(Keyboard.Modifiers);
        if ((modifiers & (HotKeyModifiers.Control | HotKeyModifiers.Alt | HotKeyModifiers.Win)) == 0)
        {
            QuickPanelHotKeyStatusText.Text = "请至少按住 Ctrl、Alt 或 Win";
            return;
        }

        var virtualKey = (uint)KeyInterop.VirtualKeyFromKey(key);
        var candidate = new QuickPanelHotKey(modifiers, virtualKey);
        if (!candidate.IsValid)
        {
            QuickPanelHotKeyStatusText.Text = "这个按键不能用作全局快捷键";
            return;
        }

        _isCapturingHotKey = false;
        _isApplyingHotKey = true;
        QuickPanelHotKeyButton.IsEnabled = false;
        try
        {
            await ApplyQuickPanelHotKeyAsync(candidate);
        }
        finally
        {
            _isApplyingHotKey = false;
            QuickPanelHotKeyButton.IsEnabled = true;
        }
    }

    private void OnQuickPanelHotKeyLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_isCapturingHotKey)
        {
            CancelHotKeyCapture("已取消修改");
        }
    }

    private async Task ApplyQuickPanelHotKeyAsync(QuickPanelHotKey candidate)
    {
        if (_hotKey is null)
        {
            UpdateHotKeyUi("快捷键组件尚未初始化");
            return;
        }

        if (candidate == _quickPanelHotKey && _isHotKeyRegistered)
        {
            UpdateHotKeyUi("快捷键未更改");
            return;
        }

        var previous = _quickPanelHotKey;
        var previousWasRegistered = _isHotKeyRegistered;
        try
        {
            _hotKey.Register(candidate.RegistrationModifiers, candidate.VirtualKey);
            _isHotKeyRegistered = true;
        }
        catch (Exception exception)
        {
            _logger.Error(exception, "Failed to register the requested quick panel hotkey.");
            RestorePreviousHotKey(previous, previousWasRegistered);
            UpdateHotKeyUi(GetHotKeyErrorText(exception));
            return;
        }

        try
        {
            await _hotKeySettings.SaveAsync(candidate);
            _quickPanelHotKey = candidate;
            UpdateHotKeyUi("已保存并立即生效");
        }
        catch (Exception exception)
        {
            _logger.Error(exception, "Failed to save quick panel hotkey.");
            RestorePreviousHotKey(previous, previousWasRegistered);
            UpdateHotKeyUi("保存失败，已恢复原快捷键");
        }
    }

    private void RestorePreviousHotKey(QuickPanelHotKey previous, bool previousWasRegistered)
    {
        if (_hotKey is null)
        {
            _isHotKeyRegistered = false;
            return;
        }

        if (!previousWasRegistered)
        {
            _hotKey.Unregister();
            _isHotKeyRegistered = false;
            return;
        }

        try
        {
            _hotKey.Register(previous.RegistrationModifiers, previous.VirtualKey);
            _isHotKeyRegistered = true;
        }
        catch (Exception restoreException)
        {
            _isHotKeyRegistered = false;
            _logger.Error(restoreException, "Failed to restore previous quick panel hotkey.");
        }
    }

    private void CancelHotKeyCapture(string statusText)
    {
        _isCapturingHotKey = false;
        UpdateHotKeyUi(statusText);
    }

    private void UpdateHotKeyUi(string statusText)
    {
        QuickPanelHotKeyButton.Content = _quickPanelHotKey.DisplayText;
        QuickPanelHotKeyStatusText.Text = statusText;
    }

    private static HotKeyModifiers GetHotKeyModifiers(ModifierKeys modifiers)
    {
        var result = HotKeyModifiers.None;
        if (modifiers.HasFlag(ModifierKeys.Control))
        {
            result |= HotKeyModifiers.Control;
        }

        if (modifiers.HasFlag(ModifierKeys.Alt))
        {
            result |= HotKeyModifiers.Alt;
        }

        if (modifiers.HasFlag(ModifierKeys.Shift))
        {
            result |= HotKeyModifiers.Shift;
        }

        if (modifiers.HasFlag(ModifierKeys.Windows))
        {
            result |= HotKeyModifiers.Win;
        }

        return result;
    }

    private static bool IsModifierKey(Key key)
    {
        return key is Key.LeftCtrl
            or Key.RightCtrl
            or Key.LeftAlt
            or Key.RightAlt
            or Key.LeftShift
            or Key.RightShift
            or Key.LWin
            or Key.RWin;
    }

    private static string GetHotKeyErrorText(Exception exception)
    {
        return exception is Win32Exception { NativeErrorCode: 1409 }
            ? "快捷键已被其他程序占用，请换一个组合"
            : "快捷键注册失败，请换一个组合重试";
    }

    private void OnShellHeaderMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void OnMinimizeClicked(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void OnCloseClicked(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private async void OnOpenNotesClicked(object sender, RoutedEventArgs e)
    {
        await OpenNotesFromProjectAsync();
    }

    private async void OnSearchLauncherClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            await _quickPanel.ToggleAsync();
        }
        catch (Exception exception)
        {
            _logger.Error(exception, "Failed to toggle quick panel from search launcher.");
        }
    }

    internal Task OpenNotesFromProjectAsync()
    {
        _paperTodoHost.CreateNotePaper();
        return Task.CompletedTask;
    }

    private nint WndProc(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == DesktopToolWindow.TaskbarCreatedMessage)
        {
            _ = Dispatcher.BeginInvoke(
                new Action(() => DesktopShellRestarted?.Invoke(this, EventArgs.Empty)));
        }

        if (message == WmHotKey && wParam.ToInt32() == QuickPanelHotKeyId)
        {
            handled = true;
            _ = Dispatcher.InvokeAsync(async () => await _quickPanel.ToggleAsync());
        }

        return nint.Zero;
    }

    private void OnPreviewDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(BoxListDragFormat))
        {
            // Let the sidebar ListBox handle its own reorder drag event.
            e.Handled = false;
            return;
        }

        if (e.Data.GetDataPresent(InternalDrawerItemDragFormat))
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        if (!ViewModel.CanImportFiles)
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnFilesDropped(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(InternalDrawerItemDragFormat))
        {
            e.Handled = true;
            return;
        }

        if (!e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            return;
        }

        if (!ViewModel.CanImportFiles)
        {
            e.Handled = true;
            return;
        }

        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths)
        {
            await ViewModel.ImportPathsAsync(paths);
            var lastItem = ViewModel.Items.LastOrDefault();
            if (lastItem is not null)
            {
                MainItemsList.SelectedItem = lastItem;
                MainItemsList.Focus();
            }
        }
    }

    private async void OnItemsMouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source)
        {
            var item = ItemsControl.ContainerFromElement((ItemsControl)sender, source) as FrameworkElement;
            if (item?.DataContext is DrawerItemViewModel drawerItem)
            {
                await ViewModel.OpenItemCommand.ExecuteAsync(drawerItem);
            }
        }
    }

    private void OnBoxesSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ListBox listBox && listBox.SelectedItem is not null)
        {
            listBox.ScrollIntoView(listBox.SelectedItem);
            ShowPrimaryBoxControls();
            ShowSelectedBoxOverview();
        }
    }

    private void OnBoxesPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source
            || ItemsControl.ContainerFromElement(BoxesList, source) is not ListBoxItem)
        {
            return;
        }

        ShowSelectedBoxOverview();
    }

    private void ShowSelectedBoxOverview()
    {
        if (ViewModel.ShowDashboardCommand.CanExecute(null))
        {
            ViewModel.ShowDashboardCommand.Execute(null);
        }
    }

    private void OnBoxesPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _boxDragStart = e.GetPosition(BoxesList);
        _boxDragSource = e.OriginalSource is DependencyObject source
            ? (ItemsControl.ContainerFromElement(BoxesList, source) as ListBoxItem)?.DataContext as BoxViewModel
            : null;
    }

    private void OnBoxesPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed
            || _boxDragStart is null
            || _boxDragSource is null)
        {
            return;
        }

        var current = e.GetPosition(BoxesList);
        if (Math.Abs(current.X - _boxDragStart.Value.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(current.Y - _boxDragStart.Value.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        var data = new DataObject(BoxListDragFormat, _boxDragSource.Id.ToString("D"));
        try
        {
            e.Handled = true;
            DragDrop.DoDragDrop(BoxesList, data, DragDropEffects.Move);
        }
        finally
        {
            _boxDragStart = null;
            _boxDragSource = null;
            ClearBoxDropIndicator();
        }
    }

    private void OnBoxesDragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(BoxListDragFormat)
            || !TryGetBoxDropTarget(e, out var target, out var insertAfter))
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            ClearBoxDropIndicator();
            return;
        }

        if (!ReferenceEquals(_boxDropTarget, target)
            || !string.Equals(
                target.Tag as string,
                insertAfter ? "DropAfter" : "DropBefore",
                StringComparison.Ordinal))
        {
            ClearBoxDropIndicator();
            _boxDropTarget = target;
            target.Tag = insertAfter ? "DropAfter" : "DropBefore";
            BoxesList.ScrollIntoView(target.DataContext);
        }

        e.Effects = DragDropEffects.Move;
        e.Handled = true;
    }

    private async void OnBoxesDrop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(BoxListDragFormat)
            || e.Data.GetData(BoxListDragFormat) is not string draggedIdText
            || !Guid.TryParse(draggedIdText, out var draggedId)
            || !TryGetBoxDropTarget(e, out var target, out var insertAfter)
            || target.DataContext is not BoxViewModel targetBox)
        {
            ClearBoxDropIndicator();
            return;
        }

        e.Effects = DragDropEffects.Move;
        e.Handled = true;
        ClearBoxDropIndicator();
        await ViewModel.ReorderBoxAsync(draggedId, targetBox.Id, insertAfter);
    }

    private bool TryGetBoxDropTarget(
        DragEventArgs e,
        out ListBoxItem target,
        out bool insertAfter)
    {
        var position = e.GetPosition(BoxesList);
        var hit = BoxesList.InputHitTest(position) as DependencyObject;
        var container = hit is null
            ? null
            : ItemsControl.ContainerFromElement(BoxesList, hit) as ListBoxItem;

        if (container is null && BoxesList.Items.Count > 0)
        {
            container = BoxesList.ItemContainerGenerator.ContainerFromIndex(
                BoxesList.Items.Count - 1) as ListBoxItem;
            insertAfter = true;
        }
        else
        {
            insertAfter = container is not null
                && e.GetPosition(container).Y >= container.ActualHeight / 2.0;
        }

        target = container!;
        return container is not null;
    }

    private void ClearBoxDropIndicator()
    {
        if (_boxDropTarget is not null)
        {
            _boxDropTarget.Tag = null;
            _boxDropTarget = null;
        }
    }

    private void OnBoxesMouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // Double-clicking a sidebar entry reopens (shows + focuses) the
        // corresponding desktop box window — the only way back from the
        // window's close (X) -> Hide() behavior short of restarting the app.
        if (e.OriginalSource is not DependencyObject source
            || sender is not ItemsControl items)
        {
            return;
        }

        var container = ItemsControl.ContainerFromElement(items, source) as FrameworkElement;
        if (container?.DataContext is BoxViewModel box)
        {
            ReopenBoxRequested?.Invoke(this, box.Id);
        }
    }

    private async void OnMainItemsPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Delete || MainItemsList.SelectedItem is not DrawerItemViewModel item)
        {
            return;
        }

        e.Handled = true;
        await ViewModel.DeleteItemCommand.ExecuteAsync(item);
        MainItemsList.Focus();
    }

    private void OnCreateBoxClicked(object sender, RoutedEventArgs e)
    {
        CreateBoxPopup.IsOpen = true;
    }

    private async void OnCreateNormalBoxClicked(object sender, RoutedEventArgs e)
    {
        CreateBoxPopup.IsOpen = false;
        await ViewModel.CreateNormalBoxCommand.ExecuteAsync(null);
    }

    private async void OnCreateBoundBoxClicked(object sender, RoutedEventArgs e)
    {
        CreateBoxPopup.IsOpen = false;
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "选择要直接绑定的现有文件夹"
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        await ViewModel.CreateBoundBoxAsync(dialog.FolderName);
    }

    private async void OnCreateMappingBoxClicked(object sender, RoutedEventArgs e)
    {
        CreateBoxPopup.IsOpen = false;
        await ViewModel.CreateMappingBoxCommand.ExecuteAsync(null);
    }

    private void OnOpenBoxVisualStylePage(object sender, RoutedEventArgs e)
    {
        if (_isBoxVisualStylePageOpen
            || _isBoxVisualStyleTransitioning
            || ViewModel.SelectedBox?.CanSelectVisualStyle != true)
        {
            return;
        }

        _isBoxVisualStylePageOpen = true;
        BoxControlsPrimaryPanel.IsHitTestVisible = false;
        BoxVisualStyleSecondaryPanel.IsHitTestVisible = true;
        UpdateBoxControlsTransitionDuration();
        VisualStateManager.GoToElementState(
            BoxControlsPageHost,
            "VisualStyleSelectionState",
            useTransitions: WindowMotion.AreAnimationsEnabled);
    }

    private void OnCloseBoxVisualStylePage(object sender, RoutedEventArgs e)
    {
        ShowPrimaryBoxControls();
    }

    private async void OnBoxVisualStyleSelected(object sender, RoutedEventArgs e)
    {
        if (_isBoxVisualStyleTransitioning
            || sender is not Button { DataContext: BoxVisualStyleOption option } button)
        {
            return;
        }

        _isBoxVisualStyleTransitioning = true;
        BoxVisualStyleSecondaryPanel.IsHitTestVisible = false;
        try
        {
            TryAnimateVisualStyleSelection(button);
            if (WindowMotion.AreAnimationsEnabled)
            {
                await Task.Delay(170);
            }
            await ViewModel.SetSelectedBoxVisualStyleCommand.ExecuteAsync(option);
            if (WindowMotion.AreAnimationsEnabled)
            {
                await Task.Delay(40);
            }
        }
        catch (Exception exception)
        {
            _logger.Error(exception, "Failed to complete box visual style selection animation.");
        }
        finally
        {
            ShowPrimaryBoxControls();
            _isBoxVisualStyleTransitioning = false;
        }
    }

    private void OnOpenDrawerSortMenu(object sender, RoutedEventArgs e)
    {
        DrawerSortPopup.IsOpen = true;
        e.Handled = true;
    }

    private void OnDrawerSortOptionClicked(object sender, RoutedEventArgs e)
    {
        DrawerSortPopup.IsOpen = false;
    }

    private void OnOpenBoxActionsMenu(object sender, RoutedEventArgs e)
    {
        BoxActionsPopup.IsOpen = !BoxActionsPopup.IsOpen;
        e.Handled = true;
    }

    private void OnBoxActionMenuItemClicked(object sender, RoutedEventArgs e)
    {
        BoxActionsPopup.IsOpen = false;
    }

    private void OnShowDesktopBoxClicked(object sender, RoutedEventArgs e)
    {
        BoxActionsPopup.IsOpen = false;
        ShowSelectedBoxOnDesktop();
    }

    internal void ShowSelectedBoxOnDesktop()
    {
        if (ViewModel.SelectedBox is { } box)
        {
            ReopenBoxRequested?.Invoke(this, box.Id);
        }
    }

    private void OnMainWindowPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!BoxActionsPopup.IsOpen || e.OriginalSource is not DependencyObject source)
        {
            return;
        }

        if (ReferenceEquals(source, BtnMoreBoxActions) || BtnMoreBoxActions.IsAncestorOf(source))
        {
            return;
        }

        BoxActionsPopup.IsOpen = false;
    }

    private void OnMainWindowDeactivated(object? sender, EventArgs e)
    {
        BoxActionsPopup.IsOpen = false;
        ArchiveProjectConfirmPopup.IsOpen = false;
    }

    private async void OnCreateDrawerBoxClicked(object sender, RoutedEventArgs e)
    {
        CreateBoxPopup.IsOpen = false;
        await ViewModel.CreateDrawerBoxCommand.ExecuteAsync(null);
    }

    private void TryAnimateVisualStyleSelection(Button button)
    {
        try
        {
            var currentTransform = button.RenderTransform as ScaleTransform;
            var scaleTransform = EnsureAnimatableScaleTransform(currentTransform);
            if (!ReferenceEquals(scaleTransform, currentTransform))
            {
                button.RenderTransform = scaleTransform;
            }

            AnimateVisualStyleSelection(scaleTransform);
        }
        catch (Exception exception)
        {
            // The style change is functional behavior; its decorative pulse must
            // never prevent the command from running.
            _logger.Error(exception, "Failed to animate box visual style selection; continuing without animation.");
        }
    }

    internal static ScaleTransform EnsureAnimatableScaleTransform(ScaleTransform? scaleTransform)
    {
        if (scaleTransform is null)
        {
            return new ScaleTransform(1, 1);
        }

        return scaleTransform.IsFrozen
            ? scaleTransform.CloneCurrentValue()
            : scaleTransform;
    }

    private void ShowPrimaryBoxControls()
    {
        if (!_isBoxVisualStylePageOpen && !_isBoxVisualStyleTransitioning)
        {
            return;
        }

        _isBoxVisualStylePageOpen = false;
        BoxVisualStyleSecondaryPanel.IsHitTestVisible = false;
        BoxControlsPrimaryPanel.IsHitTestVisible = true;
        UpdateBoxControlsTransitionDuration();
        VisualStateManager.GoToElementState(
            BoxControlsPageHost,
            "PrimaryControlsState",
            useTransitions: WindowMotion.AreAnimationsEnabled);
    }

    private static void AnimateVisualStyleSelection(ScaleTransform scaleTransform)
    {
        if (!WindowMotion.AreAnimationsEnabled)
        {
            scaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            scaleTransform.ScaleX = 1;
            scaleTransform.ScaleY = 1;
            return;
        }

        var easing = new BackEase
        {
            Amplitude = 0.3,
            EasingMode = EasingMode.EaseOut
        };
        var pulse = new DoubleAnimation(
            fromValue: 1,
            toValue: 1.07,
            duration: TimeSpan.FromMilliseconds(85))
        {
            AutoReverse = true,
            EasingFunction = easing
        };

        scaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, pulse);
        scaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, pulse.Clone());
    }

    private void OnCreateTodoBoxClicked(object sender, RoutedEventArgs e)
    {
        CreateBoxPopup.IsOpen = false;
        _paperTodoHost.CreateTodoPaper();
    }

    private void OnCreateNoteBoxClicked(object sender, RoutedEventArgs e)
    {
        CreateBoxPopup.IsOpen = false;
        _paperTodoHost.CreateNotePaper();
    }

    private void OnOpenPaperTodoSettingsClicked(object sender, RoutedEventArgs e)
    {
        _paperTodoHost.OpenSettingsWindow();
    }

    private void OnOpenDesktopPaperManagerClicked(object sender, RoutedEventArgs e)
    {
        OpenDesktopPaperManager();
    }

    private void OnDesktopPaperManagerClosed(object? sender, EventArgs e)
    {
        if (ReferenceEquals(sender, _desktopPaperManagerWindow))
        {
            _desktopPaperManagerWindow = null;
        }
    }

    private async void OnCreateProjectBoxClicked(object sender, RoutedEventArgs e)
    {
        CreateBoxPopup.IsOpen = false;
        await ViewModel.CreateProjectBoxCommand.ExecuteAsync(null);
    }

    private void OnDeleteBoxClicked(object sender, RoutedEventArgs e)
    {
        BoxActionsPopup.IsOpen = false;
        DeleteConfirmPopup.IsOpen = true;
    }

    private void OnArchiveProjectClicked(object sender, RoutedEventArgs e)
    {
        BoxActionsPopup.IsOpen = false;
        ArchiveProjectConfirmPopup.IsOpen = true;
    }

    private void OnCancelArchiveProjectClicked(object sender, RoutedEventArgs e)
    {
        ArchiveProjectConfirmPopup.IsOpen = false;
    }

    private async void OnConfirmArchiveProjectClicked(object sender, RoutedEventArgs e)
    {
        ArchiveProjectConfirmPopup.IsOpen = false;
        await ArchiveSelectedProjectAsync();
    }

    internal async Task ArchiveSelectedProjectAsync()
    {
        if (!ViewModel.ArchiveSelectedProjectCommand.CanExecute(null))
        {
            return;
        }

        try
        {
            await ViewModel.ArchiveSelectedProjectCommand.ExecuteAsync(null);
        }
        catch (Exception exception)
        {
            _logger.Error(exception, "Failed to archive project box.");
        }
    }

    private void OnCancelDeleteBoxClicked(object sender, RoutedEventArgs e)
    {
        DeleteConfirmPopup.IsOpen = false;
    }

    private void OnConfirmDeleteBoxClicked(object sender, RoutedEventArgs e)
    {
        DeleteConfirmPopup.IsOpen = false;
        if (ViewModel.DeleteSelectedBoxCommand.CanExecute(null))
        {
            ViewModel.DeleteSelectedBoxCommand.Execute(null);
        }
    }

    private void OnRenameBoxClicked(object sender, RoutedEventArgs e)
    {
        RenameBoxPopup.IsOpen = true;
        TxtRenameBox.Text = ViewModel.SelectedBox?.Name ?? "";

        Dispatcher.InvokeAsync(() =>
        {
            TxtRenameBox.Focus();
            System.Windows.Input.Keyboard.Focus(TxtRenameBox);
            TxtRenameBox.SelectAll();
        }, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void OnRenameBoxPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && sender is System.Windows.Controls.TextBox tb)
        {
            var caret = tb.CaretIndex;
            tb.Text = tb.Text.Insert(caret, " ");
            tb.CaretIndex = caret + 1;
            e.Handled = true;
        }
    }

    private void OnConfirmRenameBoxClicked(object sender, RoutedEventArgs e)
    {
        var newName = TxtRenameBox.Text ?? "";

        RenameBoxPopup.IsOpen = false;
        if (ViewModel.RenameSelectedBoxCommand.CanExecute(newName))
        {
            ViewModel.RenameSelectedBoxCommand.Execute(newName);
        }
    }

    private void OnRenameBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            OnConfirmRenameBoxClicked(sender, e);
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            RenameBoxPopup.IsOpen = false;
        }
    }

}
