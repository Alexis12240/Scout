using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;

namespace Scout.Glass;

/// <summary>Bends the icon of a round button for an instant when it is born or changes state, as if the glass were forming it.
/// The effect leaves by itself, so a still icon is always the sharp drawing. It takes a button that has an icon and no text,
/// or the icon itself.</summary>
public sealed class IconBend : ShaderEffect
{
    internal const string Source = """
// WPF ps_3_0. Bends an icon inside its round button. The input is the icon already drawn, premultiplied, with room around it.
sampler2D icon : register(s0);
float amount : register(c0);        // how much it bends: 0 straight, 1 as in Apple's video
float grow   : register(c1);        // how much it grows
float glyph  : register(c2);        // side of the icon over side of the area

float4 main(float2 uv : TEXCOORD0) : COLOR0 {
    float2 p = (uv - 0.5) / glyph / grow;                       // 0.5 is the edge of the icon
    float bend = 1.0 - amount * min(dot(p, p) / 2.62, 0.3333);  // each point comes from further in, more so near the corners
    float2 at = p * bend * glyph + 0.5;
    float inside = all(saturate(at) == at) ? 1.0 : 0.0;
    return tex2D(icon, at) * inside;
}
""";

    internal static readonly GlassShader Program = new(Source, "main", "Scout.Glass.IconBend.ps");

    /// <summary>Medium, the strength chosen for Scout: seen as it appears, gone before anyone wants to read it.</summary>
    const double Strength = 0.72;
    const double Growth = Strength * Strength;

    /// <summary>The area is twice the icon, so growing never cuts it.</summary>
    const double Glyph = 0.5;

    static readonly DependencyProperty InputProperty = RegisterPixelShaderSamplerProperty("Input", typeof(IconBend), 0, SamplingMode.Bilinear);
    static readonly DependencyProperty AmountProperty = Constant("Amount", 0, 0.0);
    static readonly DependencyProperty GrowProperty = Constant("Grow", 1, 1.0);
    static readonly DependencyProperty GlyphProperty = Constant("Glyph", 2, Glyph);

    static DependencyProperty Constant(string name, int register, double value) =>
        DependencyProperty.Register(name, typeof(double), typeof(IconBend), new UIPropertyMetadata(value, PixelShaderConstantCallback(register)));

    IconBend(PixelShader shader)
    {
        PixelShader = shader;
        foreach (var property in new[] { InputProperty, AmountProperty, GrowProperty, GlyphProperty })
            UpdateShaderValue(property);
    }

    /// <summary>Makes the area a square twice the size of the icon and with the same centre. WPF gives an effect only the box of
    /// what is drawn, which is narrower than the icon and changes from play to pause.</summary>
    void Surround(FrameworkElement icon)
    {
        Rect drawn = VisualTreeHelper.GetDescendantBounds(icon);
        if (drawn.IsEmpty)
            return;
        double side = Math.Max(icon.ActualWidth, icon.ActualHeight), x = icon.ActualWidth * 0.5, y = icon.ActualHeight * 0.5;
        PaddingLeft = Math.Max(0.0, drawn.Left - (x - side));
        PaddingRight = Math.Max(0.0, x + side - drawn.Right);
        PaddingTop = Math.Max(0.0, drawn.Top - (y - side));
        PaddingBottom = Math.Max(0.0, y + side - drawn.Bottom);
    }

    /// <summary>Born: it enters bent and large and is straight after 563 ms.</summary>
    internal static void Appear(FrameworkElement target)
    {
        const double large = 0.667 * Growth;
        Run(target,
            [(0, 1.0), (292, 1.0), (382, 0.45), (467, 0.08), (563, 0.0)],
            [(0, 1.0 + large), (292, 1.0 + large), (382, 1.0 + 0.40 * large), (467, 1.0 + 0.10 * large), (563, 1.0)]);
    }

    /// <summary>Touched: it bends about half as much and comes back.</summary>
    internal static void Tap(FrameworkElement target) =>
        Run(target, [(0, 0.0), (90, 0.62), (350, 0.0)], [(0, 1.0), (90, 1.0 + 0.42 * Growth), (350, 1.0)]);

    static void Run(FrameworkElement target, (double At, double Value)[] amount, (double At, double Value)[] grow)
    {
        if (!Motion.Enabled || !target.IsVisible || (target is Button ? Icon(target) : target) is not { ActualWidth: > 0, ActualHeight: > 0 } icon || Program.TryGet(out _) is not { } shader)
            return;
        Start(icon, shader, amount, grow);
    }

    internal static void Start(FrameworkElement icon, PixelShader shader, (double At, double Value)[] amount, (double At, double Value)[] grow)
    {
        var bend = new IconBend(shader);
        EventHandler surround = (_, _) => bend.Surround(icon);
        bend.Surround(icon);
        icon.LayoutUpdated += surround;
        icon.Effect = bend;
        var frames = Frames(grow, 1.0);
        frames.Completed += (_, _) =>
        {
            icon.LayoutUpdated -= surround;
            if (ReferenceEquals(icon.Effect, bend))
                icon.Effect = null;
        };
        bend.BeginAnimation(AmountProperty, Frames(amount, Strength));
        bend.BeginAnimation(GrowProperty, frames);
    }

    static FrameworkElement? Icon(DependencyObject element)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
        {
            var child = VisualTreeHelper.GetChild(element, i);
            if ((child as ContentPresenter ?? Icon(child)) is { } found)
                return found;
        }
        return null;
    }

    static DoubleAnimationUsingKeyFrames Frames((double At, double Value)[] points, double scale)
    {
        var frames = new DoubleAnimationUsingKeyFrames();
        foreach (var (at, value) in points)
            frames.KeyFrames.Add(new LinearDoubleKeyFrame(value * scale, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(at))));
        return frames;
    }
}
