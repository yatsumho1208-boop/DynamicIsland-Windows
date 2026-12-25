namespace DynamicIsland.Core.Animation;

/// <summary>
/// Interruptible damped harmonic oscillator (spring) preserving velocity across retargeting.
/// </summary>
public sealed class Spring1D
{
    public double Value { get; private set; }
    public double Target { get; private set; }
    public double Velocity { get; private set; }

    public double Stiffness { get; set; }
    public double Damping { get; set; }
    public double Precision { get; set; }

    public bool IsSettled =>
        Math.Abs(Target - Value) <= Precision &&
        Math.Abs(Velocity) <= Precision * 10.0;

    public Spring1D(double initialValue = 0.0, double stiffness = 320.0, double damping = 30.0, double precision = 0.15)
    {
        Value = initialValue;
        Target = initialValue;
        Velocity = 0.0;
        Stiffness = stiffness;
        Damping = damping;
        Precision = precision;
    }

    public void SetTarget(double target)
    {
        Target = target;
    }

    public void Snap(double value)
    {
        Value = value;
        Target = value;
        Velocity = 0.0;
    }

    public void Configure(double stiffness, double damping)
    {
        Stiffness = Math.Max(10.0, stiffness);
        Damping = Math.Max(1.0, damping);
    }

    /// <summary>
    /// Advances the spring using semi-implicit Euler integration with fixed substep clamping
    /// for unconditional stability even across frame drops.
    /// </summary>
    public double Update(double dtSeconds)
    {
        if (IsSettled)
        {
            Value = Target;
            Velocity = 0.0;
            return Value;
        }

        // Clamp large pauses (e.g. debugger or sleep resume) to avoid explosions.
        var remaining = Math.Clamp(dtSeconds, 0.0, 0.05);
        const double maxStep = 1.0 / 240.0;

        while (remaining > 0.0)
        {
            var dt = Math.Min(remaining, maxStep);
            var displacement = Value - Target;
            var acceleration = -Stiffness * displacement - Damping * Velocity;
            Velocity += acceleration * dt;
            Value += Velocity * dt;
            remaining -= dt;
        }

        if (IsSettled)
        {
            Value = Target;
            Velocity = 0.0;
        }

        return Value;
    }
}
