namespace WitchDrawer.App.Infrastructure;

public sealed record SystemMonitorWidgetState(
    bool IsVisible,
    double? Left,
    double? Top,
    bool IsLocked,
    bool IsCompact,
    bool IsTopmost)
{
    public static SystemMonitorWidgetState Default { get; } = new(
        IsVisible: false,
        Left: null,
        Top: null,
        IsLocked: false,
        IsCompact: false,
        IsTopmost: false);
}
