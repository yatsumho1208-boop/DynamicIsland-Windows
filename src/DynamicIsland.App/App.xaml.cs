using System.Windows;
using System.Windows.Threading;
using DynamicIsland.App.Logging;
using DynamicIsland.App.Overlay;
using DynamicIsland.App.SettingsUi;
using DynamicIsland.Core.Settings;
using DynamicIsland.Core.StateMachine;
using DynamicIsland.Platform.Audio;
using DynamicIsland.Platform.Fullscreen;
using DynamicIsland.Platform.Media;
using DynamicIsland.Platform.SystemServices;
using DynamicIsland.Platform.Tray;
using DynamicIsland.Platform.Windowing;

namespace DynamicIsland.App;

public partial class App : Application
{
    private const string SingleInstanceMutexName = "DynamicIsland_SingleInstance_Mutex";
    private Mutex? _singleInstanceMutex;

    private SettingsStore _settingsStore = null!;
    private AppSettings _settings = null!;
    private IslandStateMachine _stateMachine = null!;
    private MonitorService _monitorService = null!;
    private NativeWindowHelper _windowHelper = null!;
    private FullscreenDetector _fullscreenDetector = null!;
    private AppIdentityResolver _identityResolver = null!;
    private AppLauncherService _launcherService = null!;
    private GsmtcMediaService _mediaService = null!;
    private WasapiAudioService _audioService = null!;
    private BatteryService _batteryService = null!;
    private BrightnessService _brightnessService = null!;
    private StartupService _startupService = null!;
    private StartMenuShortcutService _startMenuService = null!;
    private TrayIconService _trayService = null!;

