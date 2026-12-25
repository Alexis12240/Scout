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
/// (lens measured on Apple's glass, corner dispersion and a 16-sample blur). Loads precompiled bytecode from the embedded <c>LiquidGlass.ps</c>
/// resource to avoid runtime <c>d3dcompiler_47.dll</c> JIT compilation, falling back to
/// <see cref="TryCompileShader"/> only if the embedded resource is missing.
/// </summary>
public sealed class LiquidGlassEffect : ShaderEffect
{
    const int RequiredRenderTier = 0x20000;

    /// <summary>Manifest resource name for the precompiled <c>ps_3_0</c> shader bytecode.</summary>
    public const string PrecompiledResourceName = "Scout.Glass.LiquidGlass.ps";

    /// <summary>Lens intensity (0..1) from which the glass bends as designed.</summary>
    public const double FullLensPower = 0.90;

    /// <summary>Default chromatic dispersion strength (subtle rim tint with zero garish rainbow fringes).</summary>
    public const double DefaultDispersion = 1.0;

    /// <summary>Height, in DIPs, from which a taller piece of glass bends no more than this.</summary>
    public const double OpticalHeightLimit = 84.0;

    /// <summary>Lens strength for an intensity in [0, 1].</summary>
    public static double LensStrength(double power) => Math.Clamp(power / FullLensPower, 0.0, 1.0);

    /// <summary>Extra blur, in device pixels, that a low intensity asks for instead of bending.</summary>
    public static double FrostBlur(double power)
    {
        double rest = 1.0 - Math.Clamp(power, 0.0, 1.0);
        return 3.25 * rest * rest * rest * rest;
    }

    // LiquidGlass.hlsl (WPF ps_3_0; premultiplied BGRA sampled as RGBA).
    // Precompiled into Glass/LiquidGlass.ps with D3DCOMPILE_OPTIMIZATION_LEVEL3.
    const string HlslSource = """
// WPF ps_3_0. Inputs are premultiplied BGRA surfaces sampled as RGBA. Works in device pixels.
// Only bends and softens the desktop; the tint and the edge light are drawn over it (see GlassRim).
sampler2D scene : register(s0);
float2 dimensions : register(c0);
float2 settings : register(c1); // lens strength [0,1], chromatic dispersion [0,1]
float2 optics : register(c2);   // blur sigma, optical height
float2 shape : register(c3);    // corner radius, device pixels per DIP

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

float4 main(float2 uv : TEXCOORD0) : COLOR0 {
    float2 size = max(dimensions, float2(1.0, 1.0));
    float2 pixel = 1.0 / size;
    float2 halfSize = size * 0.5;
    float2 p = (uv - 0.5) * size;

    // The same rounded rectangle that clips the island gives the depth and the outward normal.
    float corner = min(shape.x, min(halfSize.x, halfSize.y));
    float2 q = abs(p) - halfSize + corner;
    float2 o = max(q, 0.0);
    float round = length(o);
    float sd = round + min(max(q.x, q.y), 0.0) - corner;
    float2 flat = q.x > q.y ? float2(1.0, 0.0) : float2(0.0, 1.0);
    float2 n = (min(q.x, q.y) > 0.0 ? o / max(round, 0.001) : flat) * (p < 0.0 ? -1.0 : 1.0);

    // Bends more and more towards the edge, as measured on Apple's glass: 0.495 of the optical height at the rim.
    float t = saturate(1.0 + sd / (0.305 * optics.y));
    float2 at = uv - n * (0.495 * optics.y * settings.x * pow(t, 3.4)) * pixel;

    // Colour separates only near two opposite corners.
    float spot = dot(n, float2(0.8, 0.6)); spot *= spot; spot *= spot * spot;
    float2 split = n * (1.1 * shape.y * settings.y * t * t * (0.25 + 0.75 * spot)) * pixel;
    float4 base = tex2D(scene, at);
    float3 rgb = float3(tex2D(scene, at + split).r, base.g, tex2D(scene, at - split).b);

    // Samples spread like a Gaussian of that sigma, on a spiral so no copy of a letter lines up with another.
    float2 spread = pixel * optics.x;
    for (int i = 0; i < 32; i++)
        rgb += tex2D(scene, at + disc[i] * spread).rgb;

    float coverage = saturate(0.5 - sd);
    return float4(saturate(rgb / 33.0) * coverage, coverage);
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
        RegisterConstant("Settings", 1, new Point(1.0, DefaultDispersion));

    public static readonly DependencyProperty OpticsProperty =
        RegisterConstant("Optics", 2, new Point(0.6, 74));

    public static readonly DependencyProperty ShapeProperty =
        RegisterConstant("Shape", 3, new Point(19, 1));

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

    /// <summary>Blur sigma and optical height, in device pixels.</summary>
    public Point Optics
    {
        get => (Point)GetValue(OpticsProperty);
        set => SetValue(OpticsProperty, value);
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
        UpdateShaderValue(OpticsProperty);
        UpdateShaderValue(ShapeProperty);
    }

    /// <summary>Describes one surface. Everything is in device pixels except the ratios.</summary>
    public void Configure(double width, double height, double power, double dispersion, double blur, double cornerRadius, double pixelsPerDip)
    {
        Shape = new Point(Math.Max(0.0, cornerRadius), pixelsPerDip);
        Dimensions = new Point(Math.Max(1.0, width), Math.Max(1.0, height));
        Settings = new Point(LensStrength(power), Math.Clamp(dispersion, 0.0, 1.0));
        Optics = new Point(blur + FrostBlur(power), Math.Max(1.0, Math.Min(height, OpticalHeightLimit * pixelsPerDip)));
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
                1u << 15,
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
