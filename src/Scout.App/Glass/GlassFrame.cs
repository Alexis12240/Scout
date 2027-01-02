using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace Scout.Glass;

/// <summary>What one island is made of at one instant, wherever it is. Lengths are in DIPs.</summary>
/// <param name="Tint">Tint from top to bottom.</param>
/// <param name="Blur">Blur that is wanted for the desktop behind it.</param>
/// <param name="Edge">How much of the light on its edge is seen, 0 to 1.</param>
/// <param name="EdgeTop">Light on the upper edge; see <see cref="GlassRim.Top"/>.</param>
/// <param name="Shadow">Strength of its shadow; see <see cref="ContactShadow.Strength"/>.</param>
/// <param name="Sides">How much the tint opens towards both ends, 0 to 1.</param>
/// <param name="Touch">Light of the pointer that falls on it.</param>
/// <param name="Presence">How much of the glass is there; see <see cref="GlassPresence"/>.</param>
public readonly record struct GlassMaterial(Brush? Tint, double Blur, double Edge, double EdgeTop, double Shadow, double Sides, GlassTouch Touch, GlassPresence Presence)
{
    /// <summary>How dark the shadow is against the edge at full strength: the eight outlines of <see cref="ContactShadow"/> together.</summary>
    internal const double ShadowAtEdge = 0.156;
}

/// <summary>One island: where it is and what it is made of.</summary>
public readonly record struct IslandGlass(IslandPose Pose, GlassMaterial Material);

/// <summary>The lens, which is the same for every island.</summary>
/// <param name="Power">Intensity chosen in the settings, 0 to 1.</param>
public readonly record struct GlassOptics(double Power, double Dispersion)
{
    /// <summary>Intensity from which the glass bends as designed.</summary>
    public const double FullLensPower = 0.90;

    /// <summary>Height, in DIPs, from which a taller piece of glass bends no more than this.</summary>
    public const double HeightLimit = 84.0;

    public double Lens => Math.Clamp(Power / FullLensPower, 0.0, 1.0);

    /// <summary>Extra blur, in device pixels, that a low intensity asks for instead of bending.</summary>
    public double Frost => 3.25 * Math.Pow(1.0 - Math.Clamp(Power, 0.0, 1.0), 4.0);

    /// <summary>Blur the shader still has to add to the copy of the desktop.</summary>
    internal double Rest(double blur, double pixelsPerDip) => BackdropCopy.Rest(blur + Frost / pixelsPerDip, BackdropCopy.Blur);
}

