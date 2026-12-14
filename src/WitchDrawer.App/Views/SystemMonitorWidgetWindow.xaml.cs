using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using WitchDrawer.App.Infrastructure;
using WitchDrawer.App.ViewModels;
using WitchDrawer.Core.Logging;
using WitchDrawer.Native.Windows;

namespace WitchDrawer.App.Views;

public partial class SystemMonitorWidgetWindow : Window
{
    private readonly SystemMonitorWidgetStateStore _stateStore;
    private readonly IAppLogger _logger;
    private readonly DispatcherTimer _saveTimer;
    private HwndSource? _source;
    private DesktopToolWindow? _nativeWindow;
    private bool _restoring = true;
    private bool _needsDefaultPlacement;
    private bool _allowClose;
    private bool _closing;
    private bool _isClosed;

    public SystemMonitorWidgetWindow(
        SystemMonitorWidgetStateStore stateStore,
        SystemMonitorWidgetState initialState,
        IAppLogger logger)
    {
        _stateStore = stateStore;
        _logger = logger;
        ViewModel = new SystemMonitorWidgetViewModel
        {
            Skin = initialState.Skin,
            IsHudDrawerExpanded = initialState.IsHudDrawerExpanded,
            IsLocked = initialState.IsLocked,
            IsCompact = initialState.IsCompact,
            IsTopmost = initialState.IsTopmost
        };
        DataContext = ViewModel;

        InitializeComponent();
        ApplyThemeResources();

        if (initialState.Left is double savedLeft && initialState.Top is double savedTop)
        {
            Left = savedLeft;
            Top = savedTop;
            EnsureInsideVirtualScreen();
        }
        else
        {
            _needsDefaultPlacement = true;
            WindowStartupLocation = WindowStartupLocation.Manual;
        }

        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _saveTimer.Tick += async (_, _) =>
        {
            _saveTimer.Stop();
            await SaveStateQuietlyAsync(IsVisible);
        };

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        LocationChanged += (_, _) => QueueSave();
        Closing += OnClosing;
        Closed += OnClosed;
        _stateStore.StateChanged += OnExternalStateChanged;
        AppThemeManager.ThemeChanged += OnThemeChanged;
        AppThemeManager.CrystalBoxTransparencyChanged += OnCrystalBoxTransparencyChanged;
    }

    public SystemMonitorWidgetViewModel ViewModel { get; }

    public void RecoverDesktopHost()
    {
        if (ViewModel.IsTopmost || _nativeWindow is null)
        {
            return;
        }

        _nativeWindow.TryAttachToDesktop();
        _nativeWindow.SendToBottom();
    }

    public Task FlushAsync()
    {
        _saveTimer.Stop();
        return SaveStateQuietlyAsync(IsVisible);
    }

    public void ForceClose()
    {
        if (_isClosed)
        {
            return;
        }

        _closing = true;
        _allowClose = true;
        _saveTimer.Stop();
        ViewModel.Stop();
        _nativeWindow?.DetachFromDesktop();
        try
        {
            Close();
        }
        catch (InvalidOperationException)
        {
            // Ignore if the window is already tearing down.
        }
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle != IntPtr.Zero)
        {
            _nativeWindow = new DesktopToolWindow(handle);
            _nativeWindow.Configure();
            _source = HwndSource.FromHwnd(handle);
            _source?.AddHook(WindowMessageHook);
        }

        if (ViewModel.IsTopmost)
        {
            ApplyLayering();
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_needsDefaultPlacement)
        {
            var workArea = SystemParameters.WorkArea;
            Left = Math.Max(workArea.Left + 16, workArea.Right - ActualWidth - 20);
            Top = workArea.Top + 20;
            _needsDefaultPlacement = false;
        }
        else
        {
            EnsureInsideVirtualScreen();
        }

