using System;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Scout.Glass;


// One physical spring step per presentation timestamp, even if WPF re-enters
// Rendering while measuring a new query or the media row.
internal struct IslandFrameClock
{
    TimeSpan? previous;
    long start;
    public void Reset(){previous=null;start=System.Diagnostics.Stopwatch.GetTimestamp();}
    public double Advance(EventArgs args)
    {
        if(args is not RenderingEventArgs frame)return 0;
        var stamp=frame.RenderingTime;
        if(previous==stamp)return 0;
        double elapsed=previous is {} last&&stamp>last?(stamp-last).TotalSeconds:
            System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalSeconds;
        previous=stamp;
        return Math.Clamp(elapsed,0.001,0.045);
    }
}

/// <summary>Spring physics preset pairing stiffness and damping for canonical Scout motion curves.</summary>
public readonly record struct SpringPreset(double Stiffness, double Damping)
{
    /// <summary>Returns an asymmetric exit preset scaled to <paramref name="durationScale"/> of the entry duration
    /// (default <c>0.75</c>, i.e. -25% exit duration) with damping ratio <c>ζ &gt;= 0.95</c> for crisp, zero-bounce exits.</summary>
    public SpringPreset WithExitSpeed(double durationScale = 0.75, double minDampingRatio = 0.95)
    {
        double inv = 1.0 / Math.Clamp(durationScale, 0.25, 1.0);
        double exitStiffness = Stiffness * inv * inv;
        double exitDamping = Damping * inv;
        double minDamping = 2.0 * Math.Sqrt(exitStiffness) * Math.Clamp(minDampingRatio, 0.5, 2.0);
        if (exitDamping < minDamping)
            exitDamping = minDamping;
        return new(Math.Round(exitStiffness, 2), Math.Round(exitDamping, 2));
    }
}

/// <summary>6-substep spring physics and analytic capsule geometry helpers for Scout Liquid Glass.
/// Honors Reduced Motion, <see cref="SystemParameters.ClientAreaAnimation"/>, and High Contrast.</summary>
public static class LiquidSpring
{
    /// <summary>Canonical ScoutMotion Smooth spring stiffness for floating island open/close and expand/collapse.</summary>
    public const double IslandStiffness = 355.31;

    /// <summary>Canonical ScoutMotion Smooth spring damping for floating island open/close and expand/collapse.</summary>
    public const double IslandDamping = 33.93;

    /// <summary>Canonical ScoutMotion spring presets (<c>Snappy</c>, <c>Smooth</c>, <c>Fluid</c>, <c>Micro</c>)
    /// and their <c>-25%</c> asymmetric exit counterparts (<c>ζ &gt;= 0.95</c>).</summary>
    public static class Presets
    {
        /// <summary>Asymmetric exit duration multiplier (-25% settling time vs. entry).</summary>
        public const double AsymmetricExitDurationScale = 0.75;

        /// <summary>Minimum damping ratio for asymmetric exit presets (crisp dismiss with zero bounce).</summary>
        public const double AsymmetricExitMinDampingRatio = 0.95;

        /// <summary>Crisp, responsive controls, pills, and popovers (ScoutMotion Snappy: k=685.39, c=47.12).</summary>
        public static readonly SpringPreset Snappy = new(685.39, 47.12);

        /// <summary>Balanced floating islands, panels, and dialogs (ScoutMotion Smooth: k=355.31, c=33.93).</summary>
        public static readonly SpringPreset Smooth = new(IslandStiffness, IslandDamping);

        /// <summary>Organic liquid morphs, bridges, and large surfaces (ScoutMotion Fluid: k=246.74, c=25.13).</summary>
        public static readonly SpringPreset Fluid = new(246.74, 25.13);

        /// <summary>Tactile micro-interactions, thumbs, and switches (ScoutMotion Micro: k=1096.62, c=56.29).</summary>
        public static readonly SpringPreset Micro = new(1096.62, 56.29);

        /// <summary>Asymmetric -25% exit preset for <see cref="Snappy"/> (ζ &gt;= 0.95).</summary>
        public static readonly SpringPreset SnappyExit = Snappy.WithExitSpeed(AsymmetricExitDurationScale, AsymmetricExitMinDampingRatio);

        /// <summary>Asymmetric -25% exit preset for <see cref="Smooth"/> (ζ &gt;= 0.95).</summary>
        public static readonly SpringPreset SmoothExit = Smooth.WithExitSpeed(AsymmetricExitDurationScale, AsymmetricExitMinDampingRatio);

