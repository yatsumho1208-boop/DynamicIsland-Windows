using System.Diagnostics;
using System.Windows.Media;
using DynamicIsland.Core.Animation;
using DynamicIsland.Core.Settings;

namespace DynamicIsland.App.Animation;

public sealed record IslandFrame(
    double Width,
    double Height,
    double CornerRadius,
    double PillOpacity,
    double ContentOpacity,
    double EqBar1,
    double EqBar2,
    double EqBar3);

public sealed class IslandAnimationController : IDisposable
{
    private readonly Spring1D _width;
    private readonly Spring1D _height;
    private readonly Spring1D _cornerRadius;
    private readonly Spring1D _pillOpacity;
    private readonly Spring1D _contentOpacity;

    private readonly Stopwatch _clock = new();
    private double _lastTimestampSec;
    private bool _subscribed;
    private bool _equalizerActive;
    private bool _reducedMotion;
    private bool _disposed;

    public event Action<IslandFrame>? FrameUpdated;
    public event Action? Settled;

    public double CurrentWidth => _width.Value;
    public double CurrentHeight => _height.Value;
    public double TargetWidth => _width.Target;
    public double TargetHeight => _height.Target;

    public IslandAnimationController(double initialWidth, double initialHeight, double initialRadius)
    {
        _width = new Spring1D(initialWidth, 340, 31, 0.25);
        _height = new Spring1D(initialHeight, 340, 31, 0.25);
        _cornerRadius = new Spring1D(initialRadius, 360, 34, 0.15);
        _pillOpacity = new Spring1D(1.0, 260, 30, 0.006);
        _contentOpacity = new Spring1D(1.0, 300, 32, 0.008);
    }

    public void ApplySpeed(AnimationSpeed speed)
    {
        _reducedMotion = speed == AnimationSpeed.ReducedMotion;
        var (k, d) = speed switch
        {
            AnimationSpeed.Slow => (180.0, 24.0),
            AnimationSpeed.Fast => (520.0, 38.0),
            AnimationSpeed.ReducedMotion => (900.0, 60.0),
            _ => (340.0, 31.0) // Normal: crisp slight organic settle
        };

        _width.Configure(k, d);
        _height.Configure(k, d);
        _cornerRadius.Configure(k * 1.05, d * 1.08);
        _pillOpacity.Configure(Math.Max(220, k * 0.85), Math.Max(28, d * 1.0));
        _contentOpacity.Configure(Math.Max(240, k * 0.9), Math.Max(30, d * 1.05));
    }

    public void AnimateTo(double width, double height, double cornerRadius, double pillOpacity, bool pulseContentFade = false)
    {
        if (_disposed) return;

        if (_reducedMotion)
        {
            _width.Snap(width);
            _height.Snap(height);
            _cornerRadius.Snap(cornerRadius);
            _pillOpacity.Snap(pillOpacity);
            _contentOpacity.Snap(1.0);
            EmitFrame();
            EnsureSubscription();
            return;
        }

        _width.SetTarget(width);
        _height.SetTarget(height);
        _cornerRadius.SetTarget(cornerRadius);
        _pillOpacity.SetTarget(pillOpacity);

        if (pulseContentFade)
        {
            _contentOpacity.Snap(0.15);
            _contentOpacity.SetTarget(1.0);
        }
        else
        {
            _contentOpacity.SetTarget(1.0);
        }

        EnsureSubscription();
    }

    public void SetEqualizerActive(bool active)
    {
        if (_equalizerActive == active) return;
        _equalizerActive = active;
        if (active)
            EnsureSubscription();
    }

    private void EnsureSubscription()
    {
        if (_disposed || _subscribed) return;
        _subscribed = true;
        _clock.Start();
        _lastTimestampSec = _clock.Elapsed.TotalSeconds;
        CompositionTarget.Rendering += OnRendering;
    }

    private void StopSubscription()
    {
        if (!_subscribed) return;
        _subscribed = false;
        CompositionTarget.Rendering -= OnRendering;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            StopSubscription();
            return;
        }

        var nowSec = _clock.Elapsed.TotalSeconds;
        var dt = nowSec - _lastTimestampSec;
        _lastTimestampSec = nowSec;
        if (dt <= 0) dt = 1.0 / 60.0;

        _width.Update(dt);
        _height.Update(dt);
        _cornerRadius.Update(dt);
        _pillOpacity.Update(dt);
        _contentOpacity.Update(dt);

        EmitFrame();

        var springsSettled =
            _width.IsSettled &&
            _height.IsSettled &&
            _cornerRadius.IsSettled &&
            _pillOpacity.IsSettled &&
            _contentOpacity.IsSettled;

        if (springsSettled && !_equalizerActive)
        {
            StopSubscription();
            Settled?.Invoke();
        }
    }

    private void EmitFrame()
    {
        double b1 = 0.35, b2 = 0.75, b3 = 0.45;
        if (_equalizerActive && !_reducedMotion)
        {
            var t = _clock.Elapsed.TotalSeconds;
            b1 = 0.28 + 0.68 * Math.Abs(Math.Sin(t * 5.2 + 0.1));
            b2 = 0.32 + 0.68 * Math.Abs(Math.Sin(t * 6.4 + 1.4));
            b3 = 0.26 + 0.68 * Math.Abs(Math.Sin(t * 4.7 + 2.7));
        }

        FrameUpdated?.Invoke(new IslandFrame(
            Width: Math.Max(16, _width.Value),
            Height: Math.Max(4, _height.Value),
            CornerRadius: Math.Max(2, _cornerRadius.Value),
            PillOpacity: Math.Clamp(_pillOpacity.Value, 0.0, 1.0),
            ContentOpacity: Math.Clamp(_contentOpacity.Value, 0.0, 1.0),
            EqBar1: b1,
            EqBar2: b2,
            EqBar3: b3));
    }

    public void Dispose()
    {
        _disposed = true;
        StopSubscription();
        _clock.Stop();
    }
}
