using System.Globalization;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using WitchDrawer.Native.Diagnostics;

namespace WitchDrawer.App.ViewModels;

public sealed class SystemMonitorWidgetViewModel : ObservableObject, IDisposable
{
    private readonly Func<SystemMetricsSnapshot> _sampler;
    private readonly Action? _resetSampler;
    private DispatcherTimer? _timer;
    private int _isSampling;
    private bool _disposed;

    private double _cpuPercent;
    private string _cpuPercentText = "0%";
    private bool _isCpuHigh;

    private double _memoryPercent;
    private string _memoryPercentText = "0%";
    private string _memoryDetailText = "0 / 0 GB";
    private bool _isMemoryHigh;

    private string _downloadSpeedText = "0 B/s";
    private string _uploadSpeedText = "0 B/s";
    private string _compactNetworkText = "↓0K ↑0K";

    private string _diskLabel = "C:";
    private double _diskPercent;
    private string _diskPercentText = "0%";
    private string _diskDetailText = "0 / 0 GB";
    private bool _isDiskHigh;

    private string _uptimeText = "0m";

    private bool _hasBattery;
    private string _batteryText = string.Empty;
    private string _batteryCompactText = string.Empty;
    private bool _isBatteryCharging;
    private bool _isBatteryLow;

    private bool _isCompact;
    private bool _isLocked;
    private bool _isTopmost;

    public SystemMonitorWidgetViewModel()
        : this(new SystemMetricsProvider())
    {
    }

    public SystemMonitorWidgetViewModel(SystemMetricsProvider provider)
        : this(provider.Sample, provider.Reset)
    {
    }

    internal SystemMonitorWidgetViewModel(
        Func<SystemMetricsSnapshot> sampler,
        Action? resetSampler = null)
    {
        _sampler = sampler;
        _resetSampler = resetSampler;
    }

    public double CpuPercent
    {
        get => _cpuPercent;
        private set => SetProperty(ref _cpuPercent, value);
    }

    public string CpuPercentText
    {
        get => _cpuPercentText;
        private set => SetProperty(ref _cpuPercentText, value);
    }

    public bool IsCpuHigh
    {
        get => _isCpuHigh;
        private set => SetProperty(ref _isCpuHigh, value);
    }

    public double MemoryPercent
    {
        get => _memoryPercent;
        private set => SetProperty(ref _memoryPercent, value);
    }

    public string MemoryPercentText
    {
        get => _memoryPercentText;
        private set => SetProperty(ref _memoryPercentText, value);
    }

    public string MemoryDetailText
    {
        get => _memoryDetailText;
        private set => SetProperty(ref _memoryDetailText, value);
    }

    public bool IsMemoryHigh
    {
        get => _isMemoryHigh;
        private set => SetProperty(ref _isMemoryHigh, value);
    }

    public string DownloadSpeedText
    {
        get => _downloadSpeedText;
        private set => SetProperty(ref _downloadSpeedText, value);
    }

    public string UploadSpeedText
    {
        get => _uploadSpeedText;
        private set => SetProperty(ref _uploadSpeedText, value);
    }

    public string CompactNetworkText
    {
        get => _compactNetworkText;
        private set => SetProperty(ref _compactNetworkText, value);
    }

    public string DiskLabel
    {
        get => _diskLabel;
        private set => SetProperty(ref _diskLabel, value);
    }

    public double DiskPercent
    {
        get => _diskPercent;
        private set => SetProperty(ref _diskPercent, value);
    }

    public string DiskPercentText
    {
        get => _diskPercentText;
        private set => SetProperty(ref _diskPercentText, value);
    }

    public string DiskDetailText
    {
        get => _diskDetailText;
        private set => SetProperty(ref _diskDetailText, value);
    }

    public bool IsDiskHigh
    {
        get => _isDiskHigh;
        private set => SetProperty(ref _isDiskHigh, value);
    }

    public string UptimeText
    {
        get => _uptimeText;
        private set => SetProperty(ref _uptimeText, value);
    }

    public bool HasBattery
    {
        get => _hasBattery;
        private set => SetProperty(ref _hasBattery, value);
    }

    public string BatteryText
    {
        get => _batteryText;
        private set => SetProperty(ref _batteryText, value);
    }

    public string BatteryCompactText
    {
        get => _batteryCompactText;
        private set => SetProperty(ref _batteryCompactText, value);
    }

    public bool IsBatteryCharging
    {
        get => _isBatteryCharging;
        private set => SetProperty(ref _isBatteryCharging, value);
    }

    public bool IsBatteryLow
    {
        get => _isBatteryLow;
        private set => SetProperty(ref _isBatteryLow, value);
    }

    public bool IsCompact
    {
        get => _isCompact;
        set
        {
            if (SetProperty(ref _isCompact, value))
            {
                OnPropertyChanged(nameof(CompactToggleGlyph));
                OnPropertyChanged(nameof(CompactToggleToolTip));
                OnPropertyChanged(nameof(CompactMenuLabel));
            }
        }
    }

    public bool IsLocked
    {
        get => _isLocked;
        set
        {
            if (SetProperty(ref _isLocked, value))
            {
                OnPropertyChanged(nameof(LockToggleGlyph));
                OnPropertyChanged(nameof(LockToggleToolTip));
                OnPropertyChanged(nameof(LockMenuLabel));
            }
        }
    }

