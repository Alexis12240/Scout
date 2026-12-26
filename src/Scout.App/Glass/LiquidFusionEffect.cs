using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace Scout.Glass;

/// <summary>
/// Draws the bar, the player and the results panel as one body of glass while they separate or merge: one outline, refracted,
/// tinted and lit as a whole. See <see cref="LiquidIslandMotion"/> for the choreography and <see cref="GlassShader"/> for the text.
/// </summary>
public sealed class LiquidFusionEffect : GlassEffect
{
    (Brush? Bar, Brush? Player, Brush? Panel) tints;

    public static PixelShader? TryGetSharedShader(out string? error) => GlassShader.Joined.TryGet(out error);

    /// <summary>Returns <see langword="null"/> when this machine cannot run the shader.</summary>
    public static LiquidFusionEffect? TryCreate(out string? error) =>
        TryGetSharedShader(out error) is { } shader ? new LiquidFusionEffect(shader) : null;

    public LiquidFusionEffect(PixelShader shader) : base(shader) { }

    /// <summary>Draws the whole group of islands. <paramref name="offset"/> takes the stage to the host.</summary>
    public void Show(in GlassFrame frame, Size host, double pixelsPerDip, Vector offset)
    {
        var next = (frame.Bar.Material.Tint, frame.Player.Material.Tint, frame.Panel.Material.Tint);
        if (tints != next)
        {
            tints = next;
            Ramp = GlassRamp.Create(next.Item1, next.Item2, next.Item3);
        }
        Apply(frame.Joined(host, pixelsPerDip, offset));
    }
}
