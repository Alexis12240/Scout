using System;

namespace Scout.Glass;

/// <summary>A spring told by how long it seems to last, in seconds, and how much it bounces, 0 to 1. This is the only table of
/// movement in Scout: each one is named after what it is for.</summary>
public readonly record struct Spring(double Duration, double Bounce)
{
    /// <summary>Pressing, highlighting, following the pointer.</summary>
    public static readonly Spring Response = new(0.14, 0.00);

    /// <summary>Sizes, menus, switches; a button that comes back.</summary>
    public static readonly Spring Shape = new(0.25, 0.05);

    /// <summary>A small window or a notice that is born by the bar.</summary>
    public static readonly Spring Floating = new(0.35, 0.25);

    /// <summary>The widgets, that open to stay and do not call for attention.</summary>
    public static readonly Spring Opening = new(0.35, 0.10);

    /// <summary>A piece that turns into another one: the widgets into a page, and back.</summary>
    public static readonly Spring Page = new(0.35, 0.00);

    /// <summary>Glass that parts, or that is let go with impulse.</summary>
    public static readonly Spring Liquid = new(0.40, 0.20);

    /// <summary>Tint, shadow and blur: what changes around the content.</summary>
    public static readonly Spring Ambient = new(0.50, 0.00);

    double Frequency => 2.0 * Math.PI / Duration;
    public double Stiffness => Frequency * Frequency;
    public double Damping => 2.0 * (1.0 - Bounce) * Frequency;

    /// <summary>The way out: a quarter shorter and without a bounce.</summary>
    public Spring Exit => new(Duration * 0.75, 0.0);

    /// <summary>Seconds until less than a thousandth of the way is left.</summary>
    public double Settle => 1.5 * Duration / (1.0 - Bounce);

    /// <summary>The way out of what was still coming: it starts with the speed it had, instead of stopping first, and is gone at the end.</summary>
    /// <param name="from">How much of it there was.</param>
    /// <param name="speed">How much more of it would have come in the time it takes to go.</param>
    /// <param name="part">Of that time, 0 to 1.</param>
    public static double Leave(double from, double speed, double part) =>
        (1.0 - part) * (from + (from + Math.Max(speed, -from)) * part);

    /// <summary>Where a spring that starts still is after some seconds, from 0 to 1.</summary>
    public double At(double seconds)
    {
        if (seconds <= 0.0)
            return 0.0;
        double ratio = 1.0 - Bounce, turn = Frequency * seconds;
        if (ratio >= 1.0)
            return 1.0 - (1.0 + turn) * Math.Exp(-turn);
        double swing = Math.Sqrt(1.0 - ratio * ratio);
        return 1.0 - Math.Exp(-ratio * turn) * (Math.Cos(swing * turn) + ratio / swing * Math.Sin(swing * turn));
    }
}
