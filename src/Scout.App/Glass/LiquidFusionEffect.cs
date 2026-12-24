using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Media3D;

namespace Scout.Glass;

/// <summary>
/// WPF <see cref="ShaderEffect"/> (<c>ps_3_0</c>) that draws the bar, the player and the results panel as one body of
/// glass while they separate or merge: one outline, refracted, tinted and lit as a whole. See <see cref="LiquidIslandMotion"/>
/// for the choreography. Bytecode is embedded as <c>Scout.Glass.LiquidFusion.ps</c>.
/// </summary>
public sealed class LiquidFusionEffect : ShaderEffect
{
    const int RequiredRenderTier = 0x20000;
    const uint D3dCompileOptimizationLevel3 = 1u << 15;

    /// <summary>Manifest resource name for the precompiled <c>ps_3_0</c> bridge shader bytecode.</summary>
    public const string PrecompiledResourceName = "Scout.Glass.LiquidFusion.ps";

    // Precompiled into Glass/LiquidFusion.ps with D3DCOMPILE_OPTIMIZATION_LEVEL3.
    internal const string HlslSource = """
// WPF ps_3_0. Output is premultiplied. Works in DIPs; units.z is device pixels per DIP.
// One signed distance field for every island: bar, player and results panel, plus the liquid necks between them.
sampler2D scene : register(s0);
sampler2D ramp : register(s1);      // premultiplied tint + polish, one column per island, top to bottom
float4 units : register(c0);        // host width, host height, device px per DIP, results present
float4 bar : register(c1);          // centre x, centre y, half width, half height
float4 player : register(c2);
float4 panel : register(c3);
float4 radii : register(c4);        // bar, player, panel, rim opacity
float4 shape : register(c5);        // k player, k panel, power, dispersion
float4 neckA : register(c6);        // centre y, half gap, waist half width, lip half width
float4 neckB : register(c7);
float4 tips : register(c8);         // centre x A, retraction A, centre x B, retraction B
float4 light : register(c9);        // cursor x, relief, shadow alpha, 0

float box(float2 p, float4 b, float r) {
    float2 q = abs(p - b.xy) - b.zw + r;
    return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r;
}
float join(float a, float b, float k) {
    float h = max(k - abs(a - b), 0.0) / max(k, 0.001);
    return min(a, b) - h * h * h * k * 0.1666667;
}
// Liquid column: narrowest in the middle, flaring into both islands. After it breaks, both tips retract.
float neck(float2 p, float x, float retract, float4 n) {
    float along = abs(p.y - n.x);
    float u = along / n.y;
    float open = saturate((u - retract) / max(1.0 - retract, 0.02));
    float reach = n.w - n.z;
    float half_ = n.z + reach * open * open * open;
    float slope = min(3.0 * reach * open * open / n.y, 2.0); // steeper would flatten the field far from the liquid
    float side = (abs(p.x - x) - half_) / sqrt(1.0 + slope * slope);
    return max(side, max(along - n.y - 30.0, (retract - u) * n.y));
}
float field(float2 p) {
    float d = join(join(box(p, bar, radii.x), box(p, player, radii.y), shape.x), box(p, panel, radii.z), shape.y);
    d = join(d, neck(p, tips.x, tips.y, neckA), 10.0 - 8.5 * tips.y);
    return join(d, neck(p, tips.z, tips.w, neckB), 10.0 - 8.5 * tips.w);
}
// How much liquid covers what used to be the edges between two islands: the neck while they are apart, the lower
// island itself once they overlap. Only depends on x, so the polish of an edge fades without creases.
float covered(float x, float cx, float retract, float4 n, float4 low, float edge) {
    float column = saturate((n.z + 34.0 - abs(x - cx)) / 64.0) * (1.0 - retract) * step(0.01, n.w);
    float body = saturate((low.z - abs(x - low.x)) / 64.0) * saturate((edge - low.y + low.w) / 10.0);
    float c = max(column, body);
    return c * c * (3.0 - 2.0 * c);
}
float4 main(float2 uv : TEXCOORD0) : COLOR0 {
    float2 p = uv * units.xy;
    float2 pixel = 1.0 / units.xy;
    float d = field(p);
    float2 g = float2(field(p + float2(0.5, 0.0)) - field(p - float2(0.5, 0.0)),
                      field(p + float2(0.0, 0.5)) - field(p - float2(0.0, 0.5)));
    float2 n = g / max(length(g), 0.05);

    // Same bevel, Snell refraction, dispersion and haze as LiquidGlass, driven by the joined outline.
    float t = saturate(1.0 + d / 22.0);
    float k = t * t * t * (10.0 + t * (-15.0 + 6.0 * t));
    float3 normal = normalize(float3(n * k * 0.84 * shape.z, 1.0));
    float cosI = normal.z;
    float cosT = sqrt(1.0 - 0.4444444 * (1.0 - cosI * cosI));
    float bend = 0.6666667 * cosI - cosT;
    float2 at = uv + bend * normal.xy / max(0.6666667 - bend * normal.z, 0.05) * 21.0 * pixel;
    float2 split = n * min(1.1, k * shape.w * shape.z * 1.15) * pixel / units.z;
    float4 base = tex2D(scene, at);
    float3 rgb = float3(tex2D(scene, at + split).r, base.g, tex2D(scene, at - split).b);
    float frost = (1.0 - shape.z) * (1.0 - shape.z); frost *= frost;
    float2 b = pixel * (1.35 + 3.25 * frost) / units.z;
    float3 haze = (tex2D(scene, at + b).rgb + tex2D(scene, at - b).rgb
        + tex2D(scene, at + float2(b.x, -b.y)).rgb + tex2D(scene, at + float2(-b.x, b.y)).rgb) * 0.25;
    rgb = lerp(rgb, haze, 0.14 + 0.52 * frost);
    rgb *= 1.0 - saturate(dot(rgb, float3(0.25, 0.5, 0.25)) - 0.58) * 0.62;
    float2 lamp = normalize(float2((light.x - 0.5) * 1.6, -0.82));
    float glint = abs(dot(n, lamp)); glint *= glint; glint *= glint * glint;
    float graze = 1.0 - cosI; graze *= graze * graze * graze * graze;
    rgb += ((0.04 + 0.96 * graze) * 0.28 + glint * 0.14) * k * light.y * base.a;

    // Tint of each island; liquid outside an island takes the colour of the one it flows into.
    float3 own = float3(box(p, bar, radii.x), box(p, player, radii.y), box(p, panel, radii.z));
    float outBar = smoothstep(0.0, 7.0, own.x);
    float outPlayer = smoothstep(0.0, 7.0, own.y) * units.w;
    float3 v = saturate((p.y - float3(bar.y, player.y, panel.y)) / (2.0 * float3(bar.w, player.w, panel.w)) + 0.5);
    // Where liquid covers what used to be an edge, that edge is gone: use the colour of the body.
    float3 upper = min(v - 0.5, 0.0), lower = max(v - 0.5, 0.0);
    float barEdge = bar.y + bar.w, playerEdge = player.y + player.w;
    float hangs = saturate((barEdge + 20.0 - neckB.x) * 0.125); // the panel hangs from the bar, not from the player
    float a = covered(p.x, tips.x, tips.y, neckA, player, barEdge);
    float b2 = covered(p.x, tips.z, tips.w, neckB, panel, lerp(playerEdge, barEdge, hangs));
    lower.x *= (1.0 - a) * (1.0 - b2 * hangs);
    upper.y *= 1.0 - a;
    lower.y *= 1.0 - b2 * (1.0 - hangs);
    upper.z *= 1.0 - b2;
    v = 0.5 + upper + lower;
    float4 tint = lerp(tex2D(ramp, float2(0.1666667, v.x)), tex2D(ramp, float2(0.5, v.y)), outBar);
    tint = lerp(tint, tex2D(ramp, float2(0.8333333, v.z)), outBar * outPlayer);
    float4 glass = float4(saturate(rgb), base.a) * (1.0 - tint.a) + tint;

    float shine = dot(n, float2(-0.55, 0.83));
    float rim = exp(min(d, 0.0) * 1.65) * (0.45 + 0.55 * abs(shine)) * 0.34 * radii.w;
    glass = lerp(glass, 1.0, rim);

    float coverage = saturate(0.5 - d * units.z);
    float fall = saturate(1.0 - field(p - float2(0.0, 2.0)) * 0.125);
    float shadow = light.z * fall * fall * (1.0 - coverage);
    return glass * coverage + float4(0.0, 0.0, 0.0, shadow);
}
""";

