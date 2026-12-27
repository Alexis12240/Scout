using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Scout.Glass;

/// <summary>Clear glass for a control that floats over a video: it bends the picture that is right behind it, with the same
/// shader as the bar. It goes behind the icon and never holds it, so the drawing is not bent. Only over video or photographs.</summary>
public sealed class VideoGlass : Decorator
{
    /// <summary>Hardly any blur, in DIPs: what is behind stays in sight.</summary>
    const double Blur = 0.8;

    /// <summary>More light on top than the islands, because there is almost no tint.</summary>
    const double Top = 0.42;

    /// <summary>Without the lens nothing separates the control from the picture, so it is never clearer than this.</summary>
    const double PlainTint = 0.30;

    /// <summary>What is behind: the video with its dark layer, together. It is inherited, so the container of the controls sets it once.</summary>
    public static readonly DependencyProperty SceneProperty = DependencyProperty.RegisterAttached("Scene", typeof(FrameworkElement), typeof(VideoGlass),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.Inherits));
    public static FrameworkElement? GetScene(DependencyObject o) => (FrameworkElement?)o.GetValue(SceneProperty);
    public static void SetScene(DependencyObject o, FrameworkElement? value) => o.SetValue(SceneProperty, value);

    /// <summary>How much black it carries: 0.15 under a large icon, 0.36 under text.</summary>
    public static readonly DependencyProperty TintProperty = DependencyProperty.Register(nameof(Tint), typeof(double), typeof(VideoGlass),
        new FrameworkPropertyMetadata(0.15, FrameworkPropertyMetadataOptions.AffectsRender));
    public double Tint { get => (double)GetValue(TintProperty); set => SetValue(TintProperty, value); }

    readonly GlassRim rim = new() { Top = Top };
    VisualBrush? behind;
    (Rect Area, double Scale, double Tint) shown;

    public VideoGlass()
    {
        IsHitTestVisible = false;
        Child = rim;
        LayoutUpdated += (_, _) => Follow();
        Unloaded += (_, _) => Leave();
    }

    void Leave()
    {
        Effect = null;
        behind = null;
        shown = default;
        rim.Visibility = Visibility.Visible;
    }

    /// <summary>Points the lens at the piece of video that is right behind.</summary>
    void Follow()
    {
        if (!IsVisible || ActualWidth < 1 || ActualHeight < 1 || GetScene(this) is not { } scene)
            return;
        if (LiquidBrushes.IsHighContrast || LiquidGlassEffect.TryGetSharedShader(out _) is not { } shader)
        {
            if (Effect is not null)
            {
                Leave();
                InvalidateVisual();
            }
            return;
        }
        var area = TransformToVisual(scene).TransformBounds(new Rect(RenderSize));
        var now = (area, VisualTreeHelper.GetDpi(this).DpiScaleX, Tint);
        if (behind is not null && now == shown)
            return;
        shown = now;
        behind ??= new VisualBrush(scene) { ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill };
        behind.Viewbox = area;
        var tint = new SolidColorBrush(Color.FromArgb((byte)Math.Round(255 * Tint), 0, 0, 0));
        tint.Freeze();
        // The shader takes away the blur that the copy of the desktop already has. A video has none.
        var material = new GlassMaterial(tint, Math.Sqrt(Blur * Blur + BackdropCopy.Blur * BackdropCopy.Blur), 1, Top, 0, 0, default, GlassPresence.Full);
        var glass = Effect as LiquidGlassEffect ?? new LiquidGlassEffect(shader);
        glass.Input = behind;
        glass.Show(new IslandGlass(IslandPose.Rest(new Rect(RenderSize), ActualHeight / 2), material),
            new GlassOptics(GlassOptics.FullLensPower, LiquidGlassEffect.DefaultDispersion), now.DpiScaleX);
        if (Effect is null)
        {
            Effect = glass;
            rim.Visibility = Visibility.Collapsed;
            InvalidateVisual();
        }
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
        double radius = area.Height / 2;
        if (LiquidBrushes.IsHighContrast)
        {
            area.Inflate(-0.5, -0.5);
            dc.DrawRoundedRectangle(Brushes.Black, new Pen(Brushes.White, 1), area, radius, radius);
            return;
        }
        dc.DrawRoundedRectangle(new SolidColorBrush(Colors.Black) { Opacity = Math.Max(Tint, PlainTint) }, null, area, radius, radius);
    }
}
