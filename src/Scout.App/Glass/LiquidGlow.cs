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
/// Light on the rim of the search bar. A pulse under the caret answers each key, and the lower edge fills with the work
/// done while an answer is prepared. A search whose length is not known has no light: the mascot already shows it. Hidden
/// and without a clock while nothing happens. Where nothing may move the edge only stays lit while the answer comes, and
/// over the solid material that takes the place of the glass it is a plain line.
/// </summary>
public sealed class LiquidGlow : Border
{
    /// <summary>A search shorter than this ends before its light would be noticed.</summary>
    const int SearchDelayMs = 250;
    const double PulseFade = 0.16, AnswerFade = 0.10, FillTime = 0.12;
    /// <summary>While a step takes long the light breathes, so it never looks frozen; past the limit it goes out.</summary>
    const double BreathSeconds = 1.6, BreathDepth = 0.22, LongestStepSeconds = 8.0;

    /// <summary>Strength of the light that stays still.</summary>
    const double StillStrength = 0.35;

    enum Look { None, Line, Still, Full }

    readonly DispatcherTimer giveUp = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(LongestStepSeconds) };
    readonly DispatcherTimer searchDelay = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(SearchDelayMs) };
    LiquidGlowEffect? effect;
    IslandFrameClock clock;
    bool ticking, searching, still, onBattery, wasLit;
    double caret, pulse, stepSeconds, pending, answer, filled;
    double? progress;
    int frames, late, slowRuns;

    /// <summary>Asked before lighting up: the owner says no while it is being dragged.</summary>
    internal Func<bool>? Allowed { get; set; }

    /// <summary>False while a solid material takes the place of the glass.</summary>
    internal Func<bool>? OnGlass { get; set; }

    /// <summary>How much of its light the edge has to give up for this one, 0 to 1. The light of the bar never grows: it moves.</summary>
    internal event Action<double>? Lit;
    double lit;
    void Tell(double value)
    {
        if (lit == value) return;
        lit = value;
        Lit?.Invoke(value);
    }

    public LiquidGlow()
    {
        IsHitTestVisible = false;
        Focusable = false;
        Visibility = Visibility.Collapsed;
        Background = Brushes.Black; // only gives the effect something to run over
        searchDelay.Tick += (_, _) => { searchDelay.Stop(); BeginSearch(); };
        giveUp.Tick += (_, _) => HideStill();
        Unloaded += (_, _) => Cancel();
    }

    /// <summary>A key changed the text. <paramref name="x"/> is the caret, from the centre of the bar.</summary>
    public void Key(double x)
    {
        caret = x;
        if (CanLight() != Look.Full) return;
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
        else if (still) HideStill();
        else if (answer > 0.0)
        {
            if (CanLight() == Look.Full) Wake();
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
            stepSeconds = 0.0;
            if (searching) Show(CanLight());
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
        pulse = answer = filled = 0.0;
        HideStill();
        Sleep();
        Tell(0.0);
        Visibility = Visibility.Collapsed;
    }

    void BeginSearch()
    {
        var look = progress is null ? Look.None : CanLight();
        if (look == Look.None) return;
        searching = true;
        stepSeconds = filled = 0.0;
        wasLit = look == Look.Full;
        Show(look);
    }

    void Show(Look look)
    {
        if (look == Look.Full) Wake();
        else if (look != Look.None) ShowStill(look == Look.Line);
    }

    void ShowStill(bool line)
    {
        Sleep();
        effect ??= LiquidGlowEffect.TryCreate();
        still = true;
        line |= effect is null;
        Effect = line ? null : effect;
        Background = line ? null : Brushes.Black;
        BorderThickness = new Thickness(0, 0, 0, line ? 2 : 0);
        BorderBrush = line ? new SolidColorBrush(LiquidBrushes.GetAccentColor()) : null;
        // Filled past the end: the tip says that something advances, and here nothing does.
        effect?.Configure(ActualSizeOfBar(), CornerRadius.TopLeft, 0.0, 0.0, StillStrength, 1.2, LiquidBrushes.GetAccentColor());
        Visibility = Visibility.Visible;
        Tell(1.0);
        giveUp.Stop();
        giveUp.Start();
    }

    void HideStill()
    {
        giveUp.Stop();
        if (!still) return;
        still = false;
        Background = Brushes.Black;
        BorderThickness = default;
        BorderBrush = null;
        Visibility = Visibility.Collapsed;
        Tell(0.0);
    }

    // While collapsed the element has no size of its own; it always covers its parent.
    Size ActualSizeOfBar() => Parent is FrameworkElement parent ? parent.RenderSize : RenderSize;

    Look CanLight()
    {
        // The state is always said in words too, so here there may be nothing at all.
        if (Motion.Level == MotionLevel.None || SystemParameters.IsRemoteSession || Allowed?.Invoke() == false
            || Parent is not FrameworkElement { IsVisible: true })
            return Look.None;
        bool known = GetSystemPowerStatus(out var power);
        onBattery = known && power.Line == 0;
        if (known && power.Saver != 0) return Look.Still;
        if (OnGlass?.Invoke() == false) return Look.Line;
        return slowRuns >= 3 || !Motion.Enabled ? Look.Still : Look.Full;
    }

    void Wake()
    {
        effect ??= LiquidGlowEffect.TryCreate();
        if (effect is null) return;
        HideStill();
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
        if (!IsVisible || Allowed?.Invoke() == false || OnGlass?.Invoke() == false) { Cancel(); return; }
        frames++;
        if (dt > 0.025) late++;
        pending += dt;
        if (onBattery && pending < 1.0 / 62.0) return;
        dt = pending;
        pending = 0.0;

        pulse *= Math.Exp(-dt / PulseFade);
        if (pulse < 0.02) pulse = 0.0;
        if (searching) stepSeconds += dt;
        bool waiting = searching && progress is not null && stepSeconds < LongestStepSeconds;
        answer += ((waiting ? 1.0 : 0.0) - answer) * (1.0 - Math.Exp(-dt / AnswerFade));
        // What is left when it ends fills up while it goes out.
        double fill = searching ? Math.Clamp(progress ?? filled, 0.0, 1.0) : 1.0;
        filled += (fill - filled) * (1.0 - Math.Exp(-dt / FillTime));
        if (answer < 0.004 && !waiting) answer = 0.0;
        double breath = 1.0 - BreathDepth * 0.5 * (1.0 - Math.Cos(stepSeconds * 2.0 * Math.PI / BreathSeconds));
        // Never two lights at once: the answer wins.
        effect!.Configure(ActualSizeOfBar(), CornerRadius.TopLeft, caret, pulse * (1.0 - answer), answer * breath, filled,
            LiquidBrushes.GetAccentColor());

        Tell(Math.Max(pulse, answer));
        if (pulse == 0.0 && answer == 0.0) { Sleep(); Visibility = Visibility.Collapsed; }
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
float4 accent : register(c2); // rgb, 0
float4 answer : register(c3); // energy, share done [0,1], 0, 0

float ring(float x) { return exp(-x * x); }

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
    static readonly DependencyProperty AccentProperty = Constant("Accent", 2);
    static readonly DependencyProperty AnswerProperty = Constant("Answer", 3);

    public Brush Input
    {
        get => (Brush)GetValue(InputProperty);
        set => SetValue(InputProperty, value);
    }

    LiquidGlowEffect(PixelShader shader)
    {
        PixelShader = shader;
        foreach (var property in new[] { InputProperty, ShapeProperty, PulseProperty, AccentProperty, AnswerProperty })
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

    static double Radius(Size size, double radius) => Math.Clamp(radius, 1.0, Math.Max(1.0, Math.Min(size.Width, size.Height) * 0.5));

    public void Configure(Size size, double radius, double caret, double pulse, double answer, double filled, Color accent)
    {
        SetValue(ShapeProperty, new Point4D(Math.Max(1.0, size.Width), Math.Max(1.0, size.Height), Radius(size, radius), 0));
        SetValue(PulseProperty, new Point4D(caret, pulse, 0, 0));
        SetValue(AnswerProperty, new Point4D(answer, filled, 0, 0));
        SetValue(AccentProperty, new Point4D(accent.R / 255.0, accent.G / 255.0, accent.B / 255.0, 0));
    }

    static DependencyProperty Constant(string name, int register) => DependencyProperty.Register(name, typeof(Point4D),
        typeof(LiquidGlowEffect), new UIPropertyMetadata(new Point4D(), PixelShaderConstantCallback(register)));
}
