using DynamicIsland.Core.Media;
using DynamicIsland.Core.Settings;

namespace DynamicIsland.Core.StateMachine;

public sealed class IslandStateMachine
{
    private readonly List<MediaSessionSnapshot> _sessions = [];
    private readonly Dictionary<string, string> _lastTrackBySession = new(StringComparer.OrdinalIgnoreCase);

    public IslandState State { get; private set; } = IslandState.Idle;
    public string? SelectedSessionKey { get; private set; }
    public bool IsSelectionPinned { get; private set; }
    public bool IsManuallyHidden { get; private set; }
    public bool IsFullscreenSuppressed { get; private set; }
    public bool IsHovered { get; private set; }
    public bool IsPausedExpired { get; private set; }
    public TransientNotification? ActiveNotification { get; private set; }

    public IReadOnlyList<MediaSessionSnapshot> Sessions => _sessions;

    public MediaSessionSnapshot? SelectedSession =>
        SelectedSessionKey is null
            ? null
            : _sessions.FirstOrDefault(s => string.Equals(s.SessionKey, SelectedSessionKey, StringComparison.OrdinalIgnoreCase));

    public event Action<IslandState, IslandState>? StateChanged;

    public void UpdateMediaSessions(IReadOnlyList<MediaSessionSnapshot> sessions, AppSettings settings)
    {
        var previousSelectedKey = SelectedSessionKey;
        var previousTrackFingerprint = SelectedSession?.TrackFingerprint;
        var previousState = State;

        var filtered = sessions
            .Where(s => s.Status != MediaPlaybackStatus.Closed)
            .Where(s => !settings.IsAppIgnored(s.SourceAppUserModelId) && !settings.IsAppIgnored(s.FriendlyAppName))
            .ToList();

        _sessions.Clear();
        _sessions.AddRange(filtered);

        // Clean track history for removed sessions
        var validKeys = new HashSet<string>(_sessions.Select(s => s.SessionKey), StringComparer.OrdinalIgnoreCase);
        foreach (var stale in _lastTrackBySession.Keys.Where(k => !validKeys.Contains(k)).ToList())
            _lastTrackBySession.Remove(stale);

        // Pick active session
        if (IsSelectionPinned && SelectedSessionKey is not null && !validKeys.Contains(SelectedSessionKey))
        {
            // Pinned session closed — unpin and fall back gracefully.
            IsSelectionPinned = false;
            SelectedSessionKey = null;
        }

        if (!IsSelectionPinned || SelectedSessionKey is null)
        {
            var preferred = PickPreferredSession(_sessions);
            SelectedSessionKey = preferred?.SessionKey;
        }

        var selected = SelectedSession;
        var isNewSession = selected is not null &&
                           !string.Equals(selected.SessionKey, previousSelectedKey, StringComparison.OrdinalIgnoreCase);
        var isNewTrack = false;

        if (selected is not null)
        {
            var fp = selected.TrackFingerprint;
            if (_lastTrackBySession.TryGetValue(selected.SessionKey, out var oldFp))
                isNewTrack = !string.Equals(oldFp, fp, StringComparison.Ordinal) && selected.HasDisplayableTrack;
            else
                isNewTrack = selected.IsPlaying && selected.HasDisplayableTrack;

            _lastTrackBySession[selected.SessionKey] = fp;
        }

        if (selected?.IsPlaying == true)
            IsPausedExpired = false;

        // Avoid auto-expanding if user is already interacting, hidden, fullscreen, or DND.
        var canAutoNotify = !IsManuallyHidden &&
                            !IsFullscreenSuppressed &&
                            !settings.DoNotDisturb &&
                            !IsInteractiveExpandedState(State);

        if (canAutoNotify && selected is not null)
        {
            if (isNewSession && previousSelectedKey is not null && settings.AutoExpandOnSessionChange && selected.HasDisplayableTrack)
            {
                TriggerTransient(new TransientNotification(
                    TransientKind.SessionChange,
                    selected.DisplayTitle,
                    selected.FriendlyAppName,
                    ArtworkKey: selected.ArtworkKey,
                    SessionKey: selected.SessionKey), settings);
                return;
            }

            if (isNewTrack && previousTrackFingerprint != selected.TrackFingerprint &&
                selected.IsPlaying && settings.AutoExpandOnTrackChange)
            {
                TriggerTransient(new TransientNotification(
                    TransientKind.TrackChange,
                    selected.DisplayTitle,
                    selected.DisplayArtist,
                    ArtworkKey: selected.ArtworkKey,
                    SessionKey: selected.SessionKey), settings);
                return;
            }
        }

        ReconcileBaseState(settings, previousState);
    }

