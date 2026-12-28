namespace VisorTray.Core.Physics;

public readonly record struct SpringParameters(
    double Stiffness,
    double Damping,
    double Mass = 1.0,
    double PositionTolerance = 0.05,
    double VelocityTolerance = 0.05)
{
    public static SpringParameters Snappy => new(Stiffness: 380.0, Damping: 32.0);
    public static SpringParameters Smooth => new(Stiffness: 240.0, Damping: 26.0);
    public static SpringParameters Gentle => new(Stiffness: 170.0, Damping: 22.0);
}

/// <summary>
/// Interruptible damped-harmonic spring solver designed for 60/120Hz frame updates.
/// Sub-steps large frame deltas so animations stay numerically stable after pauses.
/// </summary>
public sealed class SpringDamper
{
    private const double MaxStepSeconds = 1.0 / 120.0;
    private const double MaxTotalDeltaSeconds = 0.1;

    public SpringParameters Parameters { get; set; }
    public double Position { get; private set; }
    public double Velocity { get; private set; }
    public double Target { get; set; }

    public bool IsSettled =>
        Math.Abs(Target - Position) <= Parameters.PositionTolerance &&
        Math.Abs(Velocity) <= Parameters.VelocityTolerance;

    public SpringDamper(double initialValue, SpringParameters? parameters = null)
    {
        Parameters = parameters ?? SpringParameters.Snappy;
        Position = initialValue;
        Target = initialValue;
        Velocity = 0.0;
    }

    public void SnapTo(double value)
    {
        Position = value;
        Target = value;
        Velocity = 0.0;
    }

    public double Step(double deltaSeconds, bool reduceMotion = false)
    {
        if (reduceMotion)
        {
            SnapTo(Target);
            return Position;
        }

        if (deltaSeconds <= 0.0 || double.IsNaN(deltaSeconds) || double.IsInfinity(deltaSeconds))
        {
            return Position;
        }

        if (IsSettled)
        {
            Position = Target;
            Velocity = 0.0;
            return Position;
        }

        double remaining = Math.Min(deltaSeconds, MaxTotalDeltaSeconds);
        double mass = Math.Max(0.01, Parameters.Mass);

        while (remaining > 0.0)
        {
            double dt = Math.Min(remaining, MaxStepSeconds);
            double displacement = Position - Target;
            double springForce = -Parameters.Stiffness * displacement;
            double dampingForce = -Parameters.Damping * Velocity;
            double acceleration = (springForce + dampingForce) / mass;

            // Symplectic Euler integration: unconditionally stable for small sub-steps
            Velocity += acceleration * dt;
            Position += Velocity * dt;
            remaining -= dt;
        }

        if (IsSettled)
        {
            Position = Target;
            Velocity = 0.0;
        }

        return Position;
    }
}
