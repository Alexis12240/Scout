using System;
using System.Windows;
using System.Windows.Media.Effects;
using System.Windows.Media.Media3D;

namespace Scout.Glass;

/// <summary>
/// Draws the bar, the player and the results panel as one body of glass while they separate or merge: one outline, refracted,
/// tinted and lit as a whole. See <see cref="LiquidIslandMotion"/> for the choreography and <see cref="GlassShader"/> for the text.
/// </summary>
public sealed class LiquidFusionEffect : GlassEffect
{
    public static PixelShader? TryGetSharedShader(out string? error) => GlassShader.Joined.TryGet(out error);

    /// <summary>Returns <see langword="null"/> when this machine cannot run the shader.</summary>
    public static LiquidFusionEffect? TryCreate(out string? error) =>
        TryGetSharedShader(out error) is { } shader ? new LiquidFusionEffect(shader) : null;

    public LiquidFusionEffect(PixelShader shader) : base(shader) { }

    // An island that is not there sits far away, where it cannot join anything.
    static Point4D ToBox(in IslandPose pose, Vector offset) => pose.Visible
        ? new(pose.Box.X + pose.Box.Width * 0.5 + offset.X, pose.Box.Y + pose.Box.Height * 0.5 + offset.Y,
            Math.Max(1.0, pose.Box.Width * 0.5), Math.Max(1.0, pose.Box.Height * 0.5))
        : new(-4000.0, -4000.0, 1.0, 1.0);

    static double Corner(in IslandPose pose) => pose.Visible
        ? Math.Min(pose.Radius, Math.Min(pose.Box.Width, pose.Box.Height) * 0.5) : 1.0;

    static Point4D ToNeck(in IslandPose pose, Vector offset) => pose.Visible && pose.Neck.Active
        ? new(pose.Neck.CenterY + offset.Y, Math.Max(0.5, pose.Neck.HalfGap), pose.Neck.Waist, pose.Neck.Lip)
        : new(-4000.0, 0.5, 0.0, 0.0);

    /// <summary>Describes the whole group of islands. Poses are in stage DIPs; <paramref name="offset"/> takes them to the host.</summary>
    public void Configure(Size host, double pixelsPerDip, Vector offset, in IslandPose bar, in IslandPose player, in IslandPose panel,
        double power, double dispersion, double barBlur, double panelBlur, double rimOpacity, double shadowStrength)
    {
        double frost = LiquidGlassEffect.FrostBlur(power) / pixelsPerDip;
        Set(Units, Math.Max(1.0, host.Width), Math.Max(1.0, host.Height), pixelsPerDip, panel.Visible ? 1.0 : 0.0);
        Set(Bar, ToBox(bar, offset));
        Set(Player, ToBox(player, offset));
        Set(Panel, ToBox(panel, offset));
        Set(Radii, Corner(bar), Corner(player), Corner(panel), rimOpacity);
        Set(Shape, player.Visible ? player.Cohesion : 0.0, panel.Visible ? panel.Cohesion : 0.0, LiquidGlassEffect.LensStrength(power), dispersion);
        Set(NeckA, ToNeck(player, offset));
        Set(NeckB, ToNeck(panel, offset));
        Set(Tips, player.Box.X + player.Box.Width * 0.5 + offset.X, player.Neck.Retract,
            panel.Box.X + panel.Box.Width * 0.5 + offset.X, panel.Neck.Retract);
        Set(Optics, BackdropCopy.Rest(barBlur + frost, BackdropCopy.Blur), BackdropCopy.Rest(panelBlur + frost, BackdropCopy.Blur),
            ContactShadow.EdgeAlpha * shadowStrength, LiquidGlassEffect.OpticalHeightLimit);
        Set(Rims, GlassRim.BarTop, GlassRim.PanelTop, 0.0, 0.0);
    }
}
