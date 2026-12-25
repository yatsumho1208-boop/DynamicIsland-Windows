using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using DynamicIsland.Core.Audio;
using DynamicIsland.Core.Interfaces;
using static DynamicIsland.Platform.Audio.WasapiInterop;

namespace DynamicIsland.Platform.Audio;

public sealed class WasapiAudioService : IAudioControlService, IMMNotificationClient, IAudioEndpointVolumeCallback, IAudioSessionNotification, IAudioSessionEvents
{
    private readonly object _lock = new();
    private IMMDeviceEnumerator? _enumerator;
    private IMMDevice? _device;
    private IAudioEndpointVolume? _endpointVolume;
    private IAudioSessionManager2? _sessionManager;
    private string _deviceName = "Speakers";
    private bool _disposed;
    private CancellationTokenSource? _sessionRefreshCts;

    private readonly List<IAudioSessionControl2> _trackedControls = [];
    private readonly Dictionary<string, List<ISimpleAudioVolume>> _volumesByAppKey = new(StringComparer.OrdinalIgnoreCase);

    public MasterVolumeState MasterVolume { get; private set; } = MasterVolumeState.Unavailable;
    public IReadOnlyList<AppAudioSession> AppSessions { get; private set; } = [];

    public event EventHandler<MasterVolumeState>? MasterVolumeChanged;
    public event EventHandler<IReadOnlyList<AppAudioSession>>? AppSessionsChanged;

    public void Initialize()
    {
        if (_disposed) return;
        try
        {
            _enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            _enumerator.RegisterEndpointNotificationCallback(this);
            BindDefaultDevice();
        }
        catch
        {
            MasterVolume = MasterVolumeState.Unavailable;
        }
    }

    private void BindDefaultDevice()
    {
        lock (_lock)
        {
            UnbindCurrentDevice();
            if (_enumerator is null || _disposed) return;

            if (_enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, out var device) != 0 || device is null)
            {
                MasterVolume = MasterVolumeState.Unavailable;
                MasterVolumeChanged?.Invoke(this, MasterVolume);
                return;
            }

            _device = device;
            _deviceName = ReadDeviceFriendlyName(device);

            var epGuid = typeof(IAudioEndpointVolume).GUID;
            if (device.Activate(ref epGuid, CLSCTX_ALL, IntPtr.Zero, out var epObj) == 0 && epObj is IAudioEndpointVolume ep)
            {
                _endpointVolume = ep;
                _endpointVolume.RegisterControlChangeNotify(this);
                if (_endpointVolume.GetMasterVolumeLevelScalar(out var lvl) == 0 &&
                    _endpointVolume.GetMute(out var muted) == 0)
                {
                    MasterVolume = new MasterVolumeState(Math.Clamp(lvl, 0f, 1f), muted, _deviceName, true);
                    MasterVolumeChanged?.Invoke(this, MasterVolume);
                }
            }

            var smGuid = typeof(IAudioSessionManager2).GUID;
            if (device.Activate(ref smGuid, CLSCTX_ALL, IntPtr.Zero, out var smObj) == 0 && smObj is IAudioSessionManager2 sm)
            {
                _sessionManager = sm;
                _sessionManager.RegisterSessionNotification(this);
            }
        }