        /// <summary>Asymmetric -25% exit preset for <see cref="Fluid"/> (ζ &gt;= 0.95).</summary>
        public static readonly SpringPreset FluidExit = Fluid.WithExitSpeed(AsymmetricExitDurationScale, AsymmetricExitMinDampingRatio);

        /// <summary>Asymmetric -25% exit preset for <see cref="Micro"/> (ζ &gt;= 0.95).</summary>
        public static readonly SpringPreset MicroExit = Micro.WithExitSpeed(AsymmetricExitDurationScale, AsymmetricExitMinDampingRatio);
    }

    /// <summary>Optional override to force reduced motion (e.g., from preferences or tests).</summary>
    public static bool ReducedMotionOverride { get; set; }

    /// <summary>True when liquid spring animations are permitted by OS and Scout settings.</summary>
    public static bool MotionEnabled =>
        !ReducedMotionOverride
        && SystemParameters.ClientAreaAnimation
        && !SystemParameters.HighContrast
        && Application.Current?.TryFindResource("UseAnimations") is not false;

    /// <summary>Clamps <paramref name="value"/> to [0, 1].</summary>
    public static double Sat(double value) => value < 0.0 ? 0.0 : value > 1.0 ? 1.0 : value;

    /// <summary>Cubic Hermite smoothstep on [0, 1].</summary>
    public static double Smooth(double t)
    {
        t = Sat(t);
        return t * t * (3.0 - 2.0 * t);
    }

    /// <summary>Advances a critically/lightly damped spring over <paramref name="dt"/> seconds
    /// using 6 substeps (or snaps immediately when reduced motion is active).</summary>
    public static double Step(
        ref double position,
        ref double velocity,
        double target,
        double dt,
        double stiffness = IslandStiffness,
        double damping = IslandDamping,
        int substeps = 6,
        bool clampUnit = true)
    {
        if (!MotionEnabled)
        {
            velocity = 0.0;
            position = target;
            return clampUnit ? Sat(position) : position;
        }

        double clampedDt = Math.Min(0.045, Math.Max(0.001, dt));
        int steps = Math.Max(1, substeps);
        double h = clampedDt / steps;
        for (int i = 0; i < steps; i++)
        {
            velocity += (stiffness * (target - position) - damping * velocity) * h;
            position += velocity * h;
        }

        if (Math.Abs(position - target) < 0.001 && Math.Abs(velocity) < 0.03)
        {
            position = target;
            velocity = 0.0;
        }

        return clampUnit ? Sat(position) : position;
    }

    /// <summary>Advances a spring using a canonical <see cref="SpringPreset"/>.</summary>
    public static double Step(
        ref double position,
        ref double velocity,
        double target,
        double dt,
        SpringPreset preset,
        int substeps = 6,
        bool clampUnit = true)
        => Step(ref position, ref velocity, target, dt, preset.Stiffness, preset.Damping, substeps, clampUnit);

    /// <summary>High-precision spring integrator used by tactile thumbs and switches.</summary>
    public static void Integrate(
        ref double position,
        ref double velocity,
        double target,
        double stiffness,
        double damping,
        double dt,
        int substeps = 8)
    {
        if (!MotionEnabled)
        {
            position = target;
            velocity = 0.0;
            return;
        }

        double clampedDt = Math.Min(0.045, Math.Max(0.001, dt));
        int steps = Math.Max(1, substeps);
        double h = clampedDt / steps;
        for (int i = 0; i < steps; i++)
        {
            velocity += (stiffness * (target - position) - damping * velocity) * h;
            position += velocity * h;
        }

        if (Math.Abs(position - target) < 0.0002 && Math.Abs(velocity) < 0.005)
        {
            position = target;
            velocity = 0.0;
        }
    }

    /// <summary>Analytic capsule signed distance ratio and directional specular response
    /// shared by <see cref="LiquidThumb"/> and <see cref="LiquidSegments"/>.</summary>
    public static double LensRadius(
        double x,
        double y,
        double rx,
        double ry,
        out double specular,
        double travel)
    {
        double safeRy = Math.Max(0.001, ry);
        double side = Math.Max(0.0, Math.Abs(x) - rx + safeRy);
        double length = Math.Sqrt(side * side + y * y);
        double invLen = 1.0 / Math.Max(0.001, length);
        double nx = (x < 0.0 ? -side : side) * invLen;
        double ny = y * invLen;
        double light = nx * (0.38 - 0.65 * travel) - 0.86 * ny;
        double l2 = light * light;
        specular = Sat(0.12 + 0.85 * l2 * l2);
        return length / safeRy;
    }
}

