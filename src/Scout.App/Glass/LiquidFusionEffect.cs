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
sampler2D ramp : register(s1);      // premultiplied tint, one column per island, top to bottom
float4 units : register(c0);        // host width, host height, device px per DIP, results present
float4 bar : register(c1);          // centre x, centre y, half width, half height
float4 player : register(c2);
float4 panel : register(c3);
float4 radii : register(c4);        // bar, player, panel, edge light
float4 shape : register(c5);        // k player, k panel, lens strength, dispersion
float4 neckA : register(c6);        // centre y, half gap, waist half width, lip half width
float4 neckB : register(c7);
float4 tips : register(c8);         // centre x A, retraction A, centre x B, retraction B
float4 optics : register(c9);       // blur sigma of the bar, blur sigma of the rest, shadow alpha, optical height limit

// Offsets in sigmas.
static const float2 disc[32] = {
    float2(0.135, 0.113), float2(-0.307, 0.013), float2(0.284, -0.282), float2(-0.022, 0.477),
    float2(-0.350, -0.419), float2(0.604, 0.081), float2(-0.548, 0.382), float2(0.159, -0.707),
    float2(0.387, 0.676), float2(-0.792, -0.253), float2(0.802, -0.371), float2(-0.361, 0.862),
    float2(-0.334, -0.927), float2(0.918, 0.482), float2(-1.051, 0.277), float2(0.616, -0.958),
    float2(0.202, 1.174), float2(-0.984, -0.761), float2(1.294, -0.108), float2(-0.919, 0.994),
    float2(0.006, -1.412), float2(0.990, 1.090), float2(-1.529, -0.141), float2(1.277, -0.970),
    float2(-0.299, 1.648), float2(-0.934, -1.484), float2(1.774, 0.486), float2(-1.722, 0.884),
    float2(0.711, -1.921), float2(0.824, 2.023), float2(-2.136, -1.012), float2(2.526, -0.780) };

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
float line_(float d, float depth, float width) {
    float x = (d + depth) / width;
    return exp(-x * x);
}
float4 main(float2 uv : TEXCOORD0) : COLOR0 {
    float2 p = uv * units.xy;
    float2 pixel = 1.0 / units.xy;
    float d = field(p);
    float2 g = float2(field(p + float2(0.5, 0.0)) - field(p - float2(0.5, 0.0)),
                      field(p + float2(0.0, 0.5)) - field(p - float2(0.0, 0.5)));
    float2 n = g / max(length(g), 0.05);

    // Which island this point belongs to; the liquid between two islands passes from one to the other.
    float3 own = float3(box(p, bar, radii.x), box(p, player, radii.y), box(p, panel, radii.z));
    float outBar = smoothstep(0.0, 7.0, own.x);
    float outPlayer = smoothstep(0.0, 7.0, own.y) * units.w;

    // Same lens, dispersion and blur as LiquidGlass, driven by the joined outline.
    float3 w = exp(-max(own, 0.0) * 0.15);
    float tall = dot(w, min(2.0 * float3(bar.w, player.w, panel.w), optics.w)) / max(dot(w, 1.0), 0.0001);
    tall = max(tall, 1.0);
    float t = saturate(1.0 + d / (0.305 * tall));
    float2 at = uv - n * (0.495 * tall * shape.z * pow(t, 3.4)) * pixel;
    float spot = dot(n, float2(0.8, 0.6)); spot *= spot; spot *= spot * spot;
    float2 split = n * (1.1 * shape.w * t * t * (0.25 + 0.75 * spot)) * pixel;
    float4 base = tex2D(scene, at);
    float3 rgb = float3(tex2D(scene, at + split).r, base.g, tex2D(scene, at - split).b);
    float2 spread = pixel * lerp(optics.x, optics.y, outBar);
    for (int i = 0; i < 32; i++)
        rgb += tex2D(scene, at + disc[i] * spread).rgb;
    rgb /= 33.0;

    float3 v = saturate((p.y - float3(bar.y, player.y, panel.y)) / (2.0 * float3(bar.w, player.w, panel.w)) + 0.5);
    float4 tint = lerp(tex2D(ramp, float2(0.1666667, v.x)), tex2D(ramp, float2(0.5, v.y)), outBar);
    tint = lerp(tint, tex2D(ramp, float2(0.8333333, v.z)), outBar * outPlayer);
    float4 glass = float4(saturate(rgb), base.a) * (1.0 - tint.a) + tint;

    // The edge light of GlassRim: a dark line on the sides, light along the bottom, a faint line on top of the lists.
    float down = saturate(n.y), up = saturate(-n.y), side = 1.0 - abs(n.y);
    glass.rgb *= 1.0 - 0.8 * radii.w * line_(d, 0.35, 0.45) * saturate(1.0 - 1.6 * up) * (1.0 - n.y * n.y);
    float lit = 0.62 * line_(d, 0.7, 0.45) * pow(down, 1.4) + (0.18 + 0.12 * outBar) * line_(d, 0.6, 0.4) * up * up
        + 0.16 * line_(d, 1.3, 0.5) * side;
    glass = lerp(glass, 1.0, saturate(lit) * radii.w);

    float coverage = saturate(0.5 - d * units.z);
    float fall = saturate(1.0 - field(p - float2(0.0, 2.0)) * 0.125);
    float shadow = optics.z * fall * fall * (1.0 - coverage);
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
        RegisterPoint4D("Optics", 9),
    ];

    public Brush Input
    {
        get => (Brush)GetValue(InputProperty);
        set => SetValue(InputProperty, value);
    }

    /// <summary>Tint of the bar, the player and the results panel as three vertical gradients.</summary>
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
        double power, double dispersion, double barBlur, double panelBlur, double rimOpacity)
    {
        double frost = LiquidGlassEffect.FrostBlur(power) / pixelsPerDip;
        SetValue(Constants[0], new Point4D(Math.Max(1.0, host.Width), Math.Max(1.0, host.Height), pixelsPerDip, panel.Visible ? 1.0 : 0.0));
        SetValue(Constants[1], ToBox(bar, offset));
        SetValue(Constants[2], ToBox(player, offset));
        SetValue(Constants[3], ToBox(panel, offset));
        SetValue(Constants[4], new Point4D(Corner(bar), Corner(player), Corner(panel), rimOpacity));
        SetValue(Constants[5], new Point4D(player.Visible ? player.Cohesion : 0.0, panel.Visible ? panel.Cohesion : 0.0, LiquidGlassEffect.LensStrength(power), dispersion));
        SetValue(Constants[6], ToNeck(player, offset));
        SetValue(Constants[7], ToNeck(panel, offset));
        SetValue(Constants[8], new Point4D(player.Box.X + player.Box.Width * 0.5 + offset.X, player.Neck.Retract,
            panel.Box.X + panel.Box.Width * 0.5 + offset.X, panel.Neck.Retract));
        SetValue(Constants[9], new Point4D(barBlur + frost, panelBlur + frost, 0.156, LiquidGlassEffect.OpticalHeightLimit));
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