        RefreshSessions();
    }

    public void SetMasterVolume(double level)
    {
        var clamped = (float)Math.Clamp(level, 0.0, 1.0);
        lock (_lock)
        {
            if (_endpointVolume is null) return;
            var ctx = Guid.Empty;
            _endpointVolume.SetMasterVolumeLevelScalar(clamped, ref ctx);
            MasterVolume = MasterVolume with { Level = clamped };
        }
    }

    public void SetMasterMute(bool isMuted)
    {
        lock (_lock)
        {
            if (_endpointVolume is null) return;
            var ctx = Guid.Empty;
            _endpointVolume.SetMute(isMuted, ref ctx);
            MasterVolume = MasterVolume with { IsMuted = isMuted };
        }
    }

    public void SetAppVolume(string appKey, double level)
    {
        var clamped = (float)Math.Clamp(level, 0.0, 1.0);
        lock (_lock)
        {
            if (!_volumesByAppKey.TryGetValue(appKey, out var volumes))
                return;

            var ctx = Guid.Empty;
            foreach (var vol in volumes)
            {
                try { vol.SetMasterVolume(clamped, ref ctx); }
                catch { }
            }

            AppSessions = AppSessions
                .Select(s => string.Equals(s.Key, appKey, StringComparison.OrdinalIgnoreCase) ? s with { Volume = clamped } : s)
                .ToList();
        }
        AppSessionsChanged?.Invoke(this, AppSessions);
    }

    public void SetAppMute(string appKey, bool isMuted)
    {
        lock (_lock)
        {
            if (!_volumesByAppKey.TryGetValue(appKey, out var volumes))
                return;

            var ctx = Guid.Empty;
            foreach (var vol in volumes)
            {
                try { vol.SetMute(isMuted, ref ctx); }
                catch { }
            }

            AppSessions = AppSessions
                .Select(s => string.Equals(s.Key, appKey, StringComparison.OrdinalIgnoreCase) ? s with { IsMuted = isMuted } : s)
                .ToList();
        }
        AppSessionsChanged?.Invoke(this, AppSessions);
    }

    public void RefreshSessions()
    {
        if (_disposed) return;

        List<AppAudioSession> snapshot;
        lock (_lock)
        {
            ClearTrackedSessions();
            _volumesByAppKey.Clear();

            if (_sessionManager is null)
            {
                AppSessions = [];
                snapshot = [];
            }
            else
            {
                snapshot = EnumerateGroupedSessionsLocked();
                AppSessions = snapshot;
            }
        }

        AppSessionsChanged?.Invoke(this, snapshot);
    }

    private List<AppAudioSession> EnumerateGroupedSessionsLocked()
    {
        var groups = new Dictionary<string, (string ProcName, string DisplayName, string? ExePath, bool Active, bool AnyMuted, double VolSum, int Count, HashSet<int> Pids)>(StringComparer.OrdinalIgnoreCase);

        if (_sessionManager!.GetSessionEnumerator(out var enumerator) != 0 || enumerator is null)
            return [];

        try
        {
            enumerator.GetCount(out var count);
            for (var i = 0; i < count; i++)
            {
                if (enumerator.GetSession(i, out var ctrl) != 0 || ctrl is null)
                    continue;

                if (ctrl is not IAudioSessionControl2 ctrl2)
                {
                    Marshal.ReleaseComObject(ctrl);
                    continue;
                }

                try
                {
                    if (ctrl2.IsSystemSoundsSession() == 0)
                        continue;

                    ctrl2.GetState(out var state);
                    if (state == AudioSessionState.Expired)
                        continue;

                    ctrl2.GetProcessId(out var pidU);
                    var pid = (int)pidU;
                    if (pid <= 0)
                        continue;

                    var (procName, exePath) = GetProcessInfo(pid);
                    if (string.IsNullOrWhiteSpace(procName))
                        continue;

                    ctrl2.RegisterAudioSessionNotification(this);
                    _trackedControls.Add(ctrl2);

                    var vol = ctrl as ISimpleAudioVolume;
                    float level = 1.0f;
                    bool muted = false;
                    if (vol is not null)
                    {
                        vol.GetMasterVolume(out level);
                        vol.GetMute(out muted);
                    }

                    var key = procName.ToLowerInvariant();
                    if (vol is not null)
                    {
                        if (!_volumesByAppKey.TryGetValue(key, out var list))
                        {
                            list = [];
                            _volumesByAppKey[key] = list;
                        }
                        list.Add(vol);
                    }

                    var isActive = state == AudioSessionState.Active;
                    var displayName = FriendlyNameFromProcess(procName);
                    if (groups.TryGetValue(key, out var existing))
                    {
                        existing.Pids.Add(pid);
                        groups[key] = (
                            existing.ProcName,
                            existing.DisplayName,
                            existing.ExePath ?? exePath,
                            existing.Active || isActive,
                            existing.AnyMuted && muted,
                            existing.VolSum + level,
                            existing.Count + 1,
                            existing.Pids);
                    }
                    else
                    {
                        groups[key] = (procName, displayName, exePath, isActive, muted, level, 1, [pid]);
                    }
                }
                catch
                {
                    // Skip broken session safely.
                }
            }
        }
        finally
        {
            Marshal.ReleaseComObject(enumerator);
        }

        return groups
            .Select(kv => new AppAudioSession(
                Key: kv.Key,
                ProcessName: kv.Value.ProcName,
                DisplayName: kv.Value.DisplayName,
                Volume: Math.Clamp(kv.Value.VolSum / Math.Max(1, kv.Value.Count), 0.0, 1.0),
                IsMuted: kv.Value.AnyMuted,
                IsActive: kv.Value.Active,
                ProcessIds: kv.Value.Pids.ToList(),
                ExecutablePath: kv.Value.ExePath))
            .OrderByDescending(s => s.IsActive)
            .ThenBy(s => s.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public AppAudioSession? FindSessionForApp(string aumid, string friendlyAppName)
    {
        var sessions = AppSessions;
        if (sessions.Count == 0) return null;

        // 1. Exact/substring match on process name vs AUMID
        var match = sessions.FirstOrDefault(s =>
            (!string.IsNullOrWhiteSpace(aumid) && aumid.Contains(s.ProcessName, StringComparison.OrdinalIgnoreCase)) ||
            (!string.IsNullOrWhiteSpace(friendlyAppName) && s.DisplayName.Equals(friendlyAppName, StringComparison.OrdinalIgnoreCase)));

        if (match is not null) return match;

        // 2. Fuzzy token match (e.g., "Google Chrome" -> "chrome", "Microsoft Edge" -> "msedge")
        return sessions.FirstOrDefault(s =>
            friendlyAppName.Contains(s.DisplayName, StringComparison.OrdinalIgnoreCase) ||
            friendlyAppName.Contains(s.ProcessName, StringComparison.OrdinalIgnoreCase) ||
            s.DisplayName.Contains(friendlyAppName, StringComparison.OrdinalIgnoreCase));
    }

    private void ScheduleSessionRefresh()
    {
        if (_disposed) return;

        CancellationTokenSource cts;
        CancellationToken token;
        lock (_lock)
        {
            var prev = _sessionRefreshCts;
            cts = new CancellationTokenSource();
            token = cts.Token;
            _sessionRefreshCts = cts;
            if (prev is not null)
            {
                try { prev.Cancel(); } catch { }
            }
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(80, token).ConfigureAwait(false);
                if (!token.IsCancellationRequested && !_disposed)
                    RefreshSessions();
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                cts.Dispose();
            }
        });
    }

    #region COM Callbacks

    void IAudioEndpointVolumeCallback.OnNotify(IntPtr pNotifyData)
    {
        if (_disposed || pNotifyData == IntPtr.Zero) return;
        try
        {
            var data = Marshal.PtrToStructure<AUDIO_VOLUME_NOTIFICATION_DATA>(pNotifyData);
            var next = new MasterVolumeState(Math.Clamp(data.fMasterVolume, 0f, 1f), data.bMuted, _deviceName, true);
            MasterVolume = next;
            MasterVolumeChanged?.Invoke(this, next);
        }
        catch
        {
        }
    }

    void IMMNotificationClient.OnDefaultDeviceChanged(EDataFlow flow, ERole role, string pwstrDefaultDeviceId)
    {
        if (flow == EDataFlow.eRender && role == ERole.eMultimedia && !_disposed)
        {
            Task.Run(BindDefaultDevice);
        }
    }

    void IMMNotificationClient.OnDeviceStateChanged(string pwstrDeviceId, uint dwNewState) { }
    void IMMNotificationClient.OnDeviceAdded(string pwstrDeviceId) { }
    void IMMNotificationClient.OnDeviceRemoved(string pwstrDeviceId) { }
    void IMMNotificationClient.OnPropertyValueChanged(string pwstrDeviceId, PROPERTYKEY key) { }

    void IAudioSessionNotification.OnSessionCreated(IAudioSessionControl NewSession)
    {
        ScheduleSessionRefresh();
    }

    void IAudioSessionEvents.OnDisplayNameChanged(string NewDisplayName, ref Guid EventContext) { }
    void IAudioSessionEvents.OnIconPathChanged(string NewIconPath, ref Guid EventContext) { }
    void IAudioSessionEvents.OnSimpleVolumeChanged(float NewVolume, bool NewMute, ref Guid EventContext)
    {
        ScheduleSessionRefresh();
    }
    void IAudioSessionEvents.OnChannelVolumeChanged(uint ChannelCount, IntPtr NewChannelVolumeArray, uint ChangedChannel, ref Guid EventContext) { }
    void IAudioSessionEvents.OnGroupingParamChanged(ref Guid NewGroupingParam, ref Guid EventContext) { }
    void IAudioSessionEvents.OnStateChanged(AudioSessionState NewState)
    {
        ScheduleSessionRefresh();
    }
    void IAudioSessionEvents.OnSessionDisconnected(int DisconnectReason)
    {
        ScheduleSessionRefresh();
    }

    #endregion

    private static string ReadDeviceFriendlyName(IMMDevice device)
    {
        try
        {
            if (device.OpenPropertyStore(0, out var store) == 0 && store is not null)
            {
                try
                {
                    var key = PKEY_Device_FriendlyName;
                    if (store.GetValue(ref key, out var pv) == 0)
                    {
                        try
                        {
                            if (pv.vt == 31 && pv.ptrVal != IntPtr.Zero) // VT_LPWSTR
                                return Marshal.PtrToStringUni(pv.ptrVal) ?? "Audio Output";
                        }
                        finally
                        {
                            PropVariantClear(ref pv);
                        }
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(store);
                }
            }
        }
        catch
        {
        }
        return "Audio Output";
    }

    private static (string ProcessName, string? ExePath) GetProcessInfo(int pid)
    {
        try
        {
            using var proc = Process.GetProcessById(pid);
            string? path = null;
            try { path = proc.MainModule?.FileName; } catch { }
            return (proc.ProcessName, path);
        }
        catch
        {
            return ("", null);
        }
    }

    private static string FriendlyNameFromProcess(string procName) =>
        procName.ToLowerInvariant() switch
        {
            "spotify" => "Spotify",
            "chrome" => "Google Chrome",
            "msedge" => "Microsoft Edge",
            "firefox" => "Firefox",
            "brave" => "Brave",
            "opera" => "Opera",
            "vivaldi" => "Vivaldi",
            "vlc" => "VLC Media Player",
            "mpv" => "mpv",
            "foobar2000" => "foobar2000",
            "potplayermini64" => "PotPlayer",
            "wmplayer" => "Windows Media Player",
            "discord" => "Discord",
            "applemusic" => "Apple Music",
            "tidal" => "TIDAL",
            _ => procName.Length > 0 ? char.ToUpperInvariant(procName[0]) + procName[1..] : "App"
        };

    private void ClearTrackedSessions()
    {
        foreach (var ctrl in _trackedControls)
        {
            try { ctrl.UnregisterAudioSessionNotification(this); } catch { }
            try { Marshal.ReleaseComObject(ctrl); } catch { }
        }
        _trackedControls.Clear();
    }

    private void UnbindCurrentDevice()
    {
        ClearTrackedSessions();
        _volumesByAppKey.Clear();

        if (_sessionManager is not null)
        {
            try { _sessionManager.UnregisterSessionNotification(this); } catch { }
            try { Marshal.ReleaseComObject(_sessionManager); } catch { }
            _sessionManager = null;
        }

        if (_endpointVolume is not null)
        {
            try { _endpointVolume.UnregisterControlChangeNotify(this); } catch { }
            try { Marshal.ReleaseComObject(_endpointVolume); } catch { }
            _endpointVolume = null;
        }

        if (_device is not null)
        {
            try { Marshal.ReleaseComObject(_device); } catch { }
            _device = null;
        }
    }

    public void Dispose()
    {
        _disposed = true;
        lock (_lock)
        {
            try { _sessionRefreshCts?.Cancel(); } catch { }
            _sessionRefreshCts = null;

            UnbindCurrentDevice();

            if (_enumerator is not null)
            {
                try { _enumerator.UnregisterEndpointNotificationCallback(this); } catch { }
                try { Marshal.ReleaseComObject(_enumerator); } catch { }
                _enumerator = null;
            }
        }
    }
}
