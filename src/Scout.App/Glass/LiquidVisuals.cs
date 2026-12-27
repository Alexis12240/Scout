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

/// <summary>6-substep spring physics and analytic capsule geometry helpers for Scout Liquid Glass.
/// Honors Reduced Motion, <see cref="SystemParameters.ClientAreaAnimation"/>, and High Contrast.</summary>
public static class LiquidSpring
{
    /// <summary>True when liquid spring animations are permitted by OS and Scout settings.</summary>
    public static bool MotionEnabled => Motion.Enabled;

    /// <summary>Clamps <paramref name="value"/> to [0, 1].</summary>
    public static double Sat(double value) => value < 0.0 ? 0.0 : value > 1.0 ? 1.0 : value;

    /// <summary>Cubic Hermite smoothstep on [0, 1].</summary>
    public static double Smooth(double t)
    {
        t = Sat(t);
        return t * t * (3.0 - 2.0 * t);
    }

    /// <summary>Longest step a spring takes at once: after a lost frame it goes on instead of jumping past its target.</summary>
    const double LongestStep = 0.045;

    /// <summary>Moves a value towards its target, which may change at any moment. Without movement it gets there at once.</summary>
    /// <param name="dt">Real seconds since the last step.</param>
    public static void Step(ref double position, ref double velocity, double target, Spring spring, double dt)
    {
        if (!MotionEnabled)
        {
            position = target;
            velocity = 0.0;
            return;
        }
        double left = Math.Clamp(dt, 0.001, LongestStep), stiffness = spring.Stiffness, damping = spring.Damping;
        int steps = (int)Math.Ceiling(left * 480.0);
        double h = left / steps;
        for (int i = 0; i < steps; i++)
        {
            velocity += (stiffness * (target - position) - damping * velocity) * h;
            position += velocity * h;
        }
        if (Math.Abs(position - target) < 0.0005 && Math.Abs(velocity) < 0.01)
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

    const byte MenuGlassAlpha = 246, MenuGlassLevel = 24;

    /// <summary>What replaces the glass in high contrast, or when the user turned transparency off.</summary>
    static Brush? Solid => IsHighContrast ? CreateFrozenSolid(SystemColors.WindowColor) : ThemePalette.Plain ? CreateFrozenSolid(ThemePalette.PlainColor) : null;

    /// <summary>Tint of the search bar for the user's setting (0..100).</summary>
    public static Brush CreateBarGlass(int tintPercent) => Solid ?? BlackGlass.Bar(tintPercent);

    /// <summary>Tint of the widgets.</summary>
    public static Brush CreateWidgetsGlass(int tintPercent) => Solid ?? BlackGlass.Widgets(tintPercent);

    /// <summary>Tint of the lists, the pages inside them and the player.</summary>
    public static Brush CreatePanelGlass(int tintPercent) => Solid ?? BlackGlass.Panel(tintPercent);

    /// <summary>Tint of a menu that floats over the results. Nearly solid: it cannot blur what is behind, and rows of text
    /// showing through its own rows are hard to read. Grey, not black, so that it stands out from the panel under it.</summary>
    public static Brush CreateMenuGlass()
    {
        if (IsHighContrast)
            return CreateFrozenSolid(SystemColors.WindowColor);
        if (ThemePalette.Plain)
            return CreateFrozenSolid(Color.FromRgb(0x2C, 0x2C, 0x2C));
        var color = Color.FromArgb(MenuGlassAlpha, MenuGlassLevel, MenuGlassLevel, MenuGlassLevel);
        return CreateFrozenLinear((color, 0.0), (color, 1.0));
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
    /// <summary>What takes the place of the glass when nothing behind it is read: almost solid, and dark like the glass.</summary>
    /// <param name="unread">The desktop cannot be read, instead of not wanting transparency: a little more solid.</param>
    /// <param name="plain">Without transparency; not given, what all of Scout has now.</param>
    public static Brush CreateFrost(bool dark, bool unread = false, bool? plain = null)
    {
        if (plain ?? ThemePalette.Plain)
            return CreateFrozenSolid(IsHighContrast ? SystemColors.WindowColor : ThemePalette.PlainColor);
        return CreateFrozenSolid(dark
            ? unread ? Color.FromArgb(245, 0, 0, 0) : Color.FromArgb(240, 0x0A, 0x0A, 0x0B)
            : Color.FromArgb(250, 247, 247, 247));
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
