using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace Scout.Glass;

/// <summary>A piece of the bar's glass over an invented scene, for the settings: the same shader, the same blur and the same
/// sums as the bar with the values it is given. It only draws the glass; what goes over it is somebody else's.</summary>
public sealed class GlassSample : Decorator
{
    /// <summary>Room around the piece that is read, so that its blur takes in what is next to it.</summary>
    const double Around = 12.0;

    static DependencyProperty Register<T>(string name, T value) => DependencyProperty.Register(name, typeof(T), typeof(GlassSample),
        new FrameworkPropertyMetadata(value, (o, _) => ((GlassSample)o).Refresh()));

    public static readonly DependencyProperty SceneProperty = Register<FrameworkElement?>(nameof(Scene), null);
    public static readonly DependencyProperty BackdropTintProperty = Register(nameof(BackdropTint), BlackGlass.DesignedTint);
    public static readonly DependencyProperty LiquidGlassIntensityProperty = Register(nameof(LiquidGlassIntensity), 90);
    public static readonly DependencyProperty GlassReliefProperty = Register(nameof(GlassRelief), GlassChoice.DesignedRelief);
    public static readonly DependencyProperty UseBackdropProperty = Register(nameof(UseBackdrop), true);
    public static readonly DependencyProperty FrostFromDesktopProperty = Register(nameof(FrostFromDesktop), false);

    /// <summary>What is behind. It shares a parent with the sample, does not contain it, and goes on a little past its edges.</summary>
    public FrameworkElement? Scene { get => (FrameworkElement?)GetValue(SceneProperty); set => SetValue(SceneProperty, value); }

    // The names and the 0 to 100 of the settings.
    public int BackdropTint { get => (int)GetValue(BackdropTintProperty); set => SetValue(BackdropTintProperty, value); }
    public int LiquidGlassIntensity { get => (int)GetValue(LiquidGlassIntensityProperty); set => SetValue(LiquidGlassIntensityProperty, value); }
    public int GlassRelief { get => (int)GetValue(GlassReliefProperty); set => SetValue(GlassReliefProperty, value); }
    public bool UseBackdrop { get => (bool)GetValue(UseBackdropProperty); set => SetValue(UseBackdropProperty, value); }
    public bool FrostFromDesktop { get => (bool)GetValue(FrostFromDesktopProperty); set => SetValue(FrostFromDesktopProperty, value); }

    /// <summary>Off, tint and edge without the lens. A picture taken of a window leaves out what the graphics card bends, and
    /// the sample would not be in it.</summary>
    internal bool Lens { get; init; } = true;

    readonly GlassRim rim = new();

    // The bar bends a copy of the desktop that is already blurred; this is that copy. BlurEffect takes three sigmas.
    readonly Rectangle copy = new() { Effect = new BlurEffect { Radius = BackdropCopy.Blur * 3.0, RenderingBias = RenderingBias.Quality } };
    VisualBrush? behind;
    (FrameworkElement? Scene, Rect Area) shown;
    GlassLook look;

    public GlassSample()
    {
        IsHitTestVisible = false;
        Child = rim;
        Loaded += (_, _) => { ThemePalette.Changed += Refresh; Refresh(); };
        Unloaded += (_, _) => { ThemePalette.Changed -= Refresh; Leave(); };
        LayoutUpdated += (_, _) => Follow();
    }

    void Leave()
    {
        Effect = null;
        behind = null;
        copy.Fill = null;
        shown = default;
    }

    void Refresh()
    {
        look = new GlassChoice(BackdropTint, LiquidGlassIntensity, GlassRelief, UseBackdrop, FrostFromDesktop)
            .Look(LiquidBrushes.IsHighContrast, WindowMaterial.TransparencyEnabled, unread: false);
        rim.Flat = look.Frosted;
        rim.Show(look.Edge);
        shown = default;
        Follow();
        InvalidateVisual();
    }

    Brush Tint => look.Contrast ? LiquidBrushes.CreateBarGlass(BackdropTint)
        : look.Frosted ? LiquidBrushes.CreateFrost(true, unread: false, plain: !UseBackdrop) : BlackGlass.Bar(BackdropTint);

    /// <summary>Points the lens at the piece of the scene that is right behind.</summary>
    void Follow()
    {
        if (!IsLoaded || !IsVisible || ActualWidth < 1 || ActualHeight < 1)
            return;
        if (!look.Live || Scene is not { } scene)
        {
            if (behind is null)
                return;
            Leave();
            rim.Visibility = Visibility.Visible;
            InvalidateVisual();
            return;
        }
        var area = TransformToVisual(scene).TransformBounds(new Rect(RenderSize));
        if (shown == (scene, area))
            return;
        shown = (scene, area);

        var wide = area;
        wide.Inflate(Around, Around);
        copy.Fill = new VisualBrush(scene) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = wide, Stretch = Stretch.Fill };
        copy.Measure(wide.Size);
        copy.Arrange(new Rect(wide.Size));
        behind = new VisualBrush(copy) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(Around, Around, area.Width, area.Height), Stretch = Stretch.Fill };

        // Like the bar, too little intensity to bend does without the shader.
        var shader = Lens && look.Power > 0 ? LiquidGlassEffect.TryGetSharedShader(out _) : null;
        if (shader is null)
            Effect = null;
        else
        {
            var material = new GlassMaterial(Tint, BackdropCopy.Blur, look.Edge, rim.Top, 0.0, GlassLayers.CapsuleSides, default, GlassPresence.Full);
            var glass = Effect as LiquidGlassEffect ?? new LiquidGlassEffect(shader);
            glass.Input = behind;
            glass.Show(new IslandGlass(IslandPose.Rest(new Rect(RenderSize), ActualHeight / 2), material),
                new GlassOptics(look.Power / 100.0, LiquidGlassEffect.DefaultDispersion), VisualTreeHelper.GetDpi(this).DpiScaleX);
            Effect = glass;
        }
        rim.Visibility = shader is null ? Visibility.Visible : Visibility.Hidden;
        InvalidateVisual();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        double radius = info.NewSize.Height / 2;
        rim.Radius = radius;
        // The shader leaves the outline to this clip, which smooths it.
        Clip = new RectangleGeometry(new Rect(info.NewSize), radius, radius);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var area = new Rect(RenderSize);
        if (Effect is not null)
        {
            dc.DrawRectangle(Brushes.White, null, area); // The shader paints over it.
            return;
        }
        if (behind is not null)
            dc.DrawRectangle(behind, null, area);
        double line = look.Border.Left;
        var edge = line > 0.0 ? new Pen(LiquidBrushes.CreateGlassBorder(), line) : null;
        area.Inflate(-line / 2, -line / 2);
        dc.DrawRoundedRectangle(Tint, edge, area, area.Height / 2, area.Height / 2);
    }
}
