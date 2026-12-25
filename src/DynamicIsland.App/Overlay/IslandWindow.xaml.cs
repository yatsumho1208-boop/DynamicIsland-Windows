using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using DynamicIsland.App.Animation;
using DynamicIsland.App.Controls;
using DynamicIsland.App.Logging;
using DynamicIsland.Core.Audio;
using DynamicIsland.Core.Media;
using DynamicIsland.Core.Settings;
using DynamicIsland.Core.StateMachine;
using DynamicIsland.Core.System;
using DynamicIsland.Platform.Audio;
using DynamicIsland.Platform.Fullscreen;
using DynamicIsland.Platform.Media;
using DynamicIsland.Platform.SystemServices;
using DynamicIsland.Platform.Tray;
using DynamicIsland.Platform.Windowing;

namespace DynamicIsland.App.Overlay;

public partial class IslandWindow : Window
{
    private const double BaseCanvasWidth = 540;
    private const double BaseCanvasHeight = 320;
    private const double TopMarginPx = 12;

    private static readonly Geometry PauseIconGeom = Geometry.Parse("M6,5 H10 V19 H6 Z M14,5 H18 V19 H14 Z");
    private static readonly Geometry PlayIconGeom = Geometry.Parse("M7,5 L19,12 L7,19 Z");
    private static readonly Geometry VolHighGeom = Geometry.Parse("M3,9 H7 L12,4 V20 L7,15 H3 Z M15.5,8.5 C17,10 17,14 15.5,15.5 M18,6 C21,9 21,15 18,18");
    private static readonly Geometry VolLowGeom = Geometry.Parse("M3,9 H7 L12,4 V20 L7,15 H3 Z M15.5,8.5 C17,10 17,14 15.5,15.5");
    private static readonly Geometry VolMuteGeom = Geometry.Parse("M3,9 H7 L12,4 V20 L7,15 H3 Z M16,9 L21,15 M21,9 L16,15");

    private AppSettings _settings;
    private readonly IslandStateMachine _stateMachine;
    private readonly MonitorService _monitorService;
    private readonly NativeWindowHelper _windowHelper;
    private readonly FullscreenDetector _fullscreenDetector;
    private readonly AppIdentityResolver _identityResolver;
    private readonly AppLauncherService _launcherService;
    private GsmtcMediaService _mediaService;
    private readonly WasapiAudioService _audioService;
    private readonly BatteryService _batteryService;
    private readonly BrightnessService _brightnessService;
    private readonly TrayIconService _trayService;
    private readonly Action _openSettingsAction;
    private readonly Action<AppSettings> _saveSettingsAction;
    private readonly Func<Task> _restartMediaAction;
    private readonly Action _exitAction;

    private readonly IslandAnimationController _anim;
    private readonly DispatcherTimer _hoverDwellTimer;
    private readonly DispatcherTimer _leaveCollapseTimer;
    private readonly DispatcherTimer _transientTimer;
    private readonly DispatcherTimer _pausedTimeoutTimer;
    private readonly DispatcherTimer _timelineTimer;
    private readonly DispatcherTimer _clockTimer;
    private readonly DispatcherTimer _seekCommitTimer;

    private DisplayMonitorInfo _currentMonitor = null!;
    private bool _preferAppVolume = true;
    private bool _isDraggingSeek;
    private bool _isDraggingVolume;
    private bool _isDraggingBrightness;
    private double _pendingSeekFraction;
    private long _lastSeekCommitTick;
    private double _lastSeekCommitFraction = -1;
    private DateTimeOffset _seekGraceUntilUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _volumeGraceUntilUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _brightnessGraceUntilUtc = DateTimeOffset.MinValue;
    private long _lastVolumeWriteTick;
    private bool _suppressSliderEvents;
    private bool _suppressBrightnessEvents;
    private bool _initializedVolumeHud;
    private double _lastKnownMasterVol = -1;
    private bool _lastKnownMasterMuted;
    private bool _lastLowBatteryAlerted;
    private bool _closing;
    private IntRect _currentHitRectPx;
    private Color _currentAccent = Color.FromRgb(100, 181, 246);
    private ContextMenu? _trayMenu;

    public IslandWindow(
        AppSettings settings,
        IslandStateMachine stateMachine,
        MonitorService monitorService,
        NativeWindowHelper windowHelper,
        FullscreenDetector fullscreenDetector,
        AppIdentityResolver identityResolver,
        AppLauncherService launcherService,
        GsmtcMediaService mediaService,
        WasapiAudioService audioService,
        BatteryService batteryService,
        BrightnessService brightnessService,
        TrayIconService trayService,
        Action openSettingsAction,
        Action<AppSettings> saveSettingsAction,
        Func<Task> restartMediaAction,
        Action exitAction)
    {
        InitializeComponent();

        // Wire SmoothSliderBehavior attached routed events directly in code-behind
        // (WPF XAML compiler can drop same-assembly attached routed event handlers in .g.cs).
        SmoothSliderBehavior.AddDragStartedHandler(SeekSlider, SeekSlider_DragStarted);
        SmoothSliderBehavior.AddDragCompletedHandler(SeekSlider, SeekSlider_DragCompleted);
        SmoothSliderBehavior.AddDragStartedHandler(VolumeSlider, VolumeSlider_DragStarted);
        SmoothSliderBehavior.AddDragCompletedHandler(VolumeSlider, VolumeSlider_DragCompleted);
        SmoothSliderBehavior.AddDragStartedHandler(QuickVolumeSlider, QuickVolumeSlider_DragStarted);
        SmoothSliderBehavior.AddDragCompletedHandler(QuickVolumeSlider, QuickVolumeSlider_DragCompleted);
        SmoothSliderBehavior.AddDragStartedHandler(QuickBrightnessSlider, QuickBrightnessSlider_DragStarted);
        SmoothSliderBehavior.AddDragCompletedHandler(QuickBrightnessSlider, QuickBrightnessSlider_DragCompleted);

        _settings = settings.Clone();
        _stateMachine = stateMachine;
        _monitorService = monitorService;
        _windowHelper = windowHelper;
        _fullscreenDetector = fullscreenDetector;
        _identityResolver = identityResolver;
        _launcherService = launcherService;
        _mediaService = mediaService;
        _audioService = audioService;
        _batteryService = batteryService;
        _brightnessService = brightnessService;
        _trayService = trayService;
        _openSettingsAction = openSettingsAction;
        _saveSettingsAction = saveSettingsAction;
        _restartMediaAction = restartMediaAction;
        _exitAction = exitAction;

        _anim = new IslandAnimationController(112, 30, 15);
        _anim.ApplySpeed(_settings.AnimationSpeed);
        _anim.FrameUpdated += OnAnimationFrame;

        _hoverDwellTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(_settings.HoverDwellMs) };
        _hoverDwellTimer.Tick += (_, _) =>
        {
            _hoverDwellTimer.Stop();
            _stateMachine.OnHoverEntered(_settings);
        };