/// <summary>Procedural 4 px hairline normal-mapped Bgra32 specular rim generator for Liquid Glass borders.
/// Every generated <see cref="BitmapSource"/> is frozen off the UI thread.</summary>
public static class LiquidRelief
{
    public const int BandPixels = 4;
    public const double MaxOpacity = 0.26;

    /// <summary>
    /// Optional predicate indicating that an island spring animation is actively running.
    /// When <see langword="true"/>, <see cref="LiquidRelief"/> defers off-thread LOH bitmap rendering
    /// and GPU texture upload until motion settles.
    /// </summary>
    public static Func<bool>? IsMotionActive { get; set; }

    /// <summary>Generates a frozen Bgra32 hairline normal-mapped edge relief bitmap for a rounded rectangle.</summary>
    public static BitmapSource? RenderEdgeRelief(int width, int height, double cornerRadius, bool isDark = true)
    {
        if (width < 16 || height < 16 || width > 4096 || height > 4096)
            return null;

        int[] pixels = new int[width * height];
        double r = Math.Min(Math.Max(1.0, cornerRadius), height * 0.5);
        int highlightRgb = isDark ? 0xF5F9FF : 0xFFFFFF;
        int shadowRgb = isDark ? 0x0B0E14 : 0x4A5568;
        double rimScale = isDark ? 86.0 : 76.0;
        double bandScale = isDark ? 22.0 : 16.0;

        for (int y = 0; y < height; y++)
        {
            double b = Math.Min(y + 0.5, height - y - 0.5);
            double v = Math.Max(0.0, r - b);
            double nySign = y < height / 2 ? -0.83 : 0.83;
            int rowOffset = y * width;

            for (int x = 0; x < width; x++)
            {
                double a = Math.Min(x + 0.5, width - x - 0.5);
                if (a > BandPixels && b > BandPixels)
                    continue;

                double u = Math.Max(0.0, r - a);
                double len = Math.Sqrt(u * u + v * v);
                double d = r - len;
                if (d < 0.0 || d > BandPixels || len <= 0.0)
                    continue;

                double light = ((x < width / 2 ? 0.55 : -0.55) * u + nySign * v) / len;
                double rim = Math.Exp(-d * 1.65) * (0.45 + 0.55 * Math.Abs(light));
                double delta = (d - 1.5) / 1.0;
                double band = Math.Exp(-(delta * delta)) * (0.30 + light * 0.70);
                int alpha = Math.Min(220, (int)(rim * rimScale + Math.Abs(band) * bandScale));
                pixels[rowOffset + x] = (alpha << 24) | (band < 0.0 && d > 2.0 ? shadowRgb : highlightRgb);
            }
        }

        var bitmap = BitmapSource.Create(width, height, 96.0, 96.0, PixelFormats.Bgra32, null, pixels, width * 4);
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>Attaches a debounced, background-rendered frozen hairline specular rim overlay to <paramref name="target"/>.
    /// Automatically disables itself in High Contrast mode.</summary>
    public static IDisposable Attach(Border target, double cornerRadius, double opacity = 0.22)
    {
        ArgumentNullException.ThrowIfNull(target);
        return new ReliefAttachment(target, cornerRadius, Math.Clamp(opacity, 0.0, MaxOpacity));
    }

    sealed class ReliefAttachment : IDisposable
    {
        readonly Border target;
        readonly double cornerRadius;
        readonly DispatcherTimer debounce;
        int generation;
        bool disposed;

        public ReliefAttachment(Border target, double cornerRadius, double opacity)
        {
            this.target = target;
            this.cornerRadius = cornerRadius;
            target.IsHitTestVisible = false;
            target.Opacity = opacity;

            debounce = new DispatcherTimer(DispatcherPriority.Background, target.Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(55)
            };
            debounce.Tick += OnDebounceTick;
            target.SizeChanged += OnSizeChanged;
            target.IsVisibleChanged += OnVisibleChanged;
            ThemePalette.Changed += OnThemeChanged;

            if (target.IsLoaded && target.ActualWidth >= 16 && target.ActualHeight >= 16)
                debounce.Start();
        }

        (int Width,int Height,bool Dark)? lastRelief;
        void OnSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (disposed)
                return;
            debounce.Stop();
            debounce.Start();
        }

        void OnVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (disposed || !target.IsVisible)
                return;
            debounce.Stop();
            debounce.Start();
        }

