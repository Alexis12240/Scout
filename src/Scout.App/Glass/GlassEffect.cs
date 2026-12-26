using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Media3D;

namespace Scout.Glass;

/// <summary>The constants of <see cref="GlassShader.Source"/>, shared by its two programs.</summary>
public abstract class GlassEffect : ShaderEffect
{
    private protected const int Units = 0, Bar = 1, Player = 2, Panel = 3, Radii = 4, Shape = 5, NeckA = 6, NeckB = 7, Tips = 8, Optics = 9, Rims = 10;

    static readonly DependencyProperty InputProperty =
        RegisterPixelShaderSamplerProperty(nameof(Input), typeof(GlassEffect), 0, SamplingMode.Bilinear);

    static readonly DependencyProperty RampProperty =
        RegisterPixelShaderSamplerProperty(nameof(Ramp), typeof(GlassEffect), 1, SamplingMode.Bilinear);

    static readonly DependencyProperty[] Constants = Array.ConvertAll(
        [nameof(Units), nameof(Bar), nameof(Player), nameof(Panel), nameof(Radii), nameof(Shape), nameof(NeckA), nameof(NeckB), nameof(Tips), nameof(Optics), nameof(Rims)],
        Register);

    static int registered;

    static DependencyProperty Register(string name) => DependencyProperty.Register(name, typeof(Point4D), typeof(GlassEffect),
        new UIPropertyMetadata(new Point4D(), PixelShaderConstantCallback(registered++)));

    private protected GlassEffect(PixelShader shader)
    {
        PixelShader = shader ?? throw new ArgumentNullException(nameof(shader));
        Ramp = GlassRamp.None; // Left alone, the second sampler would read the scene as if it were the tint.
        UpdateShaderValue(InputProperty);
        UpdateShaderValue(RampProperty);
        foreach (var constant in Constants)
            UpdateShaderValue(constant);
    }

    public Brush Input
    {
        get => (Brush)GetValue(InputProperty);
        set => SetValue(InputProperty, value);
    }

    /// <summary>Tint of each island as a vertical gradient; see <see cref="GlassRamp"/>.</summary>
    public Brush Ramp
    {
        get => (Brush)GetValue(RampProperty);
        set => SetValue(RampProperty, value);
    }

    private protected void Set(int constant, double x, double y, double z, double w) => SetValue(Constants[constant], new Point4D(x, y, z, w));

    private protected void Set(int constant, Point4D value) => SetValue(Constants[constant], value);
}
