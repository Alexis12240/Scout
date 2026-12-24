using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace Scout.Glass;

/// <summary>
/// WPF <see cref="ShaderEffect"/> wrapping the upgraded <c>ps_3_0</c> optical glass shader
/// ($C^2$ squircle bevel SDF, Snell refraction, Schlick Fresnel rim, clamped Cauchy dispersion,
/// and 4-tap frost haze). Loads precompiled bytecode from the embedded <c>LiquidGlass.ps</c>
/// resource to avoid runtime <c>d3dcompiler_47.dll</c> JIT compilation, falling back to
/// <see cref="TryCompileShader"/> only if the embedded resource is missing.
/// </summary>
public sealed class LiquidGlassEffect : ShaderEffect
{
    const int RequiredRenderTier = 0x20000;

    /// <summary>Manifest resource name for the precompiled <c>ps_3_0</c> shader bytecode.</summary>
    public const string PrecompiledResourceName = "Scout.Glass.LiquidGlass.ps";

    /// <summary>Default optical refraction strength (subtle, crisp glass depth without heavy distortion).</summary>
    public const double DefaultPower = 0.72;

    /// <summary>Default chromatic dispersion strength (subtle rim tint with zero garish rainbow fringes).</summary>
    public const double DefaultDispersion = 1.0;

    /// <summary>Default edge refraction gain.</summary>
    public const double DefaultEdgeGain = 1.17;

    // Upgraded optical LiquidGlass.hlsl (WPF ps_3_0; premultiplied BGRA sampled as RGBA).
    // Precompiled into Glass/LiquidGlass.ps with D3DCOMPILE_OPTIMIZATION_LEVEL3.
    const string HlslSource = """
// WPF ps_3_0. Inputs are premultiplied BGRA surfaces sampled as RGBA.
sampler2D scene : register(s0);
float2 dimensions : register(c0);
float2 settings : register(c1); // refraction power [0,1], chromatic dispersion [0,1]
float2 light : register(c2); // normalized cursor X [0,1], relief [0,1]
float2 shape : register(c3); // real corner radius in device pixels, edge gain

float4 main(float2 uv : TEXCOORD0) : COLOR0 {
    float2 size = max(dimensions, float2(1.0, 1.0));
    float2 pixel = 1.0 / size;
    float2 halfSize = size * 0.5;
    float2 p = (uv - 0.5) * size;

    // Destination coverage (rounded-rect SDF matching WPF Border.CornerRadius).
    float corner = min(shape.x, min(halfSize.x, halfSize.y));
    float2 q = abs(p) - halfSize + corner;
    float sd = length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - corner;
    float coverage = saturate(0.5 - sd);

    // C2 Squircle (p=4 superellipse) bevel SDF using sqrt(sqrt(...)), no pow().
    // Strictly 0 over the inner text plateau so text stays crisp with zero seam.
    float bevel = max(1.0, min(size.y * 0.36, size.x * 0.056));
    float2 innerHalf = max(halfSize - bevel, float2(0.0, 0.0));
    float2 outward = max(abs(p) - innerHalf, 0.0);
    float2 u = outward / bevel;
    float2 u2 = u * u;
    float2 u4 = u2 * u2;
    float t = saturate(sqrt(sqrt(u4.x + u4.y)));

    // C2 quintic bevel ramp: zero value, 1st and 2nd derivatives at plateau boundary (t=0).
    float t2 = t * t;
    float k = t2 * t * (10.0 + t * (-15.0 + 6.0 * t));

    // Exact p=4 superellipse gradient normal (0 on plateau).
    float2 grad = sign(p) * (u * u2);
    float gradLen = length(grad);
    float2 normal2D = gradLen > 1e-5 ? (grad / gradLen) : float2(0.0, 0.0);

    // 3D surface normal and physically-based Snell refraction (-R_z sign, IOR = 1.50).
    float slope = k * 0.72 * settings.x * shape.y;
    float3 N = normalize(float3(normal2D * slope, 1.0));
    float eta = 0.6666667;
    float cosI = N.z;
    float sin2T = eta * eta * max(0.0, 1.0 - cosI * cosI);
    float cosT = sqrt(max(1e-4, 1.0 - sin2T));
    float refractFactor = eta * cosI - cosT;
    float2 Rxy = refractFactor * N.xy;
    float Rz = -eta + refractFactor * N.z;
    float2 offset = (Rxy / max(-Rz, 0.05)) * (bevel * 0.85 * shape.y) * pixel;
    float2 at = uv + offset;

    // Subtle Cauchy chromatic dispersion clamped <= 1.1 px (strictly 0 on plateau).
    float dispPx = min(1.1, k * settings.y * settings.x * 1.15);
    float2 delta = normal2D * dispPx * pixel;
    float4 base = tex2D(scene, at);
    float3 rgb = float3(
        tex2D(scene, at + delta).r,
        base.g,
        tex2D(scene, at - delta).b);

    // Smooth 4-tap frost haze (calibrated without needing an outer WPF BlurEffect, no pow()).
    float invP = 1.0 - settings.x;
    float invP2 = invP * invP;
    float frost = invP2 * invP2;
    float2 b = pixel * (1.35 + 3.25 * frost);
    float3 haze = (
        tex2D(scene, at + b).rgb +
        tex2D(scene, at - b).rgb +
        tex2D(scene, at + float2(b.x, -b.y)).rgb +
        tex2D(scene, at + float2(-b.x, b.y)).rgb) * 0.25;
    rgb = lerp(rgb, haze, 0.14 + 0.52 * frost);

    // Gentle highlight compression to preserve foreground text contrast.
    float luma = dot(rgb, float3(0.25, 0.5, 0.25));
    rgb *= 1.0 - saturate(luma - 0.58) * 0.62;

    // Schlick Fresnel (F0 = 0.04) rim highlight + directional cursor glint (no pow()).
    float omc = saturate(1.0 - cosI);
    float omc2 = omc * omc;
    float fresnel = 0.04 + 0.96 * (omc2 * omc2 * omc);
    float2 lightDir = normalize(float2((light.x - 0.5) * 1.6, -0.82));
    float inc = saturate(abs(dot(normal2D, lightDir)));
    float inc2 = inc * inc;
    float glint = inc2 * inc2 * inc2 * k * light.y;
    rgb += (fresnel * 0.28 * k + glint * 0.14) * light.y;

    return float4(saturate(rgb) * coverage, coverage);
}
""";