        void OnThemeChanged()
        {
            if (disposed || target.Dispatcher.HasShutdownStarted)
                return;
            target.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (disposed)
                    return;
                debounce.Stop();
                debounce.Start();
            }));
        }

        bool IsMotionCurrentlyActive()
        {
            if (IsMotionActive?.Invoke() == true)
                return true;
            return Window.GetWindow(target) is MainWindow { IslandsInMotion: true };
        }

        void OnDebounceTick(object? sender, EventArgs e)
        {
            debounce.Stop();
            if (disposed)
                return;

            // Never allocate or upload a ~3 MB LOH edge-relief bitmap mid-spring; re-schedule until settled.
            if (IsMotionCurrentlyActive())
            {
                debounce.Start();
                return;
            }

            if (LiquidBrushes.IsHighContrast)
            {
                target.Background = null;
                return;
            }

            int w = (int)Math.Round(target.ActualWidth);
            int h = (int)Math.Round(target.ActualHeight);
            if (w < 16 || h < 16 || w > 4096 || h > 4096)
                return;

            bool isDark = LiquidBrushes.IsDark;
            int token = Interlocked.Increment(ref generation);
            if(lastRelief==(w,h,isDark)&&target.Background is ImageBrush)return;
            double radius = cornerRadius;

            ThreadPool.QueueUserWorkItem(_ =>
            {
                var bitmap = RenderEdgeRelief(w, h, radius, isDark);
                if (bitmap is null || disposed || target.Dispatcher.HasShutdownStarted)
                    return;

                var brush = new ImageBrush(bitmap) { Stretch = Stretch.Fill };
                brush.Freeze();

                target.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                {
                    if (disposed || token != Volatile.Read(ref generation))
                        return;
                    if (IsMotionCurrentlyActive())
                    {
                        debounce.Start();
                        return;
                    }
                    if ((int)Math.Round(target.ActualWidth) == w && (int)Math.Round(target.ActualHeight) == h)
                    {
                        lastRelief=(w,h,isDark);
                        target.Background = brush;
                    }
                }));
            });
        }

        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;
            Interlocked.Increment(ref generation);
            debounce.Stop();
            debounce.Tick -= OnDebounceTick;
            target.SizeChanged -= OnSizeChanged;
            target.IsVisibleChanged -= OnVisibleChanged;
            ThemePalette.Changed -= OnThemeChanged;
        }
    }
}

/// <summary>Frozen Liquid Glass brushes, cursor-tracked specular shine, and scroll-edge fade masks
/// that honor High Contrast and Scout's <see cref="AccentTheme"/> / <see cref="ThemePalette"/> resources.</summary>
public static class LiquidBrushes
{
    public const int DefaultBackdropTintPercent = 72;

    static volatile int activeBackdropTint = DefaultBackdropTintPercent;

    /// <summary>Active backdrop tint percentage (0..100) synced from ScoutSettings.BackdropTint.</summary>
    public static int ActiveBackdropTint
    {
        get => activeBackdropTint;
        set => activeBackdropTint = Math.Clamp(value, 0, 100);
    }

    static readonly (Color Color, double Offset)[] DarkTintStops =
    [
        (Color.FromArgb(0xFE, 0x07, 0x07, 0x07), 0.0),
        (Color.FromArgb(0xD9, 0x0D, 0x0D, 0x0D), 0.48),
        (Color.FromArgb(0x95, 0x16, 0x16, 0x16), 0.86),
        (Color.FromArgb(0x76, 0x1D, 0x1D, 0x1D), 1.0)
    ];

    static readonly (Color Color, double Offset)[] LightTintStops =
    [
        (Color.FromArgb(0xF6, 0xFA, 0xFA, 0xFA), 0.0),
        (Color.FromArgb(0xEC, 0xF4, 0xF4, 0xF4), 0.48),
        (Color.FromArgb(0xDE, 0xEC, 0xEC, 0xEC), 0.86),
        (Color.FromArgb(0xD2, 0xE6, 0xE6, 0xE6), 1.0)
    ];

    static readonly (Color Color, double Offset)[] DarkPanelTintStops =
    [
        (Color.FromArgb(0xF4, 0x08, 0x08, 0x08), 0.0),
        (Color.FromArgb(0xEC, 0x0E, 0x0E, 0x0E), 0.63),
        (Color.FromArgb(0xDF, 0x17, 0x17, 0x17), 0.965),
        (Color.FromArgb(0xD4, 0x1D, 0x1D, 0x1D), 1.0)
    ];

