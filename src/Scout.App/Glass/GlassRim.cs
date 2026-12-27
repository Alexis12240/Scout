using System;
using System.Windows;
using System.Windows.Media;

namespace Scout.Glass;

/// <summary>The edge of an island at rest: a dark line on its sides, light along the bottom and a faint line
/// on top. The same formula as the edge in <see cref="GlassShader"/>, drawn as strokes for the pieces without a lens
/// and for when the desktop behind cannot be read.</summary>
public sealed class GlassRim : FrameworkElement
{
    // A Gaussian line of that width covers the same as a stroke this many times wider.
    const double Stroke = 1.7724539;
    const int Steps = 8;

    /// <summary>Light on the upper edge of the bar, which is black there, and of the other islands.</summary>
    internal const double BarTop = 0.18, PanelTop = 0.3;

    public double Radius { get; set; } = 19;

    /// <summary>Light on the upper edge. Fainter on the bar, which is black there, but enough to tell it from a black desktop.</summary>
    public double Top { get; set; } = BarTop;

    double light = 1.0;
    bool flat;

    /// <summary>How much of its light is lit; the dark line on the sides stays.</summary>
    public double Light
    {
        get => light;
        set
        {
            if (light == value)
                return;
            light = value;
            InvalidateVisual();
        }
    }

    /// <summary>Light on the edge over an almost black desktop, where the edge is all there is of the island.</summary>
    internal const double OverBlack = 1.3;

    public static readonly DependencyProperty BoostProperty = DependencyProperty.Register(nameof(Boost), typeof(double), typeof(GlassRim),
        new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>What the desktop behind adds to the light: 1, or up to <see cref="OverBlack"/>.</summary>
    public double Boost
    {
        get => (double)GetValue(BoostProperty);
        set => SetValue(BoostProperty, value);
    }

    /// <summary>One even and faint line, for the solid material that takes the place of the glass.</summary>
    public bool Flat
    {
        get => flat;
        set
        {
            if (flat == value)
                return;
            flat = value;
            InvalidateVisual();
        }
    }

    static readonly Pen FlatLine = MakeFlatLine();
    static Pen MakeFlatLine()
    {
        var pen = new Pen(new SolidColorBrush(Color.FromArgb(46, 255, 255, 255)), 1.0); // 18 %
        pen.Freeze();
        return pen;
    }

    public GlassRim()
    {
        IsHitTestVisible = false;
        Focusable = false;
    }

    /// <summary>Sets how much of the edge is seen, and draws it again in case the contrast mode changed.</summary>
    public void Show(double opacity)
    {
        Opacity = opacity;
        InvalidateVisual();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (LiquidBrushes.IsHighContrast || ActualWidth < 8 || ActualHeight < 8)
            return;
        if (flat)
        {
            double r = Math.Max(0.0, Math.Min(Radius, Math.Min(ActualWidth, ActualHeight) * 0.5) - 0.5);
            dc.DrawRoundedRectangle(null, FlatLine, new Rect(0.5, 0.5, ActualWidth - 1.0, ActualHeight - 1.0), r, r);
            return;
        }
        double lit = light * Boost;
        Line(dc, 0.35, 0.45, Colors.Black, y => 0.8 * Math.Clamp(1.0 + 1.6 * Math.Min(y, 0.0), 0.0, 1.0) * (1.0 - y * y));
        Line(dc, 1.3, 0.5, Colors.White, y => lit * 0.16 * (1.0 - Math.Abs(y)));
        Line(dc, 0.7, 0.45, Colors.White, y => lit * (y > 0.0 ? 0.62 * Math.Pow(y, 1.4) : Top * y * y));
    }

    /// <param name="opacity">Opacity for the vertical part of the outward normal: -1 on top, 0 on the sides, 1 at the bottom.</param>
    void Line(DrawingContext dc, double depth, double width, Color color, Func<double, double> opacity)
    {
        double height = ActualHeight, radius = Math.Min(Radius, Math.Min(ActualWidth, height) * 0.5);
        var brush = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = new Point(),
            EndPoint = new Point(0, height)
        };
        // On a rounded corner the normal turns evenly with the height, so a vertical gradient follows it exactly.
        for (int i = 0; i <= Steps; i++)
        {
            double y = i / (double)Steps;
            Add(radius * y, y - 1.0);
            Add(height - radius * (1.0 - y), y);
        }
        brush.Freeze();
        var pen = new Pen(brush, width * Stroke);
        pen.Freeze();
        double r = Math.Max(0.0, radius - depth);
        dc.DrawRoundedRectangle(null, pen, new Rect(depth, depth, ActualWidth - depth * 2, height - depth * 2), r, r);

        void Add(double at, double normal) => brush.GradientStops.Add(new GradientStop(
            Color.FromArgb((byte)Math.Round(255.0 * Math.Clamp(opacity(normal), 0.0, 1.0)), color.R, color.G, color.B), at / height));
    }
}
