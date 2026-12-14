using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace WitchDrawer.App.Infrastructure;

/// <summary>
/// Owns semantic application brushes. Views should consume these resources instead of choosing
/// a per-screen color; replacing a resource keeps theme changes live through DynamicResource.
/// </summary>
public static class AppThemeManager
{
    private static AppTheme _currentTheme = AppTheme.Glass;
    private static bool _useTransparentCrystalBoxes;

    private static readonly IReadOnlyDictionary<string, string> TransparentCrystalBoxColors =
        new Dictionary<string, string>
        {
            ["WindowFallbackBrush"] = "#FFF4F7FB",
            ["AppBackgroundBrush"] = "#66FFFFFF",
            ["PanelBrush"] = "#80FFFFFF",
            ["PanelAltBrush"] = "#5CEFF3F9",
            ["BorderBrushSoft"] = "#1A0F172A",
            ["TextPrimaryBrush"] = "#FF131A26",
            ["TextMutedBrush"] = "#FF4D5B6E",
            ["AccentBrush"] = "#FF1D64EC",
            ["AccentHoverBrush"] = "#FF1752C9",
            ["AccentPressedBrush"] = "#FF1342A6",
            ["AccentSoftBrush"] = "#241D64EC",
            ["SelectionBackgroundBrush"] = "#241D64EC",
            ["SelectionForegroundBrush"] = "#FF164EB8",
            ["OnAccentBrush"] = "#FFFFFFFF",
            ["GlassSurfaceBrush"] = "#78FFFFFF",
            ["AcrylicSurfaceBrush"] = "#C2FCFDFF",
            ["DrawerSecondarySurfaceBrush"] = "#8CF4F7FC",
            ["ProjectAttachmentChevronBrush"] = "#FF1D64EC",
            ["GlassInnerBrush"] = "#4DFFFFFF",
            ["AcrylicInnerBrush"] = "#73FFFFFF",
            ["GlassStrokeBrush"] = "#240F172A",
            ["AcrylicStrokeBrush"] = "#2E0F172A",
            ["GlassHighlightBrush"] = "#66FFFFFF",
            ["GlassControlBrush"] = "#66FFFFFF",
            ["AcrylicHoverBrush"] = "#8CFFFFFF",
            ["AmbientCyanBrush"] = "#181D64EC",
            ["AmbientVioletBrush"] = "#144F46E5",
            ["AmbientPeachBrush"] = "#10F472B6",
            ["FocusRingBrush"] = "#FF1D64EC",
            ["PositiveBrush"] = "#FF15803D",
            ["PositiveSoftBrush"] = "#2115803D",
            ["DangerBrush"] = "#FFDC2626",
            ["DangerSoftBrush"] = "#1FDC2626",
            ["HoverBrush"] = "#140F172A",
            ["CardShadowBrush"] = "#180F172A",
            ["DropZoneBrush"] = "#241D64EC",
            ["WindowOverlayBrush"] = "#240F172A",
            ["ScrimBrush"] = "#300F172A",
            ["SwitchTrackOffBrush"] = "#380F172A",
            ["SwitchThumbBrush"] = "#FFFFFFFF",
            ["MonitorSurfaceBrush"] = "#80FFFFFF",
            ["MonitorDockSurfaceBrush"] = "#6EFFFFFF",
            ["MonitorChassisBrush"] = "#99F6F9FD",
            ["MonitorTileBrush"] = "#59FFFFFF",
            ["MonitorChassisCellBrush"] = "#52FFFFFF",
            ["MonitorCpuBrush"] = "#FF1D64EC",
            ["MonitorRamBrush"] = "#FF6355E6",
            ["MonitorRamSoftBrush"] = "#286355E6",
            ["MonitorDiskBrush"] = "#FF0D9488",
            ["MonitorDiskSoftBrush"] = "#280D9488",
            ["MonitorWarnBrush"] = "#FFD97706",
            ["MonitorWarnSoftBrush"] = "#2CD97706",
            ["MonitorSignalRedBrush"] = "#FFDC2626",
            ["MonitorTrackBrush"] = "#1E0F172A",
            ["MonitorTickBrush"] = "#300F172A",
            ["MonitorSegmentOnBrush"] = "#FF152033",
            ["MonitorSegmentOffBrush"] = "#220F172A",
            ["MonitorHoverCapsuleBrush"] = "#D6FFFFFF"
        };

