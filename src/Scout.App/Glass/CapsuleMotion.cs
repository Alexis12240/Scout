using System;
using System.Windows;

namespace Scout.Glass;

/// <summary>The bar when Scout comes and goes: it opens out of a capsule that only holds the mascot, and closes into it.
/// Pure functions, so every instant can be checked without a window.</summary>
public static class CapsuleMotion
{
    /// <summary>Glass that parts; on the way out, shorter and without a bounce.</summary>
    public static readonly Spring Open = Spring.Liquid, Close = Spring.Liquid.Exit;

    /// <summary>The bar first takes in the player or the results, like a drop, and only then closes.</summary>
    public const double SwallowHold = 0.07, SwallowSeconds = 0.20;

    /// <summary>The capsule goes in the last frames, when it is already small.</summary>
    const double FadeSeconds = 0.09;

    /// <summary>How open the bar has to be before another island comes out of it.</summary>
    public const double RoomForDrops = 0.5;

    public static double LeaveSeconds(bool swallows) => swallows ? 0.30 : 0.23;

    public static double LeaveOpacity(double seconds, bool swallows) =>
        1.0 - Math.Clamp((seconds - LeaveSeconds(swallows) + FadeSeconds) / FadeSeconds, 0.0, 1.0);

    /// <summary>Text and icons, which are read only when there is room for them.</summary>
    public static double Content(double open)
    {
        double t = Math.Clamp((open - 0.45) / 0.45, 0.0, 1.0);
        return t * t * (3.0 - 2.0 * t);
    }

    /// <param name="open">0, a capsule as wide as it is tall; 1, the whole bar. A little more while it bounces.</param>
    public static Rect Box(double open, Size bar)
    {
        double width = Math.Max(bar.Height, bar.Height + (bar.Width - bar.Height) * open);
        return new Rect((bar.Width - width) * 0.5, 0.0, width, bar.Height);
    }
}
