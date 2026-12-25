using DynamicIsland.Core.Audio;
using DynamicIsland.Core.Media;
using DynamicIsland.Core.System;

namespace DynamicIsland.Core.Interfaces;

public interface IMediaSessionService : IDisposable
{
    IReadOnlyList<MediaSessionSnapshot> CurrentSessions { get; }
    event EventHandler<IReadOnlyList<MediaSessionSnapshot>>? SessionsChanged;

    Task InitializeAsync(CancellationToken ct = default);
    Task<bool> TogglePlayPauseAsync(string sessionKey);
    Task<bool> PlayAsync(string sessionKey);
    Task<bool> PauseAsync(string sessionKey);
    Task<bool> SwitchAndPlayAsync(string targetSessionKey);
    Task<bool> NextAsync(string sessionKey);
    Task<bool> PreviousAsync(string sessionKey);
    Task<bool> SeekAsync(string sessionKey, TimeSpan position);
}

public interface IAudioControlService : IDisposable
{
    MasterVolumeState MasterVolume { get; }
    IReadOnlyList<AppAudioSession> AppSessions { get; }

    event EventHandler<MasterVolumeState>? MasterVolumeChanged;
    event EventHandler<IReadOnlyList<AppAudioSession>>? AppSessionsChanged;

    void Initialize();
    void SetMasterVolume(double level);
    void SetMasterMute(bool isMuted);
    void SetAppVolume(string appKey, double level);
    void SetAppMute(string appKey, bool isMuted);
    void RefreshSessions();
}

public interface IMonitorService
{
    IReadOnlyList<DisplayMonitorInfo> GetMonitors();
    DisplayMonitorInfo ResolveTargetMonitor(string targetMonitorId);
}

public interface IFullscreenDetector : IDisposable
{
    bool IsFullscreenActive { get; }
    event EventHandler<bool>? FullscreenChanged;
    void Start(IntPtr ignoredWindowHandle, Func<IntRect?> islandMonitorBoundsProvider, Func<bool> checkAllMonitorsProvider);
    void Reevaluate();
}

public interface IBatteryService : IDisposable
{
    BatterySnapshot Current { get; }
    event EventHandler<BatterySnapshot>? BatteryChanged;
    void Start();
    void Refresh();
}

public interface IBrightnessService : IDisposable
{
    BrightnessSnapshot Current { get; }
    event EventHandler<BrightnessSnapshot>? BrightnessChanged;
    void Initialize(IntPtr monitorHandle);
    void SetBrightness(int percent);
}

public interface IStartupService
{
    bool IsEnabled();
    void SetEnabled(bool enabled);
}

public interface IStartMenuShortcutService
{
    string ShortcutPath { get; }
    bool IsEnabled();
    void SetEnabled(bool enabled);
}