    public void SelectSession(string sessionKey, bool pin, AppSettings settings)
    {
        if (!_sessions.Any(s => string.Equals(s.SessionKey, sessionKey, StringComparison.OrdinalIgnoreCase)))
            return;

        SelectedSessionKey = sessionKey;
        IsSelectionPinned = pin;
        IsPausedExpired = false;

        if (State == IslandState.AppSwitcher)
        {
            TransitionTo(IslandState.ExpandedMedia);
        }
        else
        {
            ReconcileBaseState(settings, State);
        }
    }

    public void SetSelectionPinned(bool pin, AppSettings settings)
    {
        IsSelectionPinned = pin;
        if (!pin)
        {
            var preferred = PickPreferredSession(_sessions);
            SelectedSessionKey = preferred?.SessionKey;
            ReconcileBaseState(settings, State);
        }
    }

    public void OnHoverEntered(AppSettings settings)
    {
        IsHovered = true;
        if (IsManuallyHidden || IsFullscreenSuppressed)
            return;

        if (State is IslandState.Idle or IslandState.CompactPlaying or IslandState.CompactPaused or IslandState.TransientNotification)
        {
            ActiveNotification = null;
            TransitionTo(SelectedSession is not null ? IslandState.ExpandedMedia : IslandState.QuickPanel);
        }
    }

    public void OnHoverExited(AppSettings settings)
    {
        IsHovered = false;
        if (IsManuallyHidden || IsFullscreenSuppressed)
            return;

        if (IsInteractiveExpandedState(State))
        {
            TransitionTo(GetRestingState(settings));
        }
    }

    public void OnClicked(AppSettings settings)
    {
        if (IsManuallyHidden || IsFullscreenSuppressed)
            return;

        if (IsInteractiveExpandedState(State))
        {
            TransitionTo(GetRestingState(settings));
            return;
        }

        if (settings.ExpandOnClick)
        {
            ActiveNotification = null;
            TransitionTo(SelectedSession is not null ? IslandState.ExpandedMedia : IslandState.QuickPanel);
        }
    }

    public void ToggleAppSwitcher()
    {
        if (IsManuallyHidden || IsFullscreenSuppressed)
            return;

        if (State == IslandState.AppSwitcher)
            TransitionTo(SelectedSession is not null ? IslandState.ExpandedMedia : IslandState.QuickPanel);
        else
            TransitionTo(IslandState.AppSwitcher);
    }

    public void ToggleQuickPanel()
    {
        if (IsManuallyHidden || IsFullscreenSuppressed)
            return;

        if (State == IslandState.QuickPanel)
            TransitionTo(SelectedSession is not null ? IslandState.ExpandedMedia : IslandState.Idle);
        else
            TransitionTo(IslandState.QuickPanel);
    }

    public void TriggerTransient(TransientNotification notification, AppSettings settings)
    {
        if (IsManuallyHidden || IsFullscreenSuppressed)
            return;

        if (IsInteractiveExpandedState(State))
            return;

        if (settings.DoNotDisturb && notification.Kind is TransientKind.TrackChange or TransientKind.SessionChange)
            return;

        ActiveNotification = notification;
        TransitionTo(IslandState.TransientNotification);
    }