    static readonly object ShaderGate = new();
    static PixelShader? sharedShader;
    static bool shaderAttempted;
    static bool loadedFromPrecompiled;
    static string? lastCompileError;

    /// <summary>True when the cached shared shader was loaded directly from precompiled <c>LiquidFusion.ps</c>.</summary>
    public static bool IsPrecompiledShaderLoaded => loadedFromPrecompiled;

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("d3dcompiler_47.dll", ExactSpelling = true, CharSet = CharSet.Ansi)]
    static extern int D3DCompile(
        byte[] data,
        UIntPtr count,
        string file,
        IntPtr defines,
        IntPtr include,
        string entry,
        string profile,
        uint flags,
        uint flags2,
        out IntPtr code,
        out IntPtr errors);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate IntPtr BlobGetBufferPointer(IntPtr self);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate UIntPtr BlobGetBufferSize(IntPtr self);

    /// <summary>True when WPF reports Hardware Tier 2 and Pixel Shader 3.0 support.</summary>
    public static bool IsHardwareSupported
    {
        get
        {
            try
            {
                return RenderCapability.Tier >= RequiredRenderTier
                    && RenderCapability.IsPixelShaderVersionSupported(3, 0);
            }
            catch
            {
                return false;
            }
        }
    }

    public static readonly DependencyProperty InputProperty =
        RegisterPixelShaderSamplerProperty(nameof(Input), typeof(LiquidFusionEffect), 0, SamplingMode.Bilinear);

    public static readonly DependencyProperty RampProperty =
        RegisterPixelShaderSamplerProperty(nameof(Ramp), typeof(LiquidFusionEffect), 1, SamplingMode.Bilinear);

    static readonly DependencyProperty[] Constants =
    [
        RegisterPoint4D("Units", 0),
        RegisterPoint4D("Bar", 1),
        RegisterPoint4D("Player", 2),
        RegisterPoint4D("Panel", 3),
        RegisterPoint4D("Radii", 4),
        RegisterPoint4D("Shape", 5),
        RegisterPoint4D("NeckA", 6),
        RegisterPoint4D("NeckB", 7),
        RegisterPoint4D("Tips", 8),
        RegisterPoint4D("Light", 9),
    ];

    public Brush Input
    {
        get => (Brush)GetValue(InputProperty);
        set => SetValue(InputProperty, value);
    }

    /// <summary>Tint and polish of the bar, the player and the results panel as three vertical gradients.</summary>
    public Brush Ramp
    {
        get => (Brush)GetValue(RampProperty);
        set => SetValue(RampProperty, value);
    }

    public LiquidFusionEffect(PixelShader shader)
    {
        PixelShader = shader ?? throw new ArgumentNullException(nameof(shader));
        UpdateShaderValue(InputProperty);
        UpdateShaderValue(RampProperty);
        foreach (var constant in Constants)
            UpdateShaderValue(constant);
    }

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
        double power, double dispersion, double lightX, double relief, double rimOpacity)
    {
        SetValue(Constants[0], new Point4D(Math.Max(1.0, host.Width), Math.Max(1.0, host.Height), pixelsPerDip, panel.Visible ? 1.0 : 0.0));
        SetValue(Constants[1], ToBox(bar, offset));
        SetValue(Constants[2], ToBox(player, offset));
        SetValue(Constants[3], ToBox(panel, offset));
        SetValue(Constants[4], new Point4D(Corner(bar), Corner(player), Corner(panel), rimOpacity));
        SetValue(Constants[5], new Point4D(player.Visible ? player.Cohesion : 0.0, panel.Visible ? panel.Cohesion : 0.0, power, dispersion));
        SetValue(Constants[6], ToNeck(player, offset));
        SetValue(Constants[7], ToNeck(panel, offset));
        SetValue(Constants[8], new Point4D(player.Box.X + player.Box.Width * 0.5 + offset.X, player.Neck.Retract,
            panel.Box.X + panel.Box.Width * 0.5 + offset.X, panel.Neck.Retract));
        SetValue(Constants[9], new Point4D(lightX, relief, 0.156, 0.0));
    }

    /// <summary>
    /// Attempts to create a <see cref="LiquidFusionEffect"/> using the shared compiled PS 3.0 shader.
    /// Returns <see langword="null"/> when GPU shader execution is unsupported or compilation fails.
    /// </summary>
    public static LiquidFusionEffect? TryCreate(out string? error)
    {
        var shader = TryGetSharedShader(out error);
        return shader is null ? null : new LiquidFusionEffect(shader);
    }

    /// <summary>
    /// Returns a cached, frozen <see cref="PixelShader"/> loaded from the embedded precompiled
    /// <c>Scout.Glass.LiquidFusion.ps</c> bytecode, falling back to <see cref="TryCompileShader"/>
    /// only if the embedded resource is absent.
    /// </summary>
    public static PixelShader? TryGetSharedShader(out string? error)
    {
        lock (ShaderGate)
        {
            if (shaderAttempted)
            {
                error = lastCompileError;
                return sharedShader;
            }
            shaderAttempted = true;
            sharedShader = TryLoadPrecompiledShader(out string? loadError);
            if (sharedShader is not null)
            {
                loadedFromPrecompiled = true;
                lastCompileError = null;
                error = null;
                return sharedShader;
            }

            loadedFromPrecompiled = false;
            sharedShader = TryCompileShader(out lastCompileError);
            if (sharedShader is null && string.IsNullOrEmpty(lastCompileError))
            {
                lastCompileError = loadError;
            }
            error = lastCompileError;
            return sharedShader;
        }
    }

    /// <summary>
    /// Loads the precompiled <c>ps_3_0</c> bytecode from the embedded <c>LiquidFusion.ps</c> resource
    /// into a frozen WPF <see cref="PixelShader"/> without invoking <c>d3dcompiler_47.dll</c>.
    /// </summary>
    public static PixelShader? TryLoadPrecompiledShader(out string? error)
    {
        error = null;
        if (!IsHardwareSupported)
        {
            error = "WPF Hardware Tier 2 / Pixel Shader 3.0 is not supported.";
            return null;
        }

        try
        {
            using Stream? stream = typeof(LiquidFusionEffect).Assembly.GetManifestResourceStream(PrecompiledResourceName);
            if (stream is null || stream.Length == 0)
            {
                error = $"Embedded shader resource '{PrecompiledResourceName}' was not found.";
                return null;
            }

            var shader = new PixelShader();
            shader.SetStreamSource(stream);
            shader.Freeze();
            return shader;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return null;
        }
    }

    /// <summary>
    /// Compiles the embedded <c>LiquidFusion.hlsl</c> (<c>ps_3_0</c>) into a frozen WPF <see cref="PixelShader"/>.
    /// Never throws; returns <see langword="null"/> and populates <paramref name="error"/> on failure.
    /// </summary>
    public static PixelShader? TryCompileShader(out string? error)
    {
        error = null;
        if (!IsHardwareSupported)
        {
            error = "WPF Hardware Tier 2 / Pixel Shader 3.0 is not supported.";
            return null;
        }

        IntPtr code = IntPtr.Zero;
        IntPtr errors = IntPtr.Zero;
        try
        {
            byte[] src = Encoding.UTF8.GetBytes(HlslSource);
            int hr = D3DCompile(
                src,
                (UIntPtr)(uint)src.Length,
                "LiquidFusion.hlsl",
                IntPtr.Zero,
                IntPtr.Zero,
                "main",
                "ps_3_0",
                D3dCompileOptimizationLevel3,
                0,
                out code,
                out errors);

            if (hr < 0 || code == IntPtr.Zero)
            {
                error = errors == IntPtr.Zero
                    ? $"D3DCompile failed (HRESULT 0x{hr:X8})."
                    : Encoding.UTF8.GetString(ReadBlob(errors)).Trim();
                return null;
            }

            byte[] bytecode = ReadBlob(code);
            var shader = new PixelShader();
            using (var stream = new MemoryStream(bytecode, writable: false))
            {
                shader.SetStreamSource(stream);
            }
            shader.Freeze();
            return shader;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or NotSupportedException or COMException or InvalidOperationException)
        {
            error = ex.Message;
            return null;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return null;
        }
        finally
        {
            if (code != IntPtr.Zero)
            {
                Marshal.Release(code);
            }
            if (errors != IntPtr.Zero)
            {
                Marshal.Release(errors);
            }
        }
    }

    static DependencyProperty RegisterPoint4D(string name, int register)
    {
        return DependencyProperty.Register(
            name,
            typeof(Point4D),
            typeof(LiquidFusionEffect),
            new UIPropertyMetadata(new Point4D(), PixelShaderConstantCallback(register)));
    }

    static byte[] ReadBlob(IntPtr blob)
    {
        IntPtr vtable = Marshal.ReadIntPtr(blob);
        var getPtr = Marshal.GetDelegateForFunctionPointer<BlobGetBufferPointer>(
            Marshal.ReadIntPtr(vtable, 3 * IntPtr.Size));
        var getSize = Marshal.GetDelegateForFunctionPointer<BlobGetBufferSize>(
            Marshal.ReadIntPtr(vtable, 4 * IntPtr.Size));
        int length = checked((int)getSize(blob).ToUInt64());
        var bytes = new byte[length];
        if (length > 0)
        {
            Marshal.Copy(getPtr(blob), bytes, 0, length);
        }
        return bytes;
    }
}
