using System.Windows;
using System.Windows.Media.Effects;
using System.Windows.Media.Media3D;

namespace Scout.Glass;

/// <summary>What <see cref="ScrollEdge"/> puts on a list where the machine can: the band goes out of focus as it dissolves, as in
/// Apple's lists. It is ps_2_0 so that a picture of the list, which WPF always draws without the graphics card, has it too.</summary>
internal sealed class ScrollSoftness : ShaderEffect
{
    internal const string Source = """
// WPF ps_2_0. A list that softens and dissolves as it reaches its edge. The input is the list already drawn, premultiplied.
sampler2D list : register(s0);
float4 area : register(c0);         // size of the input and of the part that scrolls, in DIPs
float2 from : register(c1);         // where that part starts
float4 band : register(c2);         // height of the band, strength at the top and at the bottom, blur at the very edge

static const float2 ring[12] = {
    float2( 0.50,  0.00), float2( 0.25,  0.43), float2(-0.25,  0.43), float2(-0.50,  0.00), float2(-0.25, -0.43), float2( 0.25, -0.43),
    float2( 0.87,  0.50), float2( 0.00,  1.00), float2(-0.87,  0.50), float2(-0.87, -0.50), float2( 0.00, -1.00), float2( 0.87, -0.50) };

float4 main(float2 uv : TEXCOORD0) : COLOR0 {
    float2 at = uv * area.xy - from;
    float2 hidden = band.yz * (1.0 - smoothstep(0.0, 1.0, float2(at.y, area.w - at.y) / band.x));
    float veil = max(hidden.x, hidden.y) * step(at.x, area.z);  // the scroll bar keeps its full strength
    float2 reach = band.w * veil / area.xy;
    float4 near = tex2D(list, uv), far = 0.0;
    for (int i = 0; i < 6; i++) near += tex2D(list, uv + ring[i] * reach);
    for (int j = 6; j < 12; j++) far += tex2D(list, uv + ring[j] * reach);
    return (near * 0.1 + far * 0.05) * (1.0 - veil);
}
""";

    internal static readonly GlassShader Program = new(Source, "main", "Scout.Glass.ScrollEdge.ps", "ps_2_0");

    static readonly DependencyProperty InputProperty = RegisterPixelShaderSamplerProperty("Input", typeof(ScrollSoftness), 0, SamplingMode.Bilinear);
    static readonly DependencyProperty AreaProperty = Constant("Area", 0);
    static readonly DependencyProperty FromProperty = Constant("From", 1);
    static readonly DependencyProperty BandProperty = Constant("Band", 2);

    static DependencyProperty Constant(string name, int register) =>
        DependencyProperty.Register(name, typeof(Point4D), typeof(ScrollSoftness), new UIPropertyMetadata(new Point4D(), PixelShaderConstantCallback(register)));

    internal ScrollSoftness(PixelShader shader)
    {
        PixelShader = shader;
        foreach (var property in new[] { InputProperty, AreaProperty, FromProperty, BandProperty })
            UpdateShaderValue(property);
    }

    /// <param name="whole">What carries the effect.</param>
    /// <param name="content">The part of it that scrolls.</param>
    /// <param name="start">How much is hidden at the top, from 0 to 1; <paramref name="end"/>, at the bottom.</param>
    internal void Show(Size whole, Rect content, double band, double start, double end, double blur)
    {
        Set(AreaProperty, new Point4D(whole.Width, whole.Height, content.Width, content.Height));
        Set(FromProperty, new Point4D(content.X, content.Y, 0, 0));
        Set(BandProperty, new Point4D(band, start, end, blur));

        void Set(DependencyProperty property, Point4D value)
        {
            if (!Equals(GetValue(property), value))
                SetValue(property, value);
        }
    }
}
