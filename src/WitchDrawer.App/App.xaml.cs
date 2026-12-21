using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using WitchDrawer.App.FileDialogAccess;
using WitchDrawer.App.Infrastructure;
using WitchDrawer.App.ViewModels;
using WitchDrawer.App.Views;
using WitchDrawer.Core;
using WitchDrawer.Core.Logging;
using WitchDrawer.Core.Services;
using WitchDrawer.Core.Storage;
using WitchDrawer.Native.Files;
using WitchDrawer.Native.Shell;
using WitchDrawer.Native.Windows;

namespace WitchDrawer.App;

public partial class App : Application
{
    internal readonly record struct TrayMenuItem(uint CommandId, string Label);

    private const string SingleInstanceMutexName = @"Local\PODO.SingleInstance";
    private const string SingleInstancePipeName = "PODO.SingleInstance";
    private const string ActivateInstanceCommand = "activate";
    private const string ThemeSettingKey = "Theme";

    private Mutex? _singleInstanceMutex;
    private CancellationTokenSource? _singleInstancePipeCts;
    private TaskbarIcon? _taskbarIcon;
    private MainWindow? _mainWindow;
    private DesktopBoxManager? _desktopBoxManager;
    private PaperTodoHost? _paperTodoHost;
    private FileDialogAccessHost? _fileDialogAccessHost;
    private IAppLogger? _logger;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        if (ProcessElevation.RequiresUnelevatedRelaunch())
        {
            var executablePath = Environment.ProcessPath;
            var nativeErrorCode = 0;
            if (!string.IsNullOrWhiteSpace(executablePath)
                && ProcessElevation.TryRelaunchCurrentProcessUnelevated(
                    executablePath,
                    e.Args,
                    AppContext.BaseDirectory,
                    out nativeErrorCode))
            {
                Shutdown(0);
                return;
            }

            AppDialog.Show(
                $"PODO 当前以管理员身份运行，Windows 会阻止桌面文件拖入盒子。\n\n"
                + $"自动切换到普通权限失败（错误码 {nativeErrorCode}）。请退出后直接双击启动，不要选择“以管理员身份运行”。",
                "PODO 无法接收桌面拖放",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            Shutdown(-1);
            return;
        }

        var silentStart = StartupLaunchPolicy.IsSilent(e.Args);

        _singleInstanceMutex = new Mutex(true, SingleInstanceMutexName, out var isFirstInstance);
        if (!isFirstInstance)
        {
            if (StartupLaunchPolicy.ShouldActivateExistingInstance(e.Args))
            {
                await SignalExistingInstanceAsync();
            }

            Shutdown(0);
            return;
        }

        try
        {
            // ForCurrentUser 会创建目录并校验可写性（SQLite WAL 需要同目录旁路文件）。
            var paths = AppPaths.ForCurrentUser();

            var logger = new FileAppLogger(paths.LogsDirectory);
            _logger = logger;
            RegisterGlobalExceptionHandlers(logger);
            var shortcutMigration = await Task.Run(() =>
                StartupShortcutMigration.EnsureSilentArguments(
                    Environment.ProcessPath,
                    StartupLaunchPolicy.SilentArgument));
            if (shortcutMigration.UpdatedCount > 0)
            {
                logger.Info(
                    $"Added silent startup arguments to {shortcutMigration.UpdatedCount} legacy shortcut(s).");
            }

            foreach (var exception in shortcutMigration.Errors)
            {
                logger.Error(exception, "Failed to update a legacy startup shortcut.");
            }

            var repository = new DrawerRepository(paths.DatabasePath);
            var recycleBinService = new RecycleBinService(paths, repository);
            var drawerService = new DrawerService(paths, repository, recycleBinService);
            var launcher = new ShellFileLauncher();
            var todoService = new TodoService(repository);
            var updateService = new UpdateService(logger);
            await updateService.CleanupLegacyUpdaterArtifactsAsync();
            var quickPanelHotKeySettings = new QuickPanelHotKeySettingsStore(drawerService);
            var fileDialogAccessSettings = new FileDialogAccessSettingsStore(drawerService);
            var boxVisualStyleStore = new BoxVisualStyleStore(drawerService, logger);
            var boxPositionLockStateStore =
                new BoxPositionLockStateStore(drawerService, logger);
            var storageLocationStore = StorageLocationStore.ForCurrentUser();
            var dataStorageMigrationService =
                new DataStorageMigrationService(paths, repository, storageLocationStore);

            logger.Info("Data directory: " + paths.RootDirectory);
            logger.Info("Database path: " + paths.DatabasePath);

            var quickPanelHotKey = await InitializeDataAndLoadQuickPanelHotKeyAsync(
                drawerService,
                quickPanelHotKeySettings);
            AppThemeManager.Apply(await LoadSavedThemeAsync(drawerService));

            // 回收站过期清理不阻塞启动：放后台跑，失败只记日志。
            _ = Task.Run(async () =>
            {
                try
                {
                    var purged = await recycleBinService.PurgeExpiredAsync();
                    if (purged > 0)
                    {
                        logger.Info($"Recycle bin purged {purged} expired entry(ies).");
                    }
                }
                catch (Exception exception)
                {
                    logger.Error(exception, "Recycle bin purge failed during startup.");
                }
            });

            var paperTodoHost = new PaperTodoHost(
                Path.Combine(paths.RootDirectory, "PaperTodo"),
                logger);
            await paperTodoHost.InitializeAsync(drawerService, todoService);
            _paperTodoHost = paperTodoHost;

            var quickPanelViewModel = new QuickPanelViewModel(
                drawerService,
                launcher,
                logger,
                boxVisualStyleStore);
            var quickPanel = new QuickPanelWindow(quickPanelViewModel);
            var mainViewModel = new MainViewModel(
                drawerService,
                todoService,
                launcher,
                logger,
                quickPanelViewModel,
                updateService,
                boxVisualStyleStore,
                boxPositionLockStateStore,
                paths,
                dataStorageMigrationService,
                paperTodoHost: paperTodoHost,
                fileDialogAccessSettings: fileDialogAccessSettings,
                confirmItemDeletion: ConfirmItemDeletion);
            _desktopBoxManager = new DesktopBoxManager(
                drawerService,
                todoService,
                launcher,
                logger,
                boxVisualStyleStore,
                boxPositionLockStateStore,
                paperTodoHost: paperTodoHost,
                confirmItemDeletion: ConfirmItemDeletion);
            _mainWindow = new MainWindow(
                mainViewModel,
                quickPanel,
                logger,
                quickPanelHotKeySettings,
                quickPanelHotKey,
                paperTodoHost);
            await _mainWindow.InitializeWeeklyPlanAsync();
            _fileDialogAccessHost = new FileDialogAccessHost(
                drawerService,
                logger,
                fileDialogAccessSettings);
            await _fileDialogAccessHost.InitializeAsync();
            StartSingleInstanceServer(logger);

            // 这些事件处理器是 async void：刷新期间的异常（如 SQLite 写入失败）会直接逃出
            // 成为进程级未处理异常，必须就地捕获记录。
            // 启动阶段由下方显式串行刷新一次桌面收纳盒，避免 LoadAsync() 触发 BoxesChanged
            // 与启动尾部 RefreshAsync() 并发抢跑导致收纳盒反复闪烁。
            var isStartupInitializing = true;
            mainViewModel.BoxesChanged += async (_, _) =>
            {
                if (isStartupInitializing)
                {
                    return;
                }

                await GuardRefreshAsync(
                    () => _desktopBoxManager.RefreshAsync(),
                    "RefreshAsync",
                    logger);
                await GuardRefreshAsync(
                    () => _fileDialogAccessHost.RefreshAsync(),
                    "FileDialogAccessRefreshAsync",
                    logger);
            };
            mainViewModel.ItemsChanged += async (_, eventArgs) =>
                await GuardRefreshAsync(() => _desktopBoxManager.RefreshItemsAsync(eventArgs.BoxId), "RefreshItemsAsync", logger);
            mainViewModel.ProjectManagement.ProjectChanged += async (_, boxId) =>
                await GuardRefreshAsync(() => _desktopBoxManager.RefreshItemsAsync(boxId), "RefreshProjectBoxAsync", logger);
            _desktopBoxManager.ItemsChanged += async (_, eventArgs) =>
                await GuardRefreshAsync(
                    () => mainViewModel.ReloadItemsFromDesktopAsync(eventArgs.BoxId),
                    "ReloadItemsFromDesktopAsync",
                    logger);
            _mainWindow.ReopenBoxRequested += async (_, boxId) => await _desktopBoxManager.ShowAsync(boxId);
            _mainWindow.DesktopShellRestarted += async (_, _) =>
            {
                await _desktopBoxManager.RecoverDesktopHostsAsync();
                _mainWindow.RecoverSystemMonitorWidgetHost();
            };
            _mainWindow.Closed += async (_, _) =>
            {
                if (_isPerformingShutdown)
                {
                    return;
                }

                try
                {
                    if (_desktopBoxManager is not null)
                    {
                        await _desktopBoxManager.CloseAllAsync();
                    }
                }
                catch (Exception exception)
                {
                    logger.Error(exception, "Failed to close desktop boxes when main window closed.");
                }
            };

            mainViewModel.UpdateRequested += async (_, result) =>
            {
                try
                {
                    var owner = _mainWindow is { IsLoaded: true, IsVisible: true } ? _mainWindow : null;
                    var versionText = $"v{result.LatestVersion.Major}.{result.LatestVersion.Minor}.{result.LatestVersion.Build}";
                    if (result.CanSelfUpdate)
                    {
                        var notes = string.IsNullOrWhiteSpace(result.ReleaseNotes)
                            ? string.Empty
                            : $"\n\n更新说明：\n{result.ReleaseNotes.Trim()}";
                        if (AppDialog.Show(
                            owner,
                            $"发现新版本 {versionText}{notes}\n\n是否立即下载更新？\n更新将自动下载并重启应用。",
                            "发现新版本",
                            System.Windows.MessageBoxButton.OKCancel,
                            System.Windows.MessageBoxImage.Question))
                        {
                            await mainViewModel.ExecuteUpdateAsync(result);
                        }
                    }
                    else
                    {
                        var releaseUrl = string.IsNullOrWhiteSpace(result.ReleasePageUrl)
                            ? "https://github.com/Robotwizardt/PODO/releases/latest"
                            : result.ReleasePageUrl;
                        if (AppDialog.Show(
                            owner,
                            $"发现新版本 {versionText}\n\n当前更新包不支持自动更新，请前往 GitHub Release 页面下载。",
                            "发现新版本",
                            System.Windows.MessageBoxButton.OKCancel,
                            System.Windows.MessageBoxImage.Information))
                        {
                            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(releaseUrl)
                            {
                                UseShellExecute = true
                            });
                        }
                    }
                }
                catch (Exception exception)
                {
                    logger.Error(exception, "Failed to handle update request.");
                }
            };

            mainViewModel.UpdateConfirmed += (_, _) =>
            {
                PerformShutdown();
            };

            InitializeTaskbarIcon(paths, logger);

            MainWindow = _mainWindow;
            if (silentStart)
            {
                _mainWindow.MinimizeToTray();
            }
            else
            {
                _mainWindow.Show();
            }
            await mainViewModel.LoadAsync();
            isStartupInitializing = false;
            await quickPanelViewModel.LoadAsync();
            await _desktopBoxManager.RefreshAsync();
            await _fileDialogAccessHost.RefreshAsync();
            await _mainWindow.InitializeSystemMonitorWidgetAsync();
            _ = CheckForUpdateAfterStartupAsync(
                mainViewModel,
                logger,
                _singleInstancePipeCts?.Token ?? CancellationToken.None);
        }
        catch (Exception exception)
        {
            _fileDialogAccessHost?.Dispose();
            _fileDialogAccessHost = null;
            _paperTodoHost?.Dispose();
            _paperTodoHost = null;
            var sb = new System.Text.StringBuilder();
            var ex = exception;
            while (ex != null)
            {
                sb.AppendLine(ex.GetType().Name + ": " + ex.Message);
                sb.AppendLine(ex.StackTrace);
                sb.AppendLine("---");
                ex = ex.InnerException;
            }
            AppDialog.Show(
                sb.ToString(),
                "PODO 启动失败",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(-1);
        }
    }