    public static event EventHandler<AppTheme>? ThemeChanged;

    public static event EventHandler<bool>? CrystalBoxTransparencyChanged;

    /// <summary>Raised when Windows high-contrast mode changes while the app is running.</summary>
    public static event EventHandler<bool>? HighContrastChanged;

    public static AppTheme CurrentTheme => _currentTheme;

    public static bool UseTransparentCrystalBoxes => _useTransparentCrystalBoxes;

    public static bool IsHighContrast => SystemParameters.HighContrast;

    static AppThemeManager()
    {
        SystemParameters.StaticPropertyChanged += OnSystemParametersChanged;
    }

    public static void Apply(AppTheme theme)
    {
        _currentTheme = theme;
        ApplyMotionResources();

        if (SystemParameters.HighContrast)
        {
            ApplyHighContrastResources();
        }
        else if (theme == AppTheme.Glass)
        {
            ApplyColors(
                ("ControlCenterSurfaceBrush", "#E014161A"),
                ("WindowFallbackBrush", "#FF121418"),
                ("AppBackgroundBrush", "#B8101216"),
                ("PanelBrush", "#D61F2229"),
                ("PanelAltBrush", "#C7191C22"),
                ("BorderBrushSoft", "#16FFFFFF"),
                ("TextPrimaryBrush", "#FFF2F4F8"),
                ("TextMutedBrush", "#FF8E97A6"),
                ("AccentBrush", "#FF4DA3FF"),
                ("AccentHoverBrush", "#FF6BB4FF"),
                ("AccentPressedBrush", "#FF328CEB"),
                ("AccentSoftBrush", "#244DA3FF"),
                ("SelectionBackgroundBrush", "#244DA3FF"),
                ("SelectionForegroundBrush", "#FF8CC4FF"),
                ("OnAccentBrush", "#FF09111C"),
                ("GlassSurfaceBrush", "#C2181B21"),
                ("AcrylicSurfaceBrush", "#E6181B20"),
                ("DrawerSecondarySurfaceBrush", "#DB15181E"),
                ("ProjectAttachmentChevronBrush", "#FF7C8CFF"),
                ("GlassInnerBrush", "#0AFFFFFF"),
                ("AcrylicInnerBrush", "#12FFFFFF"),
                ("GlassStrokeBrush", "#17FFFFFF"),
                ("AcrylicStrokeBrush", "#21FFFFFF"),
                ("GlassHighlightBrush", "#12FFFFFF"),
                ("GlassControlBrush", "#0EFFFFFF"),
                ("AcrylicHoverBrush", "#18FFFFFF"),
                ("AmbientCyanBrush", "#1A4DA3FF"),
                ("AmbientVioletBrush", "#146366F1"),
                ("AmbientPeachBrush", "#12F472B6"),
                ("FocusRingBrush", "#FF8CC4FF"),
                ("PositiveBrush", "#FF34C759"),
                ("PositiveSoftBrush", "#2434C759"),
                ("DangerBrush", "#FFFF5F57"),
                ("DangerSoftBrush", "#24FF5F57"),
                ("HoverBrush", "#13FFFFFF"),
                ("CardShadowBrush", "#66000000"),
                ("DropZoneBrush", "#1A4DA3FF"),
                ("WindowOverlayBrush", "#4D080A0E"),
                ("ScrimBrush", "#7A000000"),
                ("SwitchTrackOffBrush", "#29FFFFFF"),
                ("SwitchThumbBrush", "#FFF2F4F8"),
                ("MonitorSurfaceBrush", "#CC14171E"),
                ("MonitorDockSurfaceBrush", "#B8101319"),
                ("MonitorChassisBrush", "#E613151A"),
                ("MonitorTileBrush", "#0DFFFFFF"),
                ("MonitorChassisCellBrush", "#0AFFFFFF"),
                ("MonitorCpuBrush", "#FF53A8FF"),
                ("MonitorRamBrush", "#FF9B8AFB"),
                ("MonitorRamSoftBrush", "#2E9B8AFB"),
                ("MonitorDiskBrush", "#FF2DD4BF"),
                ("MonitorDiskSoftBrush", "#2B2DD4BF"),
                ("MonitorWarnBrush", "#FFFBBF24"),
                ("MonitorWarnSoftBrush", "#33FBBF24"),
                ("MonitorSignalRedBrush", "#FFFF3B30"),
                ("MonitorTrackBrush", "#1AFFFFFF"),
                ("MonitorTickBrush", "#2EFFFFFF"),
                ("MonitorSegmentOnBrush", "#FFE6ECF5"),
                ("MonitorSegmentOffBrush", "#1AFFFFFF"),
                ("MonitorHoverCapsuleBrush", "#EB151820"));
        }
        else if (theme == AppTheme.Crystal)
        {
            ApplyColors(
                ("ControlCenterSurfaceBrush", "#B8F8FAFD"),
                ("WindowFallbackBrush", "#FFF4F7FB"),
                ("AppBackgroundBrush", "#85FFFFFF"),
                ("PanelBrush", "#B3FFFFFF"),
                ("PanelAltBrush", "#99F2F6FC"),
                ("BorderBrushSoft", "#1A0F172A"),
                ("TextPrimaryBrush", "#FF131A26"),
                ("TextMutedBrush", "#FF4D5B6E"),
                ("AccentBrush", "#FF1D64EC"),
                ("AccentHoverBrush", "#FF1752C9"),
                ("AccentPressedBrush", "#FF1342A6"),
                ("AccentSoftBrush", "#211D64EC"),
                ("SelectionBackgroundBrush", "#211D64EC"),
                ("SelectionForegroundBrush", "#FF164EB8"),
                ("OnAccentBrush", "#FFFFFFFF"),
                ("GlassSurfaceBrush", "#8CFFFFFF"),
                ("AcrylicSurfaceBrush", "#CCFCFDFF"),
                ("DrawerSecondarySurfaceBrush", "#B8F4F7FC"),
                ("ProjectAttachmentChevronBrush", "#FF1D64EC"),
                ("GlassInnerBrush", "#57FFFFFF"),
                ("AcrylicInnerBrush", "#7AFFFFFF"),
                ("GlassStrokeBrush", "#1C0F172A"),
                ("AcrylicStrokeBrush", "#260F172A"),
                ("GlassHighlightBrush", "#78FFFFFF"),
                ("GlassControlBrush", "#7AFFFFFF"),
                ("AcrylicHoverBrush", "#A6FFFFFF"),
                ("AmbientCyanBrush", "#1A1D64EC"),
                ("AmbientVioletBrush", "#144F46E5"),
                ("AmbientPeachBrush", "#10F472B6"),
                ("FocusRingBrush", "#FF1D64EC"),
                ("PositiveBrush", "#FF15803D"),
                ("PositiveSoftBrush", "#2115803D"),
                ("DangerBrush", "#FFDC2626"),
                ("DangerSoftBrush", "#1FDC2626"),
                ("HoverBrush", "#100F172A"),
                ("CardShadowBrush", "#1A0F172A"),
                ("DropZoneBrush", "#241D64EC"),
                ("WindowOverlayBrush", "#240F172A"),
                ("ScrimBrush", "#330F172A"),
                ("SwitchTrackOffBrush", "#380F172A"),
                ("SwitchThumbBrush", "#FFFFFFFF"),
                ("MonitorSurfaceBrush", "#A3FFFFFF"),
                ("MonitorDockSurfaceBrush", "#8CFFFFFF"),
                ("MonitorChassisBrush", "#B8F6F9FD"),
                ("MonitorTileBrush", "#66FFFFFF"),
                ("MonitorChassisCellBrush", "#5CFFFFFF"),
                ("MonitorCpuBrush", "#FF1D64EC"),
                ("MonitorRamBrush", "#FF6355E6"),
                ("MonitorRamSoftBrush", "#286355E6"),
                ("MonitorDiskBrush", "#FF0D9488"),
                ("MonitorDiskSoftBrush", "#280D9488"),
                ("MonitorWarnBrush", "#FFD97706"),
                ("MonitorWarnSoftBrush", "#2CD97706"),
                ("MonitorSignalRedBrush", "#FFDC2626"),
                ("MonitorTrackBrush", "#1E0F172A"),
                ("MonitorTickBrush", "#300F172A"),
                ("MonitorSegmentOnBrush", "#FF152033"),
                ("MonitorSegmentOffBrush", "#220F172A"),
                ("MonitorHoverCapsuleBrush", "#DEFFFFFF"));
        }
        else
        {
            ApplyColors(
                ("ControlCenterSurfaceBrush", "#EBF6F7FA"),
                ("WindowFallbackBrush", "#FFF6F7FA"),
                ("AppBackgroundBrush", "#E0F9FAFC"),
                ("PanelBrush", "#F5FFFFFF"),
                ("PanelAltBrush", "#E0EFF2F7"),
                ("BorderBrushSoft", "#160F172A"),
                ("TextPrimaryBrush", "#FF14181F"),
                ("TextMutedBrush", "#FF646E7D"),
                ("AccentBrush", "#FF2563EB"),
                ("AccentHoverBrush", "#FF1D4ED8"),
                ("AccentPressedBrush", "#FF1E40AF"),
                ("AccentSoftBrush", "#1A2563EB"),
                ("SelectionBackgroundBrush", "#1A2563EB"),
                ("SelectionForegroundBrush", "#FF1D4ED8"),
                ("OnAccentBrush", "#FFFFFFFF"),
                ("GlassSurfaceBrush", "#DBFAFBFE"),
                ("AcrylicSurfaceBrush", "#F0FCFDFF"),
                ("DrawerSecondarySurfaceBrush", "#E6F8FAFD"),
                ("ProjectAttachmentChevronBrush", "#FF2563EB"),
                ("GlassInnerBrush", "#070F172A"),
                ("AcrylicInnerBrush", "#0D0F172A"),
                ("GlassStrokeBrush", "#170F172A"),
                ("AcrylicStrokeBrush", "#210F172A"),
                ("GlassHighlightBrush", "#80FFFFFF"),
                ("GlassControlBrush", "#0A0F172A"),
                ("AcrylicHoverBrush", "#120F172A"),
                ("AmbientCyanBrush", "#142563EB"),
                ("AmbientVioletBrush", "#126366F1"),
                ("AmbientPeachBrush", "#10EC4899"),
                ("FocusRingBrush", "#FF2563EB"),
                ("PositiveBrush", "#FF16803C"),
                ("PositiveSoftBrush", "#1C16803C"),
                ("DangerBrush", "#FFDC2626"),
                ("DangerSoftBrush", "#1ADC2626"),
                ("HoverBrush", "#0E0F172A"),
                ("CardShadowBrush", "#1A0F172A"),
                ("DropZoneBrush", "#142563EB"),
                ("WindowOverlayBrush", "#240F172A"),
                ("ScrimBrush", "#380F172A"),
                ("SwitchTrackOffBrush", "#2E0F172A"),
                ("SwitchThumbBrush", "#FFFFFFFF"),
                ("MonitorSurfaceBrush", "#E6FAFBFE"),
                ("MonitorDockSurfaceBrush", "#D6FAFBFE"),
                ("MonitorChassisBrush", "#F0F4F5F8"),
                ("MonitorTileBrush", "#0B0F172A"),
                ("MonitorChassisCellBrush", "#080F172A"),
                ("MonitorCpuBrush", "#FF2563EB"),
                ("MonitorRamBrush", "#FF6D5CE7"),
                ("MonitorRamSoftBrush", "#246D5CE7"),
                ("MonitorDiskBrush", "#FF0D9488"),
                ("MonitorDiskSoftBrush", "#240D9488"),
                ("MonitorWarnBrush", "#FFD97706"),
                ("MonitorWarnSoftBrush", "#2AD97706"),
                ("MonitorSignalRedBrush", "#FFE12D24"),
                ("MonitorTrackBrush", "#180F172A"),
                ("MonitorTickBrush", "#290F172A"),
                ("MonitorSegmentOnBrush", "#FF1B2230"),
                ("MonitorSegmentOffBrush", "#1C0F172A"),
                ("MonitorHoverCapsuleBrush", "#F5FFFFFF"));
        }

        ThemeChanged?.Invoke(null, theme);
    }

