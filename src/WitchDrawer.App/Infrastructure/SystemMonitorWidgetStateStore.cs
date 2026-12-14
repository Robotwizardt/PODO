using System.Text.Json;
using System.Text.Json.Serialization;
using WitchDrawer.Core.Services;

namespace WitchDrawer.App.Infrastructure;

public sealed class SystemMonitorWidgetStateStore(DrawerService drawerService)
{
    internal const string SettingKey = "SystemMonitorWidget";
    private static readonly JsonSerializerOptions JsonOptions = CreateJsonOptions();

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

        var skin = Enum.IsDefined(state.Skin) ? state.Skin : SystemMonitorSkin.Bento;

        return state with
        {
            Left = left,
            Top = top,
            Skin = skin
        };
    }

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }
}
