using System;
using System.Windows;

namespace Scout.Glass;

/// <summary>Liquid column between two islands. It stretches, thins to nothing, breaks, and its two tips retract.</summary>
public readonly record struct LiquidNeck(bool Active, double CenterY, double HalfGap, double Waist, double Lip, double Retract);

/// <summary>Shape of one island at one instant, in stage DIPs.</summary>
public readonly record struct IslandPose(bool Visible, Rect Box, double Radius, double Cohesion, LiquidNeck Neck, double Content)
{
    public static readonly IslandPose None = new(false, new Rect(), 0, 0, default, 0);
    public static IslandPose Rest(Rect box, double radius) => new(true, box, radius, 0, default, 1);
}

/// <summary>
/// How an island leaves the glass above it and how it returns, as pure functions of progress in [0, 1].
/// Leaving:
/// <list type="number">
/// <item>The island starts hidden inside the island above and pushes its lower edge out as a bulge.</item>
/// <item>A gap opens. Surface tension holds a column of liquid that stretches past the resting gap and thins.</item>
/// <item>At <see cref="Break"/> the column breaks: its tips retract and the island springs back to its place.</item>
/// </list>
/// Returning is not the same film backwards, which would push the island away before pulling it in: the two edges reach
/// for each other, touch, and the island above swallows the other in one movement. <c>closing</c> blends both shapes, so
/// a motion can change its mind at any instant without a jump.
/// </summary>
public static class LiquidIslandMotion
{
    public const double BarCornerRadius = 37.0;
    public const double PlayerCornerRadius = 32.0;
    public const double PanelCornerRadius = 23.0;

    /// <summary>Resting distance between islands.</summary>
    public const double Gap = 12.0;

    /// <summary>Seconds of a whole motion. Long enough for the column to be seen stretching; content is readable well before.</summary>
    public const double PlayerOpenSeconds = 0.68, PlayerCloseSeconds = 0.46, PanelOpenSeconds = 0.56, PanelCloseSeconds = 0.36;

    /// <summary>Progress at which the gap starts to open.</summary>
    public const double Detach = 0.26;

    /// <summary>Progress at which the liquid column breaks.</summary>
    public const double Break = 0.62;

    /// <summary>How far past its resting place the player is pulled before the column breaks.</summary>
    public const double PlayerStretch = 13.0;
    const double PanelStretch = 11.0;

    /// <summary>Room the window keeps below the player so the stretch is never cut off.</summary>
    public const double Headroom = 14.0;

    /// <summary>Distance between the lower edge of the upper island and the upper edge of the one leaving it.</summary>
    public static double GapAt(double t, double hidden, double stretch)
    {
        t = Sat(t);
        if (t < Detach)
        {
            // Slow start (the surface resists), arriving with the speed at which the gap goes on opening.
            double s = t / Detach;
            double m = 3.0 * (Gap + stretch) * Detach / ((Break - Detach) * hidden);
            return -hidden * (1.0 - ((3.0 - m) * s * s + (m - 2.0) * s * s * s));
        }
        if (t < Break)
        {
            double left = 1.0 - (t - Detach) / (Break - Detach);
            return (Gap + stretch) * (1.0 - left * left * left);
        }
        // Released: a damped return that crosses the resting place once.
        double u = (t - Break) / (1.0 - Break);
        return Gap + stretch * Math.Exp(-3.2 * u) * Math.Cos(Math.PI * 1.5 * u) * (1.0 - u * u);
    }

    /// <summary>Returning, measured from rest: the edges touch, and the gap is gone.</summary>
    const double Touch = 0.12, Swallow = 0.40;

    static double ClosingGapAt(double s, double hidden)
    {
        if (s < Swallow)
            return Gap * (1.0 - s * s / (Swallow * Swallow));
        // Goes on with the speed it arrived with and ends at rest inside the island above.
        double u = (s - Swallow) / (1.0 - Swallow), speed = 2.0 * Gap * (1.0 - Swallow) / (Swallow * hidden);
        return -hidden * (speed * u * (1.0 - u) * (1.0 - u) + u * u * (3.0 - 2.0 * u));
    }

    static LiquidNeck ClosingNeckAt(double s, double gap, double upperBottom, double width, double lip)
    {
        if (gap < -30.0)
            return default;
        double retract = 1.0 - Sat(s / Touch);
        double waist = width * 0.41 * Math.Pow(Sat((s - Touch) / (Swallow - Touch)), 1.3);
        double mouth = Math.Max(waist, lip * Smooth(s / Touch)) + 12.0 * (1.0 - retract);
        return new(true, upperBottom + Math.Max(gap, 0.0) * 0.5, Math.Max(gap, 0.0) * 0.5, waist, mouth, retract);
    }

    static double Mix(double a, double b, double amount) => a + (b - a) * amount;

    static LiquidNeck Mix(in LiquidNeck open, in LiquidNeck close, double amount, double gap, double upperBottom)
    {
        if (amount <= 0.0) return open;
        if (amount >= 1.0) return close;
        if (!open.Active && !close.Active) return default;
        // An absent neck is one that has fully retracted.
        var a = open.Active ? open : new LiquidNeck(true, 0, 0, 0, 0, 1);
        var b = close.Active ? close : new LiquidNeck(true, 0, 0, 0, 0, 1);
        double half = Math.Max(gap, 0.0) * 0.5;
        return new(true, upperBottom + half, half, Mix(a.Waist, b.Waist, amount), Mix(a.Lip, b.Lip, amount), Mix(a.Retract, b.Retract, amount));
    }