    public static void SetCrystalBoxTransparency(bool enabled)
    {
        if (_useTransparentCrystalBoxes == enabled)
        {
            return;
        }

        _useTransparentCrystalBoxes = enabled;
        CrystalBoxTransparencyChanged?.Invoke(null, enabled);
    }

    public static void ApplyDesktopBoxResources(ResourceDictionary resources)
    {
        ArgumentNullException.ThrowIfNull(resources);

        foreach (var key in TransparentCrystalBoxColors.Keys)
        {
            resources.Remove(key);
        }

        // High contrast intentionally never opts into translucent per-window overrides.
        if (IsHighContrast || _currentTheme != AppTheme.Crystal || !_useTransparentCrystalBoxes)
        {
            return;
        }

        foreach (var (key, color) in TransparentCrystalBoxColors)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
            brush.Freeze();
            resources[key] = brush;
        }
    }

    public static void ApplyToWindow(Window window) =>
        ApplyToWindow(window, WindowBackdropKind.Automatic);

    public static void ApplyToWindow(Window window, WindowBackdropKind backdropKind)
    {
        ArgumentNullException.ThrowIfNull(window);

        var nativeBackdropApplied = WindowBackdropManager.TryApply(window, _currentTheme, backdropKind);

        var resources = Application.Current?.Resources;
        var fallbackBrush = resources?["WindowFallbackBrush"] as Brush
            ?? resources?["AppBackgroundBrush"] as Brush
            ?? SystemColors.WindowBrush;
        var foregroundBrush = resources?["TextPrimaryBrush"] as Brush
            ?? SystemColors.WindowTextBrush;

        // Layered windows cannot expose a DWM backdrop and therefore keep their transparent
        // chrome. Normal windows use a transparent client surface only when the requested
        // native backdrop can actually paint behind it; Windows 10, Moe and failed-DWM paths
        // retain an opaque fallback instead of exposing an undefined desktop colour.
        window.Background = window.AllowsTransparency || nativeBackdropApplied
            ? Brushes.Transparent
            : fallbackBrush;
        window.Foreground = foregroundBrush;
    }

    private static void ApplyHighContrastResources()
    {
        ApplyBrushes(
            ("ControlCenterSurfaceBrush", SystemColors.WindowBrush),
            ("WindowFallbackBrush", SystemColors.WindowBrush),
            ("AppBackgroundBrush", SystemColors.WindowBrush),
            ("PanelBrush", SystemColors.ControlBrush),
            ("PanelAltBrush", SystemColors.ControlBrush),
            ("BorderBrushSoft", SystemColors.WindowTextBrush),
            ("TextPrimaryBrush", SystemColors.WindowTextBrush),
            ("TextMutedBrush", SystemColors.GrayTextBrush),
            ("AccentBrush", SystemColors.HighlightBrush),
            ("AccentHoverBrush", SystemColors.HighlightBrush),
            ("AccentPressedBrush", SystemColors.HighlightBrush),
            ("AccentSoftBrush", SystemColors.HighlightBrush),
            ("SelectionBackgroundBrush", SystemColors.HighlightBrush),
            ("SelectionForegroundBrush", SystemColors.HighlightTextBrush),
            ("OnAccentBrush", SystemColors.HighlightTextBrush),
            ("GlassSurfaceBrush", SystemColors.ControlBrush),
            ("AcrylicSurfaceBrush", SystemColors.ControlBrush),
            ("DrawerSecondarySurfaceBrush", SystemColors.ControlBrush),
            ("ProjectAttachmentChevronBrush", SystemColors.HighlightBrush),
            ("GlassInnerBrush", SystemColors.ControlBrush),
            ("AcrylicInnerBrush", SystemColors.ControlBrush),
            ("GlassStrokeBrush", SystemColors.WindowTextBrush),
            ("AcrylicStrokeBrush", SystemColors.WindowTextBrush),
            ("GlassHighlightBrush", SystemColors.WindowTextBrush),
            ("GlassControlBrush", SystemColors.ControlBrush),
            ("AcrylicHoverBrush", SystemColors.ControlBrush),
            ("AmbientCyanBrush", SystemColors.ControlBrush),
            ("AmbientVioletBrush", SystemColors.ControlBrush),
            ("AmbientPeachBrush", SystemColors.ControlBrush),
            ("FocusRingBrush", SystemColors.HighlightBrush),
            ("PositiveBrush", SystemColors.WindowTextBrush),
            ("PositiveSoftBrush", SystemColors.ControlBrush),
            ("DangerBrush", SystemColors.WindowTextBrush),
            ("DangerSoftBrush", SystemColors.ControlBrush),
            ("HoverBrush", SystemColors.ControlBrush),
            ("CardShadowBrush", Brushes.Transparent),
            ("DropZoneBrush", SystemColors.ControlBrush),
            ("WindowOverlayBrush", SystemColors.WindowBrush),
            ("ScrimBrush", SystemColors.WindowBrush),
            ("SwitchTrackOffBrush", SystemColors.ControlBrush),
            ("SwitchThumbBrush", SystemColors.WindowTextBrush),
            ("MonitorSurfaceBrush", SystemColors.ControlBrush),
            ("MonitorDockSurfaceBrush", SystemColors.ControlBrush),
            ("MonitorChassisBrush", SystemColors.WindowBrush),
            ("MonitorTileBrush", SystemColors.ControlBrush),
            ("MonitorChassisCellBrush", SystemColors.ControlBrush),
            ("MonitorCpuBrush", SystemColors.HighlightBrush),
            ("MonitorRamBrush", SystemColors.HighlightBrush),
            ("MonitorRamSoftBrush", SystemColors.ControlBrush),
            ("MonitorDiskBrush", SystemColors.HighlightBrush),
            ("MonitorDiskSoftBrush", SystemColors.ControlBrush),
            ("MonitorWarnBrush", SystemColors.HighlightBrush),
            ("MonitorWarnSoftBrush", SystemColors.ControlBrush),
            ("MonitorSignalRedBrush", SystemColors.HighlightBrush),
            ("MonitorTrackBrush", SystemColors.GrayTextBrush),
            ("MonitorTickBrush", SystemColors.GrayTextBrush),
            ("MonitorSegmentOnBrush", SystemColors.HighlightBrush),
            ("MonitorSegmentOffBrush", SystemColors.GrayTextBrush),
            ("MonitorHoverCapsuleBrush", SystemColors.WindowBrush));
    }

    private static void ApplyColors(params (string Key, string Color)[] colors)
    {
        foreach (var (key, color) in colors)
        {
            SetColor(key, color);
        }
    }

    private static void ApplyBrushes(params (string Key, Brush Brush)[] brushes)
    {
        foreach (var (key, brush) in brushes)
        {
            SetBrush(key, brush);
        }
    }

    private static void OnSystemParametersChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(SystemParameters.HighContrast)
            or nameof(SystemParameters.ClientAreaAnimation)
            or null))
        {
            return;
        }

        var highContrastChanged = e.PropertyName is nameof(SystemParameters.HighContrast) or null;
        var highContrast = SystemParameters.HighContrast;
        Apply(_currentTheme);
        if (highContrastChanged)
        {
            HighContrastChanged?.Invoke(null, highContrast);
        }
    }

    private static void ApplyMotionResources()
    {
        var duration = WindowMotion.AreAnimationsEnabled
            ? new Duration(TimeSpan.FromMilliseconds(180))
            : new Duration(TimeSpan.Zero);
        var fastDuration = WindowMotion.AreAnimationsEnabled
            ? new Duration(TimeSpan.FromMilliseconds(120))
            : new Duration(TimeSpan.Zero);
        SetResource("MotionDuration", duration);
        SetResource("MotionDurationFast", fastDuration);
    }

    private static void SetColor(string key, string color)
    {
        SetBrush(key, new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)));
    }

    private static void SetBrush(string key, Brush brush)
    {
        if (Application.Current is not null)
        {
            Application.Current.Resources[key] = brush;
        }
    }

    private static void SetResource(string key, object value)
    {
        if (Application.Current is not null)
        {
            Application.Current.Resources[key] = value;
        }
    }
}
