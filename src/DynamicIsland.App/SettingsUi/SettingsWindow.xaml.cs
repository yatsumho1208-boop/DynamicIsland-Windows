using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DynamicIsland.Core.Settings;
using DynamicIsland.Platform.Audio;
using DynamicIsland.Platform.Media;
using DynamicIsland.Platform.SystemServices;
using DynamicIsland.Platform.Windowing;

namespace DynamicIsland.App.SettingsUi;

public partial class SettingsWindow : Window
{
    private AppSettings _settings;
    private readonly MonitorService _monitorService;
    private readonly GsmtcMediaService _mediaService;
    private readonly WasapiAudioService _audioService;
    private readonly BrightnessService _brightnessService;
    private readonly BatteryService _batteryService;
    private readonly StartMenuShortcutService _startMenuService;
    private readonly Action<AppSettings> _applyAction;
    private bool _loading = true;

    public SettingsWindow(
        AppSettings currentSettings,
        MonitorService monitorService,
        GsmtcMediaService mediaService,
        WasapiAudioService audioService,
        BrightnessService brightnessService,
        BatteryService batteryService,
        StartMenuShortcutService startMenuService,
        Action<AppSettings> applyAction)
    {
        InitializeComponent();

        _settings = currentSettings.Clone();
        _monitorService = monitorService;
        _mediaService = mediaService;
        _audioService = audioService;
        _brightnessService = brightnessService;
        _batteryService = batteryService;
        _startMenuService = startMenuService;
        _applyAction = applyAction;

        PopulateCombos();
        LoadFromSettings(_settings);
        PopulateDetectedApps();
        PopulateDiagnostics();

        Loaded += (_, _) => _loading = false;
    }

    private void PopulateCombos()
    {
        _loading = true;

        MonitorCombo.Items.Clear();
        MonitorCombo.Items.Add(new ComboBoxItem { Content = "Primary Display (Automatic)", Tag = "primary" });
        foreach (var m in _monitorService.GetMonitors())
        {
            MonitorCombo.Items.Add(new ComboBoxItem { Content = m.FriendlyName, Tag = m.Id });
        }

        SurfaceStyleCombo.ItemsSource = new[]
        {
            new ComboBoxItem { Content = "Smoked Glass (Soft dark gradient)", Tag = PillSurfaceStyle.SmokedGlass },
            new ComboBoxItem { Content = "OLED Black (Deep high contrast)", Tag = PillSurfaceStyle.OledBlack },
            new ComboBoxItem { Content = "Translucent Glass (Lighter blend)", Tag = PillSurfaceStyle.TranslucentGlass }
        };

        IdleStyleCombo.ItemsSource = new[]
        {
            new ComboBoxItem { Content = "Minimal Pill (with optional clock/battery)", Tag = IdleStyle.MinimalPill },
            new ComboBoxItem { Content = "Ultra-Slim Top Notch", Tag = IdleStyle.UltraSlimNotch },
            new ComboBoxItem { Content = "Auto-Hide When Nothing Plays", Tag = IdleStyle.AutoHideWhenIdle }
        };

        AnimSpeedCombo.ItemsSource = new[]
        {
            new ComboBoxItem { Content = "Slow & Fluid", Tag = AnimationSpeed.Slow },
            new ComboBoxItem { Content = "Normal (Recommended)", Tag = AnimationSpeed.Normal },
            new ComboBoxItem { Content = "Fast & Snappy", Tag = AnimationSpeed.Fast },
            new ComboBoxItem { Content = "Reduced Motion", Tag = AnimationSpeed.ReducedMotion }
        };

        AccentModeCombo.ItemsSource = new[]
        {
            new ComboBoxItem { Content = "Dynamic from Album Artwork", Tag = AccentMode.DynamicFromArtwork },
            new ComboBoxItem { Content = "Custom Hex Color", Tag = AccentMode.Custom }
        };

        FullscreenCombo.ItemsSource = new[]
        {
            new ComboBoxItem { Content = "Hide when fullscreen on Island monitor", Tag = FullscreenPolicy.HideOnIslandMonitor },
            new ComboBoxItem { Content = "Hide when fullscreen on any monitor", Tag = FullscreenPolicy.HideAlways },
            new ComboBoxItem { Content = "Never auto-hide for fullscreen", Tag = FullscreenPolicy.NeverHide }
        };

        _loading = false;
    }

