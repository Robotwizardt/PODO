using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Threading;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using WitchDrawer.App.FileDialogAccess;
using WitchDrawer.App.Infrastructure;
using WitchDrawer.App.Messages;
using WitchDrawer.Core;
using WitchDrawer.Core.Abstractions;
using WitchDrawer.Core.Logging;
using WitchDrawer.Core.Models;
using WitchDrawer.Core.Services;
using WitchDrawer.Native.Windows;

namespace WitchDrawer.App.ViewModels;

public sealed class MainViewModel : ObservableObject
{
    private const double ItemIconSizeDip = 19;
    private const string ThemeSettingKey = "Theme";
    private const string CrystalBoxTransparencySettingKey = "CrystalBoxTransparency";
    private const string StartupRegistryKeyName = "PODO";

    private readonly DrawerService _drawerService;
    private readonly TodoService _todoService;
    private readonly ProjectService _projectService;
    private readonly IFileLauncher _launcher;
    private readonly IAppLogger _logger;
    private readonly QuickPanelViewModel _quickPanelViewModel;
    private readonly UpdateService _updateService;
    private readonly BoxVisualStyleStore _boxVisualStyleStore;
    private readonly BoxPositionLockStateStore _boxPositionLockStateStore;
    private readonly AppPaths _appPaths;
    private readonly DataStorageMigrationService _dataStorageMigrationService;
    private readonly IDesktopPaperService? _paperTodoHost;
    private readonly FileDialogAccessSettingsStore? _fileDialogAccessSettings;
    private readonly SystemMonitorWidgetStateStore _systemMonitorWidgetStateStore;
    private readonly Func<DrawerItemViewModel, bool> _confirmItemDeletion;
    private BoxViewModel? _selectedBox;
    private CancellationTokenSource? _itemsLoadCts;
    private int _itemsLoadVersion;
    private bool _isBusy;
    private bool _pendingDesktopReload;
    private Guid? _pendingDesktopReloadBoxId;
    private int _externalBoxCollectionReloadQueued;
    private bool _isSettingsPage;
    private bool _isAboutPage;
    private bool _isArchivePage;
    private bool _isWeeklyPlanPage;
    private bool _isRecyclePage;
    private string _statusText = "准备就绪";
    private string _themeLabel = "清透雅致";
    private AppTheme _currentTheme;
    private bool _isTransparentCrystalBoxes;
    private bool _launchOnStartup;
    private bool _isFileDialogAccessEnabled = true;
    private int _fileDialogAccessBlacklistCount;
    private bool _isSystemMonitorVisible;
    private SystemMonitorSkin _systemMonitorSkin = SystemMonitorSkin.Bento;
    private bool _areDesktopIconsHidden;
    private string _updateStatusText = string.Empty;
    private bool _isCheckingUpdate;
    private bool _isDownloadingUpdate;
    private int _updateDownloadProgress;
    private bool _hasAvailableUpdate;
    private string _availableUpdateVersionText = string.Empty;
    private UpdateCheckResult? _availableUpdate;
    private CancellationTokenSource? _updateDownloadCts;
    private string? _pendingUpdateSha256;
    private double _iconDpiScaleX = 1;
    private double _iconDpiScaleY = 1;
    private HashSet<string> _archivedProjectPaperIds = new(StringComparer.Ordinal);

