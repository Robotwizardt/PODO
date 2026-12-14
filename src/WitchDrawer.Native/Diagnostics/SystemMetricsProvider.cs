using System.Globalization;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace WitchDrawer.Native.Diagnostics;

public sealed record SystemMetricsSnapshot(
    double CpuPercent,
    double MemoryPercent,
    ulong MemoryUsedBytes,
    ulong MemoryTotalBytes,
    double NetworkDownloadBytesPerSecond,
    double NetworkUploadBytesPerSecond,
    string SystemDriveLabel,
    double DiskPercent,
    long DiskUsedBytes,
    long DiskTotalBytes,
    TimeSpan Uptime,
    bool HasBattery,
    int BatteryPercent,
    bool IsBatteryCharging);

/// <summary>
/// Lightweight native Windows metrics sampler using Win32 P/Invoke and BCL APIs.
/// Requires no elevated permissions and no external monitoring dependencies.
/// </summary>
public sealed class SystemMetricsProvider
{
    private const long DiskRefreshIntervalMs = 10_000;
    private const byte NoSystemBatteryFlag = 128;
    private const byte UnknownBatteryStatusFlag = 255;

    private readonly object _gate = new();
    private bool _hasCpuSample;
    private ulong _prevIdle;
    private ulong _prevKernel;
    private ulong _prevUser;

    private bool _hasNetworkSample;
    private long _prevReceivedBytes;
    private long _prevSentBytes;
    private long _prevNetworkTickMs;

    private long _lastDiskTickMs = -DiskRefreshIntervalMs;
    private string _cachedDriveLabel = "C:";
    private double _cachedDiskPercent;
    private long _cachedDiskUsedBytes;
    private long _cachedDiskTotalBytes;

    public SystemMetricsSnapshot Sample()
    {
        lock (_gate)
        {
            var nowTickMs = Environment.TickCount64;
            var cpu = SampleCpuPercent();
            var (memPercent, memUsed, memTotal) = SampleMemory();
            var (downBps, upBps) = SampleNetwork(nowTickMs);
            RefreshDiskIfDue(nowTickMs);
            var (hasBattery, batteryPercent, isCharging) = SampleBattery();
            var uptime = TimeSpan.FromMilliseconds(Math.Max(0, nowTickMs));

            return new SystemMetricsSnapshot(
                CpuPercent: cpu,
                MemoryPercent: memPercent,
                MemoryUsedBytes: memUsed,
                MemoryTotalBytes: memTotal,
                NetworkDownloadBytesPerSecond: downBps,
                NetworkUploadBytesPerSecond: upBps,
                SystemDriveLabel: _cachedDriveLabel,
                DiskPercent: _cachedDiskPercent,
                DiskUsedBytes: _cachedDiskUsedBytes,
                DiskTotalBytes: _cachedDiskTotalBytes,
                Uptime: uptime,
                HasBattery: hasBattery,
                BatteryPercent: batteryPercent,
                IsBatteryCharging: isCharging);
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            _hasCpuSample = false;
            _hasNetworkSample = false;
            _lastDiskTickMs = -DiskRefreshIntervalMs;
        }
    }

    public static double CalculateCpuPercent(
        ulong previousIdle,
        ulong previousKernel,
        ulong previousUser,
        ulong currentIdle,
        ulong currentKernel,
        ulong currentUser)
    {
        if (currentIdle < previousIdle
            || currentKernel < previousKernel
            || currentUser < previousUser)
        {
            return 0;
        }

        var idleDelta = currentIdle - previousIdle;
        var kernelDelta = currentKernel - previousKernel;
        var userDelta = currentUser - previousUser;
        var totalDelta = kernelDelta + userDelta;
        if (totalDelta == 0)
        {
            return 0;
        }

        // Win32 kernelTime includes idleTime.
        var busyDelta = totalDelta > idleDelta ? totalDelta - idleDelta : 0;
        return Math.Clamp((double)busyDelta * 100.0 / totalDelta, 0.0, 100.0);
    }