    internal static async Task<QuickPanelHotKey> InitializeDataAndLoadQuickPanelHotKeyAsync(
        DrawerService drawerService,
        QuickPanelHotKeySettingsStore quickPanelHotKeySettings,
        CancellationToken cancellationToken = default)
    {
        await drawerService.InitializeAsync(cancellationToken);
        return await quickPanelHotKeySettings.LoadAsync(cancellationToken);
    }

    private static async Task<AppTheme> LoadSavedThemeAsync(DrawerService drawerService)
    {
        var savedTheme = await drawerService.GetSettingAsync(ThemeSettingKey);
        return Enum.TryParse<AppTheme>(savedTheme, ignoreCase: true, out var theme)
            ? theme
            : AppTheme.Glass;
    }

    private static async Task GuardRefreshAsync(Func<Task> refresh, string operationName, IAppLogger logger)
    {
        try
        {
            await refresh();
        }
        catch (Exception exception)
        {
            logger.Error(exception, $"Desktop box refresh failed during {operationName}.");
        }
    }

    private async Task CheckForUpdateAfterStartupAsync(
        MainViewModel mainViewModel,
        IAppLogger logger,
        CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(8), cancellationToken);
            if (_isPerformingShutdown || cancellationToken.IsCancellationRequested)
            {
                return;
            }