        AppThemeManager.ApplyToWindow(this, WindowBackdropKind.None);
        ApplyLayering();
        ViewModel.Start();
        _restoring = false;
        QueueSave();
    }

    private nint WindowMessageHook(
        nint windowHandle,
        int message,
        nint wordParameter,
        nint longParameter,
        ref bool handled)
    {
        if (DesktopToolWindow.IsMinimizeSystemCommand(message, wordParameter))
        {
            // Keep desktop widget visible on Win+D / Show Desktop.
            handled = true;
            return nint.Zero;
        }

        if (message == DesktopToolWindow.TaskbarCreatedMessage && DesktopToolWindow.TaskbarCreatedMessage != 0)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(RecoverDesktopHost));
        }

        return nint.Zero;
    }

    private void OnSurfaceMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (ViewModel.IsLocked || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        var source = e.OriginalSource as DependencyObject;
        while (source is not null)
        {
            if (source is Button)
            {
                return;
            }

            source = VisualTreeHelper.GetParent(source);
        }

        try
        {
            DragMove();
            QueueSave();
        }
        catch (InvalidOperationException)
        {
            // Ignore transient drag cancellation.
        }
    }

    private void OnCycleSkinClick(object sender, RoutedEventArgs e)
    {
        ViewModel.CycleNextSkin();
        ScheduleBoundsClamp();
        QueueSave();
    }

    private void OnSelectBentoSkinClick(object sender, RoutedEventArgs e) => ApplySkin(SystemMonitorSkin.Bento);

    private void OnSelectHaloRingsSkinClick(object sender, RoutedEventArgs e) => ApplySkin(SystemMonitorSkin.HaloRings);

    private void OnSelectInstrumentSkinClick(object sender, RoutedEventArgs e) => ApplySkin(SystemMonitorSkin.Instrument);

    private void OnSelectWaveHudSkinClick(object sender, RoutedEventArgs e) => ApplySkin(SystemMonitorSkin.WaveHud);

    private void OnToggleHudDrawerClick(object sender, RoutedEventArgs e)
    {
        ViewModel.IsHudDrawerExpanded = !ViewModel.IsHudDrawerExpanded;
        ScheduleBoundsClamp();
        QueueSave();
    }

    private void OnToggleCompactClick(object sender, RoutedEventArgs e)
    {
        ViewModel.IsCompact = !ViewModel.IsCompact;
        ScheduleBoundsClamp();
        QueueSave();
    }

    private void OnToggleLockClick(object sender, RoutedEventArgs e)
    {
        ViewModel.IsLocked = !ViewModel.IsLocked;
        QueueSave();
    }

    private void OnToggleTopmostClick(object sender, RoutedEventArgs e)
    {
        ViewModel.IsTopmost = !ViewModel.IsTopmost;
        ApplyLayering();
        QueueSave();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        _ = DismissAndCloseAsync();
    }

    private async Task DismissAndCloseAsync()
    {
        if (_closing || _isClosed)
        {
            return;
        }

        _closing = true;
        _saveTimer.Stop();
        ViewModel.Stop();
        try
        {
            Hide();
        }
        catch (InvalidOperationException)
        {
            // Ignore if already closing.
        }

        _nativeWindow?.DetachFromDesktop();
        await SaveStateQuietlyAsync(isVisible: false);

        if (_isClosed)
        {
            return;
        }

        _allowClose = true;
        await Dispatcher.InvokeAsync(
            () =>
            {
                if (_isClosed)
                {
                    return;
                }

                try
                {
                    Close();
                }
                catch (InvalidOperationException)
                {
                    // Ignore if closed concurrently.
                }
            },
            DispatcherPriority.Background);
    }

    private void ApplySkin(SystemMonitorSkin skin)
    {
        if (ViewModel.Skin == skin)
        {
            return;
        }

        ViewModel.Skin = skin;
        ScheduleBoundsClamp();
        QueueSave();
    }

    private void OnExternalStateChanged(object? sender, SystemMonitorWidgetState state)
    {
        if (_closing || ViewModel.Skin == state.Skin)
        {
            return;
        }

        Dispatcher.BeginInvoke(
            DispatcherPriority.Normal,
            new Action(() =>
            {
                if (_closing || ViewModel.Skin == state.Skin)
                {
                    return;
                }

                ViewModel.Skin = state.Skin;
                ScheduleBoundsClamp();
            }));
    }

    private void ScheduleBoundsClamp()
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(ClampRightEdgeIfOverflowing));
    }

    private void ClampRightEdgeIfOverflowing()
    {
        if (_closing || ActualWidth <= 0 || ActualHeight <= 0)
        {
            return;
        }

        var vLeft = SystemParameters.VirtualScreenLeft;
        var vTop = SystemParameters.VirtualScreenTop;
        var vRight = vLeft + SystemParameters.VirtualScreenWidth;
        var vBottom = vTop + SystemParameters.VirtualScreenHeight;

        if (Left + ActualWidth > vRight)
        {
            Left = Math.Max(vLeft, vRight - ActualWidth - 8);
        }

        if (Top + ActualHeight > vBottom)
        {
            Top = Math.Max(vTop, vBottom - ActualHeight - 8);
        }
    }

    private void ApplyLayering()
    {
        if (_closing || _isClosed)
        {
            return;
        }

        if (ViewModel.IsTopmost)
        {
            _nativeWindow?.DetachFromDesktop();
            Topmost = true;
            return;
        }

        Topmost = false;
        Dispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new Action(() =>
            {
                if (!_closing && !_isClosed && !ViewModel.IsTopmost)
                {
                    _nativeWindow?.TryAttachToDesktop();
                    _nativeWindow?.SendToBottom();
                }
            }));
    }

    private void ApplyThemeResources()
    {
        AppThemeManager.ApplyDesktopBoxResources(Resources);
    }

    private void OnThemeChanged(object? sender, AppTheme theme)
    {
        ApplyThemeResources();
        AppThemeManager.ApplyToWindow(this, WindowBackdropKind.None);
    }

    private void OnCrystalBoxTransparencyChanged(object? sender, bool enabled)
    {
        ApplyThemeResources();
    }

    private void EnsureInsideVirtualScreen()
    {
        var virtualBounds = new Rect(
            SystemParameters.VirtualScreenLeft,
            SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth,
            SystemParameters.VirtualScreenHeight);
        var probeWidth = ActualWidth > 0 ? ActualWidth : 282;
        if (!virtualBounds.IntersectsWith(new Rect(Left, Top, probeWidth, 40)))
        {
            var workArea = SystemParameters.WorkArea;
            Left = Math.Max(workArea.Left + 16, workArea.Right - probeWidth - 20);
            Top = workArea.Top + 20;
        }
    }

    private void QueueSave()
    {
        if (_restoring || _closing)
        {
            return;
        }

        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_allowClose)
        {
            _nativeWindow?.DetachFromDesktop();
            return;
        }

        e.Cancel = true;
        if (_closing)
        {
            return;
        }

        // Defer closing work out of the Closing event so synchronous SQLite saves
        // never trigger a re-entrant Close() while WPF is still unwinding InternalClose().
        Dispatcher.BeginInvoke(
            DispatcherPriority.Normal,
            new Action(() => _ = DismissAndCloseAsync()));
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _isClosed = true;
        _saveTimer.Stop();
        ViewModel.Stop();
        ViewModel.Dispose();
        _nativeWindow?.DetachFromDesktop();
        _stateStore.StateChanged -= OnExternalStateChanged;
        AppThemeManager.ThemeChanged -= OnThemeChanged;
        AppThemeManager.CrystalBoxTransparencyChanged -= OnCrystalBoxTransparencyChanged;
        if (_source is not null)
        {
            _source.RemoveHook(WindowMessageHook);
            _source = null;
        }

        _nativeWindow = null;
    }

    private async Task SaveStateQuietlyAsync(bool isVisible)
    {
        try
        {
            var state = new SystemMonitorWidgetState(
                IsVisible: isVisible,
                Left: double.IsFinite(Left) ? Left : null,
                Top: double.IsFinite(Top) ? Top : null,
                IsLocked: ViewModel.IsLocked,
                IsCompact: ViewModel.IsCompact,
                IsTopmost: ViewModel.IsTopmost,
                Skin: ViewModel.Skin,
                IsHudDrawerExpanded: ViewModel.IsHudDrawerExpanded);
            await _stateStore.SaveAsync(state);
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Failed to save system monitor widget state.");
        }
    }
}