    private void LoadFromSettings(AppSettings s)
    {
        _loading = true;

        SelectByTag(MonitorCombo, s.TargetMonitorId);
        OffsetXSlider.Value = s.OffsetX;
        OffsetYSlider.Value = s.OffsetY;
        ScaleSlider.Value = Math.Round(s.Scale * 100);
        StartupCheck.IsChecked = s.LaunchAtStartup;
        StartMenuCheck.IsChecked = _startMenuService.IsEnabled();
        HotkeyBox.Text = s.ToggleVisibilityHotkey;

        OpacitySlider.Value = Math.Round(s.Opacity * 100);
        SelectByTag(SurfaceStyleCombo, s.SurfaceStyle);
        SelectByTag(IdleStyleCombo, s.IdleStyle);
        SelectByTag(AnimSpeedCombo, s.AnimationSpeed);
        SelectByTag(AccentModeCombo, s.AccentMode);
        AccentHexBox.Text = s.CustomAccentHex;

        ExpandHoverCheck.IsChecked = s.ExpandOnHover;
        DwellSlider.Value = s.HoverDwellMs;
        ExpandClickCheck.IsChecked = s.ExpandOnClick;
        AutoTrackCheck.IsChecked = s.AutoExpandOnTrackChange;
        AutoSessionCheck.IsChecked = s.AutoExpandOnSessionChange;
        DndCheck.IsChecked = s.DoNotDisturb;
        AutoDurationSlider.Value = Math.Round(s.AutoExpandDurationMs / 100.0);
        PausedDelaySlider.Value = s.PausedCollapseDelaySec;
        SelectByTag(FullscreenCombo, s.FullscreenPolicy);

        IgnoredAppsBox.Text = string.Join(", ", s.IgnoredAppIds);

        ModClockCheck.IsChecked = s.ShowIdleClock;
        ModBatteryCheck.IsChecked = s.ShowBatteryModule;
        ModVolumeHudCheck.IsChecked = s.ShowVolumeHud;
        ModBrightnessCheck.IsChecked = s.ShowBrightnessControl;
        ModQuickActionsCheck.IsChecked = s.ShowQuickActions;

        UpdateValueLabels();
    }

    private void UpdateValueLabels()
    {
        if (OffsetXValue is null || OffsetYValue is null || ScaleValue is null ||
            OpacityValue is null || DwellValue is null || AutoDurationValue is null || PausedDelayValue is null)
            return;

        OffsetXValue.Text = $"{Math.Round(OffsetXSlider.Value)} px";
        OffsetYValue.Text = $"{Math.Round(OffsetYSlider.Value)} px";
        ScaleValue.Text = $"{Math.Round(ScaleSlider.Value)}%";
        OpacityValue.Text = $"{Math.Round(OpacitySlider.Value)}%";
        DwellValue.Text = $"{Math.Round(DwellSlider.Value)} ms";
        AutoDurationValue.Text = $"{AutoDurationSlider.Value / 10.0:0.0} s";
        PausedDelayValue.Text = $"{Math.Round(PausedDelaySlider.Value)} s";
    }

    private void PopulateDetectedApps()
    {
        DetectedAppsList.Children.Clear();
        var smtc = _mediaService.CurrentSessions;
        var audio = _audioService.AppSessions;

        if (smtc.Count == 0 && audio.Count == 0)
        {
            DetectedAppsList.Children.Add(new TextBlock
            {
                Text = "No active media or audio apps detected right now.",
                Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
                FontSize = 12
            });
            return;
        }

        foreach (var s in smtc)
        {
            DetectedAppsList.Children.Add(new TextBlock
            {
                Text = $"• {s.FriendlyAppName} — GSMTC ({s.Status}) | Seek: {(s.Capabilities.CanSeek ? "Yes" : "No")}",
                Foreground = new SolidColorBrush(Color.FromRgb(226, 232, 240)),
                FontSize = 12,
                Margin = new Thickness(0, 0, 0, 4)
            });
        }

        foreach (var a in audio.Where(x => x.IsActive && !smtc.Any(m => m.SourceAppUserModelId.Contains(x.ProcessName, StringComparison.OrdinalIgnoreCase))))
        {
            DetectedAppsList.Children.Add(new TextBlock
            {
                Text = $"• {a.DisplayName} — Audio Only (WASAPI {a.Percent}%, no SMTC playback controls)",
                Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
                FontSize = 12,
                Margin = new Thickness(0, 0, 0, 4)
            });
        }
    }

    private void PopulateDiagnostics()
    {
        var bat = _batteryService.Current;
        DiagBatteryText.Text = bat.HasBattery
            ? $"Battery: {bat.Percent}% ({(bat.IsCharging ? "Charging" : "Discharging")})"
            : "Battery: Not present (desktop power)";

        var b = _brightnessService.Current;
        DiagBrightnessText.Text = b.IsSupported
            ? $"Brightness: Supported via {b.Source} ({b.Level}%) — {b.Details}"
            : $"Brightness: Unsupported — {b.Details}";

        var master = _audioService.MasterVolume;
        DiagAudioText.Text = master.IsAvailable
            ? $"Audio Output: {master.DeviceName} ({Math.Round(master.Level * 100)}%{(master.IsMuted ? ", Muted" : "")})"
            : "Audio Output: Unavailable";

        DiagMediaText.Text = $"Active GSMTC Sessions: {_mediaService.CurrentSessions.Count} | Active WASAPI Apps: {_audioService.AppSessions.Count(a => a.IsActive)}";
    }

