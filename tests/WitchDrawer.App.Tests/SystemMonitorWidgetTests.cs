using System.IO;
using WitchDrawer.App.Infrastructure;
using WitchDrawer.App.ViewModels;
using WitchDrawer.Core;
using WitchDrawer.Core.Services;
using WitchDrawer.Core.Storage;
using WitchDrawer.Native.Diagnostics;

namespace WitchDrawer.App.Tests;

public sealed class SystemMonitorWidgetTests
{
    [Fact]
    public void CalculateCpuPercent_ComputesBusyRatioFromWin32Times()
    {
        // Win32 kernelTime includes idleTime:
        // kernel delta = 100 (includes 60 idle -> 40 busy kernel), user delta = 100 -> total 200, busy 140 => 70%
        var percent = SystemMetricsProvider.CalculateCpuPercent(
            previousIdle: 1000,
            previousKernel: 2000,
            previousUser: 500,
            currentIdle: 1060,
            currentKernel: 2100,
            currentUser: 600);

        Assert.Equal(70.0, percent, precision: 3);
    }

    [Fact]
    public void CalculateCpuPercent_HandlesZeroOrNegativeDeltasSafely()
    {
        Assert.Equal(0.0, SystemMetricsProvider.CalculateCpuPercent(100, 200, 300, 100, 200, 300));
        Assert.Equal(0.0, SystemMetricsProvider.CalculateCpuPercent(500, 500, 500, 100, 100, 100));
    }

    [Fact]
    public void CalculateMemoryUsage_ComputesUsedBytesAndPercentage()
    {
        const ulong gb = 1024UL * 1024UL * 1024UL;
        var (used, percent) = SystemMetricsProvider.CalculateMemoryUsage(32UL * gb, 8UL * gb);

        Assert.Equal(24UL * gb, used);
        Assert.Equal(75.0, percent, precision: 3);
    }

    [Fact]
    public void ParseBatteryStatus_HidesDesktopWithoutBattery()
    {
        var desktop = SystemMetricsProvider.ParseBatteryStatus(batteryFlag: 128, lifePercent: 255, acLineStatus: 1);
        Assert.False(desktop.HasBattery);

        var laptop = SystemMetricsProvider.ParseBatteryStatus(batteryFlag: 8, lifePercent: 84, acLineStatus: 1);
        Assert.True(laptop.HasBattery);
        Assert.Equal(84, laptop.Percent);
        Assert.True(laptop.IsCharging);
    }

    [Fact]
    public void FormattingHelpers_ProduceReadableUnits()
    {
        Assert.Equal("16.0 GB", SystemMetricsProvider.FormatByteSize(16.0 * 1024 * 1024 * 1024));
        Assert.Equal("512 KB/s", SystemMetricsProvider.FormatTransferRate(512.0 * 1024));
        Assert.Equal("2.5 MB/s", SystemMetricsProvider.FormatTransferRate(2.5 * 1024 * 1024));
        Assert.Equal("2.5M", SystemMetricsProvider.FormatCompactTransferRate(2.5 * 1024 * 1024));
        Assert.Equal("3h 15m", SystemMetricsProvider.FormatUptime(new TimeSpan(3, 15, 0)));
        Assert.Equal("2d 4h", SystemMetricsProvider.FormatUptime(new TimeSpan(2, 4, 30, 0)));
    }

    [Fact]
    public void ViewModelApplySnapshot_FormatsFieldsAndThresholdFlags()
    {
        using var vm = new SystemMonitorWidgetViewModel(() => throw new InvalidOperationException());
        const ulong gb = 1024UL * 1024UL * 1024UL;

        vm.ApplySnapshot(new SystemMetricsSnapshot(
            CpuPercent: 87.6,
            MemoryPercent: 90.1,
            MemoryUsedBytes: 28UL * gb,
            MemoryTotalBytes: 32UL * gb,
            NetworkDownloadBytesPerSecond: 1.5 * 1024 * 1024,
            NetworkUploadBytesPerSecond: 256 * 1024,
            SystemDriveLabel: "C:",
            DiskPercent: 91.2,
            DiskUsedBytes: 450L * (long)gb,
            DiskTotalBytes: 500L * (long)gb,
            Uptime: new TimeSpan(5, 22, 0),
            HasBattery: false,
            BatteryPercent: 0,
            IsBatteryCharging: false));

        Assert.Equal("88%", vm.CpuPercentText);
        Assert.True(vm.IsCpuHigh);
        Assert.Equal("90%", vm.MemoryPercentText);
        Assert.Equal("28.0 GB / 32.0 GB", vm.MemoryDetailText);
        Assert.True(vm.IsMemoryHigh);
        Assert.Equal("1.5 MB/s", vm.DownloadSpeedText);
        Assert.Equal("256 KB/s", vm.UploadSpeedText);
        Assert.Equal("↓1.5M ↑256K", vm.CompactNetworkText);
        Assert.Equal("91%", vm.DiskPercentText);
        Assert.True(vm.IsDiskHigh);
        Assert.Equal("5h 22m", vm.UptimeText);
        Assert.False(vm.HasBattery);
        Assert.Equal(string.Empty, vm.BatteryText);
    }

    [Fact]
    public async Task StateStore_PersistsAndNormalizesState()
    {
        var root = Path.Combine(Path.GetTempPath(), "PODO-SystemMonitor-Tests", Guid.NewGuid().ToString("N"));
        try
        {
            var paths = new AppPaths(root);
            var repository = new DrawerRepository(paths.DatabasePath);
            var drawerService = new DrawerService(paths, repository);
            await drawerService.InitializeAsync();

            var store = new SystemMonitorWidgetStateStore(drawerService);
            var initial = await store.LoadAsync();
            Assert.Equal(SystemMonitorWidgetState.Default, initial);

            var expected = new SystemMonitorWidgetState(
                IsVisible: true,
                Left: 1280,
                Top: 48,
                IsLocked: true,
                IsCompact: true,
                IsTopmost: false);
            await store.SaveAsync(expected);

            var reloaded = await store.LoadAsync();
            Assert.Equal(expected, reloaded);

            var invalid = SystemMonitorWidgetStateStore.Normalize(
                new SystemMonitorWidgetState(true, double.NaN, 100, false, false, false));
            Assert.Null(invalid.Left);
            Assert.Null(invalid.Top);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
