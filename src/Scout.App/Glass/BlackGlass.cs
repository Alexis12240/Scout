using System;
using System.Windows;
using System.Windows.Media;

namespace Scout.Glass;

/// <summary>The black gradient of every piece of glass. All of them start equally dark at the top; they only differ in how
/// far they open towards the bottom, which is as much as their own text allows.</summary>
internal static class BlackGlass
{
    // Alpha (0-255) of pure black, and where it applies from the top. 240 is 94 %: some colour still comes through.
    static readonly (byte Alpha, double Offset)[] BarStops =
        [(240, 0.0), (240, 0.30), (233, 0.40), (219, 0.50), (197, 0.60), (184, BarTextBottom), (145, 0.80), (103, 0.90), (56, 1.0)];

    // The list fills the whole height, so the panel cannot open as far as the bar.
    static readonly (byte Alpha, double Offset)[] PanelStops =
        [(240, 0.0), (240, 0.18), (227, 0.40), (204, 0.70), (189, 1.0)];

    static readonly (byte Alpha, double Offset)[] WidgetsStops =
        [(240, 0.0), (240, 0.18), (219, 0.40), (183, 0.70), (158, 1.0)];

    /// <summary>Share of the bar's height, from the top, that has text and icons over it.</summary>
    internal const double BarTextBottom = 0.68;

    /// <summary>Tint setting at which the glass looks as designed.</summary>
    internal const int DesignedTint = 60;

    internal static LinearGradientBrush Bar(int tint) => Make(BarStops, tint);
    internal static LinearGradientBrush Panel(int tint) => Make(PanelStops, tint);
    internal static LinearGradientBrush Widgets(int tint) => Make(WidgetsStops, tint);

    /// <summary>Tint of a whole window. The dark top is measured in DIPs, the height of its title: as a share of the
    /// height it would grow with the window until it looked like a slab.</summary>
    internal static LinearGradientBrush Window(int tint, double height)
    {
        height = double.IsFinite(height) ? Math.Max(height, 1.0) : 1.0;
        return Make(
            [(240, 0.0), (240, Math.Min(40.0 / height, 0.20)), (219, Math.Min(110.0 / height, 0.40)), (179, 0.50), (140, 0.75), (140, 1.0)],
            tint);
    }

    internal static byte ScaleAlpha(byte alpha, int tint)
    {
        double t = Math.Clamp(tint, 0, 100);
        double scaled = t >= DesignedTint
            ? alpha + (255.0 - alpha) * (t - DesignedTint) / (100.0 - DesignedTint)
            : alpha * (0.35 + 0.65 * t / DesignedTint);
        return (byte)Math.Round(scaled);
    }

    static LinearGradientBrush Make((byte Alpha, double Offset)[] stops, int tint)
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        foreach (var (alpha, offset) in stops)
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(ScaleAlpha(alpha, tint), 0, 0, 0), offset));
        brush.Freeze();
        return brush;
    }
}