    private void PushChanges()
    {
        if (_loading || !IsLoaded) return;

        UpdateValueLabels();

        _settings.TargetMonitorId = GetSelectedTag<string>(MonitorCombo) ?? "primary";
        _settings.OffsetX = OffsetXSlider.Value;
        _settings.OffsetY = OffsetYSlider.Value;
        _settings.Scale = ScaleSlider.Value / 100.0;
        _settings.LaunchAtStartup = StartupCheck.IsChecked == true;
        _settings.ToggleVisibilityHotkey = string.IsNullOrWhiteSpace(HotkeyBox.Text) ? "Ctrl+Alt+I" : HotkeyBox.Text.Trim();

        _settings.Opacity = OpacitySlider.Value / 100.0;
        _settings.SurfaceStyle = GetSelectedTag<PillSurfaceStyle>(SurfaceStyleCombo);
        _settings.IdleStyle = GetSelectedTag<IdleStyle>(IdleStyleCombo);
        _settings.AnimationSpeed = GetSelectedTag<AnimationSpeed>(AnimSpeedCombo);
        _settings.AccentMode = GetSelectedTag<AccentMode>(AccentModeCombo);
        _settings.CustomAccentHex = AccentHexBox.Text.Trim();

        _settings.ExpandOnHover = ExpandHoverCheck.IsChecked == true;
        _settings.HoverDwellMs = (int)Math.Round(DwellSlider.Value);
        _settings.ExpandOnClick = ExpandClickCheck.IsChecked == true;
        _settings.AutoExpandOnTrackChange = AutoTrackCheck.IsChecked == true;
        _settings.AutoExpandOnSessionChange = AutoSessionCheck.IsChecked == true;
        _settings.DoNotDisturb = DndCheck.IsChecked == true;
        _settings.AutoExpandDurationMs = (int)Math.Round(AutoDurationSlider.Value * 100.0);
        _settings.PausedCollapseDelaySec = (int)Math.Round(PausedDelaySlider.Value);
        _settings.FullscreenPolicy = GetSelectedTag<FullscreenPolicy>(FullscreenCombo);

        _settings.IgnoredAppIds = IgnoredAppsBox.Text
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();

        _settings.ShowIdleClock = ModClockCheck.IsChecked == true;
        _settings.ShowBatteryModule = ModBatteryCheck.IsChecked == true;
        _settings.ShowVolumeHud = ModVolumeHudCheck.IsChecked == true;
        _settings.ShowBrightnessControl = ModBrightnessCheck.IsChecked == true;
        _settings.ShowQuickActions = ModQuickActionsCheck.IsChecked == true;

        _applyAction(_settings.Clone());
        StatusText.Text = "Saved & applied";
    }

    private void SettingControl_Changed(object sender, RoutedEventArgs e) => PushChanges();
    private void SettingControl_LostFocus(object sender, RoutedEventArgs e) => PushChanges();

    private void StartMenuCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading || !IsLoaded) return;
        _startMenuService.SetEnabled(StartMenuCheck.IsChecked == true);
        StatusText.Text = StartMenuCheck.IsChecked == true
            ? "Added to Windows Search"
            : "Removed from Start Menu";
    }

    private void ResetDefaults_Click(object sender, RoutedEventArgs e)
    {
        _loading = true;
        _settings = new AppSettings();
        LoadFromSettings(_settings);
        _loading = false;
        _applyAction(_settings.Clone());
        StatusText.Text = "Reset to defaults";
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (PageGeneral is null) return;
        PageGeneral.Visibility = NavGeneral.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageAppearance.Visibility = NavAppearance.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageBehavior.Visibility = NavBehavior.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageApps.Visibility = NavApps.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageModules.Visibility = NavModules.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageAbout.Visibility = NavAbout.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

        if (NavApps.IsChecked == true) PopulateDetectedApps();
        if (NavAbout.IsChecked == true) PopulateDiagnostics();
    }

    private static void SelectByTag<T>(ComboBox combo, T value)
    {
        foreach (var item in combo.Items)
        {
            if (item is ComboBoxItem cbi && Equals(cbi.Tag, value))
            {
                combo.SelectedItem = cbi;
                return;
            }
        }
        if (combo.Items.Count > 0)
            combo.SelectedIndex = 0;
    }

    private static T GetSelectedTag<T>(ComboBox combo)
    {
        if (combo.SelectedItem is ComboBoxItem cbi && cbi.Tag is T typed)
            return typed;
        return default!;
    }
}
