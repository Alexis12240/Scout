using System;
using System.Windows.Media.Effects;

namespace Scout.Glass;

/// <summary>One still island: lens, blur, tint and edge in a single pass. See <see cref="GlassShader"/> for the text.</summary>
public sealed class LiquidGlassEffect : GlassEffect
{
    /// <summary>Lens intensity (0..1) from which the glass bends as designed.</summary>
    public const double FullLensPower = 0.90;

    /// <summary>Default chromatic dispersion strength (subtle rim tint with zero garish rainbow fringes).</summary>
    public const double DefaultDispersion = 1.0;

    /// <summary>Height, in DIPs, from which a taller piece of glass bends no more than this.</summary>
    public const double OpticalHeightLimit = 84.0;

    /// <summary>Lens strength for an intensity in [0, 1].</summary>
    public static double LensStrength(double power) => Math.Clamp(power / FullLensPower, 0.0, 1.0);

    /// <summary>Extra blur, in device pixels, that a low intensity asks for instead of bending.</summary>
    public static double FrostBlur(double power)
    {
        double rest = 1.0 - Math.Clamp(power, 0.0, 1.0);
        return 3.25 * rest * rest * rest * rest;
    }

    public static bool IsHardwareSupported => GlassShader.IsHardwareSupported;

    public static PixelShader? TryGetSharedShader(out string? error) => GlassShader.Rest.TryGet(out error);

    public LiquidGlassEffect(PixelShader shader) : base(shader) { }

    /// <summary>Describes one island. Everything is in DIPs except the ratios.</summary>
    /// <param name="edge">How much of the edge is seen, 0 to 1.</param>
    /// <param name="edgeTop">Light on the upper edge; see <see cref="GlassRim.Top"/>.</param>
    public void Configure(double width, double height, double power, double dispersion, double blur, double cornerRadius, double pixelsPerDip, double edge, double edgeTop)
    {
        width = Math.Max(1.0, width);
        height = Math.Max(1.0, height);
        Set(Units, width, height, pixelsPerDip, 0.0);
        Set(Bar, width * 0.5, height * 0.5, width * 0.5, height * 0.5);
        Set(Radii, Math.Clamp(cornerRadius, 0.0, Math.Min(width, height) * 0.5), 0.0, 0.0, edge);
        Set(Shape, 0.0, 0.0, LensStrength(power), Math.Clamp(dispersion, 0.0, 1.0));
        Set(Optics, BackdropCopy.Rest(blur + FrostBlur(power) / pixelsPerDip, BackdropCopy.Blur), 0.0, 0.0, OpticalHeightLimit);
        Set(Rims, edgeTop, 0.0, 0.0, 0.0);
    }
}
