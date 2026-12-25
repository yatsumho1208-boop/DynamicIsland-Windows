namespace DynamicIsland.Core.Media;

public enum MediaPlaybackStatus
{
    Closed,
    Opened,
    Changing,
    Stopped,
    Playing,
    Paused
}

public enum MediaContentKind
{
    Unknown,
    Music,
    Video,
    Image
}

public sealed record MediaCapabilities(
    bool CanPlay,
    bool CanPause,
    bool CanTogglePlayPause,
    bool CanNext,
    bool CanPrevious,
    bool CanStop,
    bool CanSeek)
{
    public static MediaCapabilities None { get; } = new(false, false, false, false, false, false, false);

    public bool HasAnyTransportControl =>
        CanPlay || CanPause || CanTogglePlayPause || CanNext || CanPrevious || CanStop;
}

public sealed record MediaTimelineSnapshot(
    TimeSpan StartTime,
    TimeSpan EndTime,
    TimeSpan Position,
    DateTimeOffset LastUpdatedUtc,
    double PlaybackRate,
    bool IsSupported)
{
    public static MediaTimelineSnapshot Unsupported { get; } =
        new(TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, DateTimeOffset.MinValue, 1.0, false);

    public TimeSpan Duration => EndTime > StartTime ? EndTime - StartTime : TimeSpan.Zero;
}

public readonly record struct RgbColor(byte R, byte G, byte B)
{
    public static RgbColor DefaultAccent { get; } = new(100, 181, 246);

    public string ToHex() => $"#{R:X2}{G:X2}{B:X2}";
}

public sealed record MediaSessionSnapshot(
    string SessionKey,
    string SourceAppUserModelId,
    string FriendlyAppName,
    string Title,
    string Artist,
    string Album,
    string Subtitle,
    MediaPlaybackStatus Status,
    MediaContentKind ContentKind,
    MediaCapabilities Capabilities,
    MediaTimelineSnapshot Timeline,
    string? ArtworkKey,
    RgbColor? AccentColor,
    bool IsSystemCurrent)
{
    public bool IsPlaying => Status == MediaPlaybackStatus.Playing;

    public bool HasDisplayableTrack =>
        !string.IsNullOrWhiteSpace(Title) || !string.IsNullOrWhiteSpace(Artist);

    public string DisplayTitle =>
        !string.IsNullOrWhiteSpace(Title)
            ? Title.Trim()
            : !string.IsNullOrWhiteSpace(FriendlyAppName)
                ? FriendlyAppName
                : "Unknown Media";

    public string DisplayArtist
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Artist))
                return Artist.Trim();
            if (!string.IsNullOrWhiteSpace(Subtitle))
                return Subtitle.Trim();
            if (!string.IsNullOrWhiteSpace(Album))
                return Album.Trim();
            return FriendlyAppName;
        }
    }

    public string TrackFingerprint =>
        $"{SessionKey}|{Title?.Trim()}|{Artist?.Trim()}|{Album?.Trim()}";
}
