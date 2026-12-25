using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Media3D;
using System.Windows.Threading;

namespace Scout.Glass;

/// <summary>
/// Light on the rim of the search bar. A pulse under the caret answers each key; a light that goes around the outline
/// says that a slow search is still running, and fills the lower edge instead when it is known how much is done. Hidden and without a clock while nothing happens.
/// </summary>
public sealed class LiquidGlow : Border
{
    /// <summary>A search shorter than this ends before its light would be noticed.</summary>
    const int SearchDelayMs = 250;
    const double LapSeconds = 1.5, LongestSearchSeconds = 8.0;
    const double PulseFade = 0.16, SearchFade = 0.10, FillTime = 0.12;

    readonly DispatcherTimer searchDelay = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(SearchDelayMs) };
    LiquidGlowEffect? effect;
    IslandFrameClock clock;
    bool ticking, searching, onBattery, wasLit;
    double caret, pulse, run, position, searchSeconds, pending, answer, filled;
    double? progress;
    int frames, late, slowRuns;

    /// <summary>Asked before lighting up: the owner says no while its glass is off or it is being dragged.</summary>
    internal Func<bool>? Allowed { get; set; }

    public LiquidGlow()
    {
        IsHitTestVisible = false;
        Focusable = false;
        Visibility = Visibility.Collapsed;
        Background = Brushes.Black; // only gives the effect something to run over
        searchDelay.Tick += (_, _) => { searchDelay.Stop(); BeginSearch(); };
        Unloaded += (_, _) => Cancel();
    }

    /// <summary>A key changed the text. <paramref name="x"/> is the caret, from the centre of the bar.</summary>
    public void Key(double x)
    {
        caret = x;
        if (!CanLight()) return;
        pulse = Math.Min(1.0, pulse * 0.6 + 0.72);
        Wake();
    }

    public void SetSearching(bool active)
    {
        searching = false;
        searchDelay.Stop();
        if (active)
        {
            wasLit = false;
            searchDelay.Start();
        }
        else if (run > 0.0 || answer > 0.0)
        {
            if (CanLight()) Wake();
            else Cancel();
        }
    }

    /// <summary>Share of the work already done, in [0, 1]; null while it cannot be known. Set it before the search starts.</summary>
    public double? Progress
    {
        get => progress;
        set
        {
            if (progress == value) return;
            progress = value;
            if (searching) Wake();
        }
    }

    /// <summary>True once after a search slow enough to have shown its light.</summary>
    public bool TakeLit()
    {
        bool lit = wasLit;
        wasLit = false;
        return lit;
    }

    /// <summary>Puts the light out at once.</summary>
    public void Cancel()
    {
        searchDelay.Stop();
        searching = false;
        pulse = run = answer = filled = 0.0;
        Sleep();
        Visibility = Visibility.Collapsed;
    }

    void BeginSearch()
    {
        if (!CanLight()) return;
        searching = wasLit = true;
        searchSeconds = filled = 0.0;
        if (run <= 0.0) position = LiquidGlowEffect.BottomPosition(caret, ActualSizeOfBar(), CornerRadius.TopLeft);
        Wake();
    }

    // While collapsed the element has no size of its own; it always covers its parent.
    Size ActualSizeOfBar() => Parent is FrameworkElement parent ? parent.RenderSize : RenderSize;

    bool CanLight()
    {
        if (slowRuns >= 3 || !LiquidSpring.MotionEnabled || SystemParameters.IsRemoteSession || Allowed?.Invoke() == false
            || Parent is not FrameworkElement { IsVisible: true })
            return false;
        if (!GetSystemPowerStatus(out var power)) return true;
        onBattery = power.Line == 0;
        return power.Saver == 0;
    }

    void Wake()
    {
        effect ??= LiquidGlowEffect.TryCreate();
        if (effect is null) return;
        if (!ReferenceEquals(Effect, effect)) Effect = effect;
        Visibility = Visibility.Visible;
        if (ticking) return;
        ticking = true;
        frames = late = 0;
        pending = 0.0;
        clock.Reset();
        CompositionTarget.Rendering += OnFrame;
    }

    void Sleep()
    {
        if (!ticking) return;
        ticking = false;
        CompositionTarget.Rendering -= OnFrame;
        // Three slow runs in a row: this machine is busy with something better than an ornament.
        if (frames >= 20) slowRuns = late * 10 > frames ? slowRuns + 1 : 0;
    }

    void OnFrame(object? sender, EventArgs e)
    {
        double dt = clock.Advance(e);
        if (dt == 0.0) return;
        if (!IsVisible || Allowed?.Invoke() == false) { Cancel(); return; }
        frames++;
        if (dt > 0.025) late++;
        pending += dt;
        if (onBattery && pending < 1.0 / 62.0) return;
        dt = pending;
        pending = 0.0;

        pulse *= Math.Exp(-dt / PulseFade);
        if (pulse < 0.02) pulse = 0.0;
        double ease = 1.0 - Math.Exp(-dt / SearchFade);
        run += ((searching && progress is null ? 1.0 : 0.0) - run) * ease;
        answer += ((searching && progress is not null ? 1.0 : 0.0) - answer) * ease;
        // What is left when it ends fills up while it goes out.
        double fill = searching ? Math.Clamp(progress ?? filled, 0.0, 1.0) : 1.0;
        filled += (fill - filled) * (1.0 - Math.Exp(-dt / FillTime));
        if (searching)
        {
            searchSeconds += dt;
            position = (position + dt / LapSeconds) % 1.0;
        }
        if (run < 0.004 && (!searching || progress is not null)) run = 0.0;
        if (answer < 0.004 && (!searching || progress is null)) answer = 0.0;
        // Never two lights at once: the answer wins, then the search.
        effect!.Configure(ActualSizeOfBar(), CornerRadius.TopLeft, caret, pulse * (1.0 - Math.Max(run, answer)), position,
            run * (1.0 - answer), answer, filled, LiquidBrushes.GetAccentColor());

        if (pulse == 0.0 && run == 0.0 && answer == 0.0) { Sleep(); Visibility = Visibility.Collapsed; }
        // A light that waits stays lit without a clock: the lap after a while, the fill until more work is done.
        else if (pulse == 0.0 && searching && (progress is null ? searchSeconds >= LongestSearchSeconds : answer > 0.99 && Math.Abs(fill - filled) < 0.002)) Sleep();
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PowerStatus { public byte Line, Battery, Percent, Saver; public int Left, Full; }
    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetSystemPowerStatus(out PowerStatus status);
}

