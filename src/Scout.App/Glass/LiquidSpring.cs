using System;
using System.Windows;
using System.Windows.Media;

namespace Scout.Glass;

// One physical spring step per presentation timestamp, even if WPF re-enters
// Rendering while measuring a new query or the media row.
internal struct IslandFrameClock
{
    TimeSpan? previous;
    long start;
    public void Reset(){previous=null;start=System.Diagnostics.Stopwatch.GetTimestamp();}
    public double Advance(EventArgs args)
    {
        if(args is not RenderingEventArgs frame)return 0;
        var stamp=frame.RenderingTime;
        if(previous==stamp)return 0;
        double elapsed=previous is {} last&&stamp>last?(stamp-last).TotalSeconds:
            System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalSeconds;
        // What was laid out before the first frame has not been seen moving: it starts from where it is, and not further on.
        double longest=previous is null?1/60d:0.045;
        previous=stamp;
        return Math.Clamp(elapsed,0.001,longest);
    }
}

/// <summary>6-substep spring physics and analytic capsule geometry helpers for Scout Liquid Glass.
/// Honors Reduced Motion, <see cref="SystemParameters.ClientAreaAnimation"/>, and High Contrast.</summary>
public static class LiquidSpring
{
    /// <summary>True when liquid spring animations are permitted by OS and Scout settings.</summary>
    public static bool MotionEnabled => Motion.Enabled;

    /// <summary>Clamps <paramref name="value"/> to [0, 1].</summary>
    public static double Sat(double value) => value < 0.0 ? 0.0 : value > 1.0 ? 1.0 : value;

    /// <summary>Cubic Hermite smoothstep on [0, 1].</summary>
    public static double Smooth(double t)
    {
        t = Sat(t);
        return t * t * (3.0 - 2.0 * t);
    }

    /// <summary>Longest step a spring takes at once: after a lost frame it goes on instead of jumping past its target.</summary>
    const double LongestStep = 0.045;

    /// <summary>Moves a value towards its target, which may change at any moment. Without movement it gets there at once.</summary>
    /// <param name="dt">Real seconds since the last step.</param>
    public static void Step(ref double position, ref double velocity, double target, Spring spring, double dt)
    {
        if (!MotionEnabled)
        {
            position = target;
            velocity = 0.0;
            return;
        }
        double left = Math.Clamp(dt, 0.001, LongestStep), stiffness = spring.Stiffness, damping = spring.Damping;
        int steps = (int)Math.Ceiling(left * 480.0);
        double h = left / steps;
        for (int i = 0; i < steps; i++)
        {
            velocity += (stiffness * (target - position) - damping * velocity) * h;
            position += velocity * h;
        }
        if (Math.Abs(position - target) < 0.0005 && Math.Abs(velocity) < 0.01)
        {
            position = target;
            velocity = 0.0;
        }
    }

    /// <summary>Analytic capsule signed distance ratio and directional specular response
    /// shared by <see cref="LiquidThumb"/> and <see cref="LiquidSegments"/>.</summary>
    public static double LensRadius(
        double x,
        double y,
        double rx,
        double ry,
        out double specular,
        double travel)
    {
        double safeRy = Math.Max(0.001, ry);
        double side = Math.Max(0.0, Math.Abs(x) - rx + safeRy);
        double length = Math.Sqrt(side * side + y * y);
        double invLen = 1.0 / Math.Max(0.001, length);
        double nx = (x < 0.0 ? -side : side) * invLen;
        double ny = y * invLen;
        double light = nx * (0.38 - 0.65 * travel) - 0.86 * ny;
        double l2 = light * light;
        specular = Sat(0.12 + 0.85 * l2 * l2);
        return length / safeRy;
    }
}

/// <summary>What something has still to travel to its place. Sent to another place half way, it turns round with the speed it had.</summary>
internal struct Drift
{
    Vector speed;

    internal bool Moving { get; private set; }

    /// <summary>How far it is from its place.</summary>
    internal Vector Behind { get; private set; }

    /// <summary>Its place is now somewhere else, this much away from the one it had.</summary>
    internal void Leave(Vector place)
    {
        Behind -= place;
        Moving = true;
    }

    /// <summary>It was thrown: it leaves with the speed that the hand gave it. Only when it has somewhere to go.</summary>
    internal void Push(Vector thrown)
    {
        if (Moving) speed = thrown;
    }

    internal void Stop()
    {
        Behind = speed = default;
        Moving = false;
    }

    /// <param name="near">In the unit of the distance; closer than this, it has arrived.</param>
    internal void Step(double dt, Spring spring, double near = 0.5)
    {
        for (double left = dt; left > 0; left -= 0.004)
        {
            double step = Math.Min(left, 0.004);
            speed -= (spring.Stiffness * Behind + spring.Damping * speed) * step;
            Behind += speed * step;
        }
        if (Behind.Length < near && speed.Length < near * 16)
            Stop();
    }
}