    public bool IsTopmost
    {
        get => _isTopmost;
        set
        {
            if (SetProperty(ref _isTopmost, value))
            {
                OnPropertyChanged(nameof(TopmostToggleToolTip));
                OnPropertyChanged(nameof(TopmostMenuLabel));
            }
        }
    }

    public string CompactToggleGlyph => IsCompact ? "\uE740" : "\uE73F";

    public string CompactToggleToolTip => IsCompact ? "展开标准卡片" : "切换紧凑横条";

    public string CompactMenuLabel => IsCompact ? "展开标准卡片" : "切换紧凑横条";

    public string LockToggleGlyph => IsLocked ? "\uE72E" : "\uE785";

    public string LockToggleToolTip => IsLocked ? "解锁位置" : "锁定位置";

    public string LockMenuLabel => IsLocked ? "解锁位置" : "锁定位置";

    public string TopmostToggleToolTip => IsTopmost ? "取消置顶（回到桌面层）" : "临时置顶";

    public string TopmostMenuLabel => IsTopmost ? "取消置顶" : "临时置顶";

    public void Start()
    {
        if (_disposed)
        {
            return;
        }

        if (_timer is null)
        {
            _timer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromSeconds(1)
            };
            _timer.Tick += OnTimerTick;
        }

        if (_timer.IsEnabled)
        {
            return;
        }

        _ = SampleOnceAsync();
        _timer.Start();
    }

    public void Stop()
    {
        _timer?.Stop();
        _resetSampler?.Invoke();
    }

    public void ApplySnapshot(SystemMetricsSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var cpuRounded = (int)Math.Round(Math.Clamp(snapshot.CpuPercent, 0, 100));
        CpuPercent = Math.Clamp(snapshot.CpuPercent, 0, 100);
        CpuPercentText = string.Create(CultureInfo.InvariantCulture, $"{cpuRounded}%");
        IsCpuHigh = cpuRounded >= 85;

        var memRounded = (int)Math.Round(Math.Clamp(snapshot.MemoryPercent, 0, 100));
        MemoryPercent = Math.Clamp(snapshot.MemoryPercent, 0, 100);
        MemoryPercentText = string.Create(CultureInfo.InvariantCulture, $"{memRounded}%");
        MemoryDetailText =
            $"{SystemMetricsProvider.FormatByteSize(snapshot.MemoryUsedBytes)} / {SystemMetricsProvider.FormatByteSize(snapshot.MemoryTotalBytes)}";
        IsMemoryHigh = memRounded >= 88;

        DownloadSpeedText = SystemMetricsProvider.FormatTransferRate(snapshot.NetworkDownloadBytesPerSecond);
        UploadSpeedText = SystemMetricsProvider.FormatTransferRate(snapshot.NetworkUploadBytesPerSecond);
        CompactNetworkText =
            $"↓{SystemMetricsProvider.FormatCompactTransferRate(snapshot.NetworkDownloadBytesPerSecond)} ↑{SystemMetricsProvider.FormatCompactTransferRate(snapshot.NetworkUploadBytesPerSecond)}";

        DiskLabel = string.IsNullOrWhiteSpace(snapshot.SystemDriveLabel) ? "C:" : snapshot.SystemDriveLabel;
        var diskRounded = (int)Math.Round(Math.Clamp(snapshot.DiskPercent, 0, 100));
        DiskPercent = Math.Clamp(snapshot.DiskPercent, 0, 100);
        DiskPercentText = string.Create(CultureInfo.InvariantCulture, $"{diskRounded}%");
        DiskDetailText =
            $"{SystemMetricsProvider.FormatByteSize(snapshot.DiskUsedBytes)} / {SystemMetricsProvider.FormatByteSize(snapshot.DiskTotalBytes)}";
        IsDiskHigh = diskRounded >= 90;

        UptimeText = SystemMetricsProvider.FormatUptime(snapshot.Uptime);

        HasBattery = snapshot.HasBattery;
        IsBatteryCharging = snapshot.IsBatteryCharging;
        IsBatteryLow = snapshot.HasBattery && !snapshot.IsBatteryCharging && snapshot.BatteryPercent <= 20;
        BatteryCompactText = snapshot.HasBattery
            ? string.Create(CultureInfo.InvariantCulture, $"{snapshot.BatteryPercent}%")
            : string.Empty;
        BatteryText = snapshot.HasBattery
            ? (snapshot.IsBatteryCharging
                ? string.Create(CultureInfo.InvariantCulture, $"{snapshot.BatteryPercent}% 充电")
                : string.Create(CultureInfo.InvariantCulture, $"{snapshot.BatteryPercent}%"))
            : string.Empty;
    }

    private async void OnTimerTick(object? sender, EventArgs e)
    {
        await SampleOnceAsync();
    }

    private async Task SampleOnceAsync()
    {
        if (_disposed || Interlocked.CompareExchange(ref _isSampling, 1, 0) != 0)
        {
            return;
        }

        try
        {
            var snapshot = await Task.Run(_sampler);
            if (!_disposed)
            {
                ApplySnapshot(snapshot);
            }
        }
        catch
        {
            // Keep last valid reading on transient platform query errors.
        }
        finally
        {
            Interlocked.Exchange(ref _isSampling, 0);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_timer is not null)
        {
            _timer.Stop();
            _timer.Tick -= OnTimerTick;
            _timer = null;
        }
    }
}
