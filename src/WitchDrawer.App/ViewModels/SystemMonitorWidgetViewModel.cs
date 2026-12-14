using System.Globalization;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using WitchDrawer.App.Controls;
using WitchDrawer.App.Infrastructure;
using WitchDrawer.Native.Diagnostics;

namespace WitchDrawer.App.ViewModels;

public sealed class SystemMonitorWidgetViewModel : ObservableObject, IDisposable
{
    internal const int HistoryCapacity = 32;
    internal const int ShortHistoryCapacity = 16;
    internal const int NetworkHistoryCapacity = 14;

    private readonly Func<SystemMetricsSnapshot> _sampler;
    private readonly Action? _resetSampler;
    private readonly double[] _cpuRing = new double[HistoryCapacity];
    private readonly double[] _memoryRing = new double[HistoryCapacity];
    private readonly NetworkPulseSample[] _networkRing = new NetworkPulseSample[NetworkHistoryCapacity];
    private DispatcherTimer? _timer;
    private int _isSampling;
    private bool _disposed;
    private bool _hasSample;

    private double _cpuPercent;
    private double _cpuPeakPercent;
    private string _cpuPercentText = "0%";
    private string _cpuNumberText = "0";
    private string _cpuStatusCaption = "平稳运行";
    private string _cpuPeakText = "PEAK 0%";
    private bool _isCpuWarn;
    private bool _isCpuHigh;

    private double _memoryPercent;
    private string _memoryPercentText = "0%";
    private string _memoryNumberText = "0";
    private string _memoryDetailText = "0 / 0 GB";
    private string _memoryCompactDetailText = "0 / 0G";
    private bool _isMemoryWarn;
    private bool _isMemoryHigh;

    private string _downloadSpeedText = "0 B/s";
    private string _uploadSpeedText = "0 B/s";
    private string _compactDownloadText = "↓0K";
    private string _compactUploadText = "↑0K";
    private string _compactNetworkText = "↓0K ↑0K";
    private double _downloadLevelPercent;
    private double _uploadLevelPercent;

    private string _diskLabel = "C:";
    private double _diskPercent;
    private string _diskPercentText = "0%";
    private string _diskNumberText = "0";
    private string _diskDetailText = "0 / 0 GB";
    private string _diskFreeText = "0G 可用";
    private string _diskInstrumentDetailText = "C: 0 / 0 GB";
    private bool _isDiskWarn;
    private bool _isDiskHigh;

    private string _hudDrawerMetaText = "0 / 0G · C: 0G 可用";

    private string _uptimeText = "0m";
    private string _uptimeMonoText = "UP 00:00";

    private bool _hasBattery;
    private double _batteryPercent;
    private string _batteryText = string.Empty;
    private string _batteryCompactText = string.Empty;
    private string _batterySymbolText = string.Empty;
    private string _batteryInstrumentText = string.Empty;
    private bool _isBatteryCharging;
    private bool _isBatteryLow;

    private IReadOnlyList<double> _cpuHistory = new double[HistoryCapacity];
    private IReadOnlyList<double> _cpuShortHistory = new double[ShortHistoryCapacity];
    private IReadOnlyList<double> _memoryHistory = new double[HistoryCapacity];
    private IReadOnlyList<NetworkPulseSample> _networkHistory = new NetworkPulseSample[NetworkHistoryCapacity];

    private SystemMonitorSkin _skin = SystemMonitorSkin.Bento;
    private bool _isHudDrawerExpanded;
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

    public string CpuNumberText
    {
        get => _cpuNumberText;
        private set => SetProperty(ref _cpuNumberText, value);
    }

    public string CpuStatusCaption
    {
        get => _cpuStatusCaption;
        private set => SetProperty(ref _cpuStatusCaption, value);
    }

    public string CpuPeakText
    {
        get => _cpuPeakText;
        private set => SetProperty(ref _cpuPeakText, value);
    }

