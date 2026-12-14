namespace WitchDrawer.App.Infrastructure;

public enum SystemMonitorSkin
{
    Bento = 0,
    HaloRings = 1,
    Instrument = 2,
    WaveHud = 3
}

public sealed record SystemMonitorWidgetState(
    bool IsVisible,
    double? Left,
    double? Top,
    bool IsLocked,
    bool IsCompact,
    bool IsTopmost,
    SystemMonitorSkin Skin = SystemMonitorSkin.Bento,
    bool IsHudDrawerExpanded = false)
{
    public static SystemMonitorWidgetState Default { get; } = new(
        IsVisible: false,
        Left: null,
        Top: null,
        IsLocked: false,
        IsCompact: false,
        IsTopmost: false,
        Skin: SystemMonitorSkin.Bento,
        IsHudDrawerExpanded: false);
}