            await mainViewModel.CheckForUpdateSilentlyAsync();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            logger.Error(exception, "Silent update check failed after startup.");
        }
    }

    private void RegisterGlobalExceptionHandlers(IAppLogger logger)
    {
        DispatcherUnhandledException += (_, args) =>
        {
            logger.Error(args.Exception, "Unhandled dispatcher exception.");
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception exception)
            {
                logger.Error(exception, "Unhandled AppDomain exception.");
            }
            else
            {
                logger.Error(new InvalidOperationException("Unknown unhandled exception object."),
                    "Unhandled AppDomain exception: " + args.ExceptionObject);
            }
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            logger.Error(args.Exception, "Unobserved task exception.");
            args.SetObserved();
        };
    }

    private void StartSingleInstanceServer(IAppLogger logger)
    {
        _singleInstancePipeCts = new CancellationTokenSource();
        var cancellationToken = _singleInstancePipeCts.Token;

        _ = Task.Run(async () =>
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(
                        SingleInstancePipeName,
                        PipeDirection.In,
                        maxNumberOfServerInstances: 1,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous);

                    await server.WaitForConnectionAsync(cancellationToken);
                    using var reader = new StreamReader(server, Encoding.UTF8);
                    var command = await reader.ReadLineAsync(cancellationToken);
                    if (string.Equals(command, ActivateInstanceCommand, StringComparison.OrdinalIgnoreCase))
                    {
                        await Dispatcher.InvokeAsync(ActivateExistingMainWindow);
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception exception)
                {
                    logger.Error(exception, "Single-instance pipe server failed.");
                    await Task.Delay(250, cancellationToken);
                }
            }
        }, cancellationToken);
    }

    private static async Task SignalExistingInstanceAsync()
    {
        for (var attempt = 0; attempt < 6; attempt++)
        {
            try
            {
                await using var client = new NamedPipeClientStream(
                    ".",
                    SingleInstancePipeName,
                    PipeDirection.Out,
                    PipeOptions.Asynchronous);

                using var timeoutCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(350));
                await client.ConnectAsync(timeoutCts.Token);
                await using var writer = new StreamWriter(client, Encoding.UTF8) { AutoFlush = true };
                await writer.WriteLineAsync(ActivateInstanceCommand);
                return;
            }
            catch
            {
                await Task.Delay(120);
            }
        }
    }

    private void ActivateExistingMainWindow()
    {
        _mainWindow?.RestoreFromTray();
    }

    private void InitializeTaskbarIcon(AppPaths paths, IAppLogger logger)
    {
        var iconPath = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");

        if (!File.Exists(iconPath))
        {
            iconPath = System.IO.Path.Combine(AppContext.BaseDirectory, "app.ico");
        }

        if (!File.Exists(iconPath))
        {
            iconPath = ExtractEmbeddedIcon();
        }

        _taskbarIcon = new TaskbarIcon(nint.Zero, iconPath, "PODO");

        _taskbarIcon.LeftClick += (_, _) =>
        {
            if (_mainWindow is null)
            {
                return;
            }

            if (_mainWindow.IsVisible)
            {
                _mainWindow.MinimizeToTray();
            }
            else
            {
                _mainWindow.RestoreFromTray();
            }
        };

        _taskbarIcon.RightClick += (_, _) =>
        {
            if (_mainWindow is null)
            {
                return;
            }

            var menu = CreatePopupMenu();
            foreach (var item in CreateTrayMenuItems(_mainWindow.IsVisible))
            {
                AppendMenuW(menu, 0, item.CommandId, item.Label);
            }

            var pt = GetCursorPosition();
            _taskbarIcon.ShowContextMenu(menu, pt.X, pt.Y);
            DestroyMenu(menu);
        };

        _taskbarIcon.MenuCommand += async (_, e) =>
        {
            switch (e.CommandId)
            {
                case 1:
                    if (_mainWindow is null)
                    {
                        return;
                    }

                    if (_mainWindow.IsVisible)
                    {
                        _mainWindow.MinimizeToTray();
                    }
                    else
                    {
                        _mainWindow.RestoreFromTray();
                    }
                    break;
                case 2:
                    if (_desktopBoxManager is not null)
                    {
                        await GuardRefreshAsync(
                            () => _desktopBoxManager.ShowAllAsync(),
                            "ShowAllAsync",
                            logger);
                    }
                    _paperTodoHost?.ShowAllPapers();
                    break;
                case 3:
                    _mainWindow?.OpenCreateBoxMenu();
                    break;
                case 4:
                    _mainWindow?.OpenDesktopPaperManager();
                    break;
                case 5:
                    _paperTodoHost?.OpenSettingsWindow();
                    break;
                case 6:
                    PerformShutdown();
                    break;
            }
        };

        _taskbarIcon.Show();
    }

    private static bool ConfirmItemDeletion(DrawerItemViewModel item)
    {
        var kind = item.Model.ItemKind == WitchDrawer.Core.Models.ItemKind.Directory
            ? "文件夹"
            : "文件";

        // PODO 自己托管的文件（普通盒、像素盒、抽屉盒、目标收纳盒）会先进回收站保留 30 天；
        // 映射盒条目没有 StoredPath，只是指向用户自己文件的链接，删除不会动磁盘。
        // 删除确认只在这五种盒子里触发（见两个 ViewModel 的 Type 判断）：
        // 便签盒/待办盒/项目盒不接受文件拖入，条目行本来就没有文件，删行不会丢数据，因此不弹框。
        var isAppManagedFile = !string.IsNullOrWhiteSpace(item.Model.StoredPath);
        var result = AppDialog.Show(
            $"确定要删除{kind}“{item.DisplayName}”吗？\n\n"
            + (isAppManagedFile
                ? "这会移除收纳盒里的文件。文件会先移入回收站并保留 30 天，期间可以在主窗口的回收站里还原。"
                : "PODO 里只保存了它的链接，删除只会移除链接，磁盘上的原文件保持不动。"),
            isAppManagedFile ? "确认删除" : "确认移除链接",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        return result;
    }

    internal static IReadOnlyList<TrayMenuItem> CreateTrayMenuItems(bool isMainWindowVisible)
    {
        return
        [
            new TrayMenuItem(1, isMainWindowVisible ? "隐藏主窗口" : "显示主窗口"),
            new TrayMenuItem(2, "显示全部桌面内容"),
            new TrayMenuItem(3, "新建收纳盒"),
            new TrayMenuItem(4, "管理桌面便签"),
            new TrayMenuItem(5, "桌面便签设置"),
            new TrayMenuItem(6, "退出 PODO")
        ];
    }

    private bool _isPerformingShutdown;

    private async void PerformShutdown()
    {
        if (_isPerformingShutdown) return;
        _isPerformingShutdown = true;
        try { if (_mainWindow is not null) await _mainWindow.FlushWeeklyPlanAsync(); }
        catch (Exception ex)
        {
            _logger?.Error(ex, "Failed to flush weekly plan before shutdown.");
            AppDialog.Show("周计划尚未保存，暂未退出：" + ex.Message, "PODO");
            _isPerformingShutdown = false;
            return;
        }
        try { if (_mainWindow is not null) await _mainWindow.FlushSystemMonitorWidgetAsync(); }
        catch (Exception ex) { _logger?.Error(ex, "Failed to flush system monitor widget before shutdown."); }
        _fileDialogAccessHost?.Dispose();
        _fileDialogAccessHost = null;
        _taskbarIcon?.Dispose();
        _taskbarIcon = null;
        _paperTodoHost?.Dispose();
        _paperTodoHost = null;
        try
        {
            if (_desktopBoxManager is not null)
            {
                await _desktopBoxManager.CloseAllAsync().WaitAsync(TimeSpan.FromSeconds(5));
            }
        }
        catch (Exception ex)
        {
            _logger?.Error(ex, "Failed to close desktop boxes cleanly before shutdown.");
        }

        if (_mainWindow is not null)
        {
            _mainWindow.ForceClose();
        }

        Shutdown(0);
    }

    /// <summary>
    /// 数据目录迁移后的重启：先布置一个分离的"等待当前进程退出再启动"的辅助进程，
    /// 再走完整关闭流程。直接启动新进程会被单实例检测吸收（新实例信号旧实例后自行退出），
    /// 导致重启落空；绕过 PerformShutdown 又可能丢掉位置保存等收尾工作。
    /// </summary>
    internal void RestartApplication()
    {
        try
        {
            var processPath = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(processPath))
            {
                var arguments =
                    "-NoProfile -WindowStyle Hidden -Command \""
                    + $"while (Get-Process -Id {Environment.ProcessId} -ErrorAction SilentlyContinue) "
                    + "{ Start-Sleep -Milliseconds 300 }; "
                    + $"Start-Process -FilePath '{processPath}' -WorkingDirectory '{AppContext.BaseDirectory}'\"";
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = arguments,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden
                });
            }
        }
        catch (Exception exception)
        {
            // 重启安排失败不阻塞关闭：用户可手动启动。
            _logger?.Error(exception, "Failed to schedule application restart after migration.");
        }

        PerformShutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _singleInstancePipeCts?.Cancel();
        _singleInstancePipeCts?.Dispose();
        _taskbarIcon?.Dispose();
        _fileDialogAccessHost?.Dispose();
        _fileDialogAccessHost = null;
        _paperTodoHost?.Dispose();
        _paperTodoHost = null;
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint CreatePopupMenu();

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern bool AppendMenuW(nint hMenu, uint uFlags, uint uIDNewItem, string lpNewItem);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool DestroyMenu(nint hMenu);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct POINT(int x, int y)
    {
        public int X = x;
        public int Y = y;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    private static POINT GetCursorPosition()
    {
        GetCursorPos(out var pt);
        return pt;
    }

    private static string ExtractEmbeddedIcon()
    {
        var tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "PODO");
        Directory.CreateDirectory(tempDir);
        var tempPath = System.IO.Path.Combine(tempDir, "app.ico");

        if (File.Exists(tempPath))
        {
            return tempPath;
        }

        var uri = new Uri("pack://application:,,,/Assets/app.ico");
        var resourceInfo = Application.GetResourceStream(uri);

        if (resourceInfo is not null)
        {
            using var stream = resourceInfo.Stream;
            using var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write);
            stream.CopyTo(fs);
        }

        return tempPath;
    }
}