    static readonly object ShaderGate = new();
    static PixelShader? sharedShader;
    static bool shaderAttempted;
    static bool loadedFromPrecompiled;
    static string? lastCompileError;

    /// <summary>True when the cached shared shader was loaded directly from precompiled <c>LiquidGlass.ps</c>.</summary>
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
        RegisterPixelShaderSamplerProperty("Input", typeof(LiquidGlassEffect), 0, SamplingMode.Bilinear);

    public static readonly DependencyProperty DimensionsProperty =
        RegisterConstant("Dimensions", 0, new Point(1, 1));

    public static readonly DependencyProperty SettingsProperty =
        RegisterConstant("Settings", 1, new Point(DefaultPower, DefaultDispersion));

    public static readonly DependencyProperty LightProperty =
        RegisterConstant("Light", 2, new Point(0.5, 0.72));

    public static readonly DependencyProperty ShapeProperty =
        RegisterConstant("Shape", 3, new Point(19, DefaultEdgeGain));

    public Brush Input
    {
        get => (Brush)GetValue(InputProperty);
        set => SetValue(InputProperty, value);
    }

    public Point Dimensions
    {
        get => (Point)GetValue(DimensionsProperty);
        set => SetValue(DimensionsProperty, value);
    }

    public Point Settings
    {
        get => (Point)GetValue(SettingsProperty);
        set => SetValue(SettingsProperty, value);
    }

    public Point Light
    {
        get => (Point)GetValue(LightProperty);
        set => SetValue(LightProperty, value);
    }

    public Point Shape
    {
        get => (Point)GetValue(ShapeProperty);
        set => SetValue(ShapeProperty, value);
    }

    public LiquidGlassEffect(PixelShader shader)
    {
        PixelShader = shader ?? throw new ArgumentNullException(nameof(shader));
        UpdateShaderValue(InputProperty);
        UpdateShaderValue(DimensionsProperty);
        UpdateShaderValue(SettingsProperty);
        UpdateShaderValue(LightProperty);
        UpdateShaderValue(ShapeProperty);
    }

    /// <summary>
    /// Updates shader uniforms for the current surface geometry and optical settings.
    /// </summary>
    public void Configure(
        double width,
        double height,
        double power,
        bool prism,
        double lightX,
        double relief,
        double cornerRadiusDevicePixels,
        double edgeGain = DefaultEdgeGain)
    {
        Configure(
            width,
            height,
            power,
            prism ? DefaultDispersion : 0.0,
            lightX,
            relief,
            cornerRadiusDevicePixels,
            edgeGain);
    }

    /// <summary>
    /// Updates shader uniforms with an explicit continuous chromatic <paramref name="dispersion"/> in [0, 1].
    /// </summary>
    public void Configure(
        double width,
        double height,
        double power,
        double dispersion,
        double lightX,
        double relief,
        double cornerRadiusDevicePixels,
        double edgeGain = DefaultEdgeGain)
    {
        Shape = new Point(Math.Max(0.0, cornerRadiusDevicePixels), Math.Max(0.0, edgeGain));
        Dimensions = new Point(Math.Max(1.0, width), Math.Max(1.0, height));
        Settings = new Point(Math.Clamp(power, 0.0, 1.0), Math.Clamp(dispersion, 0.0, 1.0));
        Light = new Point(Math.Clamp(lightX, 0.0, 1.0), Math.Clamp(relief, 0.0, 1.0));
    }

    /// <summary>
    /// Attempts to create a <see cref="LiquidGlassEffect"/> using the shared compiled PS 3.0 shader.
    /// Returns <see langword="null"/> when GPU shader execution is unsupported or compilation fails.
    /// </summary>
    public static LiquidGlassEffect? TryCreate(out string? error)
    {
        var shader = TryGetSharedShader(out error);
        return shader is null ? null : new LiquidGlassEffect(shader);
    }

    /// <summary>
    /// Returns a cached, frozen <see cref="PixelShader"/> loaded from the embedded precompiled
    /// <c>LiquidGlass.ps</c> bytecode (zero startup <c>d3dcompiler_47.dll</c> JIT), falling back to
    /// <see cref="TryCompileShader"/> only if the embedded resource is absent.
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
    /// Loads the precompiled <c>ps_3_0</c> bytecode from the embedded <c>LiquidGlass.ps</c> resource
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
            using Stream? stream = typeof(LiquidGlassEffect).Assembly.GetManifestResourceStream(PrecompiledResourceName);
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
    /// Compiles the embedded <c>Glass.hlsl</c> (<c>ps_3_0</c>) into a frozen WPF <see cref="PixelShader"/>.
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
                "Glass.hlsl",
                IntPtr.Zero,
                IntPtr.Zero,
                "main",
                "ps_3_0",
                0,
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

    static DependencyProperty RegisterConstant(string name, int register, Point defaultValue)
    {
        return DependencyProperty.Register(
            name,
            typeof(Point),
            typeof(LiquidGlassEffect),
            new UIPropertyMetadata(defaultValue, PixelShaderConstantCallback(register)));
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