/// <summary>WPF <see cref="ShaderEffect"/> (<c>ps_3_0</c>) behind <see cref="LiquidGlow"/>, embedded as <c>Scout.Glass.LiquidGlow.ps</c>.</summary>
public sealed class LiquidGlowEffect : ShaderEffect
{
    public const string PrecompiledResourceName = "Scout.Glass.LiquidGlow.ps";

    // Precompiled into Glass/LiquidGlow.ps with D3DCOMPILE_OPTIMIZATION_LEVEL3.
    internal const string HlslSource = """
// WPF ps_3_0. Light that lives on the rim of the search bar, drawn between its glass and its text. Works in DIPs.
// Premultiplied output: it darkens the glass a little around the light, so the light shows over a white window too.
sampler2D unused : register(s0);
float4 shape : register(c0);  // width, height, corner radius, 0
float4 pulse : register(c1);  // caret x from the centre, energy, 0, 0
float4 run : register(c2);    // position along the outline [0,1], energy, 0, 0
float4 accent : register(c3); // rgb, 0
float4 answer : register(c4); // energy, share done [0,1], 0, 0

float ring(float x) { return exp(-x * x); }

// Distance travelled along the outline, clockwise from the start of the top edge.
float along(float2 p, float2 q, float r) {
    float a = 1.5707963 * r;
    float2 c = abs(p) - q;
    float turn = r * atan2(max(c.x, 0.0), max(c.y, 0.001)); // 0 on the horizontal edges, a on the vertical ones
    float right = p.y < 0.0 ? 2.0 * q.x + min(turn, a) + max(p.y + q.y, 0.0)
                            : 2.0 * q.x + 2.0 * a + 2.0 * q.y - min(turn, a) - max(q.y - p.y, 0.0);
    float left = p.y < 0.0 ? 4.0 * q.x + 4.0 * a + 4.0 * q.y - min(turn, a) - max(p.y + q.y, 0.0)
                           : 4.0 * q.x + 2.0 * a + 2.0 * q.y + min(turn, a) + max(q.y - p.y, 0.0);
    float flat = p.y < 0.0 ? p.x + q.x : 3.0 * q.x + 2.0 * a + 2.0 * q.y - p.x;
    return c.x < 0.0 ? flat : (p.x > 0.0 ? right : left);
}

float4 main(float2 uv : TEXCOORD0) : COLOR0 {
    float2 halfSize = shape.xy * 0.5;
    float2 p = uv * shape.xy - halfSize;
    float r = shape.z;
    float2 q = halfSize - r;
    float2 o = abs(p) - q;
    float dep = r - length(max(o, 0.0)) - min(max(o.x, o.y), 0.0);

    // Typing: under the caret, on the lower edge. It widens as it fades.
    float g = ring((p.x - pulse.x) / (34.0 + 52.0 * (1.0 - pulse.y))) * pulse.y * saturate(p.y * 0.25);
    float dark = 0.6 * g * exp(-dep / 16.0);
    float3 light = g * (lerp(accent.rgb, 1.0, 0.8) * ring(dep - 0.8)
        + accent.rgb * (0.62 * exp(-dep / 7.0) + 0.24 * exp(-dep / 20.0)));

    // Searching: a head with a tail that goes around the outline.
    float whole = 4.0 * (q.x + q.y) + 6.2831853 * r;
    float behind = frac(run.x - along(p, q, r) / whole + 1.0) * whole;
    float t = min(behind / 150.0, (whole - behind) / 34.0);
    float k = pow(saturate(1.0 - t), 1.8) * run.y;
    dark = max(dark, 0.6 * k * exp(-dep / 14.0));
    light += k * (lerp(1.0, accent.rgb, smoothstep(0.0, 0.45, t)) * ring(dep - 0.8)
        + accent.rgb * (0.66 * exp(-dep / 6.0) + 0.26 * exp(-dep / 18.0)));

    // Answering: the lower edge fills from the mascot to the right, with a white tip.
    float ahead = p.x - lerp(30.0 - halfSize.x, halfSize.x - 24.0, answer.y);
    float down = max(o.y, 0.0) / max(length(max(o, 0.0)), 0.001) + step(o.x, 0.0);
    float filled = saturate(0.5 - ahead * 0.1) * pow(saturate(down), 0.7) * step(0.0, p.y) * answer.x;
    float tip = ring(ahead / (ahead > 0.0 ? 8.0 : 46.0)) * step(0.0, p.y) * answer.x;
    dark = max(dark, 0.6 * max(filled * 0.6, tip) * exp(-dep / 14.0));
    light += filled * (lerp(accent.rgb, 1.0, 0.25) * 0.85 * ring(dep - 0.8) + accent.rgb * 0.30 * exp(-dep / 6.0))
        + tip * (ring((dep - 0.8) / 1.1) + accent.rgb * 0.5 * exp(-dep / 9.0));

    light = saturate(light);
    float inside = saturate(dep + 0.5);
    float cover = 1.0 - (1.0 - dark) * (1.0 - max(light.r, max(light.g, light.b)));
    return float4(light, cover) * inside;
}
""";