/// <summary>
/// Everything that decides one drawn frame of the launcher's glass. It is the only way into the shader, for the islands at
/// rest and for the ones that move, so a colour, a strength or a length has one owner and a frame can be checked without a window.
/// </summary>
public readonly record struct GlassFrame(IslandGlass Bar, IslandGlass Player, IslandGlass Panel, GlassOptics Optics)
{
    // Registers of GlassShader.Source.
    internal const int Units = 0, BarBox = 1, PlayerBox = 2, PanelBox = 3, Radii = 4, Shape = 5, NeckA = 6, NeckB = 7, Tips = 8, Lens = 9, Rims = 10, Ends = 11, Touch = 12, Touched = 13, Drop = 14, Registers = 15;

    /// <summary>Constants for one still island that fills its own surface.</summary>
    /// <param name="host">The surface when it is larger than the island, which starts at its corner and then paints its own outline.</param>
    internal static Point4D[] Still(in IslandGlass island, GlassOptics optics, double pixelsPerDip, Size? host = null)
    {
        double width = Math.Max(1.0, island.Pose.Box.Width), height = Math.Max(1.0, island.Pose.Box.Height);
        var material = island.Material;
        var c = new Point4D[Registers];
        c[Units] = host is { } room ? new(Math.Max(width, room.Width), Math.Max(height, room.Height), pixelsPerDip, 1.0) : new(width, height, pixelsPerDip, 0.0);
        c[BarBox] = new(width * 0.5, height * 0.5, width * 0.5, height * 0.5);
        c[Radii] = new(Math.Clamp(island.Pose.Radius, 0.0, Math.Min(width, height) * 0.5), 0.0, 0.0, material.Edge);
        c[Shape] = new(0.0, 0.0, optics.Lens * material.Presence.Lens, Math.Clamp(optics.Dispersion, 0.0, 1.0));
        c[Lens] = new(optics.Rest(material.Blur, pixelsPerDip), 0.0, 0.0, GlassOptics.HeightLimit);
        c[Rims] = new(material.EdgeTop, 0.0, material.Presence.Light, 0.0);
        c[Ends] = new(material.Sides, 0.0, 0.0, 0.0);
        c[Touch] = new(material.Touch.At.X, material.Touch.At.Y, GlassTouch.Reach, 0.0);
        c[Touched] = new(material.Touch.Power, 0.0, 0.0, 0.0);
        return c;
    }

    /// <summary>Constants for the three islands as one body. Poses are in stage DIPs; <paramref name="offset"/> takes them to the host.</summary>
    internal Point4D[] Joined(Size host, double pixelsPerDip, Vector offset)
    {
        var c = new Point4D[Registers];
        c[Units] = new(Math.Max(1.0, host.Width), Math.Max(1.0, host.Height), pixelsPerDip, Panel.Pose.Visible ? 1.0 : 0.0);
        c[BarBox] = ToBox(Bar.Pose, offset);
        c[PlayerBox] = ToBox(Player.Pose, offset);
        c[PanelBox] = ToBox(Panel.Pose, offset);
        c[Radii] = new(Corner(Bar.Pose), Corner(Player.Pose), Corner(Panel.Pose), Bar.Material.Edge);
        c[Shape] = new(Player.Pose.Visible ? Player.Pose.Cohesion : 0.0, Panel.Pose.Visible ? Panel.Pose.Cohesion : 0.0,
            Optics.Lens * Bar.Material.Presence.Lens, Math.Clamp(Optics.Dispersion, 0.0, 1.0));
        c[NeckA] = ToNeck(Player.Pose, offset);
        c[NeckB] = ToNeck(Panel.Pose, offset);
        c[Tips] = new(Middle(Player.Pose, offset), Player.Pose.Neck.Retract, Middle(Panel.Pose, offset), Panel.Pose.Neck.Retract);
        c[Lens] = new(Optics.Rest(Bar.Material.Blur, pixelsPerDip), Optics.Rest(Panel.Material.Blur, pixelsPerDip),
            GlassMaterial.ShadowAtEdge * Bar.Material.Shadow, GlassOptics.HeightLimit);
        c[Rims] = new(Bar.Material.EdgeTop, Panel.Material.EdgeTop, Bar.Material.Presence.Light, Panel.Material.Presence.Light);
        c[Ends] = new(Bar.Material.Sides, Player.Material.Sides, Panel.Material.Sides, 0.0);
        var (bar, player) = Drops(Bar.Pose, Player.Pose, Panel.Pose);
        c[Drop] = new(bar.Share, bar.Reach, player.Share, player.Reach);
        // It is the same light on all of them; the one that has most of it knows best where it is.
        var lit = Bar;
        if (Player.Material.Touch.Power > lit.Material.Touch.Power)
            lit = Player;
        if (Panel.Material.Touch.Power > lit.Material.Touch.Power)
            lit = Panel;
        c[Touch] = new(lit.Pose.Box.X + lit.Material.Touch.At.X + offset.X, lit.Pose.Box.Y + lit.Material.Touch.At.Y + offset.Y, GlassTouch.Reach, 0.0);
        c[Touched] = new(Bar.Material.Touch.Power, Player.Material.Touch.Power, Panel.Material.Touch.Power, 0.0);
        return c;
    }

    /// <summary>The bar and the player as part of the drop that each one holds: what share of its height is theirs, and how far
    /// from the middle they are joined to what hangs from them. Their tint is measured on the whole drop there, or it would open
    /// at their lower edge and close again in the neck. The liquid that retracts leaves each one by itself.</summary>
    internal static ((double Share, double Reach) Bar, (double Share, double Reach) Player) Drops(in IslandPose bar, in IslandPose player, in IslandPose panel)
    {
        if (!player.Visible)
            return (Hold(bar.Box, panel, panel.Box.Bottom), (1.0, 0.0));
        var below = Hold(player.Box, panel, panel.Box.Bottom);
        return (Hold(bar.Box, player, player.Box.Top + player.Box.Height / below.Share), below);

        static (double Share, double Reach) Hold(Rect upper, in IslandPose lower, double end)
        {
            double joined = LiquidIslandMotion.Joining(lower, upper.Bottom);
            if (joined == 0.0)
                return (1.0, 0.0);
            double half = lower.Box.Width * 0.5, inside = 1.0;
            if (lower.Neck.Active)
            {
                inside = Math.Clamp((upper.Bottom - lower.Box.Top) / 30.0, 0.0, 1.0);
                half = half * inside + (lower.Neck.Waist + lower.Neck.Lip) * 0.5 * (1.0 - inside);
            }
            return (1.0 + (upper.Height / (Math.Max(end, upper.Bottom) - upper.Top) - 1.0) * joined, half);
        }
    }

    static double Middle(in IslandPose pose, Vector offset) => pose.Box.X + pose.Box.Width * 0.5 + offset.X;

    // An island that is not there sits far away, where it cannot join anything.
    static Point4D ToBox(in IslandPose pose, Vector offset) => pose.Visible
        ? new(Middle(pose, offset), pose.Box.Y + pose.Box.Height * 0.5 + offset.Y,
            Math.Max(1.0, pose.Box.Width * 0.5), Math.Max(1.0, pose.Box.Height * 0.5))
        : new(-4000.0, -4000.0, 1.0, 1.0);

    static double Corner(in IslandPose pose) => pose.Visible
        ? Math.Min(pose.Radius, Math.Min(pose.Box.Width, pose.Box.Height) * 0.5) : 1.0;

    static Point4D ToNeck(in IslandPose pose, Vector offset) => pose.Visible && pose.Neck.Active
        ? new(pose.Neck.CenterY + offset.Y, Math.Max(0.5, pose.Neck.HalfGap), pose.Neck.Waist, pose.Neck.Lip)
        : new(-4000.0, 0.5, 0.0, 0.0);
}