    public void OnTransientExpired(AppSettings settings)
    {
        if (State != IslandState.TransientNotification)
            return;

        ActiveNotification = null;
        TransitionTo(GetRestingState(settings));
    }

    public void OnPausedTimeoutExpired(AppSettings settings)
    {
        IsPausedExpired = true;
        if (State == IslandState.CompactPaused)
            TransitionTo(GetRestingState(settings));
    }

    public void SetManualHidden(bool hidden, AppSettings settings)
    {
        IsManuallyHidden = hidden;
        if (hidden)
        {
            ActiveNotification = null;
            TransitionTo(IslandState.Hidden);
        }
        else
        {
            ReconcileBaseState(settings, State);
        }
    }

    public void SetFullscreenSuppressed(bool suppressed, AppSettings settings)
    {
        if (IsFullscreenSuppressed == suppressed)
            return;

        IsFullscreenSuppressed = suppressed;
        if (suppressed)
        {
            ActiveNotification = null;
            TransitionTo(IslandState.Hidden);
        }
        else
        {
            ReconcileBaseState(settings, State);
        }
    }

    public void ApplySettings(AppSettings settings)
    {
        if (IsManuallyHidden || IsFullscreenSuppressed)
        {
            TransitionTo(IslandState.Hidden);
            return;
        }

        if (!IsInteractiveExpandedState(State) && State != IslandState.TransientNotification)
            TransitionTo(GetRestingState(settings));
    }

    public void Collapse(AppSettings settings)
    {
        ActiveNotification = null;
        IsHovered = false;
        if (IsManuallyHidden || IsFullscreenSuppressed)
            TransitionTo(IslandState.Hidden);
        else
            TransitionTo(GetRestingState(settings));
    }

    private void ReconcileBaseState(AppSettings settings, IslandState previousState)
    {
        if (IsManuallyHidden || IsFullscreenSuppressed)
        {
            TransitionTo(IslandState.Hidden);
            return;
        }

        // If user had ExpandedMedia open but all media sessions disappeared, gracefully switch to QuickPanel.
        if (State == IslandState.ExpandedMedia && SelectedSession is null)
        {
            TransitionTo(IslandState.QuickPanel);
            return;
        }

        if (IsInteractiveExpandedState(State) || State == IslandState.TransientNotification)
            return;

        TransitionTo(GetRestingState(settings));
    }

    private IslandState GetRestingState(AppSettings settings)
    {
        if (IsManuallyHidden || IsFullscreenSuppressed)
            return IslandState.Hidden;

        var selected = SelectedSession;
        if (selected is not null)
        {
            if (selected.IsPlaying)
                return IslandState.CompactPlaying;

            if (selected.Status == MediaPlaybackStatus.Paused && !IsPausedExpired)
                return IslandState.CompactPaused;
        }

        return settings.IdleStyle == IdleStyle.AutoHideWhenIdle
            ? IslandState.Hidden
            : IslandState.Idle;
    }

    private static bool IsInteractiveExpandedState(IslandState state) =>
        state is IslandState.ExpandedMedia or IslandState.AppSwitcher or IslandState.QuickPanel;

    private static MediaSessionSnapshot? PickPreferredSession(IReadOnlyList<MediaSessionSnapshot> sessions)
    {
        if (sessions.Count == 0)
            return null;

        // Priority: playing system current > any playing > paused system current > first session
        return sessions.FirstOrDefault(s => s.IsPlaying && s.IsSystemCurrent)
               ?? sessions.FirstOrDefault(s => s.IsPlaying)
               ?? sessions.FirstOrDefault(s => s.IsSystemCurrent)
               ?? sessions[0];
    }

    private void TransitionTo(IslandState next)
    {
        if (State == next)
            return;

        var prev = State;
        State = next;
        StateChanged?.Invoke(prev, next);
    }
}