    static double ClosingCohesionAt(double s) => 40.0 * Smooth((s - Touch) / (Swallow - Touch)) * Smooth((1.0 - s) / 0.14);

    static LiquidNeck NeckAt(double t, double gap, double upperBottom, double width, double lip)
    {
        const double retracted = 0.80;
        if (gap < -30.0 || t >= retracted)
            return default;
        double s = Sat((t - Detach) / (Break - Detach));
        double waist = width * 0.41 * Math.Pow(1.0 - s, 1.7);
        double retract = Sat((t - Break) / (retracted - Break));
        // The mouths keep narrowing after the break until the edges are flat again.
        double mouth = Math.Max(waist, lip * (1.0 - Smooth(retract))) + 12.0 * (1.0 - retract);
        return new(true, upperBottom + Math.Max(gap, 0.0) * 0.5, Math.Max(gap, 0.0) * 0.5, waist, mouth, retract);
    }

    // Rounds the shoulders while the two shapes overlap; the column takes over once there is a gap.
    static double CohesionAt(double t) => 40.0 * Smooth(t / 0.14) * (1.0 - Smooth((t - Detach) / 0.16));

    /// <summary>The player leaving the bar. <paramref name="rest"/> is its final rectangle.</summary>
    public static IslandPose Player(double t, Rect rest, double closing = 0.0)
    {
        if (t <= 0.0)
            return IslandPose.None;
        if (t >= 1.0)
            return IslandPose.Rest(rest, PlayerCornerRadius);
        double upperBottom = rest.Top - Gap;
        double hidden = rest.Height + 3.0, s = 1.0 - t;
        double gap = Mix(GapAt(t, hidden, PlayerStretch), ClosingGapAt(s, hidden), closing);
        double width = rest.Width * (0.46 + 0.54 * Smooth(t / 0.52));
        var box = new Rect(rest.X + (rest.Width - width) * 0.5, upperBottom + gap, width, rest.Height);
        double radius = rest.Height * 0.5 + (PlayerCornerRadius - rest.Height * 0.5) * Smooth((t - 0.15) / 0.5);
        return new(true, box, radius, Mix(CohesionAt(t), ClosingCohesionAt(s), closing),
            Mix(NeckAt(t, gap, upperBottom, width, 46.0), ClosingNeckAt(s, gap, upperBottom, width, 46.0), closing, gap, upperBottom),
            Mix(Smooth((t - 0.42) / 0.24), Smooth((t - 0.60) / 0.34), closing));
    }

    /// <summary>The results panel pouring out of the island above it.</summary>
    public static IslandPose Panel(double t, Rect rest, double upperWidth, double closing = 0.0)
    {
        if (t <= 0.0)
            return IslandPose.None;
        if (t >= 1.0)
            return IslandPose.Rest(rest, PanelCornerRadius);
        const double hidden = 60.0;
        double upperBottom = rest.Top - Gap;
        double s = 1.0 - t;
        double gap = Mix(GapAt(t, hidden, PanelStretch), ClosingGapAt(s, hidden), closing);
        double start = Math.Min(upperWidth * 0.62, rest.Width);
        // Only as wide as the straight part of the island above while they touch, or its corners would show beside the round ends.
        double free = Mix(Smooth((t - Detach) / 0.26), 1.0 - Smooth(s / Swallow), closing);
        double width = Math.Min(start + (rest.Width - start) * Smooth(t / 0.5),
            Mix(Math.Min(rest.Width, upperWidth - 2.0 * BarCornerRadius), rest.Width, free));
        double neckWidth = Math.Min(width, upperWidth), top = upperBottom + gap;
        double fall = 1.0 - Sat(t / 0.78);
        double bottom = upperBottom - 3.0 + (rest.Bottom - upperBottom + 3.0) * (1.0 - fall * fall * fall) * Smooth(t / 0.22);
        var box = new Rect(rest.X + (rest.Width - width) * 0.5, top, width, Math.Max(8.0, bottom - top));
        return new(true, box, PanelCornerRadius, Mix(CohesionAt(t), ClosingCohesionAt(s), closing),
            Mix(NeckAt(t, gap, upperBottom, neckWidth, 64.0), ClosingNeckAt(s, gap, upperBottom, neckWidth, 64.0), closing, gap, upperBottom),
            Mix(Smooth((t - 0.16) / 0.3), Smooth((t - 0.45) / 0.45), closing));
    }

    /// <summary>Width of liquid joining both islands half way across the gap: zero means they are separate bodies.</summary>
    public static double JoinedWidth(in IslandPose pose, double upperBottom)
    {
        if (!pose.Visible)
            return 0.0;
        if (pose.Box.Top <= upperBottom)
            return pose.Box.Width;
        return pose.Neck.Active && pose.Neck.Retract <= 0.0 ? pose.Neck.Waist * 2.0 : 0.0;
    }

    /// <summary>How much an island and the one above it are one drop, 0 to 1: whole while they touch, and less as the liquid retracts.</summary>
    internal static double Joining(in IslandPose pose, double upperBottom)
    {
        if (!pose.Visible)
            return 0.0;
        if (pose.Box.Top <= upperBottom)
            return 1.0;
        return pose.Neck.Active ? 1.0 - Smooth(pose.Neck.Retract) : 0.0;
    }

    static double Sat(double t) => Math.Clamp(t, 0.0, 1.0);
    static double Smooth(double t) { t = Sat(t); return t * t * (3.0 - 2.0 * t); }
}