    public bool IsCpuWarn
    {
        get => _isCpuWarn;
        private set => SetProperty(ref _isCpuWarn, value);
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

    public string MemoryNumberText
    {
        get => _memoryNumberText;
        private set => SetProperty(ref _memoryNumberText, value);
    }

    public string MemoryDetailText
    {
        get => _memoryDetailText;
        private set => SetProperty(ref _memoryDetailText, value);
    }

    public string MemoryCompactDetailText
    {
        get => _memoryCompactDetailText;
        private set => SetProperty(ref _memoryCompactDetailText, value);
    }

    public bool IsMemoryWarn
    {
        get => _isMemoryWarn;
        private set => SetProperty(ref _isMemoryWarn, value);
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

    public string CompactDownloadText
    {
        get => _compactDownloadText;
        private set => SetProperty(ref _compactDownloadText, value);
    }

    public string CompactUploadText
    {
        get => _compactUploadText;
        private set => SetProperty(ref _compactUploadText, value);
    }

    public string CompactNetworkText
    {
        get => _compactNetworkText;
        private set => SetProperty(ref _compactNetworkText, value);
    }

    public double DownloadLevelPercent
    {
        get => _downloadLevelPercent;
        private set => SetProperty(ref _downloadLevelPercent, value);
    }

    public double UploadLevelPercent
    {
        get => _uploadLevelPercent;
        private set => SetProperty(ref _uploadLevelPercent, value);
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

    public string DiskNumberText
    {
        get => _diskNumberText;
        private set => SetProperty(ref _diskNumberText, value);
    }

    public string DiskDetailText
    {
        get => _diskDetailText;
        private set => SetProperty(ref _diskDetailText, value);
    }

    public string DiskFreeText
    {
        get => _diskFreeText;
        private set => SetProperty(ref _diskFreeText, value);
    }

    public string DiskInstrumentDetailText
    {
        get => _diskInstrumentDetailText;
        private set => SetProperty(ref _diskInstrumentDetailText, value);
    }

    public bool IsDiskWarn
    {
        get => _isDiskWarn;
        private set => SetProperty(ref _isDiskWarn, value);
    }

    public bool IsDiskHigh
    {
        get => _isDiskHigh;
        private set => SetProperty(ref _isDiskHigh, value);
    }

    public string HudDrawerMetaText
    {
        get => _hudDrawerMetaText;
        private set => SetProperty(ref _hudDrawerMetaText, value);
    }

    public string UptimeText
    {
        get => _uptimeText;
        private set => SetProperty(ref _uptimeText, value);
    }

    public string UptimeMonoText
    {
        get => _uptimeMonoText;
        private set => SetProperty(ref _uptimeMonoText, value);
    }

    public bool HasBattery
    {
        get => _hasBattery;
        private set => SetProperty(ref _hasBattery, value);
    }

    public double BatteryPercent
    {
        get => _batteryPercent;
        private set => SetProperty(ref _batteryPercent, value);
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

    public string BatterySymbolText
    {
        get => _batterySymbolText;
        private set => SetProperty(ref _batterySymbolText, value);
    }

    public string BatteryInstrumentText
    {
        get => _batteryInstrumentText;
        private set => SetProperty(ref _batteryInstrumentText, value);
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

    public IReadOnlyList<double> CpuHistory
    {
        get => _cpuHistory;
        private set => SetProperty(ref _cpuHistory, value);
    }

    public IReadOnlyList<double> CpuShortHistory
    {
        get => _cpuShortHistory;
        private set => SetProperty(ref _cpuShortHistory, value);
    }

    public IReadOnlyList<double> MemoryHistory
    {
        get => _memoryHistory;
        private set => SetProperty(ref _memoryHistory, value);
    }

    public IReadOnlyList<NetworkPulseSample> NetworkHistory
    {
        get => _networkHistory;
        private set => SetProperty(ref _networkHistory, value);
    }

    public SystemMonitorSkin Skin
    {
        get => _skin;
        set
        {
            var normalized = Enum.IsDefined(value) ? value : SystemMonitorSkin.Bento;
            if (SetProperty(ref _skin, normalized))
            {
                OnPropertyChanged(nameof(IsBentoSkin));
                OnPropertyChanged(nameof(IsHaloRingsSkin));
                OnPropertyChanged(nameof(IsInstrumentSkin));
                OnPropertyChanged(nameof(IsWaveHudSkin));
                OnPropertyChanged(nameof(SkinDisplayName));
                OnPropertyChanged(nameof(CycleSkinToolTip));
            }
        }
    }

    public bool IsBentoSkin => Skin == SystemMonitorSkin.Bento;

    public bool IsHaloRingsSkin => Skin == SystemMonitorSkin.HaloRings;

    public bool IsInstrumentSkin => Skin == SystemMonitorSkin.Instrument;

    public bool IsWaveHudSkin => Skin == SystemMonitorSkin.WaveHud;

    public string SkinDisplayName => GetSkinDisplayName(Skin);

    public string CycleSkinToolTip => $"切换皮肤（当前：{SkinDisplayName}）";

    public bool IsHudDrawerExpanded
    {
        get => _isHudDrawerExpanded;
        set
        {
            if (SetProperty(ref _isHudDrawerExpanded, value))
            {
                OnPropertyChanged(nameof(HudDrawerToggleLabel));
            }
        }
    }

    public string HudDrawerToggleLabel => IsHudDrawerExpanded ? "收起趋势波纹 ▴" : "展开趋势波纹 ▾";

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

    public string CompactToggleToolTip => IsCompact ? "展开标准视图" : "切换紧凑条";

    public string CompactMenuLabel => IsCompact ? "展开标准视图" : "切换紧凑条";

    public string LockToggleGlyph => IsLocked ? "\uE72E" : "\uE785";

    public string LockToggleToolTip => IsLocked ? "解锁位置" : "锁定位置";

    public string LockMenuLabel => IsLocked ? "解锁位置" : "锁定位置";

    public string TopmostToggleToolTip => IsTopmost ? "取消置顶（回到桌面层）" : "临时置顶";

    public string TopmostMenuLabel => IsTopmost ? "取消置顶" : "临时置顶";

    public void CycleNextSkin()
    {
        Skin = Skin switch
        {
            SystemMonitorSkin.Bento => SystemMonitorSkin.HaloRings,
            SystemMonitorSkin.HaloRings => SystemMonitorSkin.Instrument,
            SystemMonitorSkin.Instrument => SystemMonitorSkin.WaveHud,
            _ => SystemMonitorSkin.Bento
        };
    }

    public static string GetSkinDisplayName(SystemMonitorSkin skin) => skin switch
    {
        SystemMonitorSkin.HaloRings => "悬浮光环",
        SystemMonitorSkin.Instrument => "工业仪器",
        SystemMonitorSkin.WaveHud => "灵动浮条",
        _ => "微透 Bento"
    };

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

        var cpuClamped = Math.Clamp(snapshot.CpuPercent, 0, 100);
        var cpuRounded = (int)Math.Round(cpuClamped);
        CpuPercent = cpuClamped;
        CpuNumberText = cpuRounded.ToString(CultureInfo.InvariantCulture);
        CpuPercentText = string.Create(CultureInfo.InvariantCulture, $"{cpuRounded}%");
        IsCpuHigh = cpuRounded >= 85;
        IsCpuWarn = cpuRounded >= 74 && cpuRounded < 85;
        CpuStatusCaption = cpuRounded >= 80 ? "高负载" : cpuRounded <= 15 ? "低负载" : "平稳运行";

        _cpuPeakPercent = _hasSample
            ? Math.Max(_cpuPeakPercent * 0.992, cpuClamped)
            : cpuClamped;
        CpuPeakText = string.Create(CultureInfo.InvariantCulture, $"PEAK {(int)Math.Round(_cpuPeakPercent)}%");

        var memClamped = Math.Clamp(snapshot.MemoryPercent, 0, 100);
        var memRounded = (int)Math.Round(memClamped);
        MemoryPercent = memClamped;
        MemoryNumberText = memRounded.ToString(CultureInfo.InvariantCulture);
        MemoryPercentText = string.Create(CultureInfo.InvariantCulture, $"{memRounded}%");
        MemoryDetailText =
            $"{SystemMetricsProvider.FormatByteSize(snapshot.MemoryUsedBytes)} / {SystemMetricsProvider.FormatByteSize(snapshot.MemoryTotalBytes)}";
        MemoryCompactDetailText = FormatCompactRatioGb(snapshot.MemoryUsedBytes, snapshot.MemoryTotalBytes);
        IsMemoryHigh = memRounded >= 88;
        IsMemoryWarn = memRounded >= 76 && memRounded < 88;

        DownloadSpeedText = SystemMetricsProvider.FormatTransferRate(snapshot.NetworkDownloadBytesPerSecond);
        UploadSpeedText = SystemMetricsProvider.FormatTransferRate(snapshot.NetworkUploadBytesPerSecond);
        CompactDownloadText = $"↓{SystemMetricsProvider.FormatCompactTransferRate(snapshot.NetworkDownloadBytesPerSecond)}";
        CompactUploadText = $"↑{SystemMetricsProvider.FormatCompactTransferRate(snapshot.NetworkUploadBytesPerSecond)}";
        CompactNetworkText = $"{CompactDownloadText} {CompactUploadText}";

        var downLevel = ComputeNetworkLevel(snapshot.NetworkDownloadBytesPerSecond);
        var upLevel = ComputeNetworkLevel(snapshot.NetworkUploadBytesPerSecond);
        DownloadLevelPercent = downLevel * 100.0;
        UploadLevelPercent = upLevel * 100.0;

        DiskLabel = string.IsNullOrWhiteSpace(snapshot.SystemDriveLabel) ? "C:" : snapshot.SystemDriveLabel;
        var diskClamped = Math.Clamp(snapshot.DiskPercent, 0, 100);
        var diskRounded = (int)Math.Round(diskClamped);
        DiskPercent = diskClamped;
        DiskNumberText = diskRounded.ToString(CultureInfo.InvariantCulture);
        DiskPercentText = string.Create(CultureInfo.InvariantCulture, $"{diskRounded}%");
        DiskDetailText =
            $"{SystemMetricsProvider.FormatByteSize(snapshot.DiskUsedBytes)} / {SystemMetricsProvider.FormatByteSize(snapshot.DiskTotalBytes)}";
        var freeBytes = Math.Max(0L, snapshot.DiskTotalBytes - snapshot.DiskUsedBytes);
        DiskFreeText = $"{FormatShortByteSize(freeBytes)} 可用";
        DiskInstrumentDetailText = $"{DiskLabel} {DiskDetailText}";
        IsDiskHigh = diskRounded >= 90;
        IsDiskWarn = diskRounded >= 80 && diskRounded < 90;

        HudDrawerMetaText = $"{MemoryCompactDetailText} · {DiskLabel} {DiskFreeText}";

        UptimeText = SystemMetricsProvider.FormatUptime(snapshot.Uptime);
        UptimeMonoText = FormatMonoUptime(snapshot.Uptime);

        HasBattery = snapshot.HasBattery;
        BatteryPercent = snapshot.HasBattery ? Math.Clamp(snapshot.BatteryPercent, 0, 100) : 0;
        IsBatteryCharging = snapshot.IsBatteryCharging;
        IsBatteryLow = snapshot.HasBattery && !snapshot.IsBatteryCharging && snapshot.BatteryPercent <= 20;
        BatteryCompactText = snapshot.HasBattery
            ? string.Create(CultureInfo.InvariantCulture, $"{snapshot.BatteryPercent}%")
            : string.Empty;
        BatterySymbolText = snapshot.HasBattery
            ? (snapshot.IsBatteryCharging
                ? string.Create(CultureInfo.InvariantCulture, $"{snapshot.BatteryPercent}%⚡")
                : string.Create(CultureInfo.InvariantCulture, $"{snapshot.BatteryPercent}%"))
            : string.Empty;
        BatteryText = snapshot.HasBattery
            ? (snapshot.IsBatteryCharging
                ? string.Create(CultureInfo.InvariantCulture, $"{snapshot.BatteryPercent}% 充电")
                : string.Create(CultureInfo.InvariantCulture, $"{snapshot.BatteryPercent}%"))
            : string.Empty;
        BatteryInstrumentText = snapshot.HasBattery
            ? (snapshot.IsBatteryCharging
                ? string.Create(CultureInfo.InvariantCulture, $"BAT {snapshot.BatteryPercent}% CHG")
                : string.Create(CultureInfo.InvariantCulture, $"BAT {snapshot.BatteryPercent}%"))
            : string.Empty;

        AppendHistory(cpuClamped, memClamped, downLevel, upLevel);
        _hasSample = true;
    }

    internal static double ComputeNetworkLevel(double bytesPerSecond)
    {
        if (!double.IsFinite(bytesPerSecond) || bytesPerSecond <= 128.0)
        {
            return 0.0;
        }

        var kilobytesPerSecond = bytesPerSecond / 1024.0;
        // Smooth logarithmic scale spanning ~1 KB/s to ~50 MB/s.
        const double maxLog = 4.709278447; // log10(51200 + 1)
        var normalized = Math.Log10(kilobytesPerSecond + 1.0) / maxLog;
        return Math.Clamp(normalized, 0.06, 1.0);
    }

    private void AppendHistory(double cpu, double memory, double downLevel, double upLevel)
    {
        if (!_hasSample)
        {
            Array.Fill(_cpuRing, cpu);
            Array.Fill(_memoryRing, memory);
        }
        else
        {
            Array.Copy(_cpuRing, 1, _cpuRing, 0, _cpuRing.Length - 1);
            _cpuRing[^1] = cpu;

            Array.Copy(_memoryRing, 1, _memoryRing, 0, _memoryRing.Length - 1);
            _memoryRing[^1] = memory;
        }

        Array.Copy(_networkRing, 1, _networkRing, 0, _networkRing.Length - 1);
        _networkRing[^1] = new NetworkPulseSample(downLevel, upLevel);

        var cpuCopy = new double[_cpuRing.Length];
        Array.Copy(_cpuRing, cpuCopy, cpuCopy.Length);
        CpuHistory = cpuCopy;

        var shortCopy = new double[ShortHistoryCapacity];
        Array.Copy(_cpuRing, _cpuRing.Length - ShortHistoryCapacity, shortCopy, 0, ShortHistoryCapacity);
        CpuShortHistory = shortCopy;

        var memCopy = new double[_memoryRing.Length];
        Array.Copy(_memoryRing, memCopy, memCopy.Length);
        MemoryHistory = memCopy;

        var netCopy = new NetworkPulseSample[_networkRing.Length];
        Array.Copy(_networkRing, netCopy, netCopy.Length);
        NetworkHistory = netCopy;
    }

    private static string FormatCompactRatioGb(ulong usedBytes, ulong totalBytes)
    {
        const double gb = 1024.0 * 1024.0 * 1024.0;
        var usedGb = usedBytes / gb;
        var totalGb = totalBytes / gb;
        var totalText = totalGb >= 10
            ? Math.Round(totalGb).ToString(CultureInfo.InvariantCulture)
            : totalGb.ToString("0.0", CultureInfo.InvariantCulture);
        return string.Create(CultureInfo.InvariantCulture, $"{usedGb:0.0} / {totalText}G");
    }

    private static string FormatShortByteSize(double bytes)
    {
        if (bytes < 0)
        {
            bytes = 0;
        }

        const double kb = 1024.0;
        const double mb = kb * 1024.0;
        const double gb = mb * 1024.0;
        const double tb = gb * 1024.0;

        if (bytes >= tb)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytes / tb:0.0}T");
        }

        if (bytes >= gb)
        {
            var g = bytes / gb;
            return g >= 100
                ? string.Create(CultureInfo.InvariantCulture, $"{Math.Round(g):0}G")
                : string.Create(CultureInfo.InvariantCulture, $"{g:0.0}G");
        }

        if (bytes >= mb)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytes / mb:0}M");
        }

        return "0G";
    }

    private static string FormatMonoUptime(TimeSpan uptime)
    {
        if (uptime < TimeSpan.Zero)
        {
            uptime = TimeSpan.Zero;
        }

        var totalDays = (int)uptime.TotalDays;
        if (totalDays > 0)
        {
            return string.Create(CultureInfo.InvariantCulture, $"UP {totalDays}D {uptime.Hours:00}H");
        }

        return string.Create(CultureInfo.InvariantCulture, $"UP {uptime.Hours:00}:{uptime.Minutes:00}");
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