    static readonly (Color Color, double Offset)[] LightPanelTintStops =
    [
        (Color.FromArgb(0xF5, 0xFA, 0xFA, 0xFA), 0.0),
        (Color.FromArgb(0xEE, 0xF5, 0xF5, 0xF5), 0.63),
        (Color.FromArgb(0xE4, 0xEE, 0xEE, 0xEE), 0.965),
        (Color.FromArgb(0xDC, 0xE7, 0xE7, 0xE7), 1.0)
    ];

    // The bar: the grey of the panels where there is text, clear glass below it. Pure black, as in Spotlight, made it a
    // different material from the results under it, and solid over a dark desktop.
    static readonly (byte Alpha, double Offset)[] BarGlassStops =
        [(212, 0.0), (212, 0.55), (196, 0.66), (160, 0.76), (116, 0.86), (74, 0.95), (56, 1.0)];

    static readonly (byte Alpha, double Offset)[] WidgetsGlassStops =
        [(212, 0.0), (212, 0.10), (205, 0.20), (173, 0.35), (141, 0.50), (113, 0.65), (91, 0.80), (74, 1.0)];

    /// <summary>Share of the bar's height, from the top, that has text and icons over it.</summary>
    public const double BarTextBottom = 0.68;
    const byte PanelGlassAlpha = 189, PanelGlassLevel = 24, MenuGlassAlpha = 246;

    /// <summary>Tint setting at which the glass looks as designed.</summary>
    const int DesignedTint = 60;

    /// <summary>Tint of the search bar for the user's setting (0..100).</summary>
    public static Brush CreateBarGlass(int tintPercent)
    {
        if (IsHighContrast)
            return CreateFrozenSolid(SystemColors.WindowColor);
        var stops = new (Color, double)[BarGlassStops.Length];
        for (int i = 0; i < stops.Length; i++)
            stops[i] = (Color.FromArgb(ScaleAlpha(BarGlassStops[i].Alpha, tintPercent), PanelGlassLevel, PanelGlassLevel, PanelGlassLevel), BarGlassStops[i].Offset);
        return CreateFrozenLinear(stops);
    }

    /// <summary>Tint of the widgets: the glass of the bar, spread over the whole height.</summary>
    public static Brush CreateWidgetsGlass(int tintPercent)
    {
        if (IsHighContrast)
            return CreateFrozenSolid(SystemColors.WindowColor);
        var stops = new (Color, double)[WidgetsGlassStops.Length];
        for (int i = 0; i < stops.Length; i++)
            stops[i] = (Color.FromArgb(ScaleAlpha(WidgetsGlassStops[i].Alpha, tintPercent), PanelGlassLevel, PanelGlassLevel, PanelGlassLevel), WidgetsGlassStops[i].Offset);
        return CreateFrozenLinear(stops);
    }

    /// <summary>Tint of the lists and the player: the same from top to bottom, because their text is everywhere.</summary>
    public static Brush CreatePanelGlass(int tintPercent) => EvenGlass(ScaleAlpha(PanelGlassAlpha, tintPercent));

    /// <summary>Tint of a menu that floats over the results. Nearly solid: it cannot blur what is behind, and rows of text
    /// showing through its own rows are hard to read.</summary>
    public static Brush CreateMenuGlass() => EvenGlass(MenuGlassAlpha);

    static Brush EvenGlass(byte alpha)
    {
        if (IsHighContrast)
            return CreateFrozenSolid(SystemColors.WindowColor);
        var color = Color.FromArgb(alpha, PanelGlassLevel, PanelGlassLevel, PanelGlassLevel);
        return CreateFrozenLinear((color, 0.0), (color, 1.0));
    }

    static byte ScaleAlpha(byte alpha, int tintPercent)
    {
        double t = Math.Clamp(tintPercent, 0, 100);
        double scaled = t >= DesignedTint
            ? alpha + (255.0 - alpha) * (t - DesignedTint) / (100.0 - DesignedTint)
            : alpha * (0.35 + 0.65 * t / DesignedTint);
        return (byte)Math.Round(scaled);
    }

    static readonly Color DarkSolidTarget = Color.FromArgb(0xFF, 0x06, 0x06, 0x06);
    static readonly Color LightSolidTarget = Color.FromArgb(0xFF, 0xF7, 0xF7, 0xF7);

    static readonly LinearGradientBrush DarkTint = CreateFrozenLinear(DarkTintStops);
    static readonly LinearGradientBrush LightTint = CreateFrozenLinear(LightTintStops);
    static readonly LinearGradientBrush DarkPanelTint = CreateFrozenLinear(DarkPanelTintStops);
    static readonly LinearGradientBrush LightPanelTint = CreateFrozenLinear(LightPanelTintStops);

