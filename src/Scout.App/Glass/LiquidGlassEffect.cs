using System.Windows;
using System.Windows.Media.Effects;

namespace Scout.Glass;

/// <summary>One still island: lens, blur, tint and edge in a single pass. See <see cref="GlassShader"/> for the text.</summary>
public sealed class LiquidGlassEffect : GlassEffect
{
    /// <summary>Default chromatic dispersion strength (subtle rim tint with zero garish rainbow fringes).</summary>
    public const double DefaultDispersion = 1.0;

    public static bool IsHardwareSupported => GlassShader.IsHardwareSupported;

    public static PixelShader? TryGetSharedShader(out string? error) => GlassShader.Rest.TryGet(out error);

    public LiquidGlassEffect(PixelShader shader) : base(shader) { }

    /// <summary>Draws an island that fills the surface it is on, or the first corner of a larger <paramref name="host"/>.</summary>
    public void Show(in IslandGlass island, GlassOptics optics, double pixelsPerDip, Size? host = null)
    {
        Ramp = GlassRamp.For(island.Material.Tint);
        Apply(GlassFrame.Still(island, optics, pixelsPerDip, host));
    }
}
