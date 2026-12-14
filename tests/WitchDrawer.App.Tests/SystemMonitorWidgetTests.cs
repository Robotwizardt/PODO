using System.IO;
using WitchDrawer.App.Controls;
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
        Assert.Equal("88", vm.CpuNumberText);
        Assert.True(vm.IsCpuHigh);
        Assert.False(vm.IsCpuWarn);
        Assert.Equal("90%", vm.MemoryPercentText);
        Assert.Equal("28.0 GB / 32.0 GB", vm.MemoryDetailText);
        Assert.Equal("28.0 / 32G", vm.MemoryCompactDetailText);
        Assert.True(vm.IsMemoryHigh);
        Assert.Equal("1.5 MB/s", vm.DownloadSpeedText);
        Assert.Equal("256 KB/s", vm.UploadSpeedText);
        Assert.Equal("↓1.5M ↑256K", vm.CompactNetworkText);
        Assert.Equal("91%", vm.DiskPercentText);
        Assert.Equal("50.0G 可用", vm.DiskFreeText);
        Assert.True(vm.IsDiskHigh);
        Assert.Equal("5h 22m", vm.UptimeText);
        Assert.Equal("UP 05:22", vm.UptimeMonoText);
        Assert.False(vm.HasBattery);
        Assert.Equal(string.Empty, vm.BatteryText);
        Assert.Equal(string.Empty, vm.BatteryInstrumentText);
    }

    [Fact]
    public void ViewModelHistoryAndSkins_TrackRollingSeriesAndCycleSkins()
    {
        using var vm = new SystemMonitorWidgetViewModel(() => throw new InvalidOperationException());
        const ulong gb = 1024UL * 1024UL * 1024UL;

        Assert.Equal(SystemMonitorSkin.Bento, vm.Skin);
        Assert.True(vm.IsBentoSkin);

        vm.CycleNextSkin();
        Assert.Equal(SystemMonitorSkin.HaloRings, vm.Skin);
        Assert.True(vm.IsHaloRingsSkin);

        vm.CycleNextSkin();
        Assert.Equal(SystemMonitorSkin.Instrument, vm.Skin);
        Assert.True(vm.IsInstrumentSkin);

        vm.CycleNextSkin();
        Assert.Equal(SystemMonitorSkin.WaveHud, vm.Skin);
        Assert.True(vm.IsWaveHudSkin);

        vm.CycleNextSkin();
        Assert.Equal(SystemMonitorSkin.Bento, vm.Skin);

        Assert.False(vm.IsHudDrawerExpanded);
        vm.IsHudDrawerExpanded = true;
        Assert.Contains("收起", vm.HudDrawerToggleLabel);

        vm.ApplySnapshot(new SystemMetricsSnapshot(
            CpuPercent: 78.0,
            MemoryPercent: 60.0,
            MemoryUsedBytes: 19UL * gb,
            MemoryTotalBytes: 32UL * gb,
            NetworkDownloadBytesPerSecond: 4.0 * 1024 * 1024,
            NetworkUploadBytesPerSecond: 512 * 1024,
            SystemDriveLabel: "C:",
            DiskPercent: 55.0,
            DiskUsedBytes: 275L * (long)gb,
            DiskTotalBytes: 500L * (long)gb,
            Uptime: new TimeSpan(2, 5, 0),
            HasBattery: true,
            BatteryPercent: 84,
            IsBatteryCharging: true));

        Assert.True(vm.IsCpuWarn);
        Assert.False(vm.IsCpuHigh);
        Assert.Equal(SystemMonitorWidgetViewModel.HistoryCapacity, vm.CpuHistory.Count);
        Assert.Equal(SystemMonitorWidgetViewModel.ShortHistoryCapacity, vm.CpuShortHistory.Count);
        Assert.Equal(SystemMonitorWidgetViewModel.HistoryCapacity, vm.MemoryHistory.Count);
        Assert.Equal(SystemMonitorWidgetViewModel.NetworkHistoryCapacity, vm.NetworkHistory.Count);
        Assert.Equal(78.0, vm.CpuHistory[^1], precision: 3);
        Assert.Equal("PEAK 78%", vm.CpuPeakText);
        Assert.Equal("BAT 84% CHG", vm.BatteryInstrumentText);
        Assert.Equal("84%⚡", vm.BatterySymbolText);
        Assert.True(vm.DownloadLevelPercent > vm.UploadLevelPercent);
    }

    [Fact]
    public async Task StateStore_PersistsSkinsAndHandlesLegacyJson()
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
                IsTopmost: false,
                Skin: SystemMonitorSkin.Instrument,
                IsHudDrawerExpanded: true);
            await store.SaveAsync(expected);

            var reloaded = await store.LoadAsync();
            Assert.Equal(expected, reloaded);

            // Legacy v1.4.0 JSON without skin or isHudDrawerExpanded fields upgrades smoothly to Bento.
            await drawerService.SetSettingAsync(
                SystemMonitorWidgetStateStore.SettingKey,
                """{"isVisible":true,"left":640,"top":120,"isLocked":false,"isCompact":true,"isTopmost":true}""");
            var legacyLoaded = await store.LoadAsync();
            Assert.True(legacyLoaded.IsVisible);
            Assert.Equal(640, legacyLoaded.Left);
            Assert.Equal(120, legacyLoaded.Top);
            Assert.True(legacyLoaded.IsCompact);
            Assert.True(legacyLoaded.IsTopmost);
            Assert.Equal(SystemMonitorSkin.Bento, legacyLoaded.Skin);
            Assert.False(legacyLoaded.IsHudDrawerExpanded);

            var invalid = SystemMonitorWidgetStateStore.Normalize(
                new SystemMonitorWidgetState(true, double.NaN, 100, false, false, false, (SystemMonitorSkin)99, false));
            Assert.Null(invalid.Left);
            Assert.Null(invalid.Top);
            Assert.Equal(SystemMonitorSkin.Bento, invalid.Skin);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public void TelemetryVisualHelpers_ComputeGeometryAndSegmentCounts()
    {
        var pts = SparklineGraph.ComputeSeriesPoints([0, 50, 100], width: 100, height: 50, paddingTop: 5, paddingBottom: 5);
        Assert.Equal(3, pts.Length);
        Assert.Equal(0, pts[0].X, precision: 3);
        Assert.Equal(50, pts[1].X, precision: 3);
        Assert.Equal(100, pts[2].X, precision: 3);
        Assert.True(pts[0].Y > pts[1].Y && pts[1].Y > pts[2].Y);

        var rightPoint = RadialGaugeRing.PointOnCircle(50, 50, 20, 0);
        Assert.Equal(70, rightPoint.X, precision: 3);
        Assert.Equal(50, rightPoint.Y, precision: 3);

        Assert.Equal(0, SegmentedMeterBar.ComputeLitSegmentCount(0, 20));
        Assert.Equal(10, SegmentedMeterBar.ComputeLitSegmentCount(50, 20));
        Assert.Equal(20, SegmentedMeterBar.ComputeLitSegmentCount(120, 20));

        Assert.Equal(0.0, SystemMonitorWidgetViewModel.ComputeNetworkLevel(0));
        Assert.True(SystemMonitorWidgetViewModel.ComputeNetworkLevel(1024 * 1024) > 0.5);
        Assert.Equal(1.0, SystemMonitorWidgetViewModel.ComputeNetworkLevel(100.0 * 1024 * 1024));
    }

    [Fact]
    public async Task StateStore_DismissPreservesSkinAndPosition()
    {
        var root = Path.Combine(Path.GetTempPath(), "PODO-SystemMonitor-Dismiss", Guid.NewGuid().ToString("N"));
        try
        {
            var paths = new AppPaths(root);
            var repository = new DrawerRepository(paths.DatabasePath);
            var drawerService = new DrawerService(paths, repository);
            await drawerService.InitializeAsync();

            var store = new SystemMonitorWidgetStateStore(drawerService);
            SystemMonitorWidgetState? observed = null;
            store.StateChanged += (_, s) => observed = s;

            await store.SaveAsync(new SystemMonitorWidgetState(
                IsVisible: true,
                Left: 960,
                Top: 40,
                IsLocked: false,
                IsCompact: false,
                IsTopmost: false,
                Skin: SystemMonitorSkin.WaveHud,
                IsHudDrawerExpanded: true));

            await store.SaveAsync(new SystemMonitorWidgetState(
                IsVisible: false,
                Left: 960,
                Top: 40,
                IsLocked: false,
                IsCompact: false,
                IsTopmost: false,
                Skin: SystemMonitorSkin.WaveHud,
                IsHudDrawerExpanded: true));

            Assert.NotNull(observed);
            Assert.False(observed!.IsVisible);
            Assert.Equal(SystemMonitorSkin.WaveHud, observed.Skin);
            Assert.Equal(960, observed.Left);
            Assert.True(observed.IsHudDrawerExpanded);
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
