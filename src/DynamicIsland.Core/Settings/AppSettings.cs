namespace DynamicIsland.Core.Settings;

public enum AccentMode
{
    DynamicFromArtwork,
    Custom
}

public enum AnimationSpeed
{
    Slow,
    Normal,
    Fast,
    ReducedMotion
}

public enum IdleStyle
{
    MinimalPill,
    UltraSlimNotch,
    AutoHideWhenIdle
}

public enum PillSurfaceStyle
{
    SmokedGlass,
    OledBlack,
    TranslucentGlass
}

public enum FullscreenPolicy
{
    HideOnIslandMonitor,
    HideAlways,
    NeverHide
}

public sealed class AppSettings
{
    // Position & Display
    public string TargetMonitorId { get; set; } = "primary";
    public double OffsetX { get; set; } = 0.0;
    public double OffsetY { get; set; } = 8.0;
    public double Scale { get; set; } = 1.0;

    // Appearance
    public double Opacity { get; set; } = 0.94;
    public AccentMode AccentMode { get; set; } = AccentMode.DynamicFromArtwork;
    public string CustomAccentHex { get; set; } = "#64B5F6";
    public AnimationSpeed AnimationSpeed { get; set; } = AnimationSpeed.Normal;
    public IdleStyle IdleStyle { get; set; } = IdleStyle.MinimalPill;
    public PillSurfaceStyle SurfaceStyle { get; set; } = PillSurfaceStyle.SmokedGlass;

    // Behavior
    public bool ExpandOnHover { get; set; } = true;
    public int HoverDwellMs { get; set; } = 200;
    public bool ExpandOnClick { get; set; } = true;
    public bool AutoExpandOnTrackChange { get; set; } = true;
    public bool AutoExpandOnSessionChange { get; set; } = true;
    public int AutoExpandDurationMs { get; set; } = 3200;
    public int PausedCollapseDelaySec { get; set; } = 15;
    public FullscreenPolicy FullscreenPolicy { get; set; } = FullscreenPolicy.HideOnIslandMonitor;
    public bool LaunchAtStartup { get; set; } = false;
    public string ToggleVisibilityHotkey { get; set; } = "Ctrl+Alt+I";
    public bool DoNotDisturb { get; set; } = false;

    // Apps
    public List<string> IgnoredAppIds { get; set; } = [];

    // Secondary Modules
    public bool ShowIdleClock { get; set; } = true;
    public bool ShowBatteryModule { get; set; } = true;
    public bool ShowBrightnessControl { get; set; } = true;
    public bool ShowVolumeHud { get; set; } = true;
    public bool ShowQuickActions { get; set; } = true;

    public AppSettings Clone()
    {
        return new AppSettings
        {
            TargetMonitorId = TargetMonitorId,
            OffsetX = OffsetX,
            OffsetY = OffsetY,
            Scale = Scale,
            Opacity = Opacity,
            AccentMode = AccentMode,
            CustomAccentHex = CustomAccentHex,
            AnimationSpeed = AnimationSpeed,
            IdleStyle = IdleStyle,
            SurfaceStyle = SurfaceStyle,
            ExpandOnHover = ExpandOnHover,
            HoverDwellMs = HoverDwellMs,
            ExpandOnClick = ExpandOnClick,
            AutoExpandOnTrackChange = AutoExpandOnTrackChange,
            AutoExpandOnSessionChange = AutoExpandOnSessionChange,
            AutoExpandDurationMs = AutoExpandDurationMs,
            PausedCollapseDelaySec = PausedCollapseDelaySec,
            FullscreenPolicy = FullscreenPolicy,
            LaunchAtStartup = LaunchAtStartup,
            ToggleVisibilityHotkey = ToggleVisibilityHotkey,
            DoNotDisturb = DoNotDisturb,
            IgnoredAppIds = [.. IgnoredAppIds],
            ShowIdleClock = ShowIdleClock,
            ShowBatteryModule = ShowBatteryModule,
            ShowBrightnessControl = ShowBrightnessControl,
            ShowVolumeHud = ShowVolumeHud,
            ShowQuickActions = ShowQuickActions
        };
    }

    public void Normalize()
    {
        TargetMonitorId = string.IsNullOrWhiteSpace(TargetMonitorId) ? "primary" : TargetMonitorId.Trim();
        OffsetX = Math.Clamp(OffsetX, -800.0, 800.0);
        OffsetY = Math.Clamp(OffsetY, 0.0, 120.0);
        Scale = Math.Clamp(Scale, 0.85, 1.35);
        Opacity = Math.Clamp(Opacity, 0.65, 1.0);
        HoverDwellMs = Math.Clamp(HoverDwellMs, 0, 1000);
        AutoExpandDurationMs = Math.Clamp(AutoExpandDurationMs, 1000, 10000);
        PausedCollapseDelaySec = Math.Clamp(PausedCollapseDelaySec, 3, 120);

        if (string.IsNullOrWhiteSpace(CustomAccentHex) || !CustomAccentHex.StartsWith('#') || (CustomAccentHex.Length != 7 && CustomAccentHex.Length != 9))
            CustomAccentHex = "#64B5F6";

        if (string.IsNullOrWhiteSpace(ToggleVisibilityHotkey))
            ToggleVisibilityHotkey = "Ctrl+Alt+I";

        IgnoredAppIds = IgnoredAppIds
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public bool IsAppIgnored(string? appId)
    {
        if (string.IsNullOrWhiteSpace(appId) || IgnoredAppIds.Count == 0)
            return false;

        return IgnoredAppIds.Any(ignored =>
            appId.Contains(ignored, StringComparison.OrdinalIgnoreCase));
    }
}