    static PixelShader? shared;
    static bool attempted;

    public static readonly DependencyProperty InputProperty =
        RegisterPixelShaderSamplerProperty(nameof(Input), typeof(LiquidGlowEffect), 0);
    static readonly DependencyProperty ShapeProperty = Constant("Shape", 0);
    static readonly DependencyProperty PulseProperty = Constant("Pulse", 1);
    static readonly DependencyProperty RunProperty = Constant("Run", 2);
    static readonly DependencyProperty AccentProperty = Constant("Accent", 3);
    static readonly DependencyProperty AnswerProperty = Constant("Answer", 4);

    public Brush Input
    {
        get => (Brush)GetValue(InputProperty);
        set => SetValue(InputProperty, value);
    }

    LiquidGlowEffect(PixelShader shader)
    {
        PixelShader = shader;
        foreach (var property in new[] { InputProperty, ShapeProperty, PulseProperty, RunProperty, AccentProperty, AnswerProperty })
            UpdateShaderValue(property);
    }

    /// <summary>Null when this machine cannot run the shader; the bar then has no light.</summary>
    public static LiquidGlowEffect? TryCreate()
    {
        if (!attempted)
        {
            attempted = true;
            try
            {
                if (LiquidGlassEffect.IsHardwareSupported
                    && typeof(LiquidGlowEffect).Assembly.GetManifestResourceStream(PrecompiledResourceName) is { } stream)
                {
                    using (stream)
                    {
                        var shader = new PixelShader();
                        shader.SetStreamSource(stream);
                        shader.Freeze();
                        shared = shader;
                    }
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                shared = null;
            }
        }
        return shared is null ? null : new LiquidGlowEffect(shared);
    }

    /// <summary>Where along the outline, in [0, 1], the lower edge is at <paramref name="x"/> from the centre.</summary>
    internal static double BottomPosition(double x, Size size, double radius)
    {
        radius = Radius(size, radius);
        double qx = size.Width * 0.5 - radius, qy = size.Height * 0.5 - radius, quarter = Math.PI * 0.5 * radius;
        double whole = 4.0 * (qx + qy + quarter);
        return whole <= 0.0 ? 0.0 : Math.Clamp((3.0 * qx + 2.0 * quarter + 2.0 * qy - Math.Clamp(x, -qx, qx)) / whole, 0.0, 1.0);
    }

    static double Radius(Size size, double radius) => Math.Clamp(radius, 1.0, Math.Max(1.0, Math.Min(size.Width, size.Height) * 0.5));

    public void Configure(Size size, double radius, double caret, double pulse, double position, double run, double answer, double filled, Color accent)
    {
        SetValue(ShapeProperty, new Point4D(Math.Max(1.0, size.Width), Math.Max(1.0, size.Height), Radius(size, radius), 0));
        SetValue(PulseProperty, new Point4D(caret, pulse, 0, 0));
        SetValue(RunProperty, new Point4D(position, run, 0, 0));
        SetValue(AnswerProperty, new Point4D(answer, filled, 0, 0));
        SetValue(AccentProperty, new Point4D(accent.R / 255.0, accent.G / 255.0, accent.B / 255.0, 0));
    }

    static DependencyProperty Constant(string name, int register) => DependencyProperty.Register(name, typeof(Point4D),
        typeof(LiquidGlowEffect), new UIPropertyMetadata(new Point4D(), PixelShaderConstantCallback(register)));
}