    static readonly LinearGradientBrush DarkPolish = CreateFrozenLinear(
        (Color.FromArgb(0x18, 0xF3, 0xF3, 0xF3), 0.0),
        (Color.FromArgb(0x0B, 0xD8, 0xD8, 0xD8), 0.043),
        (Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 0.18),
        (Color.FromArgb(0x00, 0x1A, 0x1A, 0x1A), 0.64),
        (Color.FromArgb(0x34, 0x1A, 0x1A, 0x1A), 0.85),
        (Color.FromArgb(0x05, 0xF6, 0xF6, 0xF6), 0.958),
        (Color.FromArgb(0x0E, 0xFD, 0xFD, 0xFD), 1.0));

    static readonly LinearGradientBrush LightPolish = CreateFrozenLinear(
        (Color.FromArgb(0x32, 0xFF, 0xFF, 0xFF), 0.0),
        (Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF), 0.05),
        (Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 0.18),
        (Color.FromArgb(0x00, 0x29, 0x29, 0x29), 0.64),
        (Color.FromArgb(0x14, 0x29, 0x29, 0x29), 0.85),
        (Color.FromArgb(0x0A, 0xFF, 0xFF, 0xFF), 0.958),
        (Color.FromArgb(0x15, 0xFF, 0xFF, 0xFF), 1.0));

    static readonly SolidColorBrush FrozenTransparent = CreateFrozenSolid(Colors.Transparent);

    public static bool IsHighContrast => SystemParameters.HighContrast || ThemePalette.HighContrast;

    /// <summary>Theme of the launcher's glass, which is dark also with Windows in light mode.</summary>
    public static bool IsDark => ThemePalette.GlassIsDark;

    /// <summary>Resolves the active Accent color from <see cref="Application.Current"/> resources,
    /// honoring <see cref="AccentTheme"/> and High Contrast.</summary>
    public static Color GetAccentColor()
    {
        if (IsHighContrast)
            return SystemColors.HighlightColor;
        if (ThemePalette.OnGlass("Accent") is SolidColorBrush brush)
            return brush.Color;
        return Color.FromRgb(0x42, 0x9C, 0xFF);
    }

    /// <summary>Resolves the active Ink color from resources.</summary>
    public static Color GetInkColor()
    {
        if (IsHighContrast)
            return SystemColors.WindowTextColor;
        if (ThemePalette.OnGlass("Ink") is SolidColorBrush brush)
            return brush.Color;
        return IsDark ? Color.FromRgb(0xF0, 0xF1, 0xF4) : Color.FromRgb(0x1D, 0x26, 0x33);
    }

    /// <summary>Returns a frozen Liquid Glass primary bar tint brush using <see cref="ActiveBackdropTint"/>.</summary>
    public static Brush CreateTint(bool? isDarkOverride = null)
        => CreateTint(isDarkOverride ?? IsDark, ActiveBackdropTint);

    /// <summary>Returns a frozen Liquid Glass primary bar tint brush scaled by <paramref name="backdropTintPercent"/> (0..100).</summary>
    public static Brush CreateTint(bool isDark, int backdropTintPercent = DefaultBackdropTintPercent)
    {
        if (IsHighContrast)
            return CreateFrozenSolid(SystemColors.WindowColor);

        int clamped = Math.Clamp(backdropTintPercent, 0, 100);
        if (clamped == DefaultBackdropTintPercent)
            return isDark ? DarkTint : LightTint;

        return CreateScaledTint(isDark ? DarkTintStops : LightTintStops, isDark, clamped);
    }

    /// <summary>Returns a frozen Liquid Glass card/panel tint brush using <see cref="ActiveBackdropTint"/>.</summary>
    public static Brush CreateFrost(bool dark)
    {
        // Frosted material remains readable without reading any desktop pixels.
        return CreateFrozenLinear(
            (dark?Color.FromArgb(253,79,79,79):Color.FromArgb(253,252,252,252),0.0),
            (dark?Color.FromArgb(249,48,48,48):Color.FromArgb(249,235,235,235),0.55),
            (dark?Color.FromArgb(251,62,62,62):Color.FromArgb(251,247,247,247),1.0));
    }

    public static Brush CreatePanelTint(bool? isDarkOverride = null)
        => CreatePanelTint(isDarkOverride ?? IsDark, ActiveBackdropTint);

    /// <summary>Returns a frozen Liquid Glass card/panel tint brush scaled by <paramref name="backdropTintPercent"/> (0..100).</summary>
    public static Brush CreatePanelTint(bool isDark, int backdropTintPercent = DefaultBackdropTintPercent)
    {
        if (IsHighContrast)
            return CreateFrozenSolid(SystemColors.WindowColor);

        int clamped = Math.Clamp(backdropTintPercent, 0, 100);
        if (clamped == DefaultBackdropTintPercent)
            return isDark ? DarkPanelTint : LightPanelTint;

        return CreateScaledTint(isDark ? DarkPanelTintStops : LightPanelTintStops, isDark, clamped);
    }

    static LinearGradientBrush CreateScaledTint((Color Color, double Offset)[] baseStops, bool isDark, int tintPercent)
    {
        var scaled = new (Color Color, double Offset)[baseStops.Length];
        if (tintPercent > DefaultBackdropTintPercent)
        {
            double t = (tintPercent - DefaultBackdropTintPercent) / (100.0 - DefaultBackdropTintPercent);
            Color solidTarget = isDark ? DarkSolidTarget : LightSolidTarget;
            for (int i = 0; i < baseStops.Length; i++)
            {
                Color c = baseStops[i].Color;
                byte a = (byte)Math.Clamp((int)Math.Round(c.A + (solidTarget.A - c.A) * t), 0, 255);
                byte r = (byte)Math.Clamp((int)Math.Round(c.R + (solidTarget.R - c.R) * t), 0, 255);
                byte g = (byte)Math.Clamp((int)Math.Round(c.G + (solidTarget.G - c.G) * t), 0, 255);
                byte b = (byte)Math.Clamp((int)Math.Round(c.B + (solidTarget.B - c.B) * t), 0, 255);
                scaled[i] = (Color.FromArgb(a, r, g, b), baseStops[i].Offset);
            }
        }
        else
        {
            double t = tintPercent / (double)DefaultBackdropTintPercent;
            for (int i = 0; i < baseStops.Length; i++)
            {
                Color c = baseStops[i].Color;
                double minAlpha = isDark ? (88.0 - i * 12.0) : (104.0 - i * 12.0);
                byte a = (byte)Math.Clamp((int)Math.Round(minAlpha + (c.A - minAlpha) * t), 24, 255);
                scaled[i] = (Color.FromArgb(a, c.R, c.G, c.B), baseStops[i].Offset);
            }
        }

        return CreateFrozenLinear(scaled);
    }

    /// <summary>Returns the frozen 7-stop specular glass polish overlay brush.</summary>
    public static Brush CreatePolish(bool? isDarkOverride = null)
    {
        if (IsHighContrast)
            return FrozenTransparent;
        return (isDarkOverride ?? IsDark) ? DarkPolish : LightPolish;
    }

    /// <summary>Returns a frozen subtle glass border brush matching the current theme.</summary>
    public static Brush CreateGlassBorder(bool? isDarkOverride = null)
    {
        if (IsHighContrast)
            return CreateFrozenSolid(SystemColors.WindowTextColor);
        return (isDarkOverride ?? IsDark)
            ? CreateFrozenSolid(Color.FromArgb(0x2E, 0xE3, 0xF3, 0xFF))
            : CreateFrozenSolid(Color.FromArgb(0x38, 0x1D, 0x26, 0x33));
    }

    /// <summary>Creates a mutable cursor-tracked radial shine brush (not frozen because Center animates).
    /// Returns a transparent brush in High Contrast mode.</summary>
    public static RadialGradientBrush CreateShine(Color? tint = null)
    {
        Color glow = IsHighContrast
            ? Colors.Transparent
            : tint ?? (IsDark
                ? Color.FromArgb(14, 240, 248, 255)
                : Color.FromArgb(20, 255, 255, 255));

        return new RadialGradientBrush(glow, Colors.Transparent)
        {
            RadiusX = 0.28,
            RadiusY = 0.085,
            Center = new Point(0.32, 1.0),
            GradientOrigin = new Point(0.32, 1.0)
        };
    }

    /// <summary>Attaches cursor-tracked radial specular shine from <paramref name="host"/> onto <paramref name="shineLayer"/>.</summary>
    public static IDisposable AttachCursorShine(FrameworkElement host, Border shineLayer)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(shineLayer);

        shineLayer.IsHitTestVisible = false;
        RadialGradientBrush brush = CreateShine();
        shineLayer.Background = brush;

        void OnMouseMove(object sender, MouseEventArgs e)
        {
            if (host.ActualWidth <= 1.0)
                return;

            double x = LiquidSpring.Sat(e.GetPosition(host).X / host.ActualWidth);
            if(Math.Abs(brush.Center.X-x)<0.016)return;

            if (!IsHighContrast && LiquidSpring.MotionEnabled)
            {
                var pt = new Point(x, 1.0);
                brush.Center = pt;
                brush.GradientOrigin = pt;
            }
        }

        void OnThemeChanged()
        {
            if (shineLayer.Dispatcher.HasShutdownStarted)
                return;
            shineLayer.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                brush = CreateShine();
                shineLayer.Background = brush;
            }));
        }

        host.MouseMove += OnMouseMove;
        ThemePalette.Changed += OnThemeChanged;

        return new CallbackDisposable(() =>
        {
            host.MouseMove -= OnMouseMove;
            ThemePalette.Changed -= OnThemeChanged;
        });
    }

    /// <summary>Attaches a dynamic top/bottom opacity fade mask to a <see cref="ScrollViewer"/>.
    /// Automatically removes the mask in High Contrast mode or when content is not scrollable.</summary>
    public static IDisposable AttachScrollFadeMask(
        ScrollViewer scrollViewer,
        double fadeBand = 0.045,
        double rampPixels = 12.0)
    {
        ArgumentNullException.ThrowIfNull(scrollViewer);

        double band = Math.Clamp(fadeBand, 0.01, 0.2);
        double ramp = Math.Max(1.0, rampPixels);

        var near = new GradientStop(Colors.White, 0.0);
        var far = new GradientStop(Colors.White, 1.0);
        var mask = new LinearGradientBrush
        {
            StartPoint = new Point(0.0, 0.0),
            EndPoint = new Point(0.0, 1.0)
        };
        mask.GradientStops.Add(near);
        mask.GradientStops.Add(new GradientStop(Colors.White, band));
        mask.GradientStops.Add(new GradientStop(Colors.White, 1.0 - band));
        mask.GradientStops.Add(far);

        byte? lastTopAlpha = null;
        byte? lastBottomAlpha = null;
        bool maskApplied = false;

        void UpdateMask()
        {
            if (IsHighContrast || scrollViewer.ScrollableHeight < 1.0)
            {
                if (maskApplied || scrollViewer.OpacityMask is not null)
                {
                    scrollViewer.OpacityMask = null;
                    maskApplied = false;
                    lastTopAlpha = null;
                    lastBottomAlpha = null;
                }
                return;
            }

            byte topAlpha = (byte)(255 - (int)(180.0 * LiquidSpring.Smooth(scrollViewer.VerticalOffset / ramp)));
            byte bottomAlpha = (byte)(255 - (int)(180.0 * LiquidSpring.Smooth((scrollViewer.ScrollableHeight - scrollViewer.VerticalOffset) / ramp)));
            if (maskApplied && lastTopAlpha == topAlpha && lastBottomAlpha == bottomAlpha)
                return;

            lastTopAlpha = topAlpha;
            lastBottomAlpha = bottomAlpha;
            near.Color = Color.FromArgb(topAlpha, 255, 255, 255);
            far.Color = Color.FromArgb(bottomAlpha, 255, 255, 255);
            if (!maskApplied)
            {
                scrollViewer.OpacityMask = mask;
                maskApplied = true;
            }
        }

        void OnScrollChanged(object sender, ScrollChangedEventArgs e) => UpdateMask();
        void OnThemeChanged()
        {
            if (!scrollViewer.Dispatcher.HasShutdownStarted)
                scrollViewer.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(UpdateMask));
        }

        scrollViewer.ScrollChanged += OnScrollChanged;
        ThemePalette.Changed += OnThemeChanged;
        UpdateMask();

        return new CallbackDisposable(() =>
        {
            scrollViewer.ScrollChanged -= OnScrollChanged;
            ThemePalette.Changed -= OnThemeChanged;
            scrollViewer.OpacityMask = null;
        });
    }

    static LinearGradientBrush CreateFrozenLinear(params (Color Color, double Offset)[] stops)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0.0, 0.0),
            EndPoint = new Point(0.0, 1.0)
        };
        foreach (var (color, offset) in stops)
            brush.GradientStops.Add(new GradientStop(color, offset));
        brush.Freeze();
        return brush;
    }

    static SolidColorBrush CreateFrozenSolid(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    sealed class CallbackDisposable(Action onDispose) : IDisposable
    {
        Action? callback = onDispose;

        public void Dispose()
        {
            Interlocked.Exchange(ref callback, null)?.Invoke();
        }
    }
}