        _leaveCollapseTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(360) };
        _leaveCollapseTimer.Tick += (_, _) =>
        {
            _leaveCollapseTimer.Stop();
            if (!SmoothSliderBehavior.IsAnyDragging && !PillBorder.IsMouseOver)
                _stateMachine.OnHoverExited(_settings);
        };

        SmoothSliderBehavior.DragStateChanged += OnAnySliderDragStateChanged;

        _transientTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(_settings.AutoExpandDurationMs) };
        _transientTimer.Tick += (_, _) =>
        {
            _transientTimer.Stop();
            _stateMachine.OnTransientExpired(_settings);
        };

        _pausedTimeoutTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(_settings.PausedCollapseDelaySec) };
        _pausedTimeoutTimer.Tick += (_, _) =>
        {
            _pausedTimeoutTimer.Stop();
            _stateMachine.OnPausedTimeoutExpired(_settings);
        };

        // Timeline interpolation timer: ONLY runs when ExpandedMedia is visible AND playing.
        _timelineTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _timelineTimer.Tick += (_, _) => UpdateTimelineUi();

        // Low-frequency clock timer (only refreshes visible minute clock).
        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _clockTimer.Tick += (_, _) => UpdateClockAndBatteryUi();

        // Fallback debounced seek commit driven by ValueChanged so seeking ALWAYS fires like VolumeSlider.
        _seekCommitTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
        _seekCommitTimer.Tick += async (_, _) =>
        {
            _seekCommitTimer.Stop();
            await CommitSeekAsync(_pendingSeekFraction);
        };

        Loaded += OnLoaded;
        StateMachineSubscribe();
    }

    private void StateMachineSubscribe()
    {
        _stateMachine.StateChanged += OnStateChanged;
        _mediaService.SessionsChanged += OnMediaSessionsChanged;
        _audioService.MasterVolumeChanged += OnMasterVolumeChanged;
        _audioService.AppSessionsChanged += OnAppSessionsChanged;
        _batteryService.BatteryChanged += OnBatteryChanged;
        _brightnessService.BrightnessChanged += OnBrightnessChanged;
        _fullscreenDetector.FullscreenChanged += OnFullscreenChanged;
    }

    public void RebindMediaService(GsmtcMediaService next)
    {
        _mediaService.SessionsChanged -= OnMediaSessionsChanged;
        _mediaService = next;
        _mediaService.SessionsChanged += OnMediaSessionsChanged;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _windowHelper.Attach(this, () => _currentHitRectPx);
        _windowHelper.HotkeyPressed += OnToggleHotkeyPressed;
        _windowHelper.DisplayChanged += () => Dispatcher.BeginInvoke(PositionOnTargetMonitor);

        _currentMonitor = _monitorService.ResolveTargetMonitor(_settings.TargetMonitorId);
        PositionOnTargetMonitor();
        _windowHelper.RegisterToggleHotkey(_settings.ToggleVisibilityHotkey);

        BuildTrayMenu();
        _trayService.Initialize(_windowHelper, "Dynamic Island");
        _trayService.LeftClicked += () => Dispatcher.BeginInvoke(ToggleManualVisibility);
        _trayService.RightClicked += () => Dispatcher.BeginInvoke(ShowTrayContextMenu);

        _fullscreenDetector.Start(
            _windowHelper.Handle,
            () => _settings.FullscreenPolicy == FullscreenPolicy.NeverHide ? null : _currentMonitor.BoundsPx,
            () => _settings.FullscreenPolicy == FullscreenPolicy.HideAlways);

        UpdateClockAndBatteryUi();
        _clockTimer.Start();
        ApplyVisualForState(_stateMachine.State, pulseFade: false);
        ApplySettings(_settings);
    }

    public void ApplySettings(AppSettings settings)
    {
        _settings = settings.Clone();
        _anim.ApplySpeed(_settings.AnimationSpeed);
        _hoverDwellTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(0, _settings.HoverDwellMs));
        _transientTimer.Interval = TimeSpan.FromMilliseconds(_settings.AutoExpandDurationMs);
        _pausedTimeoutTimer.Interval = TimeSpan.FromSeconds(_settings.PausedCollapseDelaySec);

        if (IsLoaded)
        {
            _windowHelper.RegisterToggleHotkey(_settings.ToggleVisibilityHotkey);
            PositionOnTargetMonitor();
            _fullscreenDetector.Reevaluate();
        }

        _stateMachine.UpdateMediaSessions(_mediaService.CurrentSessions, _settings);
        _stateMachine.ApplySettings(_settings);
        ApplySurfaceStyle();
        UpdateAccentBrush(_stateMachine.SelectedSession);
        UpdateClockAndBatteryUi();
        UpdateModuleVisibility();
        ApplyVisualForState(_stateMachine.State, pulseFade: false);
        UpdateTrayMenuChecks();
    }

    private void PositionOnTargetMonitor()
    {
        _currentMonitor = _monitorService.ResolveTargetMonitor(_settings.TargetMonitorId);
        var dpi = _currentMonitor.DpiScale > 0 ? _currentMonitor.DpiScale : 1.0;
        var scale = _settings.Scale;

        var winWidthPx = (int)Math.Round(BaseCanvasWidth * scale * dpi);
        var winHeightPx = (int)Math.Round(BaseCanvasHeight * scale * dpi);

        var work = _currentMonitor.WorkAreaPx;
        var centerX = work.Left + work.Width / 2;
        var xPx = centerX - winWidthPx / 2 + (int)Math.Round(_settings.OffsetX * dpi);
        var yPx = work.Top + (int)Math.Round(_settings.OffsetY * dpi);

        _windowHelper.SetBoundsPx(xPx, yPx, winWidthPx, winHeightPx);
        UpdateHitRectPx(PillBorder.Width, PillBorder.Height);
    }

    private void UpdateHitRectPx(double pillWidthDip, double pillHeightDip)
    {
        var dpi = _currentMonitor?.DpiScale > 0 ? _currentMonitor.DpiScale : 1.0;
        var work = _currentMonitor?.WorkAreaPx ?? new IntRect(0, 0, 1920, 1080);

        if (_stateMachine.State == IslandState.Hidden && _stateMachine.IsManuallyHidden)
        {
            _currentHitRectPx = new IntRect(0, 0, 0, 0);
            return;
        }

        // In AutoHideWhenIdle or UltraSlimNotch, keep a small subtle edge hit strip so hovering can wake it.
        var wPx = (int)Math.Round((pillWidthDip + 6) * dpi);
        var hPx = (int)Math.Round((Math.Max(14, pillHeightDip) + 6) * dpi);
        var centerX = work.Left + work.Width / 2 + (int)Math.Round(_settings.OffsetX * dpi);
        var topY = work.Top + (int)Math.Round((_settings.OffsetY + TopMarginPx - 3) * dpi);

        _currentHitRectPx = new IntRect(centerX - wPx / 2, topY, centerX + wPx / 2, topY + hPx);
    }

    private void OnAnimationFrame(IslandFrame frame)
    {
        var r = Math.Min(frame.CornerRadius, frame.Height / 2.0);
        var cr = new CornerRadius(r);

        PillBorder.Width = frame.Width;
        PillBorder.Height = frame.Height;
        PillBorder.CornerRadius = cr;
        PillBorder.Opacity = frame.PillOpacity * _settings.Opacity;

        // Sync soft shadow sibling and glow corner radius so nothing bleeds outside rounded corners.
        ShadowBorder.Width = frame.Width;
        ShadowBorder.Height = frame.Height;
        ShadowBorder.CornerRadius = cr;
        ShadowBorder.Opacity = frame.PillOpacity * (_settings.SurfaceStyle == PillSurfaceStyle.TranslucentGlass ? 0.55 : 0.9);
        AmbientGlow.CornerRadius = cr;

        // Clip inner content cleanly to the exact rounded pill geometry (never a rectangle!).
        var innerW = Math.Max(1, frame.Width - 2);
        var innerH = Math.Max(1, frame.Height - 2);
        var innerR = Math.Max(0, r - 1);
        ContentClipGrid.Clip = new RectangleGeometry(new Rect(0, 0, innerW, innerH), innerR, innerR);

        ContentHost.Opacity = frame.ContentOpacity;

        if (frame.PillOpacity < 0.02 && _stateMachine.State == IslandState.Hidden)
        {
            if (Visibility == Visibility.Visible)
                Visibility = Visibility.Hidden;
        }
        else if (Visibility != Visibility.Visible)
        {
            Visibility = Visibility.Visible;
        }

        EqBar1.Height = 3 + frame.EqBar1 * 10;
        EqBar2.Height = 3 + frame.EqBar2 * 11;
        EqBar3.Height = 3 + frame.EqBar3 * 10;

        UpdateHitRectPx(frame.Width, frame.Height);
    }

    private void ApplySurfaceStyle()
    {
        switch (_settings.SurfaceStyle)
        {
            case PillSurfaceStyle.OledBlack:
                PillBorder.Background = new SolidColorBrush(Color.FromArgb(0xFA, 0x04, 0x05, 0x07));
                PillBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF));
                AmbientGlow.Opacity = 0.12;
                break;

            case PillSurfaceStyle.TranslucentGlass:
                PillBorder.Background = new LinearGradientBrush(
                    Color.FromArgb(0xC2, 0x11, 0x14, 0x1C),
                    Color.FromArgb(0xD4, 0x09, 0x0B, 0x10),
                    90);
                PillBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));
                AmbientGlow.Opacity = 0.24;
                break;

            default: // SmokedGlass
                PillBorder.Background = new LinearGradientBrush(
                    Color.FromArgb(0xE8, 0x0C, 0x0E, 0x14),
                    Color.FromArgb(0xF4, 0x07, 0x08, 0x0C),
                    90);
                PillBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF));
                AmbientGlow.Opacity = 0.18;
                break;
        }
    }

    private void OnStateChanged(IslandState previous, IslandState next)
    {
        Dispatcher.BeginInvoke(() => ApplyVisualForState(next, pulseFade: previous != next));
    }

    private void ApplyVisualForState(IslandState state, bool pulseFade)
    {
        var s = _settings.Scale;

        // Manage active timers strictly by state
        _timelineTimer.Stop();
        _pausedTimeoutTimer.Stop();

        if (state != IslandState.TransientNotification)
            _transientTimer.Stop();

        switch (state)
        {
            case IslandState.Hidden:
                _anim.SetEqualizerActive(false);
                SetVisibleView(null);
                _anim.AnimateTo(92 * s, 6, 3, 0.0);
                break;

            case IslandState.Idle:
                _anim.SetEqualizerActive(false);
                if (_settings.IdleStyle == IdleStyle.UltraSlimNotch)
                {
                    SetVisibleView(null);
                    _anim.AnimateTo(106 * s, 6, 3, 0.88);
                }
                else
                {
                    UpdateClockAndBatteryUi();
                    SetVisibleView(IdleView);
                    var hasBat = _settings.ShowBatteryModule && _batteryService.Current.HasBattery;
                    var idleWidth = hasBat
                        ? 144 * s
                        : (_settings.ShowIdleClock ? 104 * s : 88 * s);
                    _anim.AnimateTo(idleWidth, 30 * s, 15 * s, 1.0, pulseFade);
                }
                break;

            case IslandState.CompactPlaying:
                RefreshCompactMediaUi(isPlaying: true);
                SetVisibleView(CompactMediaView);
                _anim.SetEqualizerActive(true);
                _anim.AnimateTo(156 * s, 34 * s, 17 * s, 1.0, pulseFade);
                break;

            case IslandState.CompactPaused:
                RefreshCompactMediaUi(isPlaying: false);
                SetVisibleView(CompactMediaView);
                _anim.SetEqualizerActive(false);
                _anim.AnimateTo(148 * s, 34 * s, 17 * s, 0.92, pulseFade);
                _pausedTimeoutTimer.Start();
                break;

            case IslandState.ExpandedMedia:
                _anim.SetEqualizerActive(false);
                RefreshExpandedMediaUi();
                SetVisibleView(ExpandedMediaView);
                var hasTimeline = _stateMachine.SelectedSession?.Timeline.IsSupported == true;
                var mediaHeight = hasTimeline ? 204 * s : 174 * s;
                _anim.AnimateTo(396 * s, mediaHeight, 26 * s, 1.0, pulseFade);
                if (_stateMachine.SelectedSession?.IsPlaying == true && hasTimeline)
                    _timelineTimer.Start();
                break;

            case IslandState.AppSwitcher:
                _anim.SetEqualizerActive(false);
                RefreshAppSwitcherUi();
                SetVisibleView(AppSwitcherView);
                var rowCount = _stateMachine.Sessions.Count + GetAudioOnlySessions().Count;
                var launchRows = _launcherService.GetAvailableLaunchers().Count > 0 ? 1.5 : 0.0;
                var swHeight = Math.Clamp(108 + rowCount * 48 + launchRows * 38, 178, 282) * s;
                _anim.AnimateTo(408 * s, swHeight, 26 * s, 1.0, pulseFade);
                break;

            case IslandState.QuickPanel:
                _anim.SetEqualizerActive(false);
                RefreshQuickPanelUi();
                SetVisibleView(QuickPanelView);
                _anim.AnimateTo(380 * s, 192 * s, 26 * s, 1.0, pulseFade);
                break;

            case IslandState.TransientNotification:
                _anim.SetEqualizerActive(false);
                RefreshTransientUi();
                SetVisibleView(TransientView);
                var isHud = _stateMachine.ActiveNotification?.Kind is TransientKind.Volume or TransientKind.Brightness;
                _anim.AnimateTo((isHud ? 268 : 316) * s, 52 * s, 22 * s, 1.0, pulseFade);
                _transientTimer.Stop();
                _transientTimer.Interval = TimeSpan.FromMilliseconds(isHud ? 1900 : _settings.AutoExpandDurationMs);
                _transientTimer.Start();
                break;
        }
    }

    private void SetVisibleView(UIElement? active)
    {
        IdleView.Visibility = active == IdleView ? Visibility.Visible : Visibility.Collapsed;
        CompactMediaView.Visibility = active == CompactMediaView ? Visibility.Visible : Visibility.Collapsed;
        TransientView.Visibility = active == TransientView ? Visibility.Visible : Visibility.Collapsed;
        ExpandedMediaView.Visibility = active == ExpandedMediaView ? Visibility.Visible : Visibility.Collapsed;
        AppSwitcherView.Visibility = active == AppSwitcherView ? Visibility.Visible : Visibility.Collapsed;
        QuickPanelView.Visibility = active == QuickPanelView ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshCompactMediaUi(bool isPlaying)
    {
        var session = _stateMachine.SelectedSession;
        if (session is null) return;

        var art = _mediaService.GetArtwork(session.ArtworkKey);
        CompactArtImage.Source = art;
        CompactArtImage.Visibility = art is not null ? Visibility.Visible : Visibility.Collapsed;
        CompactFallbackGlyph.Visibility = art is null ? Visibility.Visible : Visibility.Collapsed;
        CompactFallbackGlyph.Text = session.ContentKind == MediaContentKind.Video ? "▶" : "♪";

        CompactCenterText.Text = isPlaying ? "" : "Paused";
        CompactEqPanel.Visibility = isPlaying ? Visibility.Visible : Visibility.Collapsed;
        CompactPausedGlyph.Visibility = isPlaying ? Visibility.Collapsed : Visibility.Visible;

        var appAudio = _audioService.FindSessionForApp(session.SourceAppUserModelId, session.FriendlyAppName);
        var isMuted = _preferAppVolume && appAudio is not null
            ? (appAudio.IsMuted || appAudio.Volume < 0.01)
            : (_audioService.MasterVolume.IsMuted || _audioService.MasterVolume.Level < 0.01);
        CompactMutedPath.Visibility = isMuted ? Visibility.Visible : Visibility.Collapsed;

        UpdateAccentBrush(session);
    }

    private void RefreshExpandedMediaUi()
    {
        var session = _stateMachine.SelectedSession;
        if (session is null)
        {
            TrackTitleText.Text = "No media playing";
            TrackArtistText.Text = "Open Spotify, Chrome, Edge, or another media app";
            ExpandedArtImage.Source = null;
            ExpandedArtFallback.Visibility = Visibility.Visible;
            TimelineRow.Visibility = Visibility.Collapsed;
            PrevButton.IsEnabled = false;
            PlayPauseButton.IsEnabled = false;
            NextButton.IsEnabled = false;
            return;
        }

        UpdateAccentBrush(session);

        // App badge
        ExpandedAppName.Text = session.FriendlyAppName;
        ExpandedAppIcon.Source = _mediaService.GetAppIcon(session.SourceAppUserModelId);
        var totalSources = _stateMachine.Sessions.Count + GetAudioOnlySessions().Count;
        SessionCountBadge.Visibility = totalSources > 1 ? Visibility.Visible : Visibility.Collapsed;
        SessionCountText.Text = totalSources.ToString();

        // Clear Pin / Auto-Follow toggle chip
        var isPinned = _stateMachine.IsSelectionPinned;
        PinLabelText.Text = isPinned ? "Pinned" : "Pin";
        PinLabelText.Foreground = new SolidColorBrush(isPinned ? _currentAccent : Color.FromRgb(203, 213, 225));
        PinIconPath.Fill = new SolidColorBrush(isPinned ? _currentAccent : Color.FromRgb(154, 163, 178));
        PinSessionButton.Background = new SolidColorBrush(isPinned
            ? Color.FromArgb(42, _currentAccent.R, _currentAccent.G, _currentAccent.B)
            : Color.FromArgb(24, 255, 255, 255));
        PinSessionButton.BorderBrush = new SolidColorBrush(isPinned
            ? Color.FromArgb(120, _currentAccent.R, _currentAccent.G, _currentAccent.B)
            : Color.FromArgb(32, 255, 255, 255));
        PinSessionButton.ToolTip = isPinned
            ? $"Pinned to {session.FriendlyAppName} — won't auto-switch when another app starts playing (click to unpin)"
            : "Auto-following active media — click to pin this app";

        ArtworkBorder.ToolTip = $"Click to open {session.FriendlyAppName}";

        // Artwork & metadata
        var art = _mediaService.GetArtwork(session.ArtworkKey);
        ExpandedArtImage.Source = art;
        ExpandedArtImage.Visibility = art is not null ? Visibility.Visible : Visibility.Collapsed;
        ExpandedArtFallback.Visibility = art is null ? Visibility.Visible : Visibility.Collapsed;
        ExpandedArtFallback.Text = session.ContentKind == MediaContentKind.Video ? "▶" : "♪";

        TrackTitleText.Text = session.DisplayTitle;
        TrackTitleText.ToolTip = session.DisplayTitle;
        TrackArtistText.Text = session.DisplayArtist;
        TrackArtistText.ToolTip = session.DisplayArtist;

        MediaKindBadge.Text = session.ContentKind switch
        {
            MediaContentKind.Video => "Video",
            MediaContentKind.Music => "Music",
            MediaContentKind.Image => "Image",
            _ => "Media"
        };
        PlaybackStatusBadge.Text = session.Status.ToString();
        PlaybackStatusBadge.Foreground = session.IsPlaying
            ? new SolidColorBrush(_currentAccent)
            : new SolidColorBrush(Color.FromRgb(154, 163, 178));

        // Strictly capability-gated controls
        PrevButton.IsEnabled = session.Capabilities.CanPrevious;
        PlayPauseButton.IsEnabled = session.Capabilities.CanTogglePlayPause || session.Capabilities.CanPlay || session.Capabilities.CanPause;
        NextButton.IsEnabled = session.Capabilities.CanNext;
        PlayPauseGlyph.Data = session.IsPlaying ? PauseIconGeom : PlayIconGeom;
        PlayPauseGlyph.Margin = session.IsPlaying ? new Thickness(0) : new Thickness(2, 0, 0, 0);

        // Conditional timeline + keep live interpolation timer synchronized (even when Play clicked while expanded!)
        UpdateTimelineUi();
        if (_stateMachine.State == IslandState.ExpandedMedia && session.IsPlaying && session.Timeline.IsSupported)
        {
            if (!_timelineTimer.IsEnabled) _timelineTimer.Start();
        }
        else
        {
            if (_timelineTimer.IsEnabled) _timelineTimer.Stop();
        }

        // Volume controls (App if WASAPI session matches, otherwise honest fallback to System)
        UpdateVolumeUi();
    }

    private void UpdateTimelineUi()
    {
        var session = _stateMachine.SelectedSession;
        if (session is null || !session.Timeline.IsSupported)
        {
            TimelineRow.Visibility = Visibility.Collapsed;
            return;
        }

        var interp = TimelineInterpolator.Compute(session.Timeline, session.Status, DateTimeOffset.UtcNow);
        if (!interp.IsValid)
        {
            TimelineRow.Visibility = Visibility.Collapsed;
            return;
        }

        TimelineRow.Visibility = Visibility.Visible;
        DurationTimeText.Text = TimelineInterpolator.FormatTime(interp.Duration);

        var now = DateTimeOffset.UtcNow;
        var inSeekGrace = _isDraggingSeek || now < _seekGraceUntilUtc;
        var displayFraction = inSeekGrace ? _pendingSeekFraction : interp.Fraction;
        var displayElapsed = inSeekGrace
            ? TimeSpan.FromMilliseconds(interp.Duration.TotalMilliseconds * displayFraction)
            : interp.Elapsed;

        ElapsedTimeText.Text = TimelineInterpolator.FormatTime(displayElapsed);

        if (session.Capabilities.CanSeek)
        {
            SeekSlider.Visibility = Visibility.Visible;
            ReadOnlyProgressTrack.Visibility = Visibility.Collapsed;
            if (!inSeekGrace)
            {
                _suppressSliderEvents = true;
                SeekSlider.Value = interp.Fraction * 1000.0;
                _suppressSliderEvents = false;
            }
        }
        else
        {
            SeekSlider.Visibility = Visibility.Collapsed;
            ReadOnlyProgressTrack.Visibility = Visibility.Visible;
            var trackW = ReadOnlyProgressTrack.ActualWidth > 0 ? ReadOnlyProgressTrack.ActualWidth : 260;
            ReadOnlyProgressFill.Width = Math.Max(0, trackW * interp.Fraction);
        }
    }

    private void UpdateVolumeUi()
    {
        var session = _stateMachine.SelectedSession;
        var appAudio = session is not null
            ? _audioService.FindSessionForApp(session.SourceAppUserModelId, session.FriendlyAppName)
            : null;

        var usingApp = _preferAppVolume && appAudio is not null;
        double vol = usingApp ? appAudio!.Volume : _audioService.MasterVolume.Level;
        bool muted = usingApp ? appAudio!.IsMuted : _audioService.MasterVolume.IsMuted;
        bool visuallyMuted = muted || vol < 0.01;
        var pct = (int)Math.Round(Math.Clamp(vol, 0.0, 1.0) * 100.0);

        var scopeLabel = usingApp ? "App" : "Sys";
        VolumeScopeText.Text = visuallyMuted ? $"{scopeLabel} · Muted" : $"{scopeLabel} {pct}%";
        VolumeScopeText.Foreground = new SolidColorBrush(visuallyMuted ? Color.FromRgb(252, 165, 165) : Color.FromRgb(229, 233, 240));
        VolumeScopeButton.Background = new SolidColorBrush(visuallyMuted ? Color.FromArgb(52, 239, 68, 68) : Color.FromArgb(24, 255, 255, 255));
        VolumeScopeButton.BorderBrush = new SolidColorBrush(visuallyMuted ? Color.FromArgb(110, 239, 68, 68) : Color.FromArgb(32, 255, 255, 255));
        VolumeScopeButton.IsEnabled = appAudio is not null;
        VolumeScopeButton.ToolTip = appAudio is not null
            ? (usingApp ? $"Controlling {appAudio.DisplayName} volume (click for System)" : "Controlling System volume (click for App)")
            : "Per-app audio session not active — controlling System volume";

        VolumeMuteButton.Background = new SolidColorBrush(visuallyMuted ? Color.FromArgb(62, 239, 68, 68) : Colors.Transparent);
        VolumeMutePath.Data = visuallyMuted ? VolMuteGeom : (vol < 0.45 ? VolLowGeom : VolHighGeom);
        VolumeMutePath.Stroke = new SolidColorBrush(visuallyMuted ? Color.FromRgb(252, 165, 165) : Color.FromRgb(229, 233, 240));
        VolumeSlider.Foreground = new SolidColorBrush(visuallyMuted ? Color.FromArgb(180, 239, 68, 68) : _currentAccent);

        if (!_isDraggingVolume && DateTimeOffset.UtcNow >= _volumeGraceUntilUtc)
        {
            _suppressSliderEvents = true;
            VolumeSlider.Value = pct;
            _suppressSliderEvents = false;
        }
    }

    private void RefreshAppSwitcherUi()
    {
        SwitcherListPanel.Children.Clear();
        SwitcherPinModeText.Text = _stateMachine.IsSelectionPinned ? "Pinned" : "Auto-Follow";

        var gsmtcSessions = _stateMachine.Sessions;
        if (gsmtcSessions.Count == 0)
        {
            SwitcherListPanel.Children.Add(new TextBlock
            {
                Text = "Nothing playing right now — launch a source below.",
                Foreground = new SolidColorBrush(Color.FromRgb(154, 163, 178)),
                FontSize = 11.5,
                Margin = new Thickness(4, 2, 4, 8)
            });
        }
        else
        {
            foreach (var session in gsmtcSessions)
            {
                var isSelected = string.Equals(session.SessionKey, _stateMachine.SelectedSessionKey, StringComparison.OrdinalIgnoreCase);
                SwitcherListPanel.Children.Add(BuildMediaSourceRow(session, isSelected));
            }
        }

        // Quick-launch installed apps / web media sources to easily change what's playing.
        var launchers = _launcherService.GetAvailableLaunchers();
        if (launchers.Count > 0)
        {
            SwitcherListPanel.Children.Add(new TextBlock
            {
                Text = "OPEN / PLAY FROM",
                Foreground = new SolidColorBrush(Color.FromRgb(125, 134, 150)),
                FontSize = 9.5,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(4, 10, 4, 6)
            });

            var wrap = new WrapPanel { Margin = new Thickness(-2, 0, -2, 2) };
            foreach (var item in launchers)
            {
                wrap.Children.Add(BuildLauncherChip(item));
            }
            SwitcherListPanel.Children.Add(wrap);
        }

        var audioOnly = GetAudioOnlySessions();
        if (audioOnly.Count > 0)
        {
            SwitcherListPanel.Children.Add(new TextBlock
            {
                Text = "AUDIO ONLY — NO PLAYBACK CONTROLS",
                Foreground = new SolidColorBrush(Color.FromRgb(125, 134, 150)),
                FontSize = 9.5,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(4, 10, 4, 4)
            });

            foreach (var app in audioOnly)
            {
                SwitcherListPanel.Children.Add(BuildAudioOnlyRow(app));
            }
        }
    }

    private UIElement BuildLauncherChip(MediaLauncherItem item)
    {
        var btn = new Button
        {
            Style = (Style)FindResource("ChipButton"),
            Padding = new Thickness(9, 5, 10, 5),
            Margin = new Thickness(2, 0, 4, 6),
            ToolTip = $"Open {item.DisplayName}"
        };

        var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (item.Icon is not null)
        {
            var img = new Image { Source = item.Icon, Width = 14, Height = 14, Margin = new Thickness(0, 0, 6, 0), Stretch = Stretch.UniformToFill };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            panel.Children.Add(img);
        }
        else
        {
            panel.Children.Add(new TextBlock
            {
                Text = item.Glyph,
                FontSize = 11,
                Foreground = new SolidColorBrush(_currentAccent),
                Margin = new Thickness(0, 0, 5, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        panel.Children.Add(new TextBlock
        {
            Text = item.DisplayName,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(235, 239, 246)),
            VerticalAlignment = VerticalAlignment.Center
        });

        btn.Content = panel;
        btn.Click += (_, _) =>
        {
            _launcherService.Launch(item);
            _stateMachine.TriggerTransient(
                new TransientNotification(TransientKind.ActionFeedback, $"Opening {item.DisplayName}", "Starting media source…"),
                _settings);
        };
        return btn;
    }

    private UIElement BuildMediaSourceRow(MediaSessionSnapshot session, bool isSelected)
    {
        var baseBg = isSelected ? Color.FromArgb(48, _currentAccent.R, _currentAccent.G, _currentAccent.B) : Color.FromArgb(20, 255, 255, 255);
        var hoverBg = isSelected ? Color.FromArgb(68, _currentAccent.R, _currentAccent.G, _currentAccent.B) : Color.FromArgb(40, 255, 255, 255);
        var baseBorder = isSelected ? Color.FromArgb(145, _currentAccent.R, _currentAccent.G, _currentAccent.B) : Color.FromArgb(28, 255, 255, 255);
        var hoverBorder = Color.FromArgb(170, _currentAccent.R, _currentAccent.G, _currentAccent.B);

        var border = new Border
        {
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 0, 0, 6),
            Cursor = Cursors.Hand,
            Background = new SolidColorBrush(baseBg),
            BorderBrush = new SolidColorBrush(baseBorder),
            BorderThickness = new Thickness(1),
            ToolTip = session.IsPlaying ? $"Click to open {session.FriendlyAppName} controls" : $"Click anywhere to pause others & play {session.FriendlyAppName}"
        };

        border.MouseEnter += (_, _) =>
        {
            border.Background = new SolidColorBrush(hoverBg);
            border.BorderBrush = new SolidColorBrush(hoverBorder);
        };
        border.MouseLeave += (_, _) =>
        {
            border.Background = new SolidColorBrush(baseBg);
            border.BorderBrush = new SolidColorBrush(baseBorder);
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var iconBorder = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(7), Background = new SolidColorBrush(Color.FromRgb(28, 32, 40)), Margin = new Thickness(0, 0, 10, 0) };
        var iconImg = new Image { Source = _mediaService.GetAppIcon(session.SourceAppUserModelId), Stretch = Stretch.UniformToFill };
        RenderOptions.SetBitmapScalingMode(iconImg, BitmapScalingMode.HighQuality);
        iconBorder.Child = iconImg;
        Grid.SetColumn(iconBorder, 0);
        grid.Children.Add(iconBorder);

        var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var topLine = new StackPanel { Orientation = Orientation.Horizontal };
        topLine.Children.Add(new TextBlock
        {
            Text = session.FriendlyAppName,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(245, 247, 250))
        });
        topLine.Children.Add(new System.Windows.Shapes.Ellipse
        {
            Width = 6,
            Height = 6,
            Margin = new Thickness(6, 0, 0, 0),
            Fill = new SolidColorBrush(session.IsPlaying ? Color.FromRgb(74, 222, 128) : Color.FromRgb(251, 191, 36)),
            VerticalAlignment = VerticalAlignment.Center
        });
        textStack.Children.Add(topLine);
        textStack.Children.Add(new TextBlock
        {
            Text = session.HasDisplayableTrack ? $"{session.DisplayTitle} — {session.DisplayArtist}" : session.Status.ToString(),
            FontSize = 10.5,
            Foreground = new SolidColorBrush(Color.FromRgb(176, 185, 200)),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        Grid.SetColumn(textStack, 1);
        grid.Children.Add(textStack);

        // High-contrast status / action chip
        var actionBtn = new Button
        {
            Style = (Style)FindResource("ChipButton"),
            Padding = new Thickness(9, 4, 9, 4),
            Margin = new Thickness(8, 0, 0, 0),
            Background = new SolidColorBrush(session.IsPlaying
                ? Color.FromArgb(42, 74, 222, 128)
                : Color.FromArgb(48, 255, 255, 255)),
            BorderBrush = new SolidColorBrush(session.IsPlaying
                ? Color.FromArgb(115, 74, 222, 128)
                : Color.FromArgb(80, 255, 255, 255)),
            ToolTip = session.IsPlaying ? $"Pause {session.FriendlyAppName}" : $"Pause others & play {session.FriendlyAppName}",
            Content = new TextBlock
            {
                Text = session.IsPlaying ? "❚❚ Playing" : "▶ Play",
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(session.IsPlaying
                    ? Color.FromRgb(187, 247, 208)
                    : Color.FromRgb(255, 255, 255))
            }
        };
        actionBtn.Click += async (_, ev) =>
        {
            ev.Handled = true;
            if (session.IsPlaying)
            {
                await _mediaService.PauseAsync(session.SessionKey);
            }
            else
            {
                await _mediaService.SwitchAndPlayAsync(session.SessionKey);
                _stateMachine.SelectSession(session.SessionKey, pin: true, _settings);
                ApplyVisualForState(_stateMachine.State, pulseFade: true);
            }
        };
        Grid.SetColumn(actionBtn, 2);
        grid.Children.Add(actionBtn);

        border.Child = grid;
        // Stop MouseLeftButtonDown from bubbling to PillBorder (fixes clicking app row closing the banner!).
        border.MouseLeftButtonDown += (_, ev) => ev.Handled = true;
        // Clicking ANYWHERE on the card switches to that app and plays it if it's not already playing!
        border.MouseLeftButtonUp += async (_, ev) =>
        {
            ev.Handled = true;
            _stateMachine.SelectSession(session.SessionKey, pin: true, _settings);
            ApplyVisualForState(_stateMachine.State, pulseFade: true);
            if (!session.IsPlaying)
            {
                await _mediaService.SwitchAndPlayAsync(session.SessionKey);
            }
        };
        return border;
    }

    private UIElement BuildAudioOnlyRow(AppAudioSession app)
    {
        var border = new Border
        {
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(10, 7, 10, 7),
            Margin = new Thickness(0, 0, 0, 5),
            Background = new SolidColorBrush(Color.FromArgb(14, 255, 255, 255)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(20, 255, 255, 255)),
            BorderThickness = new Thickness(1)
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var iconBorder = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(6), Background = new SolidColorBrush(Color.FromRgb(28, 32, 40)), Margin = new Thickness(0, 0, 10, 0) };
        var icon = _identityResolver.ExtractIconFromPath(app.ExecutablePath);
        if (icon is not null)
        {
            var img = new Image { Source = icon, Stretch = Stretch.UniformToFill };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            iconBorder.Child = img;
        }
        Grid.SetColumn(iconBorder, 0);
        grid.Children.Add(iconBorder);

        var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        textStack.Children.Add(new TextBlock
        {
            Text = app.DisplayName,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(229, 233, 240))
        });
        textStack.Children.Add(new TextBlock
        {
            Text = "Playback controls not exposed by app",
            FontSize = 9.5,
            Foreground = new SolidColorBrush(Color.FromRgb(138, 147, 162)),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        Grid.SetColumn(textStack, 1);
        grid.Children.Add(textStack);

        var ctrlPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var muteBtn = new Button
        {
            Style = (Style)FindResource("PillIconButton"),
            Width = 24,
            Height = 24,
            Content = new TextBlock { Text = app.IsMuted ? "🔇" : "🔊", FontSize = 11 }
        };
        var slider = new Slider
        {
            Style = (Style)FindResource("SleekSlider"),
            Width = 68,
            Minimum = 0,
            Maximum = 100,
            Value = app.Percent,
            Foreground = new SolidColorBrush(_currentAccent),
            Margin = new Thickness(4, 0, 0, 0)
        };
        muteBtn.Click += (_, _) => _audioService.SetAppMute(app.Key, !app.IsMuted);
        slider.ValueChanged += (_, ev) =>
        {
            _volumeGraceUntilUtc = DateTimeOffset.UtcNow.AddMilliseconds(250);
            var nowTick = Environment.TickCount64;
            if (nowTick - _lastVolumeWriteTick >= 16)
            {
                _lastVolumeWriteTick = nowTick;
                _audioService.SetAppVolume(app.Key, ev.NewValue / 100.0);
            }
        };
        SmoothSliderBehavior.AddDragCompletedHandler(slider, (_, _) =>
        {
            _volumeGraceUntilUtc = DateTimeOffset.UtcNow.AddMilliseconds(250);
            _audioService.SetAppVolume(app.Key, slider.Value / 100.0);
        });
        ctrlPanel.Children.Add(muteBtn);
        ctrlPanel.Children.Add(slider);
        Grid.SetColumn(ctrlPanel, 2);
        grid.Children.Add(ctrlPanel);

        border.Child = grid;
        return border;
    }

    private List<AppAudioSession> GetAudioOnlySessions()
    {
        var mediaSessions = _stateMachine.Sessions;
        return _audioService.AppSessions
            .Where(a => a.IsActive &&
                        !_settings.IsAppIgnored(a.ProcessName) &&
                        !_settings.IsAppIgnored(a.DisplayName) &&
                        !mediaSessions.Any(m =>
                            m.SourceAppUserModelId.Contains(a.ProcessName, StringComparison.OrdinalIgnoreCase) ||
                            m.FriendlyAppName.Contains(a.DisplayName, StringComparison.OrdinalIgnoreCase) ||
                            a.DisplayName.Contains(m.FriendlyAppName, StringComparison.OrdinalIgnoreCase)))
            .ToList();
    }

    private void RefreshQuickPanelUi()
    {
        UpdateClockAndBatteryUi();
        UpdateModuleVisibility();
        QuickBackButton.Visibility = _stateMachine.SelectedSession is not null ? Visibility.Visible : Visibility.Collapsed;

        var master = _audioService.MasterVolume;
        if (!_isDraggingVolume && DateTimeOffset.UtcNow >= _volumeGraceUntilUtc)
        {
            _suppressSliderEvents = true;
            QuickVolumeSlider.Value = Math.Round(master.Level * 100.0);
            _suppressSliderEvents = false;
        }
        var masterMuted = master.IsMuted || master.Level < 0.01;
        QuickVolPctText.Text = masterMuted ? "Muted" : $"{Math.Round(master.Level * 100)}%";
        QuickVolPctText.Foreground = new SolidColorBrush(masterMuted ? Color.FromRgb(252, 165, 165) : Color.FromRgb(203, 213, 225));
        QuickVolPath.Data = masterMuted ? VolMuteGeom : (master.Level < 0.45 ? VolLowGeom : VolHighGeom);
        QuickVolPath.Stroke = new SolidColorBrush(masterMuted ? Color.FromRgb(252, 165, 165) : Color.FromRgb(229, 233, 240));
        QuickVolumeSlider.Foreground = new SolidColorBrush(masterMuted ? Color.FromArgb(180, 239, 68, 68) : _currentAccent);
        QaMuteLabel.Text = master.IsMuted ? "Muted ✓" : "Mute";
        QaMuteLabel.Foreground = new SolidColorBrush(master.IsMuted ? Color.FromRgb(252, 165, 165) : Color.FromRgb(229, 233, 240));
        QaMuteButton.Background = new SolidColorBrush(master.IsMuted ? Color.FromArgb(52, 239, 68, 68) : Color.FromArgb(24, 255, 255, 255));
        QaMuteButton.BorderBrush = new SolidColorBrush(master.IsMuted ? Color.FromArgb(110, 239, 68, 68) : Color.FromArgb(32, 255, 255, 255));
        QaDndLabel.Text = _settings.DoNotDisturb ? "DND: On" : "DND: Off";

        var b = _brightnessService.Current;
        if (b.IsSupported)
        {
            QuickBrightnessSlider.IsEnabled = true;
            if (!_isDraggingBrightness && DateTimeOffset.UtcNow >= _brightnessGraceUntilUtc)
            {
                _suppressBrightnessEvents = true;
                QuickBrightnessSlider.Value = b.Level;
                _suppressBrightnessEvents = false;
            }
            QuickBrightnessText.Text = $"{b.Level}%";
            QuickBrightnessRow.ToolTip = b.Details;
        }
        else
        {
            QuickBrightnessSlider.IsEnabled = false;
            QuickBrightnessText.Text = "N/A";
            QuickBrightnessRow.ToolTip = b.Details;
        }
    }

    private void RefreshTransientUi()
    {
        var n = _stateMachine.ActiveNotification;
        if (n is null) return;

        TransientTitleText.Text = n.Title;
        TransientSubtitleText.Text = n.Subtitle;

        var isLevel = n.Level.HasValue;
        TransientBarTrack.Visibility = isLevel ? Visibility.Visible : Visibility.Collapsed;
        TransientSubtitleText.Visibility = isLevel ? Visibility.Collapsed : Visibility.Visible;

        if (isLevel)
        {
            var pct = (int)Math.Round(Math.Clamp(n.Level!.Value, 0.0, 1.0) * 100.0);
            TransientValueText.Text = n.IsMuted ? "Muted" : $"{pct}%";
            TransientBarFill.Width = 140 * Math.Clamp(n.Level.Value, 0.0, 1.0);
            TransientBarFill.Background = n.Kind == TransientKind.Brightness
                ? new SolidColorBrush(Color.FromRgb(251, 191, 36))
                : new SolidColorBrush(_currentAccent);
            TransientArtImage.Source = null;
            TransientIconText.Visibility = Visibility.Visible;
            TransientIconText.Text = n.Kind == TransientKind.Brightness ? "☀" : (n.IsMuted ? "🔇" : "🔊");
        }
        else
        {
            TransientValueText.Text = "";
            var art = _mediaService.GetArtwork(n.ArtworkKey);
            TransientArtImage.Source = art;
            TransientArtImage.Visibility = art is not null ? Visibility.Visible : Visibility.Collapsed;
            TransientIconText.Visibility = art is null ? Visibility.Visible : Visibility.Collapsed;
            TransientIconText.Text = n.Kind switch
            {
                TransientKind.Battery => "🔋",
                TransientKind.ActionFeedback => "✓",
                _ => "♪"
            };
        }
    }

    private void UpdateClockAndBatteryUi()
    {
        var now = DateTime.Now;
        IdleClockText.Text = now.ToString("HH:mm");
        IdleClockText.Visibility = _settings.ShowIdleClock ? Visibility.Visible : Visibility.Collapsed;
        QuickClockText.Text = now.ToString("h:mm tt");
        QuickDateText.Text = now.ToString("dddd, MMM d");

        var bat = _batteryService.Current;
        var showBat = _settings.ShowBatteryModule && bat.HasBattery;
        IdleBatteryPanel.Visibility = showBat ? Visibility.Visible : Visibility.Collapsed;
        QuickBatteryBadge.Visibility = showBat ? Visibility.Visible : Visibility.Collapsed;
        if (showBat)
        {
            IdleBatteryText.Text = $"{bat.Percent}%";
            IdleBatteryDot.Fill = new SolidColorBrush(
                bat.IsCharging ? Color.FromRgb(74, 222, 128) :
                bat.Percent <= 20 ? Color.FromRgb(248, 113, 113) :
                Color.FromRgb(154, 163, 178));
            QuickBatteryText.Text = bat.IsCharging ? $"{bat.Percent}% ⚡" : $"{bat.Percent}%";
        }
    }

    private void UpdateModuleVisibility()
    {
        QuickBrightnessRow.Visibility = _settings.ShowBrightnessControl ? Visibility.Visible : Visibility.Collapsed;
        QuickActionsRow.Visibility = _settings.ShowQuickActions ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateAccentBrush(MediaSessionSnapshot? session)
    {
        Color accent = Color.FromRgb(100, 181, 246);
        if (_settings.AccentMode == AccentMode.DynamicFromArtwork && session?.AccentColor is RgbColor rgb)
        {
            accent = Color.FromRgb(rgb.R, rgb.G, rgb.B);
        }
        else if (TryParseHexColor(_settings.CustomAccentHex, out var custom))
        {
            accent = custom;
        }

        _currentAccent = accent;
        var brush = new SolidColorBrush(accent);
        GlowColorStop.Color = accent;
        IdleDot.Fill = brush;
        EqBar1.Background = brush;
        EqBar2.Background = brush;
        EqBar3.Background = brush;
        SeekSlider.Foreground = brush;
        ReadOnlyProgressFill.Background = brush;
        VolumeSlider.Foreground = brush;
        QuickVolumeSlider.Foreground = brush;
    }

    private static bool TryParseHexColor(string hex, out Color color)
    {
        try
        {
            color = (Color)ColorConverter.ConvertFromString(hex);
            return true;
        }
        catch
        {
            color = Color.FromRgb(100, 181, 246);
            return false;
        }
    }

    #region Service Event Handlers

    private void OnMediaSessionsChanged(object? sender, IReadOnlyList<MediaSessionSnapshot> sessions)
    {
        Dispatcher.BeginInvoke(() =>
        {
            _stateMachine.UpdateMediaSessions(sessions, _settings);

            // If player committed our pending seek, clear grace early so live interpolation resumes smoothly.
            if (!_isDraggingSeek && DateTimeOffset.UtcNow < _seekGraceUntilUtc)
            {
                var sel = _stateMachine.SelectedSession;
                if (sel is not null && sel.Timeline.IsSupported)
                {
                    var interp = TimelineInterpolator.Compute(sel.Timeline, sel.Status, DateTimeOffset.UtcNow);
                    if (interp.IsValid && Math.Abs(interp.Fraction - _pendingSeekFraction) <= 0.025)
                        _seekGraceUntilUtc = DateTimeOffset.MinValue;
                }
            }

            // Refresh whichever state is currently on screen
            if (_stateMachine.State == IslandState.ExpandedMedia)
                RefreshExpandedMediaUi();
            else if (_stateMachine.State == IslandState.CompactPlaying)
                RefreshCompactMediaUi(isPlaying: true);
            else if (_stateMachine.State == IslandState.CompactPaused)
                RefreshCompactMediaUi(isPlaying: false);
            else if (_stateMachine.State == IslandState.AppSwitcher)
                RefreshAppSwitcherUi();
        });
    }

    private void OnMasterVolumeChanged(object? sender, MasterVolumeState vol)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (!_initializedVolumeHud)
            {
                _initializedVolumeHud = true;
                _lastKnownMasterVol = vol.Level;
                _lastKnownMasterMuted = vol.IsMuted;
                return;
            }

            var changed = Math.Abs(vol.Level - _lastKnownMasterVol) >= 0.008 || vol.IsMuted != _lastKnownMasterMuted;
            _lastKnownMasterVol = vol.Level;
            _lastKnownMasterMuted = vol.IsMuted;

            if (_stateMachine.State == IslandState.ExpandedMedia)
            {
                if (!_isDraggingVolume && DateTimeOffset.UtcNow >= _volumeGraceUntilUtc)
                    UpdateVolumeUi();
            }
            else if (_stateMachine.State == IslandState.QuickPanel)
            {
                if (!_isDraggingVolume && DateTimeOffset.UtcNow >= _volumeGraceUntilUtc)
                    RefreshQuickPanelUi();
            }
            else if (_stateMachine.State == IslandState.CompactPlaying)
            {
                RefreshCompactMediaUi(isPlaying: true);
            }
            else if (_stateMachine.State == IslandState.CompactPaused)
            {
                RefreshCompactMediaUi(isPlaying: false);
            }
            else if (changed && _settings.ShowVolumeHud)
            {
                _stateMachine.TriggerTransient(
                    new TransientNotification(TransientKind.Volume, "Volume", "", Level: vol.Level, IsMuted: vol.IsMuted),
                    _settings);
            }
        });
    }

    private void OnAppSessionsChanged(object? sender, IReadOnlyList<AppAudioSession> sessions)
    {
        Dispatcher.BeginInvoke(() =>
        {
            // Never destroy/rebuild sliders while the user is actively dragging one!
            if (SmoothSliderBehavior.IsAnyDragging)
                return;

            if (_stateMachine.State == IslandState.ExpandedMedia)
                UpdateVolumeUi();
            else if (_stateMachine.State == IslandState.AppSwitcher)
                RefreshAppSwitcherUi();
        });
    }

    private void OnBatteryChanged(object? sender, BatterySnapshot bat)
    {
        Dispatcher.BeginInvoke(() =>
        {
            UpdateClockAndBatteryUi();
            if (_settings.ShowBatteryModule && bat.HasBattery && !bat.IsCharging && bat.Percent <= 20 && !_lastLowBatteryAlerted)
            {
                _lastLowBatteryAlerted = true;
                _stateMachine.TriggerTransient(
                    new TransientNotification(TransientKind.Battery, "Low Battery", $"{bat.Percent}% remaining"),
                    _settings);
            }
            else if (bat.IsCharging || bat.Percent > 25)
            {
                _lastLowBatteryAlerted = false;
            }
        });
    }

    private void OnBrightnessChanged(object? sender, BrightnessSnapshot b)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_stateMachine.State == IslandState.QuickPanel)
                RefreshQuickPanelUi();
        });
    }

    private void OnFullscreenChanged(object? sender, bool isFullscreen)
    {
        Dispatcher.BeginInvoke(() =>
        {
            var suppress = isFullscreen && _settings.FullscreenPolicy != FullscreenPolicy.NeverHide;
            _stateMachine.SetFullscreenSuppressed(suppress, _settings);
        });
    }

    private void OnToggleHotkeyPressed()
    {
        Dispatcher.BeginInvoke(ToggleManualVisibility);
    }

    private void ToggleManualVisibility()
    {
        _stateMachine.SetManualHidden(!_stateMachine.IsManuallyHidden, _settings);
        UpdateTrayMenuChecks();
    }

    #endregion

    #region Mouse & UI Control Handlers

    private void PillBorder_MouseEnter(object sender, MouseEventArgs e)
    {
        _leaveCollapseTimer.Stop();
        if (_settings.ExpandOnHover &&
            _stateMachine.State is IslandState.Idle or IslandState.CompactPlaying or IslandState.CompactPaused or IslandState.TransientNotification)
        {
            if (_settings.HoverDwellMs <= 0)
                _stateMachine.OnHoverEntered(_settings);
            else
                _hoverDwellTimer.Start();
        }
    }

    private void OnAnySliderDragStateChanged(bool anyDragging)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (anyDragging)
            {
                _leaveCollapseTimer.Stop();
            }
            else if (!PillBorder.IsMouseOver &&
                     _stateMachine.State is IslandState.ExpandedMedia or IslandState.AppSwitcher or IslandState.QuickPanel)
            {
                _leaveCollapseTimer.Start();
            }
        });
    }

    private void PillBorder_MouseLeave(object sender, MouseEventArgs e)
    {
        _hoverDwellTimer.Stop();
        if (SmoothSliderBehavior.IsAnyDragging)
            return;

        if (_stateMachine.State is IslandState.ExpandedMedia or IslandState.AppSwitcher or IslandState.QuickPanel)
            _leaveCollapseTimer.Start();
    }

    private void PillBorder_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Only expand when collapsed/compact — clicking inside an already-expanded view must NEVER accidentally close it.
        if (_stateMachine.State is not (IslandState.Idle or IslandState.CompactPlaying or IslandState.CompactPaused or IslandState.TransientNotification))
            return;

        if (IsInteractiveDescendant(e.OriginalSource as DependencyObject))
            return;

        _hoverDwellTimer.Stop();
        _stateMachine.OnClicked(_settings);
    }

    private async void PillBorder_MouseDown(object sender, MouseButtonEventArgs e)
    {
        // Middle-click anywhere on the pill toggles Play/Pause immediately without expanding.
        if (e.ChangedButton == MouseButton.Middle)
        {
            e.Handled = true;
            var key = _stateMachine.SelectedSessionKey;
            if (key is not null)
                await _mediaService.TogglePlayPauseAsync(key);
        }
    }

    private void PillBorder_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (IsInteractiveDescendant(e.OriginalSource as DependencyObject))
            return;

        e.Handled = true;
        ShowTrayContextMenu();
    }

    private void PillBorder_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        // Ignore if cursor is directly on a slider (SmoothSliderBehavior handles slider wheel scrubbing).
        DependencyObject? cur = e.OriginalSource as DependencyObject;
        while (cur is not null)
        {
            if (cur is Slider) return;
            cur = VisualTreeHelper.GetParent(cur);
        }

        // Scroll anywhere on the pill to nudge active app/system volume by 5%.
        var delta = e.Delta > 0 ? 0.05 : -0.05;
        var session = _stateMachine.SelectedSession;
        var appAudio = session is not null
            ? _audioService.FindSessionForApp(session.SourceAppUserModelId, session.FriendlyAppName)
            : null;

        if (_preferAppVolume && appAudio is not null)
        {
            var next = Math.Clamp(appAudio.Volume + delta, 0.0, 1.0);
            _audioService.SetAppVolume(appAudio.Key, next);
            if (_stateMachine.State == IslandState.ExpandedMedia) UpdateVolumeUi();
        }
        else
        {
            var next = Math.Clamp(_audioService.MasterVolume.Level + delta, 0.0, 1.0);
            _audioService.SetMasterVolume(next);
            if (_stateMachine.State == IslandState.ExpandedMedia) UpdateVolumeUi();
            else if (_stateMachine.State == IslandState.QuickPanel) RefreshQuickPanelUi();
        }

        e.Handled = true;
    }

    private void ArtworkBorder_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private void ArtworkBorder_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        var session = _stateMachine.SelectedSession;
        if (session is null) return;

        var launcher = _launcherService.GetAvailableLaunchers()
            .FirstOrDefault(l =>
                session.FriendlyAppName.Contains(l.DisplayName, StringComparison.OrdinalIgnoreCase) ||
                session.SourceAppUserModelId.Contains(l.Id, StringComparison.OrdinalIgnoreCase));

        if (launcher is not null)
            _launcherService.Launch(launcher);
    }

    private static bool IsInteractiveDescendant(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is ButtonBase or Slider or ScrollBar)
                return true;
            source = VisualTreeHelper.GetParent(source);
        }
        return false;
    }

    private void AppSelectorButton_Click(object sender, RoutedEventArgs e) => _stateMachine.ToggleAppSwitcher();
    private void QuickSourcesButton_Click(object sender, RoutedEventArgs e) => _stateMachine.ToggleAppSwitcher();
    private void QuickPanelButton_Click(object sender, RoutedEventArgs e) => _stateMachine.ToggleQuickPanel();
    private void BackToMediaButton_Click(object sender, RoutedEventArgs e)
    {
        if (_stateMachine.State == IslandState.QuickPanel)
            _stateMachine.ToggleQuickPanel();
        else
            _stateMachine.ToggleAppSwitcher();
    }

    private void PinSessionButton_Click(object sender, RoutedEventArgs e)
    {
        _stateMachine.SetSelectionPinned(!_stateMachine.IsSelectionPinned, _settings);
        if (_stateMachine.State == IslandState.ExpandedMedia)
            RefreshExpandedMediaUi();
        else if (_stateMachine.State == IslandState.AppSwitcher)
            RefreshAppSwitcherUi();
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        _stateMachine.Collapse(_settings);
        _openSettingsAction();
    }

    private async void PrevButton_Click(object sender, RoutedEventArgs e)
    {
        var key = _stateMachine.SelectedSessionKey;
        if (key is not null) await _mediaService.PreviousAsync(key);
    }

    private async void PlayPauseButton_Click(object sender, RoutedEventArgs e)
    {
        var key = _stateMachine.SelectedSessionKey;
        if (key is not null) await _mediaService.TogglePlayPauseAsync(key);
    }

    private async void NextButton_Click(object sender, RoutedEventArgs e)
    {
        var key = _stateMachine.SelectedSessionKey;
        if (key is not null) await _mediaService.NextAsync(key);
    }

    private void SeekSlider_DragStarted(object sender, RoutedEventArgs e)
    {
        _isDraggingSeek = true;
        _pendingSeekFraction = Math.Clamp(SeekSlider.Value / 1000.0, 0.0, 1.0);
    }

    private async void SeekSlider_DragCompleted(object sender, RoutedEventArgs e)
    {
        _isDraggingSeek = false;
        _seekCommitTimer.Stop();
        var fraction = Math.Clamp(SeekSlider.Value / 1000.0, 0.0, 1.0);
        await CommitSeekAsync(fraction);
    }

    private void SeekSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressSliderEvents) return;
        var session = _stateMachine.SelectedSession;
        if (session is null || !session.Timeline.IsSupported) return;

        var fraction = Math.Clamp(e.NewValue / 1000.0, 0.0, 1.0);
        _pendingSeekFraction = fraction;
        var preview = TimeSpan.FromMilliseconds(session.Timeline.Duration.TotalMilliseconds * fraction);
        ElapsedTimeText.Text = TimelineInterpolator.FormatTime(preview);

        // Hold UI and guarantee SeekAsync fires 160ms after user stops sliding (even if DragCompleted is dropped).
        _seekGraceUntilUtc = DateTimeOffset.UtcNow.AddMilliseconds(900);
        _seekCommitTimer.Stop();
        _seekCommitTimer.Start();
    }

    private async Task CommitSeekAsync(double fraction)
    {
        var session = _stateMachine.SelectedSession;
        if (session is null || !session.Timeline.IsSupported)
            return;

        // Deduplicate if DragCompleted and the debounce timer arrive back-to-back for the same spot.
        var nowTick = Environment.TickCount64;
        if (nowTick - _lastSeekCommitTick < 250 && Math.Abs(fraction - _lastSeekCommitFraction) < 0.005)
            return;
        _lastSeekCommitTick = nowTick;
        _lastSeekCommitFraction = fraction;

        _pendingSeekFraction = Math.Clamp(fraction, 0.0, 1.0);
        _seekGraceUntilUtc = DateTimeOffset.UtcNow.AddMilliseconds(1200);
        var beforePos = session.Timeline.Position;
        var target = TimeSpan.FromMilliseconds(session.Timeline.Duration.TotalMilliseconds * _pendingSeekFraction);
        ElapsedTimeText.Text = TimelineInterpolator.FormatTime(target);

        var applied = await _mediaService.SeekAsync(session.SessionKey, target);
        AppLogger.Info($"Seek: app={session.FriendlyAppName} status={session.Status} before={TimelineInterpolator.FormatTime(beforePos)} target={TimelineInterpolator.FormatTime(target)} applied={applied}");
        if (_closing) return;

        if (!applied)
        {
            AppLogger.Warn($"Seek did not apply for {session.FriendlyAppName} (target={TimelineInterpolator.FormatTime(target)}, status={session.Status})");
            _seekGraceUntilUtc = DateTimeOffset.MinValue;
            PlaybackStatusBadge.Text = "Seek blocked";
            PlaybackStatusBadge.ToolTip = $"{session.FriendlyAppName} ignored seek while in the background (or track restricts seeking).";
            UpdateTimelineUi();
            _ = Task.Run(async () =>
            {
                await Task.Delay(2200).ConfigureAwait(false);
                if (_closing) return;
                await Dispatcher.InvokeAsync(() =>
                {
                    if (_stateMachine.State == IslandState.ExpandedMedia)
                    {
                        var cur = _stateMachine.SelectedSession;
                        if (cur is not null)
                        {
                            PlaybackStatusBadge.Text = cur.Status.ToString();
                            PlaybackStatusBadge.ToolTip = null;
                        }
                    }
                });
            });
        }
        else
        {
            // Schedule a clean post-seek resync even when paused (where _timelineTimer is stopped).
            _ = Task.Run(async () =>
            {
                await Task.Delay(1300).ConfigureAwait(false);
                if (_closing) return;
                await Dispatcher.InvokeAsync(() =>
                {
                    if (_stateMachine.State == IslandState.ExpandedMedia)
                        UpdateTimelineUi();
                });
            });
        }
    }

    private void VolumeSlider_DragStarted(object sender, RoutedEventArgs e) => _isDraggingVolume = true;

    private void VolumeSlider_DragCompleted(object sender, RoutedEventArgs e)
    {
        _isDraggingVolume = false;
        _volumeGraceUntilUtc = DateTimeOffset.UtcNow.AddMilliseconds(250);
        ApplyVolumeFromSlider(VolumeSlider.Value);
    }

    private void ApplyVolumeFromSlider(double sliderValue)
    {
        var level = sliderValue / 100.0;
        var session = _stateMachine.SelectedSession;
        var appAudio = session is not null
            ? _audioService.FindSessionForApp(session.SourceAppUserModelId, session.FriendlyAppName)
            : null;

        if (_preferAppVolume && appAudio is not null)
            _audioService.SetAppVolume(appAudio.Key, level);
        else
            _audioService.SetMasterVolume(level);

        var pct = (int)Math.Round(Math.Clamp(level, 0.0, 1.0) * 100.0);
        var scopeLabel = (_preferAppVolume && appAudio is not null) ? "App" : "Sys";
        var isMuted = (_preferAppVolume && appAudio is not null ? appAudio.IsMuted : _audioService.MasterVolume.IsMuted) || level < 0.01;
        VolumeScopeText.Text = isMuted ? $"{scopeLabel} · Muted" : $"{scopeLabel} {pct}%";
        VolumeScopeText.Foreground = new SolidColorBrush(isMuted ? Color.FromRgb(252, 165, 165) : Color.FromRgb(229, 233, 240));
        VolumeMuteButton.Background = new SolidColorBrush(isMuted ? Color.FromArgb(62, 239, 68, 68) : Colors.Transparent);
        VolumeMutePath.Data = isMuted ? VolMuteGeom : (level < 0.45 ? VolLowGeom : VolHighGeom);
        VolumeMutePath.Stroke = new SolidColorBrush(isMuted ? Color.FromRgb(252, 165, 165) : Color.FromRgb(229, 233, 240));
        VolumeSlider.Foreground = new SolidColorBrush(isMuted ? Color.FromArgb(180, 239, 68, 68) : _currentAccent);
    }

    private void VolumeScopeButton_Click(object sender, RoutedEventArgs e)
    {
        _preferAppVolume = !_preferAppVolume;
        UpdateVolumeUi();
    }

    private void VolumeMuteButton_Click(object sender, RoutedEventArgs e)
    {
        var session = _stateMachine.SelectedSession;
        var appAudio = session is not null
            ? _audioService.FindSessionForApp(session.SourceAppUserModelId, session.FriendlyAppName)
            : null;

        if (_preferAppVolume && appAudio is not null)
            _audioService.SetAppMute(appAudio.Key, !appAudio.IsMuted);
        else
            _audioService.SetMasterMute(!_audioService.MasterVolume.IsMuted);

        UpdateVolumeUi();
    }

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressSliderEvents) return;
        _volumeGraceUntilUtc = DateTimeOffset.UtcNow.AddMilliseconds(250);
        var nowTick = Environment.TickCount64;
        if (nowTick - _lastVolumeWriteTick < 16)
            return;
        _lastVolumeWriteTick = nowTick;
        ApplyVolumeFromSlider(e.NewValue);
    }

    private void QuickMuteButton_Click(object sender, RoutedEventArgs e)
    {
        _audioService.SetMasterMute(!_audioService.MasterVolume.IsMuted);
        RefreshQuickPanelUi();
    }

    private void QuickVolumeSlider_DragStarted(object sender, RoutedEventArgs e) => _isDraggingVolume = true;

    private void QuickVolumeSlider_DragCompleted(object sender, RoutedEventArgs e)
    {
        _isDraggingVolume = false;
        _volumeGraceUntilUtc = DateTimeOffset.UtcNow.AddMilliseconds(250);
        _audioService.SetMasterVolume(QuickVolumeSlider.Value / 100.0);
        QuickVolPctText.Text = $"{Math.Round(QuickVolumeSlider.Value)}%";
    }

    private void QuickVolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressSliderEvents) return;
        _volumeGraceUntilUtc = DateTimeOffset.UtcNow.AddMilliseconds(250);
        QuickVolPctText.Text = $"{Math.Round(e.NewValue)}%";
        var nowTick = Environment.TickCount64;
        if (nowTick - _lastVolumeWriteTick < 16)
            return;
        _lastVolumeWriteTick = nowTick;
        _audioService.SetMasterVolume(e.NewValue / 100.0);
    }

    private void QuickBrightnessSlider_DragStarted(object sender, RoutedEventArgs e) => _isDraggingBrightness = true;

    private void QuickBrightnessSlider_DragCompleted(object sender, RoutedEventArgs e)
    {
        _isDraggingBrightness = false;
        _brightnessGraceUntilUtc = DateTimeOffset.UtcNow.AddMilliseconds(250);
        if (_brightnessService.Current.IsSupported)
        {
            var pct = (int)Math.Round(QuickBrightnessSlider.Value);
            QuickBrightnessText.Text = $"{pct}%";
            _brightnessService.SetBrightness(pct);
        }
    }

    private void QuickBrightnessSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressBrightnessEvents || !_brightnessService.Current.IsSupported) return;
        _brightnessGraceUntilUtc = DateTimeOffset.UtcNow.AddMilliseconds(250);
        var pct = (int)Math.Round(e.NewValue);
        QuickBrightnessText.Text = $"{pct}%";
        _brightnessService.SetBrightness(pct);
    }

    private void QuickDndButton_Click(object sender, RoutedEventArgs e)
    {
        _settings.DoNotDisturb = !_settings.DoNotDisturb;
        _saveSettingsAction(_settings);
        RefreshQuickPanelUi();
    }

    private void QuickHideButton_Click(object sender, RoutedEventArgs e)
    {
        _stateMachine.SetManualHidden(true, _settings);
        UpdateTrayMenuChecks();
    }

    #endregion

    #region Tray Context Menu

    private MenuItem? _trayHideItem;
    private MenuItem? _trayDndItem;

    private void BuildTrayMenu()
    {
        _trayMenu = new ContextMenu { Style = (Style)FindResource("DarkContextMenu") };

        _trayHideItem = new MenuItem { Header = "Hide Dynamic Island", Style = (Style)FindResource("DarkMenuItem"), IsCheckable = true };
        _trayHideItem.Click += (_, _) => ToggleManualVisibility();

        _trayDndItem = new MenuItem { Header = "Pause Auto-Expand (DND)", Style = (Style)FindResource("DarkMenuItem"), IsCheckable = true };
        _trayDndItem.Click += (_, _) =>
        {
            _settings.DoNotDisturb = !_settings.DoNotDisturb;
            _saveSettingsAction(_settings);
            UpdateTrayMenuChecks();
        };

        var settingsItem = new MenuItem { Header = "Settings…", Style = (Style)FindResource("DarkMenuItem") };
        settingsItem.Click += (_, _) => _openSettingsAction();

        var restartItem = new MenuItem { Header = "Restart Media Service", Style = (Style)FindResource("DarkMenuItem") };
        restartItem.Click += async (_, _) => await _restartMediaAction();

        var exitItem = new MenuItem { Header = "Exit Dynamic Island", Style = (Style)FindResource("DarkMenuItem") };
        exitItem.Click += (_, _) => _exitAction();

        _trayMenu.Items.Add(_trayHideItem);
        _trayMenu.Items.Add(_trayDndItem);
        _trayMenu.Items.Add(new Separator { Background = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)), Margin = new Thickness(6, 3, 6, 3) });
        _trayMenu.Items.Add(settingsItem);
        _trayMenu.Items.Add(restartItem);
        _trayMenu.Items.Add(new Separator { Background = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)), Margin = new Thickness(6, 3, 6, 3) });
        _trayMenu.Items.Add(exitItem);

        UpdateTrayMenuChecks();
    }

    private void UpdateTrayMenuChecks()
    {
        if (_trayHideItem is not null) _trayHideItem.IsChecked = _stateMachine.IsManuallyHidden;
        if (_trayDndItem is not null) _trayDndItem.IsChecked = _settings.DoNotDisturb;
    }

    private void ShowTrayContextMenu()
    {
        if (_trayMenu is null) return;
        UpdateTrayMenuChecks();
        _trayMenu.Placement = PlacementMode.MousePoint;
        _trayMenu.IsOpen = true;
    }

    #endregion

    public void RunSeekSmokeTest()
    {
        // Verify SmoothSliderBehavior attached handler actually fires even if PreviewMouseLeftButtonDown is marked handled.
        _suppressSliderEvents = true;
        var savedVolVal = VolumeSlider.Value;
        var testArgs = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
        {
            RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent,
            Handled = true
        };
        var dragStartedSeen = false;
        void OnStart(object? s, RoutedEventArgs e) => dragStartedSeen = true;
        SmoothSliderBehavior.AddDragStartedHandler(VolumeSlider, OnStart);
        VolumeSlider.RaiseEvent(testArgs);
        var isDraggingAfterDown = SmoothSliderBehavior.GetIsDragging(VolumeSlider);
        SmoothSliderBehavior.RemoveDragStartedHandler(VolumeSlider, OnStart);
        VolumeSlider.Value = savedVolVal;
        _suppressSliderEvents = false;
        AppLogger.Info($"DRAG_VERIFIED={dragStartedSeen && isDraggingAfterDown} (started={dragStartedSeen}, isDragging={isDraggingAfterDown})");

        var session = _stateMachine.SelectedSession;
        if (session is null || !session.Timeline.IsSupported)
        {
            AppLogger.Info("SMOKE_SEEK_NO_SESSION");
            return;
        }

        // Set SeekSlider to the current track position so playback isn't disrupted, then raise DragCompletedEvent.
        var interp = TimelineInterpolator.Compute(session.Timeline, session.Status, DateTimeOffset.UtcNow);
        _suppressSliderEvents = true;
        SeekSlider.Value = Math.Clamp(interp.Fraction * 1000.0, 0.0, 1000.0);
        _suppressSliderEvents = false;

        SeekSlider.RaiseEvent(new RoutedEventArgs(SmoothSliderBehavior.DragStartedEvent, SeekSlider));
        SeekSlider.RaiseEvent(new RoutedEventArgs(SmoothSliderBehavior.DragCompletedEvent, SeekSlider));
    }

    public void DisposeAndClose()
    {
        if (_closing) return;
        _closing = true;
        _anim.Dispose();
        _hoverDwellTimer.Stop();
        _leaveCollapseTimer.Stop();
        _transientTimer.Stop();
        _pausedTimeoutTimer.Stop();
        _timelineTimer.Stop();
        _clockTimer.Stop();
        _seekCommitTimer.Stop();
        _stateMachine.StateChanged -= OnStateChanged;
        _mediaService.SessionsChanged -= OnMediaSessionsChanged;
        _audioService.MasterVolumeChanged -= OnMasterVolumeChanged;
        _audioService.AppSessionsChanged -= OnAppSessionsChanged;
        _batteryService.BatteryChanged -= OnBatteryChanged;
        _brightnessService.BrightnessChanged -= OnBrightnessChanged;
        _fullscreenDetector.FullscreenChanged -= OnFullscreenChanged;
        SmoothSliderBehavior.DragStateChanged -= OnAnySliderDragStateChanged;
        Close();
    }
}
