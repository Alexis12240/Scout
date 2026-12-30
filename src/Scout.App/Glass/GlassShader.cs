using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace Scout.Glass;

/// <summary>
/// The glass of Scout, written once. <see cref="Rest"/> draws one still island and <see cref="Joined"/> the three of the
/// launcher while they part or merge; they only differ in how they find the outline. Bytecode is embedded, one file for each.
/// </summary>
internal sealed class GlassShader
{
    const uint OptimizationLevel3 = 1u << 15;

    internal static readonly GlassShader Rest = new(Source, "rest", "Scout.Glass.LiquidGlass.ps");
    internal static readonly GlassShader Joined = new(Source, "joined", "Scout.Glass.LiquidFusion.ps");

    // Precompiled into Glass/LiquidGlass.ps (entry `rest`) and Glass/LiquidFusion.ps (entry `joined`): ps_3_0, level 3.
    internal const string Source = """
// WPF ps_3_0. Output is premultiplied. Works in DIPs; units.z is device pixels per DIP.
sampler2D scene : register(s0);     // the desktop already blurred (BackdropCopy)
sampler2D ramp : register(s1);      // premultiplied tint, one column per island, top to bottom
float4 units : register(c0);        // host width, host height, device px per DIP, results present; at rest, whether nothing else clips the island
float4 bar : register(c1);          // centre x, centre y, half width, half height. At rest, the only island
float4 player : register(c2);
float4 panel : register(c3);
float4 radii : register(c4);        // bar, player, panel, edge light
float4 shape : register(c5);        // k player, k panel, lens strength, dispersion
float4 neckA : register(c6);        // centre y, half gap, waist half width, lip half width
float4 neckB : register(c7);
float4 tips : register(c8);         // centre x A, retraction A, centre x B, retraction B
float4 optics : register(c9);       // blur still to add in the bar, in the rest, shadow alpha, optical height limit
float4 rims : register(c10);        // light on the upper edge of the bar, of the rest; how much of all its light is lit in the bar, in the rest
float4 sides : register(c11);       // how much the tint opens at the ends of the bar, the player, the panel
float4 touch : register(c12);       // light under the pointer: x, y, reach
float4 touched : register(c13);     // how much of it reaches the bar, the player, the panel
float4 drop : register(c14);        // joined to what hangs from them: share of the whole drop, reach from the middle; of the bar, of the player

// Offsets in sigmas. The scene is already blurred, so few samples are enough and they leave no grain.
static const float2 ring[8] = {
    float2(1.433, 0.443), float2(0.700, 1.327), float2(-0.443, 1.433), float2(-1.327, 0.700),
    float2(-1.433, -0.443), float2(-0.700, -1.327), float2(0.443, -1.433), float2(1.327, -0.700) };

float line_(float d, float depth, float width) {
    float x = (d + depth) / width;
    return exp(-x * x);
}

// The tint follows the outline instead of being a flat band: it thins out towards both ends, below the title line.
float3 kept(float3 toSide, float3 v, float3 opening) {
    return 1.0 - opening * exp(-max(toSide, 0.0) / 30.0) * smoothstep(0.12, 0.35, v);
}

// The glass itself. d is the distance to the outline, negative inside, and n points out of it.
float4 glass(float2 uv, float d, float2 n, float tall, float blur, float4 tint, float top, float lighting, float power) {
    float2 pixel = 1.0 / units.xy;

    // Bends more and more towards the edge, as measured on Apple's glass: 0.495 of the optical height at the rim.
    float t = saturate(1.0 + d / (0.305 * tall));
    float2 at = uv - n * (0.495 * tall * shape.z * pow(t, 3.4)) * pixel;

    // Colour separates only near two opposite corners.
    float spot = dot(n, float2(0.8, 0.6)); spot *= spot; spot *= spot * spot;
    float2 split = n * (1.1 * shape.w * t * t * (0.25 + 0.75 * spot)) * pixel;
    float4 base = tex2D(scene, at);
    float3 rgb = float3(tex2D(scene, at + split).r, base.g, tex2D(scene, at - split).b);
    float2 spread = pixel * blur;
    for (int i = 0; i < 8; i++)
        rgb += tex2D(scene, at + ring[i] * spread).rgb;
    float4 c = float4(saturate(rgb / 9.0), base.a) * (1.0 - tint.a) + tint;

    // The light under the pointer is born inside the glass and also lights the edge near it.
    float2 m = uv * units.xy - touch.xy;
    float reach = power * exp(-dot(m, m) / max(2.0 * touch.z * touch.z, 0.001));
    c = lerp(c, 1.0, saturate(reach));

    // The edge, the same as GlassRim: a dark line on the sides, light along the bottom, a faint line on top.
    float down = saturate(n.y), up = saturate(-n.y);
    c.rgb *= 1.0 - 0.8 * radii.w * line_(d, 0.35, 0.45) * saturate(1.0 - 1.6 * up) * (1.0 - n.y * n.y);
    float lit = 0.62 * line_(d, 0.7, 0.45) * pow(down, 1.4) + top * line_(d, 0.6, 0.4) * up * up
        + 0.16 * line_(d, 1.3, 0.5) * (1.0 - abs(n.y));
    c = lerp(c, 1.0, saturate(lit * lighting * (1.0 + 4.0 * reach)) * radii.w);

    // Half a level of noise, so the gradient of the tint shows no bands.
    c.rgb += (frac(sin(dot(uv * units.xy * units.z, float2(12.9898, 78.233))) * 43758.5453) - 0.5) / 255.0;
    return saturate(c);
}

// One still island: the same rounded rectangle that clips it gives the distance and the normal.
float4 rest(float2 uv : TEXCOORD0) : COLOR0 {
    float2 p = uv * units.xy - bar.xy;
    float down = saturate(0.5 * p.y / bar.w + 0.5);
    float2 q = abs(p) - bar.zw + radii.x;
    float2 o = max(q, 0.0);
    float away = length(o);
    float d = away + min(max(q.x, q.y), 0.0) - radii.x;
    float2 flat_ = q.x > q.y ? float2(1.0, 0.0) : float2(0.0, 1.0);
    float2 n = (min(q.x, q.y) > 0.0 ? o / max(away, 0.001) : flat_) * (p < 0.0 ? -1.0 : 1.0);
    float4 tint = tex2D(ramp, float2(0.5, down)) * kept(bar.z - abs(p.x), down, sides.x).x;
    float3 c = glass(uv, d, n, min(2.0 * bar.w, optics.w), optics.x, tint, rims.x, rims.z, touched.x).rgb;
    // The clip of the island already smooths the outline; smoothing it twice would thin the edge.
    float coverage = saturate(1.5 - units.w - d * units.z);
    return float4(c * coverage, coverage);
}

float box(float2 p, float4 b, float r) {
    float2 q = abs(p - b.xy) - b.zw + r;
    return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r;
}
float join(float a, float b, float k) {
    float h = max(k - abs(a - b), 0.0) / max(k, 0.001);
    return min(a, b) - h * h * h * k * 0.1666667;
}
// Liquid column: narrowest in the middle, flaring into both islands. After it breaks, both tips retract;
// until then nothing cuts it in the middle, where the light of an edge would cross it.
float neck(float2 p, float x, float retract, float4 n) {
    float along = abs(p.y - n.x);
    float u = along / n.y;
    float open = saturate((u - retract) / max(1.0 - retract, 0.02));
    float reach = n.w - n.z;
    float half_ = n.z + reach * open * open * open;
    float slope = min(3.0 * reach * open * open / n.y, 2.0); // steeper would flatten the field far from the liquid
    float side = (abs(p.x - x) - half_) / sqrt(1.0 + slope * slope);
    return max(side, max(along - n.y - 30.0, lerp(-30.0, (retract - u) * n.y, saturate(retract * 8.0))));
}
// One signed distance field for every island: bar, player and results panel, plus the liquid necks between them.
float field(float2 p) {
    float d = join(join(box(p, bar, radii.x), box(p, player, radii.y), shape.x), box(p, panel, radii.z), shape.y);
    d = join(d, neck(p, tips.x, tips.y, neckA), 10.0 - 8.5 * tips.y);
    return join(d, neck(p, tips.z, tips.w, neckB), 10.0 - 8.5 * tips.w);
}

float4 joined(float2 uv : TEXCOORD0) : COLOR0 {
    float2 p = uv * units.xy;
    float d = field(p);
    float2 g = float2(field(p + float2(0.5, 0.0)) - field(p - float2(0.5, 0.0)),
                      field(p + float2(0.0, 0.5)) - field(p - float2(0.0, 0.5)));
    float2 n = g / max(length(g), 0.05);

    // Which island this point belongs to; the liquid between two islands passes from one to the other.
    float3 own = float3(box(p, bar, radii.x), box(p, player, radii.y), box(p, panel, radii.z));
    float outBar = smoothstep(0.0, 7.0, own.x);
    float outPlayer = smoothstep(0.0, 7.0, own.y) * units.w;
    float3 w = exp(-max(own, 0.0) * 0.15);
    float tall = dot(w, min(2.0 * float3(bar.w, player.w, panel.w), optics.w)) / max(dot(w, 1.0), 0.0001);

    float3 v = saturate((p.y - float3(bar.y, player.y, panel.y)) / (2.0 * float3(bar.w, player.w, panel.w)) + 0.5);
    // Over the liquid that joins them the tint runs through the whole drop, so it does not open above the neck to close in it.
    float2 over = smoothstep(-110.0, 30.0, drop.yw - abs(p.x - float2(bar.x, player.x)));
    v.xy *= lerp(1.0, drop.xz, over * over);
    float3 keep = kept(float3(bar.z, player.z, panel.z) - abs(p.x - float3(bar.x, player.x, panel.x)), v, sides.xyz);
    // What hangs from the bar first: a player that is not there would leave a light seam between the other two.
    float4 tint = lerp(tex2D(ramp, float2(0.5, v.y)) * keep.y, tex2D(ramp, float2(0.8333333, v.z)) * keep.z, outPlayer);
    tint = lerp(tex2D(ramp, float2(0.1666667, v.x)) * keep.x, tint, outBar);

    float power = lerp(touched.x, lerp(touched.y, touched.z, outPlayer), outBar);
    float4 c = glass(uv, d, n, max(tall, 1.0), lerp(optics.x, optics.y, outBar), tint, lerp(rims.x, rims.y, outBar), lerp(rims.z, rims.w, outBar), power);
    float coverage = saturate(0.5 - d * units.z);
    float fall = saturate(1.0 - field(p - float2(0.0, 2.0)) * 0.125);
    float shadow = optics.z * fall * fall * (1.0 - coverage);
    return c * coverage + float4(0.0, 0.0, 0.0, shadow);
}
""";

