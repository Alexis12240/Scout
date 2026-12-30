using System;

namespace Scout.Glass;

/// <summary>A large piece of glass is a thicker one, not a small one stretched. This number is how thick: 0 a bar, 1 a panel.
/// It only comes from the height the piece has at that instant.</summary>
internal static class GlassThickness
{
    const double Bar = 64.0, Panel = 300.0;

    internal static double Of(double height)
    {
        double t = Math.Clamp((height - Bar) / (Panel - Bar), 0.0, 1.0);
        return t * t * (3.0 - 2.0 * t);
    }

    /// <summary>Strength of the shadow. Against the edge it is 4 % over a flat background and 9 % over text for a bar, and 8 and 12 % for a panel.</summary>
    /// <param name="busy">0 a flat background, 1 one full of text.</param>
    internal static double Shadow(double thickness, double busy)
    {
        double thin = 0.28 + 0.34 * busy, thick = 0.55 + 0.27 * busy;
        return thin + (thick - thin) * thickness;
    }
}
