namespace DynamicIsland.Core.StateMachine;

public enum IslandState
{
    Hidden,
    Idle,
    CompactPlaying,
    CompactPaused,
    ExpandedMedia,
    AppSwitcher,
    QuickPanel,
    TransientNotification
}

public enum TransientKind
{
    TrackChange,
    SessionChange,
    Volume,
    Brightness,
    Battery,
    ActionFeedback
}

public sealed record TransientNotification(
    TransientKind Kind,
    string Title,
    string Subtitle,
    double? Level = null,
    bool IsMuted = false,
    string? ArtworkKey = null,
    string? SessionKey = null);
