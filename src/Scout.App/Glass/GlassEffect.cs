using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Media3D;

namespace Scout.Glass;

/// <summary>Runs one of the two programs of <see cref="GlassShader"/>. What it draws is decided in <see cref="GlassFrame"/>.</summary>
public abstract class GlassEffect : ShaderEffect
{
    static readonly DependencyProperty InputProperty =
        RegisterPixelShaderSamplerProperty(nameof(Input), typeof(GlassEffect), 0, SamplingMode.Bilinear);

    static readonly DependencyProperty RampProperty =
        RegisterPixelShaderSamplerProperty(nameof(Ramp), typeof(GlassEffect), 1, SamplingMode.Bilinear);

    static readonly DependencyProperty[] Constants = RegisterConstants();

    static DependencyProperty[] RegisterConstants()
    {
        var constants = new DependencyProperty[GlassFrame.Registers];
        for (int i = 0; i < constants.Length; i++)
            constants[i] = DependencyProperty.Register("Constant" + i, typeof(Point4D), typeof(GlassEffect),
                new UIPropertyMetadata(new Point4D(), PixelShaderConstantCallback(i)));
        return constants;
    }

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

    private protected void Apply(Point4D[] constants)
    {
        for (int i = 0; i < constants.Length; i++)
            SetValue(Constants[i], constants[i]);
    }
}
