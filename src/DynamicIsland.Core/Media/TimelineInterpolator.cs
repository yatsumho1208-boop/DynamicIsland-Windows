namespace DynamicIsland.Core.Media;

public readonly record struct InterpolatedTimeline(
    bool IsValid,
    TimeSpan Elapsed,
    TimeSpan Duration,
    double Fraction)
{
    public static InterpolatedTimeline Invalid { get; } =
        new(false, TimeSpan.Zero, TimeSpan.Zero, 0.0);
}

public static class TimelineInterpolator
{
    public static InterpolatedTimeline Compute(
        MediaTimelineSnapshot? timeline,
        MediaPlaybackStatus status,
        DateTimeOffset nowUtc)
    {
        if (timeline is null || !timeline.IsSupported)
            return InterpolatedTimeline.Invalid;

        var duration = timeline.EndTime - timeline.StartTime;
        if (duration <= TimeSpan.Zero)
            return InterpolatedTimeline.Invalid;

        var basePosition = timeline.Position - timeline.StartTime;
        if (basePosition < TimeSpan.Zero)
            basePosition = TimeSpan.Zero;

        var elapsed = basePosition;
        if (status == MediaPlaybackStatus.Playing &&
            timeline.LastUpdatedUtc > DateTimeOffset.MinValue)
        {
            var delta = nowUtc - timeline.LastUpdatedUtc;
            if (delta > TimeSpan.Zero)
            {
                var rate = timeline.PlaybackRate is > 0.0 and <= 8.0 ? timeline.PlaybackRate : 1.0;
                elapsed = basePosition + TimeSpan.FromTicks((long)(delta.Ticks * rate));
            }
        }

        if (elapsed < TimeSpan.Zero)
            elapsed = TimeSpan.Zero;
        if (elapsed > duration)
            elapsed = duration;

        var fraction = Math.Clamp(elapsed.TotalMilliseconds / duration.TotalMilliseconds, 0.0, 1.0);
        return new InterpolatedTimeline(true, elapsed, duration, fraction);
    }

    public static string FormatTime(TimeSpan value)
    {
        if (value < TimeSpan.Zero)
            value = TimeSpan.Zero;

        return value.TotalHours >= 1.0
            ? $"{(int)value.TotalHours}:{value.Minutes:D2}:{value.Seconds:D2}"
            : $"{(int)value.TotalMinutes}:{value.Seconds:D2}";
    }
}
