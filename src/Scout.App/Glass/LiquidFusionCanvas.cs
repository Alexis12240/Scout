using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Scout.Glass;

/// <summary>
/// Draws every island as a single body of glass while any of them is separating or merging. It lies under the islands'
/// content; the islands hide their own glass meanwhile. Costs nothing at rest: it is hidden.
/// </summary>
public sealed class LiquidFusionCanvas : FrameworkElement
{
    /// <summary>Space around the islands for their shadow.</summary>
    const double Outset = 10.0;
    const int RampRows = 128;

    readonly Border host = new() { IsHitTestVisible = false, Focusable = false };
    readonly ImageBrush sceneCrop = LiquidBackdropCapture.CreateSceneBrush();
    readonly Brush?[] rampSources = new Brush?[4];
    LiquidFusionEffect? effect;

    public LiquidFusionCanvas()
    {
        IsHitTestVisible = false;
        Focusable = false;
        Visibility = Visibility.Hidden;
        AddVisualChild(host);
    }

    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index) => host;
    protected override Size MeasureOverride(Size available) => new();

    protected override Size ArrangeOverride(Size size)
    {
        var bounds = new Rect(-Outset, -Outset, size.Width + Outset * 2, size.Height + Outset * 2);
        host.Measure(bounds.Size);
        host.Arrange(bounds);
        return size;
    }

    /// <summary>True when this machine can draw the joined glass; otherwise islands appear without it.</summary>
    public bool Prepare()
    {
        if (LiquidBrushes.IsHighContrast)
            return false;
        effect ??= LiquidFusionEffect.TryCreate(out _);
        if (effect is null)
            return false;
        host.Effect = effect;
        return true;
    }

    /// <summary>Sets the tints of bar, player and panel, and the polish common to all. Rebuilt only when one changes.</summary>
    public void SetTints(Brush? bar, Brush? player, Brush? panel, Brush? polish)
    {
        if (effect is null || (ReferenceEquals(rampSources[0], bar) && ReferenceEquals(rampSources[1], player)
            && ReferenceEquals(rampSources[2], panel) && ReferenceEquals(rampSources[3], polish)))
            return;
        rampSources[0] = bar;
        rampSources[1] = player;
        rampSources[2] = panel;
        rampSources[3] = polish;
        // Three columns per island, so filtering at a column's centre never mixes in its neighbours.
        int[] pixels = new int[9 * RampRows];
        for (int row = 0; row < RampRows; row++)
        {
            double v = (row + 0.5) / RampRows;
            Color shine = Sample(polish, v);
            for (int column = 0; column < 9; column++)
            {
                Color tint = Sample(rampSources[column / 3], v);
                double keep = 1.0 - shine.A / 255.0;
                double a = shine.A + tint.A * keep;
                double Channel(byte top, byte below) => top * shine.A / 255.0 + below * tint.A / 255.0 * keep;
                pixels[row * 9 + column] = (int)Math.Round(a) << 24 | (int)Math.Round(Channel(shine.R, tint.R)) << 16
                    | (int)Math.Round(Channel(shine.G, tint.G)) << 8 | (int)Math.Round(Channel(shine.B, tint.B));
            }
        }
        var bitmap = BitmapSource.Create(9, RampRows, 96, 96, PixelFormats.Pbgra32, null, pixels, 36);
        bitmap.Freeze();
        var brush = new ImageBrush(bitmap) { Stretch = Stretch.Fill };
        brush.Freeze();
        effect.Ramp = brush;
    }

    static Color Sample(Brush? brush, double v)
    {
        if (brush is SolidColorBrush solid)
            return solid.Color;
        if (brush is not GradientBrush { GradientStops.Count: > 0 } gradient)
            return Colors.Transparent;
        GradientStop? below = null, above = null;
        foreach (var stop in gradient.GradientStops)
        {
            if (stop.Offset <= v && (below is null || stop.Offset >= below.Offset))
                below = stop;
            if (stop.Offset >= v && (above is null || stop.Offset < above.Offset))
                above = stop;
        }
        if (below is null || above is null || above.Offset <= below.Offset)
            return (below ?? above)!.Color;
        double t = (v - below.Offset) / (above.Offset - below.Offset);
        byte Mix(byte from, byte to) => (byte)Math.Round(from + (to - from) * t);
        return Color.FromArgb(Mix(below.Color.A, above.Color.A), Mix(below.Color.R, above.Color.R),
            Mix(below.Color.G, above.Color.G), Mix(below.Color.B, above.Color.B));
    }

    /// <summary>Shows the islands in the given poses.</summary>
    public void Render(LiquidBackdropCapture? backdrop, in IslandPose bar, in IslandPose player, in IslandPose panel, double rimOpacity)
    {
        if (effect is null)
            return;
        if (Visibility != Visibility.Visible)
            Visibility = Visibility.Visible;
        RefreshScene(backdrop);
        effect.Configure(
            new Size(ActualWidth + Outset * 2, ActualHeight + Outset * 2),
            VisualTreeHelper.GetDpi(this).DpiScaleX,
            new Vector(Outset, Outset),
            bar, player, panel,
            (backdrop?.Power ?? 0) * 0.01,
            backdrop is { Prism: true } ? backdrop.Dispersion : 0.0,
            backdrop?.LightX ?? 0.5,
            backdrop?.Relief ?? 0.0,
            rimOpacity);
    }

    /// <summary>Follows the desktop behind the islands between animation frames.</summary>
    public void RefreshScene(LiquidBackdropCapture? backdrop)
    {
        if (Visibility != Visibility.Visible)
            return;
        var bounds = new Rect(-Outset, -Outset, ActualWidth + Outset * 2, ActualHeight + Outset * 2);
        Brush? scene = backdrop?.TryCropScene(this, sceneCrop, bounds) == true ? sceneCrop : Brushes.Transparent;
        if (!ReferenceEquals(host.Background, scene))
            host.Background = scene;
    }

    public void Hide()
    {
        if (Visibility == Visibility.Hidden)
            return;
        Visibility = Visibility.Hidden;
        host.Background = null;
        sceneCrop.ImageSource = null;
    }
}