    private IslandWindow? _islandWindow;
    private SettingsWindow? _settingsWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        _singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out var createdNew);
        if (!createdNew)
        {
            AppLogger.Info("Another instance is already running; exiting.");
            Shutdown(0);
            return;
        }

        try
        {
            AppLogger.Info("Dynamic Island starting up...");
            _settingsStore = new SettingsStore();
            _settings = _settingsStore.Load();

            _stateMachine = new IslandStateMachine();
            _monitorService = new MonitorService();
            _windowHelper = new NativeWindowHelper();
            _fullscreenDetector = new FullscreenDetector();
            _identityResolver = new AppIdentityResolver();
            _launcherService = new AppLauncherService(_identityResolver);
            _mediaService = new GsmtcMediaService(_identityResolver);
            _audioService = new WasapiAudioService();
            _batteryService = new BatteryService();
            _brightnessService = new BrightnessService();
            _startupService = new StartupService();
            _startMenuService = new StartMenuShortcutService();
            _trayService = new TrayIconService();

            // Sync startup toggle state with actual registry entry on boot
            _settings.LaunchAtStartup = _startupService.IsEnabled();

            _islandWindow = new IslandWindow(
                _settings,
                _stateMachine,
                _monitorService,
                _windowHelper,
                _fullscreenDetector,
                _identityResolver,
                _launcherService,
                _mediaService,
                _audioService,
                _batteryService,
                _brightnessService,
                _trayService,
                OpenSettingsWindow,
                ApplyAndSaveSettings,
                RestartMediaServiceAsync,
                ShutdownGracefully);

            _islandWindow.Show();
            AppLogger.Info("Overlay window initialized.");

            _ = Task.Run(async () =>
            {
                try
                {
                    _audioService.Initialize();
                    AppLogger.Info($"WASAPI ready: available={_audioService.MasterVolume.IsAvailable}, device=\"{_audioService.MasterVolume.DeviceName}\", sessions={_audioService.AppSessions.Count}");

                    _batteryService.Start();
                    AppLogger.Info($"Battery ready: hasBattery={_batteryService.Current.HasBattery}, pct={_batteryService.Current.Percent}%");

                    var targetMonitor = _monitorService.ResolveTargetMonitor(_settings.TargetMonitorId);
                    _brightnessService.Initialize(_monitorService.GetMonitorHandle(targetMonitor));

                    await _mediaService.InitializeAsync().ConfigureAwait(false);
                    AppLogger.Info($"GSMTC ready: sessions={_mediaService.CurrentSessions.Count}");

                    if (e.Args.Contains("--smoke-settings", StringComparer.OrdinalIgnoreCase))
                    {
                        await Dispatcher.InvokeAsync(() =>
                        {
                            OpenSettingsWindow();
                            AppLogger.Info("SMOKE_SETTINGS_OPENED");
                        });
                        await Task.Delay(1200).ConfigureAwait(false);
                        await Dispatcher.InvokeAsync(() =>
                        {
                            _settingsWindow?.Close();
                            AppLogger.Info("SMOKE_SETTINGS_OK");
                            ShutdownGracefully();
                        });
                    }
                    else if (e.Args.Contains("--smoke-seek", StringComparer.OrdinalIgnoreCase))
                    {
                        await Task.Delay(600).ConfigureAwait(false);
                        await Dispatcher.InvokeAsync(() =>
                        {
                            _islandWindow?.RunSeekSmokeTest();
                        });
                        await Task.Delay(1500).ConfigureAwait(false);
                        await Dispatcher.InvokeAsync(() =>
                        {
                            AppLogger.Info("SMOKE_SEEK_DONE");
                            ShutdownGracefully();
                        });
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Error("Background service initialization error", ex);
                }
            });
        }
        catch (Exception ex)
        {
            AppLogger.Error("Fatal startup error", ex);
            MessageBox.Show($"Dynamic Island failed to start:\n{ex.Message}", "Dynamic Island", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private void ApplyAndSaveSettings(AppSettings updated)
    {
        updated.Normalize();
        var oldStartup = _settings.LaunchAtStartup;
        _settings = updated.Clone();

        try
        {
            _settingsStore.Save(_settings);
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed saving settings", ex);
        }

        if (oldStartup != _settings.LaunchAtStartup)
            _startupService.SetEnabled(_settings.LaunchAtStartup);

        _islandWindow?.ApplySettings(_settings);
    }

    private void OpenSettingsWindow()
    {
        if (_settingsWindow is not null)
        {
            if (_settingsWindow.WindowState == WindowState.Minimized)
                _settingsWindow.WindowState = WindowState.Normal;
            _settingsWindow.Activate();
            return;
        }

        _settingsWindow = new SettingsWindow(
            _settings.Clone(),
            _monitorService,
            _mediaService,
            _audioService,
            _brightnessService,
            _batteryService,
            _startMenuService,
            ApplyAndSaveSettings);

        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    private async Task RestartMediaServiceAsync()
    {
        try
        {
            AppLogger.Info("Restarting GSMTC media service...");
            _mediaService.Dispose();
            _mediaService = new GsmtcMediaService(_identityResolver);
            _islandWindow?.RebindMediaService(_mediaService);
            await _mediaService.InitializeAsync().ConfigureAwait(false);
            AppLogger.Info($"GSMTC restarted: sessions={_mediaService.CurrentSessions.Count}");
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed restarting media service", ex);
        }
    }

    private void ShutdownGracefully()
    {
        AppLogger.Info("Dynamic Island shutting down gracefully...");
        Shutdown(0);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _settingsWindow?.Close(); } catch { }
        try { _islandWindow?.DisposeAndClose(); } catch { }
        try { _trayService?.Dispose(); } catch { }
        try { _fullscreenDetector?.Dispose(); } catch { }
        try { _windowHelper?.Dispose(); } catch { }
        try { _mediaService?.Dispose(); } catch { }
        try { _audioService?.Dispose(); } catch { }
        try { _batteryService?.Dispose(); } catch { }
        try { _brightnessService?.Dispose(); } catch { }

        if (_singleInstanceMutex is not null)
        {
            try { _singleInstanceMutex.ReleaseMutex(); } catch { }
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
        }

        AppLogger.Info("Dynamic Island exited cleanly.");
        base.OnExit(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        AppLogger.Error("Unhandled UI exception", e.Exception);
        e.Handled = true;
    }

    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
            AppLogger.Error("Unhandled domain exception", ex);
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        AppLogger.Error("Unobserved task exception", e.Exception);
        e.SetObserved();
    }
}
