using DynamicIsland.Core.Media;
using Xunit;

namespace DynamicIsland.Core.Tests;

public sealed class TimelineInterpolatorTests
{
    [Fact]
    public void Compute_ReturnsInvalid_WhenUnsupported()
    {
        var result = TimelineInterpolator.Compute(
            MediaTimelineSnapshot.Unsupported,
            MediaPlaybackStatus.Playing,
            DateTimeOffset.UtcNow);

        Assert.False(result.IsValid);
    }

    [Fact]
    public void Compute_ReturnsInvalid_WhenDurationIsZeroOrNegative()
    {
        var now = DateTimeOffset.UtcNow;
        var snap = new MediaTimelineSnapshot(
            TimeSpan.FromSeconds(10),
            TimeSpan.FromSeconds(10),
            TimeSpan.FromSeconds(10),
            now,
            1.0,
            true);

        Assert.False(TimelineInterpolator.Compute(snap, MediaPlaybackStatus.Playing, now).IsValid);
    }

    [Fact]
    public void Compute_InterpolatesWhenPlaying_AndClampsToDuration()
    {
        var t0 = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var snap = new MediaTimelineSnapshot(
            TimeSpan.Zero,
            TimeSpan.FromSeconds(100),
            TimeSpan.FromSeconds(20),
            t0,
            1.5,
            true);

        var mid = TimelineInterpolator.Compute(snap, MediaPlaybackStatus.Playing, t0.AddSeconds(10));
        Assert.True(mid.IsValid);
        Assert.Equal(TimeSpan.FromSeconds(35), mid.Elapsed);
        Assert.Equal(0.35, mid.Fraction, 3);

        var end = TimelineInterpolator.Compute(snap, MediaPlaybackStatus.Playing, t0.AddSeconds(200));
        Assert.Equal(TimeSpan.FromSeconds(100), end.Elapsed);
        Assert.Equal(1.0, end.Fraction, 3);
    }

    [Fact]
    public void Compute_DoesNotAdvanceWhenPaused()
    {
        var t0 = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var snap = new MediaTimelineSnapshot(
            TimeSpan.Zero,
            TimeSpan.FromSeconds(120),
            TimeSpan.FromSeconds(42),
            t0,
            1.0,
            true);

        var result = TimelineInterpolator.Compute(snap, MediaPlaybackStatus.Paused, t0.AddSeconds(30));
        Assert.Equal(TimeSpan.FromSeconds(42), result.Elapsed);
    }

    [Fact]
    public void FormatTime_FormatsMinutesAndHours()
    {
        Assert.Equal("0:00", TimelineInterpolator.FormatTime(TimeSpan.FromSeconds(-5)));
        Assert.Equal("3:07", TimelineInterpolator.FormatTime(TimeSpan.FromSeconds(187)));
        Assert.Equal("1:05:09", TimelineInterpolator.FormatTime(new TimeSpan(1, 5, 9)));
    }
}