    public static (ulong UsedBytes, double Percent) CalculateMemoryUsage(
        ulong totalBytes,
        ulong availableBytes)
    {
        if (totalBytes == 0)
        {
            return (0, 0);
        }

        var boundedAvailable = Math.Min(availableBytes, totalBytes);
        var used = totalBytes - boundedAvailable;
        var percent = Math.Clamp((double)used * 100.0 / totalBytes, 0.0, 100.0);
        return (used, percent);
    }

    public static double CalculateNetworkSpeed(
        long previousBytes,
        long currentBytes,
        double elapsedSeconds)
    {
        if (elapsedSeconds <= 0.05 || currentBytes < previousBytes)
        {
            return 0;
        }

        return (currentBytes - previousBytes) / elapsedSeconds;
    }

    public static (bool HasBattery, int Percent, bool IsCharging) ParseBatteryStatus(
        byte batteryFlag,
        byte lifePercent,
        byte acLineStatus)
    {
        if (batteryFlag == UnknownBatteryStatusFlag
            || (batteryFlag & NoSystemBatteryFlag) != 0
            || lifePercent > 100)
        {
            return (false, 0, false);
        }

        return (true, lifePercent, acLineStatus == 1);
    }

    public static string FormatByteSize(double bytes)
    {
        if (!double.IsFinite(bytes) || bytes <= 0)
        {
            return "0 B";
        }

        const double kb = 1024.0;
        const double mb = kb * 1024.0;
        const double gb = mb * 1024.0;
        const double tb = gb * 1024.0;

        if (bytes >= tb)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytes / tb:0.0} TB");
        }

        if (bytes >= gb)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytes / gb:0.0} GB");
        }

        if (bytes >= mb)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytes / mb:0} MB");
        }

        if (bytes >= kb)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytes / kb:0} KB");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{bytes:0} B");
    }

    public static string FormatTransferRate(double bytesPerSecond)
    {
        if (!double.IsFinite(bytesPerSecond) || bytesPerSecond < 1024.0)
        {
            var value = double.IsFinite(bytesPerSecond) && bytesPerSecond > 0 ? bytesPerSecond : 0;
            return string.Create(CultureInfo.InvariantCulture, $"{value:0} B/s");
        }

        const double kb = 1024.0;
        const double mb = kb * 1024.0;
        const double gb = mb * 1024.0;

        if (bytesPerSecond >= gb)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytesPerSecond / gb:0.00} GB/s");
        }

        if (bytesPerSecond >= mb)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytesPerSecond / mb:0.0} MB/s");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{bytesPerSecond / kb:0} KB/s");
    }

    public static string FormatCompactTransferRate(double bytesPerSecond)
    {
        if (!double.IsFinite(bytesPerSecond) || bytesPerSecond < 1024.0)
        {
            return "0K";
        }

        const double kb = 1024.0;
        const double mb = kb * 1024.0;
        if (bytesPerSecond >= mb)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytesPerSecond / mb:0.0}M");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{bytesPerSecond / kb:0}K");
    }

    public static string FormatUptime(TimeSpan uptime)
    {
        if (uptime < TimeSpan.Zero)
        {
            uptime = TimeSpan.Zero;
        }

        if (uptime.TotalDays >= 1)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{(int)uptime.TotalDays}d {uptime.Hours}h");
        }

        if (uptime.TotalHours >= 1)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{uptime.Hours}h {uptime.Minutes}m");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{Math.Max(1, uptime.Minutes)}m");
    }

    private double SampleCpuPercent()
    {
        if (!GetSystemTimes(out var idleFt, out var kernelFt, out var userFt))
        {
            return 0;
        }

        var idle = idleFt.ToUInt64();
        var kernel = kernelFt.ToUInt64();
        var user = userFt.ToUInt64();

        if (!_hasCpuSample)
        {
            _prevIdle = idle;
            _prevKernel = kernel;
            _prevUser = user;
            _hasCpuSample = true;
            return 0;
        }

        var percent = CalculateCpuPercent(_prevIdle, _prevKernel, _prevUser, idle, kernel, user);
        _prevIdle = idle;
        _prevKernel = kernel;
        _prevUser = user;
        return percent;
    }

    private static (double Percent, ulong UsedBytes, ulong TotalBytes) SampleMemory()
    {
        var status = new MemoryStatusEx
        {
            Length = (uint)Marshal.SizeOf<MemoryStatusEx>()
        };
        if (!GlobalMemoryStatusEx(ref status))
        {
            return (0, 0, 0);
        }

        var (used, percent) = CalculateMemoryUsage(status.TotalPhysical, status.AvailablePhysical);
        return (percent, used, status.TotalPhysical);
    }

    private (double DownloadBps, double UploadBps) SampleNetwork(long nowTickMs)
    {
        long totalReceived = 0;
        long totalSent = 0;

        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up
                    || nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

                try
                {
                    var stats = nic.GetIPStatistics();
                    totalReceived += Math.Max(0, stats.BytesReceived);
                    totalSent += Math.Max(0, stats.BytesSent);
                }
                catch
                {
                    // Skip virtual or disconnected adapters that refuse statistics queries.
                }
            }
        }
        catch
        {
            return (0, 0);
        }

        if (!_hasNetworkSample)
        {
            _prevReceivedBytes = totalReceived;
            _prevSentBytes = totalSent;
            _prevNetworkTickMs = nowTickMs;
            _hasNetworkSample = true;
            return (0, 0);
        }

        var elapsedSeconds = (nowTickMs - _prevNetworkTickMs) / 1000.0;
        var downBps = CalculateNetworkSpeed(_prevReceivedBytes, totalReceived, elapsedSeconds);
        var upBps = CalculateNetworkSpeed(_prevSentBytes, totalSent, elapsedSeconds);
        _prevReceivedBytes = totalReceived;
        _prevSentBytes = totalSent;
        _prevNetworkTickMs = nowTickMs;
        return (downBps, upBps);
    }

    private void RefreshDiskIfDue(long nowTickMs)
    {
        if (nowTickMs - _lastDiskTickMs < DiskRefreshIntervalMs)
        {
            return;
        }

        _lastDiskTickMs = nowTickMs;
        try
        {
            var root = Path.GetPathRoot(Environment.SystemDirectory);
            if (string.IsNullOrWhiteSpace(root))
            {
                root = "C:\\";
            }

            var drive = new DriveInfo(root);
            if (!drive.IsReady || drive.TotalSize <= 0)
            {
                return;
            }

            var total = drive.TotalSize;
            var free = Math.Min(drive.AvailableFreeSpace, total);
            var used = total - free;
            _cachedDriveLabel = root.TrimEnd('\\', '/');
            _cachedDiskTotalBytes = total;
            _cachedDiskUsedBytes = used;
            _cachedDiskPercent = Math.Clamp((double)used * 100.0 / total, 0.0, 100.0);
        }
        catch
        {
            // Keep last valid disk snapshot on transient I/O errors.
        }
    }

    private static (bool HasBattery, int Percent, bool IsCharging) SampleBattery()
    {
        if (!GetSystemPowerStatus(out var status))
        {
            return (false, 0, false);
        }

        return ParseBatteryStatus(
            status.BatteryFlag,
            status.BatteryLifePercent,
            status.AcLineStatus);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint LowDateTime;
        public uint HighDateTime;

        public readonly ulong ToUInt64() => ((ulong)HighDateTime << 32) | LowDateTime;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte AcLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(
        out FileTime idleTime,
        out FileTime kernelTime,
        out FileTime userTime);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);
}