    public MainViewModel(
        DrawerService drawerService,
        TodoService todoService,
        IFileLauncher launcher,
        IAppLogger logger,
        QuickPanelViewModel quickPanelViewModel,
        UpdateService updateService,
        BoxVisualStyleStore boxVisualStyleStore,
        BoxPositionLockStateStore boxPositionLockStateStore,
        AppPaths appPaths,
        DataStorageMigrationService dataStorageMigrationService,
        ProjectService? projectService = null,
        IDesktopPaperService? paperTodoHost = null,
        FileDialogAccessSettingsStore? fileDialogAccessSettings = null,
        Func<DrawerItemViewModel, bool>? confirmItemDeletion = null)
    {
        _drawerService = drawerService;
        _todoService = todoService;
        _launcher = launcher;
        _logger = logger;
        _quickPanelViewModel = quickPanelViewModel;
        _updateService = updateService;
        _boxVisualStyleStore = boxVisualStyleStore;
        _boxPositionLockStateStore = boxPositionLockStateStore;
        _appPaths = appPaths;
        _dataStorageMigrationService = dataStorageMigrationService;
        _paperTodoHost = paperTodoHost;
        _fileDialogAccessSettings = fileDialogAccessSettings;
        _systemMonitorWidgetStateStore = new SystemMonitorWidgetStateStore(drawerService);
        _systemMonitorWidgetStateStore.StateChanged += (_, state) =>
        {
            IsSystemMonitorVisible = state.IsVisible;
            SystemMonitorSkin = state.Skin;
        };
        _confirmItemDeletion = confirmItemDeletion ?? (_ => true);
        if (_fileDialogAccessSettings is not null)
        {
            _fileDialogAccessSettings.SettingsChanged += (_, settings) =>
            {
                IsFileDialogAccessEnabled = settings.IsEnabled;
                FileDialogAccessBlacklistCount = settings.BlacklistedApplications.Length;
            };
        }
        _projectService = projectService ?? new ProjectService(todoService.Repository);
        RecycleBin = new RecycleBinViewModel(
            drawerService.RecycleBin,
            logger,
            confirmItemDeletion: ConfirmRecycleBinDeletion,
            confirmEmptyAll: ConfirmRecycleBinEmpty);
        RecycleBin.ItemsChanged += OnRecycleBinItemsChanged;
        RecycleBin.EntriesChanged += OnRecycleBinEntriesChanged;
        TodoBoxDetail = new TodoBoxDetailViewModel(todoService, logger);
        TodoBoxDetail.ItemsChanged += OnTodoBoxDetailItemsChanged;
        ArchivedTodos.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasArchivedTodos));
        ProjectManagement = new ProjectManagementViewModel(_projectService, logger);
        WeakReferenceMessenger.Default.Register<MainViewModel, BoxCollectionChangedMessage>(
            this,
            static (recipient, _) => recipient.QueueExternalBoxCollectionReload());

        LoadCommand = new AsyncRelayCommand(LoadAsync);
        CreateNormalBoxCommand = new AsyncRelayCommand(
            () => CreateBoxAsync(BoxType.Normal, BoxVisualStyle.Modern));
        CreateMappingBoxCommand = new AsyncRelayCommand(() => CreateBoxAsync(BoxType.Mapping));
        CreatePixelBoxCommand = new AsyncRelayCommand(
            () => CreateBoxAsync(BoxType.Normal, BoxVisualStyle.Pixel));
        CreateStyledNormalBoxCommand =
            new AsyncRelayCommand<BoxVisualStyleOption?>(CreateStyledNormalBoxAsync);
        SetSelectedBoxVisualStyleCommand =
            new AsyncRelayCommand<BoxVisualStyleOption?>(
                SetSelectedBoxVisualStyleAsync,
                option => option is not null && SelectedBox?.CanSelectVisualStyle == true);
        ToggleSelectedBoxVisualStyleCommand =
            new AsyncRelayCommand(
                ToggleSelectedBoxVisualStyleAsync,
                () => SelectedBox?.CanSelectVisualStyle == true);
        ToggleSelectedBoxPositionLockCommand =
            new AsyncRelayCommand(
                ToggleSelectedBoxPositionLockAsync,
                () => SelectedBox is not null);
        CreateTodoBoxCommand = new AsyncRelayCommand(CreateTodoPaperAsync);
        CreateNoteBoxCommand = new AsyncRelayCommand(CreateNotePaperAsync);
        CreateProjectBoxCommand = new AsyncRelayCommand(() => CreateBoxAsync(BoxType.Project));
        CreateDrawerBoxCommand = new AsyncRelayCommand(() => CreateBoxAsync(BoxType.Drawer));
        DeleteSelectedBoxCommand = new AsyncRelayCommand(DeleteSelectedBoxAsync, () => SelectedBox is not null);
        RenameSelectedBoxCommand = new AsyncRelayCommand<string?>(RenameSelectedBoxAsync, _ => SelectedBox is not null);
        OpenItemCommand = new AsyncRelayCommand<DrawerItemViewModel?>(OpenItemAsync);
        DeleteItemCommand = new AsyncRelayCommand<DrawerItemViewModel?>(DeleteItemAsync);
        ArchiveSelectedProjectCommand = new AsyncRelayCommand(
            ArchiveSelectedProjectAsync,
            () => SelectedBox?.IsProjectBox == true && !IsBusy);
        RestoreArchivedTodoCommand = new AsyncRelayCommand<ArchivedTodoItemViewModel?>(RestoreArchivedTodoAsync);
        DeleteArchivedTodoCommand = new AsyncRelayCommand<ArchivedTodoItemViewModel?>(DeleteArchivedTodoAsync);
        RestoreArchivedProjectCommand = new AsyncRelayCommand<ArchivedProjectViewModel?>(RestoreArchivedProjectAsync);
        RestoreArchivedPaperCommand = new AsyncRelayCommand<DesktopPaperSummary?>(RestoreArchivedPaperAsync);
        DeleteArchivedPaperCommand = new AsyncRelayCommand<DesktopPaperSummary?>(DeleteArchivedPaperAsync);
        SetCurrentTheme(AppThemeManager.CurrentTheme);

        ApplyMoeThemeCommand = new AsyncRelayCommand(() => ApplyThemeAsync(AppTheme.Moe));
        ApplyGlassThemeCommand = new AsyncRelayCommand(() => ApplyThemeAsync(AppTheme.Glass));
        ApplyCrystalThemeCommand = new AsyncRelayCommand(ApplyCrystalThemeAsync);
        ToggleLaunchOnStartupCommand = new AsyncRelayCommand(ToggleLaunchOnStartupAsync);
        ToggleFileDialogAccessCommand = new AsyncRelayCommand(ToggleFileDialogAccessAsync);
        ClearFileDialogAccessBlacklistCommand = new AsyncRelayCommand(
            ClearFileDialogAccessBlacklistAsync);
        ToggleSystemMonitorCommand = new AsyncRelayCommand(ToggleSystemMonitorAsync);
        SelectBentoMonitorSkinCommand = new AsyncRelayCommand(() => SelectSystemMonitorSkinAsync(SystemMonitorSkin.Bento));
        SelectHaloRingsMonitorSkinCommand = new AsyncRelayCommand(() => SelectSystemMonitorSkinAsync(SystemMonitorSkin.HaloRings));
        SelectInstrumentMonitorSkinCommand = new AsyncRelayCommand(() => SelectSystemMonitorSkinAsync(SystemMonitorSkin.Instrument));
        SelectWaveHudMonitorSkinCommand = new AsyncRelayCommand(() => SelectSystemMonitorSkinAsync(SystemMonitorSkin.WaveHud));
        ToggleDesktopIconsCommand = new AsyncRelayCommand(ToggleDesktopIconsAsync);
        CheckForUpdateCommand = new AsyncRelayCommand(CheckForUpdateAsync, () => CanCheckForUpdate);
        InstallAvailableUpdateCommand = new AsyncRelayCommand(InstallAvailableUpdateAsync);
        CancelUpdateDownloadCommand = new RelayCommand(CancelUpdateDownload);
        ShowDashboardCommand = new RelayCommand(() =>
        {
            IsWeeklyPlanPage = false;
            IsArchivePage = false;
            IsSettingsPage = false;
            IsAboutPage = false;
            IsRecyclePage = false;
        });
        ShowProjectCommand = new AsyncRelayCommand(ShowProjectAsync);
        ShowArchiveCommand = new AsyncRelayCommand(ShowArchiveAsync);
        ShowSettingsCommand = new RelayCommand(() =>
        {
            SelectedBox = null;
            AreDesktopIconsHidden = DesktopIconVisibility.IsHidden();
            IsArchivePage = false;
            IsSettingsPage = true;
            IsAboutPage = false;
            IsRecyclePage = false;
        });
        ShowAboutCommand = new RelayCommand(() =>
        {
            SelectedBox = null;
            IsArchivePage = false;
            IsSettingsPage = false;
            IsAboutPage = true;
            IsRecyclePage = false;
        });
        ShowRecycleBinCommand = new RelayCommand(ShowRecycleBin);
    }

    public event EventHandler? BoxesChanged;

    public event EventHandler<BoxItemsChangedEventArgs>? ItemsChanged;

    public ObservableCollection<BoxViewModel> Boxes { get; } = [];

    public ResettableObservableCollection<DrawerItemViewModel> Items { get; } = [];

    public ObservableCollection<ArchivedTodoItemViewModel> ArchivedTodos { get; } = [];

    public bool HasArchivedTodos => ArchivedTodos.Count > 0;

    public ObservableCollection<ArchivedProjectViewModel> ArchivedProjects { get; } = [];

    public ObservableCollection<DesktopPaperSummary> ArchivedPapers { get; } = [];

    public TodoBoxDetailViewModel TodoBoxDetail { get; }

    public ProjectManagementViewModel ProjectManagement { get; }

    public IReadOnlyList<BoxVisualStyleOption> BoxVisualStyleOptions =>
        BoxVisualStyleCatalog.Options;

    public void UpdateIconDisplayMetrics(double dpiScaleX, double dpiScaleY)
    {
        _iconDpiScaleX = NormalizeDpiScale(dpiScaleX);
        _iconDpiScaleY = NormalizeDpiScale(dpiScaleY);

        foreach (var item in Items)
        {
            item.RequestIconSize(GetIconPixelSize(item.IsPixelated));
        }
    }

    public IAsyncRelayCommand LoadCommand { get; }

    public IAsyncRelayCommand CreateNormalBoxCommand { get; }

    public IAsyncRelayCommand CreateMappingBoxCommand { get; }

    public IAsyncRelayCommand CreatePixelBoxCommand { get; }

    public IAsyncRelayCommand<BoxVisualStyleOption?> CreateStyledNormalBoxCommand { get; }

    public IAsyncRelayCommand<BoxVisualStyleOption?> SetSelectedBoxVisualStyleCommand { get; }

    public IAsyncRelayCommand ToggleSelectedBoxVisualStyleCommand { get; }

    public IAsyncRelayCommand ToggleSelectedBoxPositionLockCommand { get; }

    public IAsyncRelayCommand CreateTodoBoxCommand { get; }

    public IAsyncRelayCommand CreateNoteBoxCommand { get; }

    public IAsyncRelayCommand CreateProjectBoxCommand { get; }

    public IAsyncRelayCommand CreateDrawerBoxCommand { get; }

    public IAsyncRelayCommand DeleteSelectedBoxCommand { get; }

    public IAsyncRelayCommand<string?> RenameSelectedBoxCommand { get; }

    public IAsyncRelayCommand<DrawerItemViewModel?> OpenItemCommand { get; }

    public IAsyncRelayCommand<DrawerItemViewModel?> DeleteItemCommand { get; }

    public IAsyncRelayCommand ArchiveSelectedProjectCommand { get; }

    public IAsyncRelayCommand<ArchivedTodoItemViewModel?> RestoreArchivedTodoCommand { get; }

    public IAsyncRelayCommand<ArchivedTodoItemViewModel?> DeleteArchivedTodoCommand { get; }

    public IAsyncRelayCommand<ArchivedProjectViewModel?> RestoreArchivedProjectCommand { get; }

    public IAsyncRelayCommand<DesktopPaperSummary?> RestoreArchivedPaperCommand { get; }

    public IAsyncRelayCommand<DesktopPaperSummary?> DeleteArchivedPaperCommand { get; }

    public IAsyncRelayCommand ApplyMoeThemeCommand { get; }

    public IAsyncRelayCommand ApplyGlassThemeCommand { get; }

    public IAsyncRelayCommand ApplyCrystalThemeCommand { get; }

    public IAsyncRelayCommand ToggleLaunchOnStartupCommand { get; }

    public IAsyncRelayCommand ToggleFileDialogAccessCommand { get; }

    public IAsyncRelayCommand ClearFileDialogAccessBlacklistCommand { get; }

    public IAsyncRelayCommand ToggleSystemMonitorCommand { get; }

    public IAsyncRelayCommand SelectBentoMonitorSkinCommand { get; }

    public IAsyncRelayCommand SelectHaloRingsMonitorSkinCommand { get; }

    public IAsyncRelayCommand SelectInstrumentMonitorSkinCommand { get; }

    public IAsyncRelayCommand SelectWaveHudMonitorSkinCommand { get; }

    public IAsyncRelayCommand ToggleDesktopIconsCommand { get; }

    public IAsyncRelayCommand CheckForUpdateCommand { get; }

    public IAsyncRelayCommand InstallAvailableUpdateCommand { get; }

    public IRelayCommand CancelUpdateDownloadCommand { get; }

    public IRelayCommand ShowDashboardCommand { get; }

    public IAsyncRelayCommand ShowProjectCommand { get; }

    public IAsyncRelayCommand ShowArchiveCommand { get; }

    public IRelayCommand ShowSettingsCommand { get; }

    public IRelayCommand ShowAboutCommand { get; }

    public IRelayCommand ShowRecycleBinCommand { get; }

    public BoxViewModel? SelectedBox
    {
        get => _selectedBox;
        set
        {
            if (value is not null)
            {
                IsWeeklyPlanPage = false;
                IsRecyclePage = false;
            }

            if (UpdateSelectedBoxCore(value))
            {
                QueueSelectedBoxItemsLoad();
            }
        }
    }

    public bool IsSelectedTodoBox => SelectedBox?.IsTodoBox == true;

    public bool IsSelectedNoteBox => SelectedBox?.IsNoteBox == true;

    public bool IsSelectedProjectBox => SelectedBox?.IsProjectBox == true;

    public bool CanImportFiles => SelectedBox is { IsTodoBox: false, IsNoteBox: false, IsProjectBox: false };

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                ArchiveSelectedProjectCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool IsSettingsPage
    {
        get => _isSettingsPage;
        set { if (value) IsRecyclePage = false; IsWeeklyPlanPage = false; SetProperty(ref _isSettingsPage, value); }
    }

    public bool IsAboutPage
    {
        get => _isAboutPage;
        set { if (value) IsRecyclePage = false; IsWeeklyPlanPage = false; SetProperty(ref _isAboutPage, value); }
    }

    public bool IsArchivePage
    {
        get => _isArchivePage;
        set { if (value) IsRecyclePage = false; IsWeeklyPlanPage = false; SetProperty(ref _isArchivePage, value); }
    }

    public bool IsRecyclePage
    {
        get => _isRecyclePage;
        set
        {
            if (value && !_isRecyclePage)
            {
                // 打开回收站页时重新拉一次列表，角标与列表保持同步。
                _ = RefreshRecycleBinAsync();
            }

            if (value)
            {
                IsWeeklyPlanPage = false;
                _isSettingsPage = false;
                _isAboutPage = false;
                _isArchivePage = false;
                OnPropertyChanged(nameof(IsSettingsPage));
                OnPropertyChanged(nameof(IsAboutPage));
                OnPropertyChanged(nameof(IsArchivePage));
            }

            SetProperty(ref _isRecyclePage, value);
        }
    }

    public RecycleBinViewModel RecycleBin { get; }

    public int RecycleBinEntryCount => RecycleBin.Entries.Count;

    public string RecycleBinBadgeText =>
        RecycleBin.Entries.Count == 0 ? string.Empty : RecycleBin.Entries.Count.ToString();

    public bool IsWeeklyPlanPage
    {
        get => _isWeeklyPlanPage;
        private set => SetProperty(ref _isWeeklyPlanPage, value);
    }

    public void ShowWeeklyPlan()
    {
        SelectedBox = null;
        IsSettingsPage = IsAboutPage = IsArchivePage = IsRecyclePage = false;
        IsWeeklyPlanPage = true;
    }

    private void ShowRecycleBin()
    {
        SelectedBox = null;
        IsWeeklyPlanPage = false;
        IsArchivePage = false;
        IsSettingsPage = false;
        IsAboutPage = false;
        IsRecyclePage = true;
    }

    private async Task RefreshRecycleBinAsync()
    {
        await RecycleBin.RefreshAsync();
        OnPropertyChanged(nameof(RecycleBinEntryCount));
        OnPropertyChanged(nameof(RecycleBinBadgeText));
    }

    private void OnRecycleBinItemsChanged(object? sender, Guid? boxId)
    {
        OnPropertyChanged(nameof(RecycleBinEntryCount));
        OnPropertyChanged(nameof(RecycleBinBadgeText));
        if (boxId is Guid restoredBoxId)
        {
            ItemsChanged?.Invoke(this, new BoxItemsChangedEventArgs(restoredBoxId));
        }
    }

    private void OnRecycleBinEntriesChanged(object? sender, EventArgs args)
    {
        // 手动还原/彻底删除/清空后也要刷新侧边栏角标。
        OnPropertyChanged(nameof(RecycleBinEntryCount));
        OnPropertyChanged(nameof(RecycleBinBadgeText));
    }

    private static bool ConfirmRecycleBinDeletion(RecycleBinEntryViewModel entry)
        => AppDialog.Confirm(
            $"确定要彻底删除{entry.KindLabel}“{entry.DisplayName}”吗？\n\n"
            + "这会删除回收站里的实际文件，操作无法撤销。",
            "确认彻底删除");

    private static bool ConfirmRecycleBinEmpty()
        => AppDialog.Confirm(
            "确定要清空回收站吗？\n\n回收站里的所有文件都会被彻底删除，操作无法撤销。",
            "确认清空回收站");

    internal WeeklyPlanService CreateWeeklyPlanService(PaperTodoHost host) => new(host,
        new WitchDrawer.Core.Storage.WeeklyPlanStore(host.DataDirectory), LoadWeeklyPlanProjectsAsync);

    private Task<IReadOnlyDictionary<string, WeeklyPlanProject>> LoadWeeklyPlanProjectsAsync() => Task.Run(async () =>
    {
        var result = new Dictionary<string, WeeklyPlanProject>(StringComparer.Ordinal);
        foreach (var box in (await _drawerService.GetBoxesAsync()).Where(b => b.Type == BoxType.Project && !b.IsArchived))
        {
            var project = await _projectService.GetOrCreateProjectAsync(box.Id);
            var color = ProjectStageCatalog.Get(project.Stage).Color;
            foreach (var link in await _projectService.GetLinkedPapersAsync(box.Id))
                result[link.PaperId] = new WeeklyPlanProject(box.Id.ToString(), box.Name, color);
        }
        return (IReadOnlyDictionary<string, WeeklyPlanProject>)result;
    });

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public string ThemeLabel
    {
        get => _themeLabel;
        private set => SetProperty(ref _themeLabel, value);
    }

    public AppTheme CurrentTheme
    {
        get => _currentTheme;
        private set
        {
            if (SetProperty(ref _currentTheme, value))
            {
                OnPropertyChanged(nameof(IsMoeTheme));
                OnPropertyChanged(nameof(IsGlassTheme));
                OnPropertyChanged(nameof(IsCrystalTheme));
            }
        }
    }

    public bool IsMoeTheme => CurrentTheme == AppTheme.Moe;

    public bool IsGlassTheme => CurrentTheme == AppTheme.Glass;

    public bool IsCrystalTheme => CurrentTheme == AppTheme.Crystal;

    public bool IsTransparentCrystalBoxes
    {
        get => _isTransparentCrystalBoxes;
        private set
        {
            if (SetProperty(ref _isTransparentCrystalBoxes, value))
            {
                UpdateThemeLabel();
            }
        }
    }

    public bool LaunchOnStartup
    {
        get => _launchOnStartup;
        private set => SetProperty(ref _launchOnStartup, value);
    }

    public bool IsFileDialogAccessEnabled
    {
        get => _isFileDialogAccessEnabled;
        private set => SetProperty(ref _isFileDialogAccessEnabled, value);
    }

    public int FileDialogAccessBlacklistCount
    {
        get => _fileDialogAccessBlacklistCount;
        private set
        {
            if (SetProperty(ref _fileDialogAccessBlacklistCount, value))
            {
                OnPropertyChanged(nameof(FileDialogAccessBlacklistText));
                OnPropertyChanged(nameof(HasFileDialogAccessBlacklist));
            }
        }
    }

    public string FileDialogAccessBlacklistText => FileDialogAccessBlacklistCount == 0
        ? "没有已屏蔽的应用"
        : $"已屏蔽 {FileDialogAccessBlacklistCount} 个应用";

    public bool HasFileDialogAccessBlacklist => FileDialogAccessBlacklistCount > 0;

    public event EventHandler<bool>? SystemMonitorVisibilityRequested;

    internal SystemMonitorWidgetStateStore SystemMonitorWidgetStateStore => _systemMonitorWidgetStateStore;

    public bool IsSystemMonitorVisible
    {
        get => _isSystemMonitorVisible;
        private set => SetProperty(ref _isSystemMonitorVisible, value);
    }

    public SystemMonitorSkin SystemMonitorSkin
    {
        get => _systemMonitorSkin;
        private set
        {
            var normalized = Enum.IsDefined(value) ? value : SystemMonitorSkin.Bento;
            if (SetProperty(ref _systemMonitorSkin, normalized))
            {
                OnPropertyChanged(nameof(IsBentoMonitorSkin));
                OnPropertyChanged(nameof(IsHaloRingsMonitorSkin));
                OnPropertyChanged(nameof(IsInstrumentMonitorSkin));
                OnPropertyChanged(nameof(IsWaveHudMonitorSkin));
            }
        }
    }

    public bool IsBentoMonitorSkin => SystemMonitorSkin == SystemMonitorSkin.Bento;

    public bool IsHaloRingsMonitorSkin => SystemMonitorSkin == SystemMonitorSkin.HaloRings;

    public bool IsInstrumentMonitorSkin => SystemMonitorSkin == SystemMonitorSkin.Instrument;

    public bool IsWaveHudMonitorSkin => SystemMonitorSkin == SystemMonitorSkin.WaveHud;

    public bool AreDesktopIconsHidden
    {
        get => _areDesktopIconsHidden;
        private set => SetProperty(ref _areDesktopIconsHidden, value);
    }

    public string UpdateStatusText
    {
        get => _updateStatusText;
        private set => SetProperty(ref _updateStatusText, value);
    }

    public bool IsCheckingUpdate
    {
        get => _isCheckingUpdate;
        private set
        {
            if (SetProperty(ref _isCheckingUpdate, value))
            {
                OnPropertyChanged(nameof(CanCheckForUpdate));
                CheckForUpdateCommand?.NotifyCanExecuteChanged();
            }
        }
    }

    public bool IsDownloadingUpdate
    {
        get => _isDownloadingUpdate;
        private set
        {
            if (SetProperty(ref _isDownloadingUpdate, value))
            {
                OnPropertyChanged(nameof(CanCheckForUpdate));
                CheckForUpdateCommand?.NotifyCanExecuteChanged();
            }
        }
    }

    public int UpdateDownloadProgress
    {
        get => _updateDownloadProgress;
        private set => SetProperty(ref _updateDownloadProgress, value);
    }

    public bool HasAvailableUpdate
    {
        get => _hasAvailableUpdate;
        private set => SetProperty(ref _hasAvailableUpdate, value);
    }

    public string AvailableUpdateVersionText
    {
        get => _availableUpdateVersionText;
        private set => SetProperty(ref _availableUpdateVersionText, value);
    }

    public bool CanCheckForUpdate => !IsCheckingUpdate && !IsDownloadingUpdate;

    public string CurrentVersionText
    {
        get
        {
            var version = GetCurrentVersion();
            return $"v{version.Major}.{version.Minor}.{version.Build}";
        }
    }

    /// <summary>
    /// 当前生效的数据根目录（数据库与收纳盒文件所在位置）。
    /// </summary>
    public string CurrentDataDirectory => _appPaths.RootDirectory;

    /// <summary>
    /// 将数据目录整体迁移到新文件夹。成功后需重启应用才会切换到新目录。
    /// </summary>
    public async Task MigrateDataDirectoryAsync(string targetDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetDirectory);
        IsBusy = true;
        StatusText = "正在迁移数据目录…";
        try
        {
            var newPaths = await _dataStorageMigrationService.MigrateAsync(targetDirectory);
            StatusText = "数据已迁移，重启后生效";
            _logger.Info($"Data directory migrated to {newPaths.RootDirectory}. Restart required.");
        }
        catch (Exception exception)
        {
            _logger.Error(exception, "Data directory migration failed.");
            StatusText = "数据目录迁移失败";
            throw;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task LoadAsync()
    {
        await RunBusyAsync(async () =>
        {
            var existingSelection = SelectedBox?.Id;
            var boxes = await _drawerService.GetBoxesAsync();
            var presentedBoxes = await LoadBoxPresentationAsync(boxes);

            Boxes.Clear();
            foreach (var (box, visualStyle, isPositionLocked) in presentedBoxes)
            {
                Boxes.Add(new BoxViewModel(
                    box,
                    _drawerService,
                    visualStyle,
                    isPositionLocked));
            }

            await SelectBoxAsync(Boxes.FirstOrDefault(box => box.Id == existingSelection) ?? Boxes.FirstOrDefault());

            LaunchOnStartup = ReadStartupRegistry();
            if (_fileDialogAccessSettings is not null)
            {
                var accessSettings = await _fileDialogAccessSettings.LoadAsync();
                IsFileDialogAccessEnabled = accessSettings.IsEnabled;
                FileDialogAccessBlacklistCount = accessSettings.BlacklistedApplications.Length;
            }
            var monitorState = await _systemMonitorWidgetStateStore.LoadAsync();
            IsSystemMonitorVisible = monitorState.IsVisible;
            SystemMonitorSkin = monitorState.Skin;
            AreDesktopIconsHidden = DesktopIconVisibility.IsHidden();
            await RestoreCrystalBoxTransparencyAsync();

            StatusText = $"{Boxes.Count} 个收纳盒已同步到桌面";
            BoxesChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    /// <summary>
    /// Reloads items/quick-panel state without raising BoxesChanged (avoids desktop refresh loops).
    /// </summary>
    public async Task ReloadItemsFromDesktopAsync(Guid? affectedBoxId = null)
    {
        if (IsBusy)
        {
            // 忙时合流而非丢弃：记录一次待刷，忙完补刷；null 表示全量，
            // 一旦出现第二个不同盒子的变更就保持全量。
            _pendingDesktopReloadBoxId = _pendingDesktopReload
                ? (_pendingDesktopReloadBoxId == affectedBoxId ? affectedBoxId : null)
                : affectedBoxId;
            _pendingDesktopReload = true;
            return;
        }

        try
        {
            IsBusy = true;
            if (affectedBoxId is null || SelectedBox?.Id == affectedBoxId.Value)
            {
                await LoadItemsForSelectedBoxAsync(SelectedBox);
            }
            if (IsArchivePage)
            {
                await LoadArchivedTodosAsync();
                await LoadArchivedProjectsAsync();
                LoadArchivedPapers();
            }
            if (affectedBoxId is Guid boxId)
            {
                await _quickPanelViewModel.RefreshBoxAsync(boxId);
            }
            else
            {
                await _quickPanelViewModel.LoadAsync();
            }
        }
        catch (Exception exception)
        {
            _logger.Error(exception, "Failed to reload items from desktop boxes.");
            StatusText = exception.Message;
        }
        finally
        {
            IsBusy = false;
            FlushPendingDesktopReload();
        }
    }

    private void FlushPendingDesktopReload()
    {
        if (!_pendingDesktopReload || IsBusy)
        {
            return;
        }

        _pendingDesktopReload = false;
        var boxId = _pendingDesktopReloadBoxId;
        _pendingDesktopReloadBoxId = null;
        _ = ReloadItemsFromDesktopAsync(boxId);
    }

    public async Task ReorderBoxAsync(Guid draggedBoxId, Guid targetBoxId, bool insertAfter)
    {
        var draggedBox = Boxes.FirstOrDefault(box => box.Id == draggedBoxId);
        var targetBox = Boxes.FirstOrDefault(box => box.Id == targetBoxId);
        if (draggedBox is null || targetBox is null || ReferenceEquals(draggedBox, targetBox))
        {
            return;
        }

        var originalIndex = Boxes.IndexOf(draggedBox);
        var originalOrder = Boxes.Select(box => box.Id).ToArray();
        Boxes.RemoveAt(originalIndex);

        var targetIndex = Boxes.IndexOf(targetBox);
        var insertionIndex = insertAfter ? targetIndex + 1 : targetIndex;
        Boxes.Insert(insertionIndex, draggedBox);

        var reorderedIds = Boxes.Select(box => box.Id).ToArray();
        if (reorderedIds.SequenceEqual(originalOrder))
        {
            return;
        }

        try
        {
            await _drawerService.ReorderBoxesAsync(reorderedIds);
            SelectedBox = draggedBox;
            StatusText = $"已调整“{draggedBox.Name}”的排列位置";
        }
        catch (Exception exception)
        {
            var currentIndex = Boxes.IndexOf(draggedBox);
            if (currentIndex >= 0 && currentIndex != originalIndex)
            {
                Boxes.Move(currentIndex, originalIndex);
            }

            _logger.Error(exception, "Failed to reorder boxes.");
            StatusText = "收纳盒排序保存失败，已恢复原顺序";
        }
    }

    public async Task ImportPathsAsync(IEnumerable<string> paths)
    {
        var selectedBox = SelectedBox;
        if (selectedBox is null)
        {
            StatusText = "请先选择一个收纳盒";
            return;
        }

        if (selectedBox.IsTodoBox)
        {
            StatusText = "桌面便签请使用任务输入框添加事项";
            return;
        }

        if (selectedBox.IsNoteBox)
        {
            StatusText = "笔记便签请直接在桌面正文区域编辑";
            return;
        }

        if (selectedBox.IsProjectBox)
        {
            StatusText = "项目收纳盒请使用模块清单添加项目模块";
            return;
        }

        var pathList = paths.ToArray();
        if (pathList.Length == 0)
        {
            return;
        }

        await RunBusyAsync(async () =>
        {
            var imported = 0;
            foreach (var path in pathList)
            {
                await _drawerService.ImportPathAsync(selectedBox.Id, path);
                imported++;
            }

            await LoadItemsForSelectedBoxAsync(selectedBox);
            await _quickPanelViewModel.RefreshBoxAsync(selectedBox.Id);
            StatusText = $"已导入 {imported} 项到 {selectedBox.Name}";
            ItemsChanged?.Invoke(this, new BoxItemsChangedEventArgs(selectedBox.Id));
        });
    }

    private Task CreateStyledNormalBoxAsync(BoxVisualStyleOption? option)
    {
        return option is null
            ? Task.CompletedTask
            : CreateBoxAsync(BoxType.Normal, option.Style);
    }

    private void QueueExternalBoxCollectionReload()
    {
        if (Interlocked.Exchange(ref _externalBoxCollectionReloadQueued, 1) != 0)
        {
            return;
        }

        _ = ReloadBoxCollectionFromDesktopAsync();
    }

    private async Task ReloadBoxCollectionFromDesktopAsync()
    {
        try
        {
            // A desktop action may happen while the manager is saving another change.
            // Wait briefly instead of dropping the refresh and leaving the two surfaces stale.
            for (var attempt = 0; IsBusy && attempt < 20; attempt++)
            {
                await Task.Delay(50);
            }

            await LoadAsync();
            await _quickPanelViewModel.LoadAsync();
        }
        catch (Exception exception)
        {
            _logger.Error(exception, "Failed to reload boxes after a desktop box action.");
        }
        finally
        {
            Interlocked.Exchange(ref _externalBoxCollectionReloadQueued, 0);
        }
    }

    private Task CreateTodoPaperAsync()
    {
        _paperTodoHost?.CreateTodoPaper();
        return Task.CompletedTask;
    }

    private Task CreateNotePaperAsync()
    {
        _paperTodoHost?.CreateNotePaper();
        return Task.CompletedTask;
    }

    private async Task ShowProjectAsync()
    {
        var projectBox = SelectedBox?.IsProjectBox == true
            ? SelectedBox
            : Boxes.FirstOrDefault(box => box.IsProjectBox);
        if (projectBox is null)
        {
            StatusText = "请先从左下角新建一个项目收纳盒";
            return;
        }

        IsArchivePage = false;
        IsSettingsPage = false;
        IsAboutPage = false;
        await SelectBoxAsync(projectBox);
    }

    private async Task CreateBoxAsync(
        BoxType type,
        BoxVisualStyle? visualStyle = null)
    {
        await RunBusyAsync(async () =>
        {
            var prefix = type switch
            {
                BoxType.Normal => "普通收纳盒",
                BoxType.Mapping => "映射收纳盒",
                BoxType.Pixel => "像素收纳盒",
                BoxType.Todo => "桌面便签",
                BoxType.Note => "笔记便签",
                BoxType.Project => "项目收纳盒",
                BoxType.Drawer => "抽屉盒",
                BoxType.Bound => "目标收纳盒",
                _ => "收纳盒"
            };
            var matchingBoxCount = type == BoxType.Normal
                ? Boxes.Count(box => box.Type is BoxType.Normal or BoxType.Pixel)
                : Boxes.Count(box => box.Type == type);
            var name = $"{prefix} {matchingBoxCount + 1}";
            var box = await _drawerService.CreateBoxAsync(name, type);
            if (type == BoxType.Drawer)
            {
                await _drawerService.SetSettingAsync(
                    BoxViewModel.GetLayoutPresetSettingKey(box.Id),
                    DesktopBoxLayoutSettings.DefaultDrawerPreset);
            }
            var effectiveStyle = visualStyle ?? BoxVisualStyle.Modern;
            if (type == BoxType.Normal)
            {
                try
                {
                    await _boxVisualStyleStore.SaveAsync(box.Id, effectiveStyle);
                }
                catch
                {
                    await CompensateFailedStyledBoxCreationAsync(box.Id);
                    throw;
                }
            }

            var viewModel = new BoxViewModel(
                box,
                _drawerService,
                effectiveStyle,
                isPositionLocked: false);
            Boxes.Add(viewModel);
            await SelectBoxAsync(viewModel);
            StatusText = $"已创建 {name}，桌面收纳栏已生成";
            BoxesChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    public async Task CreateBoundBoxAsync(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
        {
            return;
        }

        await RunBusyAsync(async () =>
        {
            var fullFolderPath = Path.GetFullPath(folderPath);
            var folderName = Path.GetFileName(
                fullFolderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            var name = string.IsNullOrWhiteSpace(folderName) ? "目标收纳盒" : folderName;
            var box = await _drawerService.CreateBoundBoxAsync(name, fullFolderPath);
            var viewModel = new BoxViewModel(
                box,
                _drawerService,
                BoxVisualStyle.Modern,
                isPositionLocked: false);
            Boxes.Add(viewModel);
            await SelectBoxAsync(viewModel);
            StatusText = $"已绑定文件夹“{name}”，桌面目标收纳盒已生成";
            BoxesChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    private async Task SetSelectedBoxVisualStyleAsync(BoxVisualStyleOption? option)
    {
        var selectedBox = SelectedBox;
        if (option is null || selectedBox?.CanSelectVisualStyle != true)
        {
            return;
        }

        await RunBusyAsync(async () =>
        {
            await _boxVisualStyleStore.SaveAsync(selectedBox.Id, option.Style);
            selectedBox.ApplyVisualStyle(option.Style);
            await LoadItemsForSelectedBoxAsync(selectedBox);
            await _quickPanelViewModel.RefreshBoxAsync(selectedBox.Id);
            StatusText = $"已将“{selectedBox.Name}”切换为{option.Name}";
            BoxesChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    private async Task ToggleSelectedBoxVisualStyleAsync()
    {
        var selectedBox = SelectedBox;
        if (selectedBox?.CanSelectVisualStyle != true)
        {
            return;
        }

        var nextStyle = selectedBox.IsPixelStyle ? BoxVisualStyle.Modern : BoxVisualStyle.Pixel;
        await SetSelectedBoxVisualStyleAsync(BoxVisualStyleCatalog.GetOption(nextStyle));
    }

    private async Task ToggleSelectedBoxPositionLockAsync()
    {
        var selectedBox = SelectedBox;
        if (selectedBox is null)
        {
            return;
        }

        await RunBusyAsync(async () =>
        {
            var isPositionLocked = !selectedBox.IsPositionLocked;
            await _boxPositionLockStateStore.SaveAsync(
                selectedBox.Id,
                isPositionLocked);
            selectedBox.ApplyPositionLockState(isPositionLocked);
            WeakReferenceMessenger.Default.Send(
                new BoxPositionLockStateChangedMessage(
                    selectedBox.Id,
                    isPositionLocked));
            StatusText = isPositionLocked
                ? $"已锁定“{selectedBox.Name}”的桌面位置"
                : $"已解锁“{selectedBox.Name}”的桌面位置";
        });
    }

    private async Task CompensateFailedStyledBoxCreationAsync(Guid boxId)
    {
        try
        {
            await _drawerService.DeleteBoxAsync(boxId);
            _logger.Info(
                $"Removed empty box {boxId:N} after visual style persistence failed.");
        }
        catch (Exception compensationException)
        {
            _logger.Error(
                compensationException,
                $"Failed to remove empty box {boxId:N} after visual style persistence failed.");
        }
    }

    private async Task<(Box Box, BoxVisualStyle VisualStyle, bool IsPositionLocked)[]> LoadBoxPresentationAsync(
        IReadOnlyList<Box> boxes)
    {
        return await Task.WhenAll(
            boxes.Where(box => box.Type != BoxType.ProjectFolder).Select(async box =>
            {
                var visualStyleTask = _boxVisualStyleStore.LoadAsync(box);
                var positionLockStateTask =
                    _boxPositionLockStateStore.LoadAsync(box.Id);
                await Task.WhenAll(visualStyleTask, positionLockStateTask);
                return (
                    Box: box,
                    VisualStyle: await visualStyleTask,
                    IsPositionLocked: await positionLockStateTask);
            }));
    }

    private async Task DeleteSelectedBoxAsync()
    {
        var selectedBox = SelectedBox;
        if (selectedBox is null)
        {
            return;
        }

        await RunBusyAsync(async () =>
        {
            var result = await _drawerService.DeleteBoxAsync(selectedBox.Id);

            var boxes = await _drawerService.GetBoxesAsync();
            var presentedBoxes = await LoadBoxPresentationAsync(boxes);
            Boxes.Clear();
            foreach (var (box, visualStyle, isPositionLocked) in presentedBoxes)
            {
                Boxes.Add(new BoxViewModel(
                    box,
                    _drawerService,
                    visualStyle,
                    isPositionLocked));
            }

            await SelectBoxAsync(
                result.BoxRemoved
                    ? Boxes.FirstOrDefault()
                    : Boxes.FirstOrDefault(box => box.Id == result.BoxId) ?? Boxes.FirstOrDefault());

            await _quickPanelViewModel.RefreshBoxAsync(selectedBox.Id);
            StatusText = result.StatusMessage;
            BoxesChanged?.Invoke(this, EventArgs.Empty);
            ItemsChanged?.Invoke(this, new BoxItemsChangedEventArgs(selectedBox.Id));
        });
    }

    private async Task RenameSelectedBoxAsync(string? newName)
    {
        var selectedBox = SelectedBox;
        if (selectedBox is null || newName is null)
        {
            return;
        }

        await RunBusyAsync(async () =>
        {
            await _drawerService.RenameBoxAsync(selectedBox.Id, newName);

            var boxes = await _drawerService.GetBoxesAsync();
            var presentedBoxes = await LoadBoxPresentationAsync(boxes);
            Boxes.Clear();
            foreach (var (box, visualStyle, isPositionLocked) in presentedBoxes)
            {
                Boxes.Add(new BoxViewModel(
                    box,
                    _drawerService,
                    visualStyle,
                    isPositionLocked));
            }

            await SelectBoxAsync(Boxes.FirstOrDefault(b => b.Id == selectedBox.Id) ?? Boxes.FirstOrDefault());

            await _quickPanelViewModel.RefreshBoxAsync(selectedBox.Id);
            StatusText = $"已重命名收纳盒为 {newName.Trim()}";
            BoxesChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    private bool UpdateSelectedBoxCore(BoxViewModel? value)
    {
        if (value is not null) IsWeeklyPlanPage = false;
        if (EqualityComparer<BoxViewModel?>.Default.Equals(_selectedBox, value))
        {
            return false;
        }

        _selectedBox = value;
        OnPropertyChanged(nameof(SelectedBox));
        OnPropertyChanged(nameof(IsSelectedTodoBox));
        OnPropertyChanged(nameof(IsSelectedNoteBox));
        OnPropertyChanged(nameof(IsSelectedProjectBox));
        OnPropertyChanged(nameof(CanImportFiles));
        DeleteSelectedBoxCommand.NotifyCanExecuteChanged();
        RenameSelectedBoxCommand.NotifyCanExecuteChanged();
        ArchiveSelectedProjectCommand.NotifyCanExecuteChanged();
        SetSelectedBoxVisualStyleCommand.NotifyCanExecuteChanged();
        ToggleSelectedBoxVisualStyleCommand.NotifyCanExecuteChanged();
        ToggleSelectedBoxPositionLockCommand.NotifyCanExecuteChanged();
        return true;
    }

    private async Task SelectBoxAsync(BoxViewModel? box)
    {
        UpdateSelectedBoxCore(box);
        await LoadItemsForSelectedBoxAsync(box);
    }

    private void QueueSelectedBoxItemsLoad()
    {
        var selectedBox = SelectedBox;
        var (version, cancellationToken) = BeginItemsLoad();
        _ = LoadItemsForSelectedBoxAsync(selectedBox, version, cancellationToken);
    }

    private async Task LoadItemsForSelectedBoxAsync(BoxViewModel? selectedBox)
    {
        var (version, cancellationToken) = BeginItemsLoad();
        await LoadItemsForSelectedBoxAsync(selectedBox, version, cancellationToken);
    }

    private (int Version, CancellationToken CancellationToken) BeginItemsLoad()
    {
        _itemsLoadCts?.Cancel();
        _itemsLoadCts = new CancellationTokenSource();

        var version = Interlocked.Increment(ref _itemsLoadVersion);
        return (version, _itemsLoadCts.Token);
    }

    private bool IsCurrentItemsLoad(BoxViewModel? selectedBox, int version)
    {
        return version == Volatile.Read(ref _itemsLoadVersion)
            && SelectedBox?.Id == selectedBox?.Id;
    }

    private async Task LoadItemsForSelectedBoxAsync(
        BoxViewModel? selectedBox,
        int version,
        CancellationToken cancellationToken)
    {
        if (selectedBox?.IsTodoBox == true)
        {
            if (IsCurrentItemsLoad(selectedBox, version))
            {
                Items.ReplaceAll([]);
            }

            await TodoBoxDetail.LoadAsync(selectedBox.Id);
            await ProjectManagement.LoadAsync(null, null);
            return;
        }

        if (selectedBox?.IsNoteBox == true)
        {
            if (IsCurrentItemsLoad(selectedBox, version))
            {
                Items.ReplaceAll([]);
            }

            await TodoBoxDetail.LoadAsync(null);
            await ProjectManagement.LoadAsync(null, null);
            return;
        }

        if (selectedBox?.IsProjectBox == true)
        {
            if (IsCurrentItemsLoad(selectedBox, version))
            {
                Items.ReplaceAll([]);
            }

            await TodoBoxDetail.LoadAsync(null);
            await ProjectManagement.LoadAsync(selectedBox.Id, selectedBox.Name);
            return;
        }

        await TodoBoxDetail.LoadAsync(null);
        await ProjectManagement.LoadAsync(null, null);
        if (selectedBox is null)
        {
            if (IsCurrentItemsLoad(null, version))
            {
                Items.ReplaceAll([]);
            }

            return;
        }

        try
        {
            var items = await _drawerService.GetItemsAsync(selectedBox.Id, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            if (!IsCurrentItemsLoad(selectedBox, version))
            {
                return;
            }

            var isPixelated = selectedBox.IsPixelStyle;
            Items.ReplaceAll(items.Select(item =>
                new DrawerItemViewModel(
                    item,
                    selectedBox.Name,
                    isPixelated,
                    GetIconPixelSize(isPixelated),
                    _logger)));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            if (!IsCurrentItemsLoad(selectedBox, version))
            {
                return;
            }

            _logger.Error(exception, "Failed to load drawer items.");
            StatusText = exception.Message;
        }
    }

    private int GetIconPixelSize(bool isPixelated)
    {
        return DpiAwareIconSize.Calculate(
            ItemIconSizeDip,
            ItemIconSizeDip,
            _iconDpiScaleX,
            _iconDpiScaleY,
            isPixelated);
    }

    private static double NormalizeDpiScale(double value)
    {
        return double.IsFinite(value) && value > 0 ? value : 1;
    }

    private async Task OpenItemAsync(DrawerItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        await RunBusyAsync(async () =>
        {
            await _drawerService.OpenItemAsync(item.Id, _launcher);
            StatusText = $"已打开 {item.DisplayName}";
        });
    }

    private async Task DeleteItemAsync(DrawerItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        if ((SelectedBox?.Type is BoxType.Normal or BoxType.Pixel or BoxType.Drawer or BoxType.Mapping or BoxType.Bound)
            && !_confirmItemDeletion(item))
        {
            return;
        }

        await RunBusyAsync(async () =>
        {
            var result = await _drawerService.DeleteItemAsync(item.Id);
            await LoadItemsForSelectedBoxAsync(SelectedBox);
            await _quickPanelViewModel.RefreshBoxAsync(item.Model.BoxId);
            if (result.Recycled)
            {
                await RefreshRecycleBinAsync();
            }

            StatusText = result.StatusMessage;
            ItemsChanged?.Invoke(this, new BoxItemsChangedEventArgs(item.Model.BoxId));
        });
    }

    private async Task ShowArchiveAsync()
    {
        SelectedBox = null;
        IsArchivePage = true;
        IsSettingsPage = false;
        IsAboutPage = false;
        await LoadArchivedTodosAsync();
        await LoadArchivedProjectsAsync();
        LoadArchivedPapers();
    }

    private async Task ArchiveSelectedProjectAsync()
    {
        var selectedBox = SelectedBox;
        if (selectedBox?.IsProjectBox != true)
        {
            return;
        }

        await RunBusyAsync(async () =>
        {
            var snapshot = await _projectService.GetProjectArchiveSnapshotAsync(selectedBox.Id);
            var paperIds = snapshot.LinkedPapers.Select(link => link.PaperId).ToArray();
            var archivedPaperIds = _paperTodoHost?.ArchivePapers(paperIds) ?? [];

            try
            {
                await _projectService.ArchiveProjectAsync(selectedBox.Id);
            }
            catch
            {
                _paperTodoHost?.RestoreArchivedPapers(archivedPaperIds);
                throw;
            }

            await ReloadVisibleBoxesAsync(selectFirstWhenMissing: false);
            await _quickPanelViewModel.LoadAsync();
            IsArchivePage = true;
            IsSettingsPage = false;
            IsAboutPage = false;
            await LoadArchivedTodosAsync();
            await LoadArchivedProjectsAsync();
            LoadArchivedPapers();
            StatusText = $"已归档项目“{selectedBox.Name}”及其关联内容";
            BoxesChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    private async Task RestoreArchivedProjectAsync(ArchivedProjectViewModel? project)
    {
        if (project is null)
        {
            return;
        }

        await RunBusyAsync(async () =>
        {
            var snapshot = await _projectService.RestoreProjectAsync(project.Id);
            try
            {
                _paperTodoHost?.RestoreArchivedPapers(
                    snapshot.LinkedPapers.Select(link => link.PaperId));
            }
            catch
            {
                await _projectService.ArchiveProjectAsync(project.Id);
                throw;
            }

            await ReloadVisibleBoxesAsync(snapshot.ProjectBox.Id);
            await _quickPanelViewModel.LoadAsync();
            await LoadArchivedTodosAsync();
            await LoadArchivedProjectsAsync();
            LoadArchivedPapers();
            StatusText = $"已恢复项目“{project.Name}”及其关联内容";
            BoxesChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    private async Task RestoreArchivedTodoAsync(ArchivedTodoItemViewModel? todo)
    {
        if (todo is null)
        {
            return;
        }

        await RunBusyAsync(async () =>
        {
            await _todoService.RestoreArchivedAsync(todo.Id);
            await LoadArchivedTodosAsync();
            if (SelectedBox?.Id == todo.Model.BoxId)
            {
                await TodoBoxDetail.LoadAsync(todo.Model.BoxId);
            }

            StatusText = $"已将“{todo.Title}”恢复到 {todo.BoxName}";
            ItemsChanged?.Invoke(this, new BoxItemsChangedEventArgs(todo.Model.BoxId));
        });
    }

    private Task RestoreArchivedPaperAsync(DesktopPaperSummary? paper)
    {
        if (paper is null || _paperTodoHost is null)
        {
            return Task.CompletedTask;
        }

        var restoredPaperIds = _paperTodoHost.RestoreArchivedPapers([paper.Id]);
        if (!restoredPaperIds.Contains(paper.Id, StringComparer.Ordinal))
        {
            return Task.CompletedTask;
        }

        _paperTodoHost.ShowPaper(paper.Id);
        LoadArchivedPapers();
        StatusText = $"已恢复桌面便签“{paper.Title}”";
        return Task.CompletedTask;
    }

    private Task DeleteArchivedPaperAsync(DesktopPaperSummary? paper)
    {
        if (paper is null || _paperTodoHost?.DeletePaper(paper.Id) != true)
        {
            return Task.CompletedTask;
        }

        LoadArchivedPapers();
        StatusText = $"已永久删除归档便签“{paper.Title}”";
        return Task.CompletedTask;
    }

    private async Task DeleteArchivedTodoAsync(ArchivedTodoItemViewModel? todo)
    {
        if (todo is null)
        {
            return;
        }

        await RunBusyAsync(async () =>
        {
            await _todoService.DeleteTodoAsync(todo.Id);
            await LoadArchivedTodosAsync();
            StatusText = $"已删除归档事项“{todo.Title}”";
        });
    }

    private async Task LoadArchivedTodosAsync()
    {
        try
        {
            var archivedTodos = await _todoService.GetArchivedTodosAsync();
            var boxNames = Boxes.ToDictionary(box => box.Id, box => box.Name);

            ArchivedTodos.Clear();
            foreach (var todo in archivedTodos)
            {
                var boxName = boxNames.GetValueOrDefault(todo.BoxId, "桌面便签");
                ArchivedTodos.Add(new ArchivedTodoItemViewModel(todo, boxName));
            }
        }
        catch (Exception exception)
        {
            _logger.Error(exception, "Failed to load archived todos.");
            StatusText = exception.Message;
        }
    }

    private async Task LoadArchivedProjectsAsync()
    {
        try
        {
            var archivedProjects = (await _drawerService.GetArchivedBoxesAsync())
                .Where(box => box.Type == BoxType.Project)
                .ToArray();
            var archivedPaperTitles = (_paperTodoHost?.GetArchivedPapers() ?? [])
                .GroupBy(paper => paper.Id, StringComparer.Ordinal)
                .ToDictionary(
                    group => group.Key,
                    group => group.First().Title,
                    StringComparer.Ordinal);
            var projectViewModels = new List<ArchivedProjectViewModel>(archivedProjects.Length);
            var archivedProjectPaperIds = new HashSet<string>(StringComparer.Ordinal);

            foreach (var project in archivedProjects)
            {
                var snapshot = await _projectService.GetProjectArchiveSnapshotAsync(project.Id);
                archivedProjectPaperIds.UnionWith(
                    snapshot.LinkedPapers.Select(link => link.PaperId));
                var linkedBoxNames = snapshot.LinkedBoxes
                    .Select(link => link.LinkedBoxName)
                    .ToArray();
                var linkedPaperTitles = snapshot.LinkedPapers
                    .Select(link => archivedPaperTitles.GetValueOrDefault(link.PaperId, "桌面便签"))
                    .ToArray();
                projectViewModels.Add(
                    new ArchivedProjectViewModel(project, linkedBoxNames, linkedPaperTitles));
            }

            ArchivedProjects.Clear();
            foreach (var project in projectViewModels)
            {
                ArchivedProjects.Add(project);
            }

            _archivedProjectPaperIds = archivedProjectPaperIds;
        }
        catch (Exception exception)
        {
            _archivedProjectPaperIds.Clear();
            _logger.Error(exception, "Failed to load archived projects.");
            StatusText = exception.Message;
        }
    }

    private void LoadArchivedPapers()
    {
        try
        {
            ArchivedPapers.Clear();
            foreach (var paper in (_paperTodoHost?.GetArchivedPapers() ?? [])
                         .Where(paper => !_archivedProjectPaperIds.Contains(paper.Id)))
            {
                ArchivedPapers.Add(paper);
            }
        }
        catch (Exception exception)
        {
            _logger.Error(exception, "Failed to load archived desktop papers.");
            StatusText = exception.Message;
        }
    }

    private async Task ReloadVisibleBoxesAsync(
        Guid? preferredSelectionId = null,
        bool selectFirstWhenMissing = true)
    {
        var boxes = await _drawerService.GetBoxesAsync();
        var presentedBoxes = await LoadBoxPresentationAsync(boxes);

        Boxes.Clear();
        foreach (var (box, visualStyle, isPositionLocked) in presentedBoxes)
        {
            Boxes.Add(new BoxViewModel(
                box,
                _drawerService,
                visualStyle,
                isPositionLocked));
        }

        var preferredSelection = preferredSelectionId is Guid boxId
            ? Boxes.FirstOrDefault(box => box.Id == boxId)
            : null;
        await SelectBoxAsync(preferredSelection ?? (selectFirstWhenMissing ? Boxes.FirstOrDefault() : null));
    }

    private void OnTodoBoxDetailItemsChanged(object? sender, EventArgs e)
    {
        StatusText = TodoBoxDetail.StatusText;
        if (TodoBoxDetail.BoxId is Guid boxId)
        {
            ItemsChanged?.Invoke(this, new BoxItemsChangedEventArgs(boxId));
        }
    }

    private async Task ApplyThemeAsync(AppTheme theme)
    {
        try
        {
            if (theme != AppTheme.Crystal)
            {
                await SetCrystalBoxTransparencyAsync(false);
            }

            AppThemeManager.Apply(theme);
            SetCurrentTheme(theme);
            await _drawerService.SetSettingAsync(ThemeSettingKey, theme.ToString());
            StatusText = $"已切换到 {ThemeLabel} 风格";
        }
        catch (Exception exception)
        {
            _logger.Error(exception, "Failed to apply theme.");
            StatusText = exception.Message;
        }
    }

    private async Task ApplyCrystalThemeAsync()
    {
        if (CurrentTheme == AppTheme.Crystal)
        {
            var useTransparentBoxes = !IsTransparentCrystalBoxes;
            await SetCrystalBoxTransparencyAsync(useTransparentBoxes);
            StatusText = useTransparentBoxes
                ? "桌面收纳盒已切换为透明水晶"
                : "桌面收纳盒已切换为清晰水晶";
            return;
        }

        await SetCrystalBoxTransparencyAsync(false);
        await ApplyThemeAsync(AppTheme.Crystal);
    }

    private async Task SetCrystalBoxTransparencyAsync(bool enabled)
    {
        IsTransparentCrystalBoxes = enabled;
        AppThemeManager.SetCrystalBoxTransparency(enabled);
        await _drawerService.SetSettingAsync(
            CrystalBoxTransparencySettingKey,
            enabled.ToString());
    }

    private void SetCurrentTheme(AppTheme theme)
    {
        CurrentTheme = theme;
        UpdateThemeLabel();
    }

    private void UpdateThemeLabel()
    {
        ThemeLabel = CurrentTheme switch
        {
            AppTheme.Glass => "暗黑曜石",
            AppTheme.Crystal when IsTransparentCrystalBoxes => "全透水晶 · 透明盒",
            AppTheme.Crystal => "全透水晶",
            _ => "清透雅致"
        };
    }

    private async Task RunBusyAsync(Func<Task> action)
    {
        if (IsBusy)
        {
            return;
        }

        try
        {
            IsBusy = true;
            await action();
        }
        catch (Exception exception)
        {
            _logger.Error(exception, "Operation failed.");
            StatusText = exception.Message;
        }
        finally
        {
            IsBusy = false;
            FlushPendingDesktopReload();
        }
    }

    private async Task ToggleLaunchOnStartupAsync()
    {
        try
        {
            var newState = !LaunchOnStartup;
            WriteStartupRegistry(newState);
            LaunchOnStartup = newState;
            StatusText = newState ? "已开启开机自启动" : "已关闭开机自启动";
        }
        catch (Exception exception)
        {
            _logger.Error(exception, "Failed to toggle startup registry key.");
            StatusText = exception.Message;
        }
    }

    private async Task ToggleFileDialogAccessAsync()
    {
        if (_fileDialogAccessSettings is null)
        {
            return;
        }

        try
        {
            var settings = await _fileDialogAccessSettings.LoadAsync();
            settings = settings with { IsEnabled = !settings.IsEnabled };
            await _fileDialogAccessSettings.SaveAsync(settings);
            StatusText = settings.IsEnabled
                ? "已开启文件对话框访问窗"
                : "已关闭文件对话框访问窗";
        }
        catch (Exception exception)
        {
            _logger.Error(exception, "Failed to toggle file dialog access window.");
            StatusText = "无法更新文件对话框访问窗设置";
        }
    }

    private async Task ClearFileDialogAccessBlacklistAsync()
    {
        if (_fileDialogAccessSettings is null)
        {
            return;
        }

        try
        {
            var settings = await _fileDialogAccessSettings.LoadAsync();
            await _fileDialogAccessSettings.SaveAsync(
                settings with { BlacklistedApplications = [] });
            StatusText = "已清空文件对话框访问窗应用黑名单";
        }
        catch (Exception exception)
        {
            _logger.Error(exception, "Failed to clear file dialog access blacklist.");
            StatusText = "无法清空应用黑名单";
        }
    }

    private async Task ToggleSystemMonitorAsync()
    {
        try
        {
            var current = await _systemMonitorWidgetStateStore.LoadAsync();
            var updated = current with { IsVisible = !current.IsVisible };
            await _systemMonitorWidgetStateStore.SaveAsync(updated);
            SystemMonitorVisibilityRequested?.Invoke(this, updated.IsVisible);
            StatusText = updated.IsVisible
                ? "已开启系统监控挂件"
                : "已关闭系统监控挂件";
        }
        catch (Exception exception)
        {
            _logger.Error(exception, "Failed to toggle system monitor widget.");
            StatusText = "无法更新系统监控挂件状态";
        }
    }

    private async Task SelectSystemMonitorSkinAsync(SystemMonitorSkin skin)
    {
        try
        {
            var current = await _systemMonitorWidgetStateStore.LoadAsync();
            if (current.Skin == skin)
            {
                SystemMonitorSkin = skin;
                return;
            }

            var updated = current with { Skin = skin };
            await _systemMonitorWidgetStateStore.SaveAsync(updated);
            StatusText = $"监控挂件皮肤已切换为{SystemMonitorWidgetViewModel.GetSkinDisplayName(skin)}";
        }
        catch (Exception exception)
        {
            _logger.Error(exception, "Failed to switch system monitor widget skin.");
            StatusText = "无法切换系统监控挂件皮肤";
        }
    }

    private async Task ToggleDesktopIconsAsync()
    {
        try
        {
            var hidden = !AreDesktopIconsHidden;
            await DesktopIconVisibility.SetHiddenAsync(hidden);
            AreDesktopIconsHidden = hidden;
            StatusText = hidden ? "已隐藏 Windows 桌面图标" : "已显示 Windows 桌面图标";
        }
        catch (Exception exception)
        {
            _logger.Error(exception, "Failed to toggle Windows desktop icons.");
            StatusText = exception.Message;
        }
    }

    private static bool ReadStartupRegistry()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Run", writable: false);
            var value = key?.GetValue(StartupRegistryKeyName) as string;
            return !string.IsNullOrEmpty(value);
        }
        catch
        {
            return false;
        }
    }

    private static void WriteStartupRegistry(bool enable)
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);

        if (key is null)
        {
            return;
        }

        if (enable)
        {
            var exePath = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exePath))
            {
                key.SetValue(StartupRegistryKeyName, $"\"{exePath}\" --silent");
            }
        }
        else
        {
            key.DeleteValue(StartupRegistryKeyName, throwOnMissingValue: false);
        }
    }

    private async Task RestoreCrystalBoxTransparencyAsync()
    {
        var savedValue = await _drawerService.GetSettingAsync(CrystalBoxTransparencySettingKey);
        var enabled = CurrentTheme == AppTheme.Crystal
            && bool.TryParse(savedValue, out var savedEnabled)
            && savedEnabled;
        IsTransparentCrystalBoxes = enabled;
        AppThemeManager.SetCrystalBoxTransparency(enabled);
    }

    public async Task CheckForUpdateSilentlyAsync()
    {
        if (IsCheckingUpdate || IsDownloadingUpdate)
        {
            return;
        }

        try
        {
            var result = await _updateService.CheckForUpdateAsync(GetCurrentVersion());
            if (!result.HasUpdate || !string.IsNullOrWhiteSpace(result.ErrorMessage))
            {
                return;
            }

            var versionText = FormatVersion(result.LatestVersion);
            _availableUpdate = result;
            _pendingUpdateSha256 = result.ExpectedSha256;
            AvailableUpdateVersionText = versionText;
            HasAvailableUpdate = true;
            UpdateStatusText = $"发现新版本 {versionText}";
        }
        catch (Exception exception)
        {
            _logger.Info($"Silent update check failed: {exception.Message}");
        }
    }

    private async Task CheckForUpdateAsync()
    {
        if (IsCheckingUpdate || IsDownloadingUpdate)
        {
            return;
        }

        UpdateCheckResult? foundUpdate = null;
        try
        {
            IsCheckingUpdate = true;
            UpdateStatusText = "正在检查更新...";

            var currentVersion = GetCurrentVersion();
            var result = await _updateService.CheckForUpdateAsync(currentVersion);

            if (!string.IsNullOrWhiteSpace(result.ErrorMessage))
            {
                UpdateStatusText = result.ErrorMessage;
                StatusText = result.ErrorMessage;
                return;
            }

            if (!result.HasUpdate)
            {
                _availableUpdate = null;
                HasAvailableUpdate = false;
                AvailableUpdateVersionText = string.Empty;
                UpdateStatusText = $"已是最新版本 v{currentVersion.Major}.{currentVersion.Minor}.{currentVersion.Build}";
                StatusText = UpdateStatusText;
                return;
            }

            var versionText = FormatVersion(result.LatestVersion);
            _availableUpdate = result;
            HasAvailableUpdate = true;
            AvailableUpdateVersionText = versionText;
            UpdateStatusText = $"发现新版本 {versionText}";
            StatusText = UpdateStatusText;
            _pendingUpdateSha256 = result.ExpectedSha256;
            foundUpdate = result;
        }
        catch (Exception exception)
        {
            _logger.Error(exception, "Update check failed.");
            UpdateStatusText = "检查更新失败";
            StatusText = UpdateStatusText;
        }
        finally
        {
            IsCheckingUpdate = false;
        }

        if (foundUpdate is not null)
        {
            UpdateRequested?.Invoke(this, foundUpdate);
        }
    }

    public async Task ExecuteUpdateAsync(UpdateCheckResult result)
    {
        if (IsDownloadingUpdate)
        {
            return;
        }

        if (!result.CanSelfUpdate)
        {
            UpdateStatusText = "当前版本不支持自动更新，请前往发布页面下载";
            StatusText = UpdateStatusText;
            OpenReleasePage(result.ReleasePageUrl);
            return;
        }

        var appExecutablePath = Environment.ProcessPath;
        var appDirectory = string.IsNullOrWhiteSpace(appExecutablePath)
            ? null
            : Path.GetDirectoryName(Path.GetFullPath(appExecutablePath));
        if (string.IsNullOrWhiteSpace(appDirectory) || !UpdateService.CanWriteToDirectory(appDirectory))
        {
            UpdateStatusText = "安装目录不可写，请前往发布页面手动下载更新";
            StatusText = UpdateStatusText;
            OpenReleasePage(result.ReleasePageUrl);
            return;
        }

        await ExecuteUpdateCoreAsync(result.DownloadUrl, result.ExpectedSha256 ?? _pendingUpdateSha256);
    }

    public Task ExecuteUpdateAsync(string downloadUrl)
    {
        return ExecuteUpdateCoreAsync(downloadUrl, _pendingUpdateSha256);
    }

    private async Task ExecuteUpdateCoreAsync(string downloadUrl, string? expectedSha256)
    {
        if (IsDownloadingUpdate)
        {
            return;
        }

        var cts = new CancellationTokenSource();
        _updateDownloadCts = cts;
        try
        {
            IsDownloadingUpdate = true;
            UpdateDownloadProgress = 0;
            UpdateStatusText = "正在下载更新...";

            var progress = new Progress<int>(percent =>
            {
                UpdateDownloadProgress = percent;
                UpdateStatusText = $"正在下载更新... {percent}%";
            });

            var success = await _updateService.DownloadAndApplyUpdateAsync(
                downloadUrl,
                progress,
                expectedSha256,
                cts.Token);

            if (success)
            {
                UpdateDownloadProgress = 100;
                UpdateStatusText = "更新下载完成，正在重启...";
                StatusText = UpdateStatusText;
                UpdateConfirmed?.Invoke(this, EventArgs.Empty);
            }
            else if (cts.IsCancellationRequested)
            {
                UpdateStatusText = "已取消更新";
                StatusText = UpdateStatusText;
            }
            else
            {
                UpdateStatusText = "下载更新失败";
                StatusText = UpdateStatusText;
            }
        }
        catch (OperationCanceledException)
        {
            UpdateStatusText = "已取消更新";
            StatusText = UpdateStatusText;
        }
        catch (Exception exception)
        {
            _logger.Error(exception, "Update download failed.");
            UpdateStatusText = "下载更新失败";
            StatusText = UpdateStatusText;
        }
        finally
        {
            IsDownloadingUpdate = false;
            if (ReferenceEquals(_updateDownloadCts, cts))
            {
                _updateDownloadCts = null;
            }
            cts.Dispose();
        }
    }

    private async Task InstallAvailableUpdateAsync()
    {
        var available = _availableUpdate;
        if (available is null || IsDownloadingUpdate)
        {
            return;
        }

        await ExecuteUpdateAsync(available);
    }

    private void CancelUpdateDownload()
    {
        try
        {
            _updateDownloadCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void OpenReleasePage(string? releaseUrl)
    {
        var url = string.IsNullOrWhiteSpace(releaseUrl)
            ? "https://github.com/Robotwizardt/PODO/releases/latest"
            : releaseUrl;
        try
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
                || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception exception)
        {
            _logger.Error(exception, "Failed to open release page.");
        }
    }

    private static string FormatVersion(Version version)
    {
        return $"v{version.Major}.{version.Minor}.{version.Build}";
    }

    public event EventHandler<UpdateCheckResult>? UpdateRequested;
    public event EventHandler? UpdateConfirmed;

    private static Version GetCurrentVersion()
    {
        var assembly = System.Reflection.Assembly.GetExecutingAssembly();
        var version = assembly.GetName().Version;
        return version ?? new Version(1, 0, 0);
    }
}
