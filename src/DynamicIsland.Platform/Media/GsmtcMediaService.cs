using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;
using DynamicIsland.Core.Interfaces;
using DynamicIsland.Core.Media;
using Windows.Media;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace DynamicIsland.Platform.Media;

public sealed class GsmtcMediaService : IMediaSessionService
{
    private const int MaxArtworkCacheEntries = 24;

    private readonly AppIdentityResolver _identityResolver;
    private readonly object _lock = new();
    private readonly Dictionary<string, GlobalSystemMediaTransportControlsSession> _sessionsByKey = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _sessionLastThumbKey = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<string> _artworkLruOrder = new();
    private readonly Dictionary<string, (BitmapSource Image, RgbColor Accent)> _artworkCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BitmapSource?> _appIconCache = new(StringComparer.OrdinalIgnoreCase);

    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private CancellationTokenSource? _refreshCts;
    private bool _disposed;

    public IReadOnlyList<MediaSessionSnapshot> CurrentSessions { get; private set; } = [];
    public event EventHandler<IReadOnlyList<MediaSessionSnapshot>>? SessionsChanged;

    public GsmtcMediaService(AppIdentityResolver identityResolver)
    {
        _identityResolver = identityResolver;
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        if (_disposed) return;

        try
        {
            var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            if (_disposed || ct.IsCancellationRequested) return;

            _manager = manager;
            _manager.SessionsChanged += OnManagerSessionsChanged;
            _manager.CurrentSessionChanged += OnManagerCurrentSessionChanged;

            SyncSessionSubscriptions();
            await RefreshAllSessionsAsync().ConfigureAwait(false);
        }
        catch (COMException)
        {
            CurrentSessions = [];
            SessionsChanged?.Invoke(this, CurrentSessions);
        }
        catch (Exception)
        {
            CurrentSessions = [];
            SessionsChanged?.Invoke(this, CurrentSessions);
        }
    }

    public BitmapSource? GetArtwork(string? artworkKey)
    {
        if (string.IsNullOrEmpty(artworkKey)) return null;
        lock (_lock)
        {
            return _artworkCache.TryGetValue(artworkKey, out var entry) ? entry.Image : null;
        }
    }

    public BitmapSource? GetAppIcon(string aumid)
    {
        lock (_lock)
        {
            if (_appIconCache.TryGetValue(aumid, out var cached))
                return cached;
        }

        var resolved = _identityResolver.Resolve(aumid);
        lock (_lock)
        {
            _appIconCache[aumid] = resolved.Icon;
        }
        return resolved.Icon;
    }