    readonly object gate = new();
    PixelShader? shared;
    bool attempted;
    string? failure;

    readonly string text, profile;

    internal GlassShader(string text, string entry, string resource, string profile = "ps_3_0")
    {
        this.profile = profile;
        this.text = text;
        Entry = entry;
        Resource = resource;
    }

    /// <summary>Function of its text where this program starts.</summary>
    internal string Entry { get; }

    /// <summary>Manifest resource with its bytecode.</summary>
    internal string Resource { get; }

    /// <summary>True when WPF reports Hardware Tier 2 and Pixel Shader 3.0 support.</summary>
    internal static bool IsHardwareSupported
    {
        get
        {
            try
            {
                return RenderCapability.Tier >= 0x20000 && RenderCapability.IsPixelShaderVersionSupported(3, 0);
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>The frozen shader, loaded once: from the embedded bytecode or, only if it is missing, compiled here.
    /// Never throws; returns <see langword="null"/> when this machine cannot run it.</summary>
    internal PixelShader? TryGet(out string? error)
    {
        lock (gate)
        {
            if (!attempted)
            {
                attempted = true;
                shared = TryLoad();
            }
            error = failure;
            return shared;
        }
    }

    PixelShader? TryLoad()
    {
        if (!IsHardwareSupported)
        {
            failure = "WPF Hardware Tier 2 / Pixel Shader 3.0 is not supported.";
            return null;
        }
        try
        {
            using Stream? embedded = typeof(GlassShader).Assembly.GetManifestResourceStream(Resource);
            using Stream bytecode = embedded is { Length: > 0 } ? embedded : new MemoryStream(Compile(D3DCompile), writable: false);
            var shader = new PixelShader();
            shader.SetStreamSource(bytecode);
            shader.Freeze();
            return shader;
        }
        catch (Exception ex)
        {
            failure = ex.Message;
            return null;
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)]
    internal delegate int Compiler(byte[] data, UIntPtr count, string file, IntPtr defines, IntPtr include, string entry,
        string profile, uint flags, uint flags2, out IntPtr code, out IntPtr errors);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("d3dcompiler_47.dll", ExactSpelling = true, CharSet = CharSet.Ansi)]
    static extern int D3DCompile(byte[] data, UIntPtr count, string file, IntPtr defines, IntPtr include, string entry,
        string profile, uint flags, uint flags2, out IntPtr code, out IntPtr errors);

    /// <summary>Compiles the text of this program. Throws with the compiler's message when it fails.</summary>
    internal byte[] Compile(Compiler compiler)
    {
        byte[] source = Encoding.UTF8.GetBytes(text);
        IntPtr code = IntPtr.Zero, errors = IntPtr.Zero;
        try
        {
            int result = compiler(source, (UIntPtr)(uint)source.Length, "Glass.hlsl", IntPtr.Zero, IntPtr.Zero, Entry, profile,
                OptimizationLevel3, 0, out code, out errors);
            if (result < 0 || code == IntPtr.Zero)
                throw new InvalidOperationException(errors == IntPtr.Zero
                    ? $"D3DCompile failed (HRESULT 0x{result:X8})."
                    : Encoding.UTF8.GetString(ReadBlob(errors)).Trim());
            return ReadBlob(code);
        }
        finally
        {
            if (code != IntPtr.Zero)
                Marshal.Release(code);
            if (errors != IntPtr.Zero)
                Marshal.Release(errors);
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate IntPtr BlobGetBufferPointer(IntPtr self);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate UIntPtr BlobGetBufferSize(IntPtr self);

    static byte[] ReadBlob(IntPtr blob)
    {
        IntPtr table = Marshal.ReadIntPtr(blob);
        var pointer = Marshal.GetDelegateForFunctionPointer<BlobGetBufferPointer>(Marshal.ReadIntPtr(table, 3 * IntPtr.Size));
        var size = Marshal.GetDelegateForFunctionPointer<BlobGetBufferSize>(Marshal.ReadIntPtr(table, 4 * IntPtr.Size));
        var bytes = new byte[checked((int)size(blob).ToUInt64())];
        if (bytes.Length > 0)
            Marshal.Copy(pointer(blob), bytes, 0, bytes.Length);
        return bytes;
    }
}
