using DynamicIsland.Core.Media;
using DynamicIsland.Core.Settings;
using DynamicIsland.Core.StateMachine;
using Xunit;

namespace DynamicIsland.Core.Tests;

public sealed class IslandStateMachineTests
{
    private static MediaSessionSnapshot MakeSession(
        string key,
        string app,
        string title,
        MediaPlaybackStatus status,
        bool isCurrent = false) =>
        new(
            SessionKey: key,
            SourceAppUserModelId: app,
            FriendlyAppName: app,
            Title: title,
            Artist: "Artist",
            Album: "Album",
            Subtitle: "",
            Status: status,
            ContentKind: MediaContentKind.Music,
            Capabilities: new MediaCapabilities(true, true, true, true, true, false, true),
            Timeline: MediaTimelineSnapshot.Unsupported,
            ArtworkKey: null,
            AccentColor: null,
            IsSystemCurrent: isCurrent);

    [Fact]
    public void PlayingMedia_TriggersTransientTrackChange_ThenCompactPlaying()
    {
        var settings = new AppSettings { AutoExpandOnTrackChange = true };
        var sm = new IslandStateMachine();

        sm.UpdateMediaSessions([MakeSession("s1", "Spotify", "Song A", MediaPlaybackStatus.Playing, true)], settings);
        Assert.Equal(IslandState.TransientNotification, sm.State);
        Assert.Equal(TransientKind.TrackChange, sm.ActiveNotification?.Kind);

        sm.OnTransientExpired(settings);
        Assert.Equal(IslandState.CompactPlaying, sm.State);
    }

    [Fact]
    public void PinnedSession_IsRetained_UntilRemoved_ThenFallsBack()
    {
        var settings = new AppSettings { AutoExpandOnSessionChange = false, AutoExpandOnTrackChange = false };
        var sm = new IslandStateMachine();

        var spotify = MakeSession("spotify", "Spotify", "S1", MediaPlaybackStatus.Paused, false);
        var chrome = MakeSession("chrome", "Chrome", "YT", MediaPlaybackStatus.Playing, true);

        sm.UpdateMediaSessions([spotify, chrome], settings);
        Assert.Equal("chrome", sm.SelectedSessionKey);

        sm.SelectSession("spotify", pin: true, settings);
        Assert.Equal("spotify", sm.SelectedSessionKey);
        Assert.True(sm.IsSelectionPinned);

        // Even though chrome is playing, pinned spotify stays selected.
        sm.UpdateMediaSessions([spotify, chrome], settings);
        Assert.Equal("spotify", sm.SelectedSessionKey);

        // Removing spotify unpins and falls back to chrome.
        sm.UpdateMediaSessions([chrome], settings);
        Assert.False(sm.IsSelectionPinned);
        Assert.Equal("chrome", sm.SelectedSessionKey);
        Assert.Equal(IslandState.CompactPlaying, sm.State);
    }

    [Fact]
    public void Fullscreen_SuppressesOverlay_AndRestoresOnExit()
    {
        var settings = new AppSettings { AutoExpandOnTrackChange = false };
        var sm = new IslandStateMachine();
        sm.UpdateMediaSessions([MakeSession("s1", "Spotify", "Song", MediaPlaybackStatus.Playing, true)], settings);
        Assert.Equal(IslandState.CompactPlaying, sm.State);

        sm.SetFullscreenSuppressed(true, settings);
        Assert.Equal(IslandState.Hidden, sm.State);

        sm.OnHoverEntered(settings);
        Assert.Equal(IslandState.Hidden, sm.State);

        sm.SetFullscreenSuppressed(false, settings);
        Assert.Equal(IslandState.CompactPlaying, sm.State);
    }

    [Fact]
    public void IgnoredApps_AreFilteredOut()
    {
        var settings = new AppSettings { IgnoredAppIds = ["Spotify"] };
        var sm = new IslandStateMachine();

        sm.UpdateMediaSessions([MakeSession("s1", "Spotify", "Song", MediaPlaybackStatus.Playing, true)], settings);
        Assert.Empty(sm.Sessions);
        Assert.Equal(IslandState.Idle, sm.State);
    }

    [Fact]
    public void PausedTimeout_ReturnsToIdle()
    {
        var settings = new AppSettings { AutoExpandOnTrackChange = false };
        var sm = new IslandStateMachine();

        sm.UpdateMediaSessions([MakeSession("s1", "Spotify", "Song", MediaPlaybackStatus.Paused, true)], settings);
        Assert.Equal(IslandState.CompactPaused, sm.State);

        sm.OnPausedTimeoutExpired(settings);
        Assert.Equal(IslandState.Idle, sm.State);
    }
}
