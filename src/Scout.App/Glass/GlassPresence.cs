using System;

namespace Scout.Glass;

/// <summary>How much of a piece of glass is there. It appears by lighting up its lens, never by becoming transparent: two
/// copies of the desktop would be seen at once.</summary>
/// <param name="Lens">Strength of the lens, 0 to 1.</param>
/// <param name="Light">Light on the edge.</param>
/// <param name="Shadow">Strength of the shadow.</param>
public readonly record struct GlassPresence(double Lens, double Light, double Shadow)
{
    public static readonly GlassPresence Full = new(1.0, 1.0, 1.0);

    /// <summary>Another application has the focus.</summary>
    public static readonly GlassPresence Unfocused = new(0.5, 0.6, 0.6);

    /// <summary>What the edge keeps while the light that answers a key or a search is on it.</summary>
    internal const double EdgeBesideLight = 0.4;

    /// <summary>Scout opens many times a day, so its entrance is shorter than any spring.</summary>
    internal const double ArriveSeconds = 0.130;

    /// <summary>The window as it opens.</summary>
    /// <param name="arrived">From 0, the first frame, to 1; see <see cref="Arrived"/>.</param>
    public static GlassPresence Arriving(double arrived) => new(0.25 + 0.75 * arrived, 0.30 + 0.70 * arrived, 0.40 + 0.60 * arrived);

    /// <summary>Quick at first and calm at the end.</summary>
    internal static double Arrived(double seconds) => 1.0 - Math.Pow(1.0 - Math.Clamp(seconds / ArriveSeconds, 0.0, 1.0), 3.0);

    /// <summary>Between having the focus, 1, and not having it, 0.</summary>
    public static GlassPresence Focused(double focus) => new(
        Unfocused.Lens + (1.0 - Unfocused.Lens) * focus,
        Unfocused.Light + (1.0 - Unfocused.Light) * focus,
        Unfocused.Shadow + (1.0 - Unfocused.Shadow) * focus);

    public static GlassPresence operator *(GlassPresence a, GlassPresence b) => new(a.Lens * b.Lens, a.Light * b.Light, a.Shadow * b.Shadow);
}