    private void OnManagerSessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender, SessionsChangedEventArgs args)
    {
        SyncSessionSubscriptions();
        ScheduleRefresh();
    }

    private void OnManagerCurrentSessionChanged(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args)
    {
        ScheduleRefresh();
    }

    private void OnSessionPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args)
    {
        ScheduleRefresh();
    }

    private void OnSessionPlaybackInfoChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args)
    {
        ScheduleRefresh();
    }

    private void OnSessionTimelineChanged(GlobalSystemMediaTransportControlsSession sender, TimelinePropertiesChangedEventArgs args)
    {
        ScheduleRefresh();
    }

    private void SyncSessionSubscriptions()
    {
        if (_manager is null || _disposed) return;

        IReadOnlyList<GlobalSystemMediaTransportControlsSession> sessions;
        try
        {
            sessions = _manager.GetSessions();
        }
        catch
        {
            return;
        }

        lock (_lock)
        {
            var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var session in sessions)
            {
                var key = BuildSessionKey(session);
                seenKeys.Add(key);

            if (_sessionsByKey.TryGetValue(key, out var existing))
            {
                if (!ReferenceEquals(existing, session))
                {
                    UnsubscribeSession(existing);
                    _sessionsByKey[key] = session;
                    try
                    {
                        session.MediaPropertiesChanged += OnSessionPropertiesChanged;
                        session.PlaybackInfoChanged += OnSessionPlaybackInfoChanged;
                        session.TimelinePropertiesChanged += OnSessionTimelineChanged;
                    }
                    catch
                    {
                    }
                }
            }
            else
            {
                _sessionsByKey[key] = session;
                try
                {
                    session.MediaPropertiesChanged += OnSessionPropertiesChanged;
                    session.PlaybackInfoChanged += OnSessionPlaybackInfoChanged;
                    session.TimelinePropertiesChanged += OnSessionTimelineChanged;
                }
                catch
                {
                }
            }
            }

            foreach (var staleKey in _sessionsByKey.Keys.Where(k => !seenKeys.Contains(k)).ToList())
            {
                var stale = _sessionsByKey[staleKey];
                _sessionsByKey.Remove(staleKey);
                _sessionLastThumbKey.Remove(staleKey);
                UnsubscribeSession(stale);
            }
        }
    }

    private void ScheduleRefresh()
    {
        if (_disposed) return;

        CancellationTokenSource cts;
        CancellationToken token;
        lock (_lock)
        {
            var prev = _refreshCts;
            cts = new CancellationTokenSource();
            token = cts.Token;
            _refreshCts = cts;
            if (prev is not null)
            {
                try { prev.Cancel(); } catch { }
            }
        }

        _ = Task.Run(async () =>
        {
            try
            {
                // Tiny debounce coalesces burst events during rapid track skipping.
                await Task.Delay(35, token).ConfigureAwait(false);
                if (token.IsCancellationRequested || _disposed) return;
                await RefreshAllSessionsAsync(token).ConfigureAwait(false);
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

    private async Task RefreshAllSessionsAsync(CancellationToken ct = default)
    {
        if (_manager is null || _disposed) return;

        List<(string Key, GlobalSystemMediaTransportControlsSession Session)> activeSessions;
        string? currentKey = null;

        try
        {
            var current = _manager.GetCurrentSession();
            if (current is not null)
                currentKey = BuildSessionKey(current);
        }
        catch
        {
        }

        lock (_lock)
        {
            activeSessions = _sessionsByKey.Select(kv => (kv.Key, kv.Value)).ToList();
        }

        var snapshots = new List<MediaSessionSnapshot>(activeSessions.Count);
        foreach (var (key, session) in activeSessions)
        {
            if (ct.IsCancellationRequested || _disposed) return;
            var snap = await ReadSessionSnapshotAsync(key, session, string.Equals(key, currentKey, StringComparison.OrdinalIgnoreCase), ct).ConfigureAwait(false);
            if (snap is not null)
                snapshots.Add(snap);
        }

        CurrentSessions = snapshots;
        SessionsChanged?.Invoke(this, snapshots);
    }

    private async Task<MediaSessionSnapshot?> ReadSessionSnapshotAsync(
        string key,
        GlobalSystemMediaTransportControlsSession session,
        bool isCurrent,
        CancellationToken ct)
    {
        try
        {
            var aumid = session.SourceAppUserModelId ?? "";
            var identity = _identityResolver.Resolve(aumid);
            lock (_lock)
            {
                _appIconCache[aumid] = identity.Icon;
            }

            var playbackInfo = session.GetPlaybackInfo();
            var status = MapStatus(playbackInfo?.PlaybackStatus);
            var contentKind = MapContentKind(playbackInfo?.PlaybackType);
            var controls = playbackInfo?.Controls;
            var timeline = ReadTimeline(session, playbackInfo, out var hasSeekRange);
            var capabilities = controls is not null
                ? new MediaCapabilities(
                    CanPlay: controls.IsPlayEnabled,
                    CanPause: controls.IsPauseEnabled,
                    CanTogglePlayPause: controls.IsPlayPauseToggleEnabled || controls.IsPlayEnabled || controls.IsPauseEnabled,
                    CanNext: controls.IsNextEnabled,
                    CanPrevious: controls.IsPreviousEnabled,
                    CanStop: controls.IsStopEnabled,
                    CanSeek: controls.IsPlaybackPositionEnabled || hasSeekRange)
                : MediaCapabilities.None;

            string title = "", artist = "", album = "", subtitle = "";
            IRandomAccessStreamReference? thumbnailRef = null;

            try
            {
                var props = await session.TryGetMediaPropertiesAsync();
                if (props is not null)
                {
                    title = props.Title ?? "";
                    artist = props.Artist ?? "";
                    album = props.AlbumTitle ?? "";
                    subtitle = props.Subtitle ?? "";
                    if (contentKind == MediaContentKind.Unknown)
                        contentKind = MapContentKind(props.PlaybackType);
                    thumbnailRef = props.Thumbnail;
                }
            }
            catch (COMException)
            {
                // Some sessions briefly throw while transitioning tracks.
            }
            string? artworkKey = null;
            RgbColor? accent = null;

            if (thumbnailRef is not null)
            {
                var candidateKey = $"{key}|{title}|{artist}|{album}";
                lock (_lock)
                {
                    if (_artworkCache.TryGetValue(candidateKey, out var cached))
                    {
                        artworkKey = candidateKey;
                        accent = cached.Accent;
                    }
                }

                if (artworkKey is null && !ct.IsCancellationRequested)
                {
                    var loaded = await LoadThumbnailAsync(thumbnailRef, ct).ConfigureAwait(false);
                    if (loaded is not null)
                    {
                        artworkKey = candidateKey;
                        accent = loaded.Value.Accent;
                        CacheArtwork(candidateKey, loaded.Value.Image, loaded.Value.Accent);
                        lock (_lock) { _sessionLastThumbKey[key] = candidateKey; }
                    }
                    else
                    {
                        lock (_lock)
                        {
                            if (_sessionLastThumbKey.TryGetValue(key, out var prevKey) &&
                                _artworkCache.TryGetValue(prevKey, out var prevEntry))
                            {
                                artworkKey = prevKey;
                                accent = prevEntry.Accent;
                            }
                        }
                    }
                }
            }

            return new MediaSessionSnapshot(
                SessionKey: key,
                SourceAppUserModelId: aumid,
                FriendlyAppName: identity.FriendlyName,
                Title: title,
                Artist: artist,
                Album: album,
                Subtitle: subtitle,
                Status: status,
                ContentKind: contentKind,
                Capabilities: capabilities,
                Timeline: timeline,
                ArtworkKey: artworkKey,
                AccentColor: accent,
                IsSystemCurrent: isCurrent);
        }
        catch
        {
            return null;
        }
    }

    private static MediaTimelineSnapshot ReadTimeline(
        GlobalSystemMediaTransportControlsSession session,
        GlobalSystemMediaTransportControlsSessionPlaybackInfo? playbackInfo,
        out bool hasSeekRange)
    {
        hasSeekRange = false;
        try
        {
            var tp = session.GetTimelineProperties();
            if (tp is null || tp.EndTime <= tp.StartTime)
                return MediaTimelineSnapshot.Unsupported;

            hasSeekRange = tp.MaxSeekTime > tp.MinSeekTime;

            var rate = playbackInfo?.PlaybackRate ?? 1.0;
            if (double.IsNaN(rate) || double.IsInfinity(rate) || rate <= 0.0)
                rate = 1.0;

            return new MediaTimelineSnapshot(
                StartTime: tp.StartTime,
                EndTime: tp.EndTime,
                Position: tp.Position,
                LastUpdatedUtc: tp.LastUpdatedTime,
                PlaybackRate: rate,
                IsSupported: true);
        }
        catch
        {
            return MediaTimelineSnapshot.Unsupported;
        }
    }

    private static async Task<(BitmapSource Image, RgbColor Accent)?> LoadThumbnailAsync(
        IRandomAccessStreamReference streamRef,
        CancellationToken ct)
    {
        try
        {
            using var winrtStream = await streamRef.OpenReadAsync();
            if (winrtStream is null || winrtStream.Size == 0 || winrtStream.Size > 8 * 1024 * 1024)
                return null;

            using var netStream = winrtStream.AsStreamForRead();
            using var ms = new MemoryStream((int)Math.Min(winrtStream.Size, 512 * 1024));
            await netStream.CopyToAsync(ms, ct).ConfigureAwait(false);
            ms.Position = 0;

            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 128; // crisp at 64x64 @ 200% DPI while keeping memory tiny
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();

            var accent = ExtractAccentColor(bmp);
            return (bmp, accent);
        }
        catch
        {
            return null;
        }
    }

    private static RgbColor ExtractAccentColor(BitmapSource source)
    {
        try
        {
            var converted = new FormatConvertedBitmap(source, System.Windows.Media.PixelFormats.Bgra32, null, 0);
            var w = converted.PixelWidth;
            var h = converted.PixelHeight;
            if (w <= 0 || h <= 0) return RgbColor.DefaultAccent;

            var stride = w * 4;
            var pixels = new byte[stride * h];
            converted.CopyPixels(pixels, stride, 0);

            long sumR = 0, sumG = 0, sumB = 0, weightSum = 0;
            var step = Math.Max(1, Math.Min(w, h) / 16);

            for (var y = 0; y < h; y += step)
            {
                for (var x = 0; x < w; x += step)
                {
                    var idx = y * stride + x * 4;
                    var b = pixels[idx];
                    var g = pixels[idx + 1];
                    var r = pixels[idx + 2];
                    var a = pixels[idx + 3];
                    if (a < 180) continue;

                    var max = Math.Max(r, Math.Max(g, b));
                    var min = Math.Min(r, Math.Min(g, b));
                    var sat = max == 0 ? 0 : (max - min);
                    var lum = (r * 3 + g * 6 + b) / 10;

                    // Favor vivid, mid-bright tones — skip muddy grays so controls always stay legible.
                    if (lum < 40 || lum > 235 || sat < 28) continue;
                    var weight = 1 + sat / 12;
                    sumR += r * weight;
                    sumG += g * weight;
                    sumB += b * weight;
                    weightSum += weight;
                }
            }

            if (weightSum == 0)
                return RgbColor.DefaultAccent;

            var rOut = (double)sumR / weightSum;
            var gOut = (double)sumG / weightSum;
            var bOut = (double)sumB / weightSum;

            // Ensure healthy perceived brightness on dark glass.
            var outLum = rOut * 0.299 + gOut * 0.587 + bOut * 0.114;
            if (outLum < 120.0 && outLum > 1.0)
            {
                var boost = 128.0 / outLum;
                rOut *= boost;
                gOut *= boost;
                bOut *= boost;
            }

            var avgR = (byte)Math.Clamp(rOut, 70, 245);
            var avgG = (byte)Math.Clamp(gOut, 70, 245);
            var avgB = (byte)Math.Clamp(bOut, 70, 245);
            return new RgbColor(avgR, avgG, avgB);
        }
        catch
        {
            return RgbColor.DefaultAccent;
        }
    }

    private void CacheArtwork(string key, BitmapSource image, RgbColor accent)
    {
        lock (_lock)
        {
            if (_artworkCache.ContainsKey(key))
            {
                _artworkLruOrder.Remove(key);
            }
            else if (_artworkCache.Count >= MaxArtworkCacheEntries && _artworkLruOrder.First is not null)
            {
                var oldest = _artworkLruOrder.First.Value;
                _artworkLruOrder.RemoveFirst();
                _artworkCache.Remove(oldest);
            }

            _artworkCache[key] = (image, accent);
            _artworkLruOrder.AddLast(key);
        }
    }

    public async Task<bool> TogglePlayPauseAsync(string sessionKey)
    {
        var session = GetSession(sessionKey);
        if (session is null) return false;

        try
        {
            var info = session.GetPlaybackInfo();
            var controls = info?.Controls;
            if (controls is null) return false;

            if (controls.IsPlayPauseToggleEnabled)
                return await session.TryTogglePlayPauseAsync();

            if (info!.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing && controls.IsPauseEnabled)
                return await session.TryPauseAsync();

            if (controls.IsPlayEnabled)
                return await session.TryPlayAsync();

            return false;
        }
        catch
        {
            return false;
        }
    }

    public async Task<bool> PlayAsync(string sessionKey)
    {
        var session = GetSession(sessionKey);
        if (session is null) return false;

        try
        {
            var info = session.GetPlaybackInfo();
            if (info?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                return true;

            var controls = info?.Controls;
            if (controls is null) return false;

            if (controls.IsPlayEnabled)
                return await session.TryPlayAsync();

            if (controls.IsPlayPauseToggleEnabled)
                return await session.TryTogglePlayPauseAsync();

            return false;
        }
        catch
        {
            return false;
        }
    }

    public async Task<bool> PauseAsync(string sessionKey)
    {
        var session = GetSession(sessionKey);
        if (session is null) return false;

        try
        {
            var info = session.GetPlaybackInfo();
            if (info?.PlaybackStatus != GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                return true;

            var controls = info.Controls;
            if (controls is null) return false;

            if (controls.IsPauseEnabled)
                return await session.TryPauseAsync();

            if (controls.IsPlayPauseToggleEnabled)
                return await session.TryTogglePlayPauseAsync();

            return false;
        }
        catch
        {
            return false;
        }
    }

    public async Task<bool> SwitchAndPlayAsync(string targetSessionKey)
    {
        List<string> otherKeys;
        lock (_lock)
        {
            otherKeys = _sessionsByKey.Keys
                .Where(k => !string.Equals(k, targetSessionKey, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        // Pause all other currently playing GSMTC sessions so only the target plays.
        foreach (var otherKey in otherKeys)
        {
            await PauseAsync(otherKey).ConfigureAwait(false);
        }

        return await PlayAsync(targetSessionKey).ConfigureAwait(false);
    }

    public async Task<bool> NextAsync(string sessionKey)
    {
        var session = GetSession(sessionKey);
        if (session is null) return false;

        try
        {
            if (session.GetPlaybackInfo()?.Controls?.IsNextEnabled != true)
                return false;
            return await session.TrySkipNextAsync();
        }
        catch
        {
            return false;
        }
    }

    public async Task<bool> PreviousAsync(string sessionKey)
    {
        var session = GetSession(sessionKey);
        if (session is null) return false;

        try
        {
            if (session.GetPlaybackInfo()?.Controls?.IsPreviousEnabled != true)
                return false;
            return await session.TrySkipPreviousAsync();
        }
        catch
        {
            return false;
        }
    }

    public async Task<bool> SeekAsync(string sessionKey, TimeSpan position)
    {
        var session = GetSession(sessionKey);
        if (session is null) return false;

        try
        {
            var tp = session.GetTimelineProperties();
            if (tp is null || tp.EndTime <= tp.StartTime)
                return false;

            var minBound = tp.MaxSeekTime > tp.MinSeekTime ? tp.MinSeekTime : tp.StartTime;
            var maxBound = tp.MaxSeekTime > tp.MinSeekTime ? tp.MaxSeekTime : tp.EndTime;

            var clamped = position < TimeSpan.Zero ? TimeSpan.Zero : position;
            var target = tp.StartTime + clamped;
            if (maxBound > minBound)
            {
                if (target < minBound) target = minBound;
                if (target > maxBound) target = maxBound;
            }

            var beforePos = tp.Position;
            var ok = await session.TryChangePlaybackPositionAsync(target.Ticks);
            await Task.Delay(220).ConfigureAwait(false);

            var moved = HasPositionReachedTarget(session, target, beforePos);
            if (!moved)
            {
                try { ok = await session.TryChangePlaybackPositionAsync(target.Ticks); }
                catch { }

                await Task.Delay(260).ConfigureAwait(false);
                moved = HasPositionReachedTarget(session, target, beforePos);
            }

            // Always push a fresh timeline snapshot immediately and once more after 500 ms for slow-buffering apps.
            await RefreshAllSessionsAsync().ConfigureAwait(false);
            _ = Task.Run(async () =>
            {
                await Task.Delay(500).ConfigureAwait(false);
                if (!_disposed) ScheduleRefresh();
            });

            return moved || (ok && Math.Abs((target - beforePos).TotalSeconds) <= 2.5);
        }
        catch
        {
            return false;
        }
    }

    private static bool HasPositionReachedTarget(GlobalSystemMediaTransportControlsSession session, TimeSpan target, TimeSpan beforePos)
    {
        try
        {
            var after = session.GetTimelineProperties();
            if (after is null) return false;

            var diffToTarget = Math.Abs((after.Position - target).TotalSeconds);
            if (diffToTarget <= 3.0)
                return true;

            // If user sought far away and position barely budged from beforePos, seek did not apply yet.
            var movedDelta = Math.Abs((after.Position - beforePos).TotalSeconds);
            var requestedDelta = Math.Abs((target - beforePos).TotalSeconds);
            return requestedDelta > 3.0 && movedDelta >= requestedDelta * 0.5;
        }
        catch
        {
            return false;
        }
    }

    private GlobalSystemMediaTransportControlsSession? GetSession(string sessionKey)
    {
        // Always prefer a fresh WinRT proxy from the manager so recreated app sessions stay responsive.
        if (_manager is not null && !_disposed)
        {
            try
            {
                var fresh = _manager.GetSessions()
                    .FirstOrDefault(s => string.Equals(BuildSessionKey(s), sessionKey, StringComparison.OrdinalIgnoreCase));
                if (fresh is not null)
                    return fresh;
            }
            catch
            {
            }
        }

        lock (_lock)
        {
            return _sessionsByKey.TryGetValue(sessionKey, out var session) ? session : null;
        }
    }

    private static string BuildSessionKey(GlobalSystemMediaTransportControlsSession session)
    {
        var aumid = session.SourceAppUserModelId;
        return string.IsNullOrWhiteSpace(aumid) ? $"session-{session.GetHashCode()}" : aumid;
    }

    private static DynamicIsland.Core.Media.MediaPlaybackStatus MapStatus(GlobalSystemMediaTransportControlsSessionPlaybackStatus? status) =>
        status switch
        {
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Closed => DynamicIsland.Core.Media.MediaPlaybackStatus.Closed,
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Opened => DynamicIsland.Core.Media.MediaPlaybackStatus.Opened,
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Changing => DynamicIsland.Core.Media.MediaPlaybackStatus.Changing,
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Stopped => DynamicIsland.Core.Media.MediaPlaybackStatus.Stopped,
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing => DynamicIsland.Core.Media.MediaPlaybackStatus.Playing,
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused => DynamicIsland.Core.Media.MediaPlaybackStatus.Paused,
            _ => DynamicIsland.Core.Media.MediaPlaybackStatus.Stopped
        };

    private static MediaContentKind MapContentKind(MediaPlaybackType? type) =>
        type switch
        {
            MediaPlaybackType.Music => MediaContentKind.Music,
            MediaPlaybackType.Video => MediaContentKind.Video,
            MediaPlaybackType.Image => MediaContentKind.Image,
            _ => MediaContentKind.Unknown
        };

    private void UnsubscribeSession(GlobalSystemMediaTransportControlsSession session)
    {
        try
        {
            session.MediaPropertiesChanged -= OnSessionPropertiesChanged;
            session.PlaybackInfoChanged -= OnSessionPlaybackInfoChanged;
            session.TimelinePropertiesChanged -= OnSessionTimelineChanged;
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        _disposed = true;
        lock (_lock)
        {
            try { _refreshCts?.Cancel(); } catch { }
            _refreshCts = null;

            foreach (var session in _sessionsByKey.Values)
                UnsubscribeSession(session);
            _sessionsByKey.Clear();
            _artworkCache.Clear();
            _artworkLruOrder.Clear();
            _appIconCache.Clear();
        }

        if (_manager is not null)
        {
            try
            {
                _manager.SessionsChanged -= OnManagerSessionsChanged;
                _manager.CurrentSessionChanged -= OnManagerCurrentSessionChanged;
            }
            catch
            {
            }
            _manager = null;
        }
    }
}
