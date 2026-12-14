using System.Text.Json;
using WitchDrawer.Core.Services;

namespace WitchDrawer.App.Infrastructure;

public sealed class SystemMonitorWidgetStateStore(DrawerService drawerService)
{
    internal const string SettingKey = "SystemMonitorWidget";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public event EventHandler<SystemMonitorWidgetState>? StateChanged;

    public async Task<SystemMonitorWidgetState> LoadAsync(
        CancellationToken cancellationToken = default)
    {
        var saved = await drawerService.GetSettingAsync(SettingKey, cancellationToken);
        if (string.IsNullOrWhiteSpace(saved))
        {
            return SystemMonitorWidgetState.Default;
        }

        try
        {
            return Normalize(
                JsonSerializer.Deserialize<SystemMonitorWidgetState>(saved, JsonOptions));
        }
        catch (JsonException)
        {
            return SystemMonitorWidgetState.Default;
        }
    }

    public async Task SaveAsync(
        SystemMonitorWidgetState state,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(state);
        var normalized = Normalize(state);
        await drawerService.SetSettingAsync(
            SettingKey,
            JsonSerializer.Serialize(normalized, JsonOptions),
            cancellationToken);
        StateChanged?.Invoke(this, normalized);
    }

    internal static SystemMonitorWidgetState Normalize(SystemMonitorWidgetState? state)
    {
        if (state is null)
        {
            return SystemMonitorWidgetState.Default;
        }

        double? left = state.Left is double l && double.IsFinite(l) ? l : null;
        double? top = state.Top is double t && double.IsFinite(t) ? t : null;
        if (left is null || top is null)
        {
            left = null;
            top = null;
        }

        return state with
        {
            Left = left,
            Top = top
        };
    }
}
