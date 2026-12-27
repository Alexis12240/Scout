using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Scout.Setup;

/// <summary>What does not fit dissolves at the edge instead of being cut: the same curve the lists of Scout use.
/// The mask goes on the content only, so the scroll bar keeps its full strength.</summary>
internal static class ScrollFade
{
    const double Band = 24;
    static readonly (double At, double Veil)[] Curve = { (0, 1), (.25, .86), (.45, .62), (.60, .36), (.75, .14), (1, 0) };

    internal static void Attach(Window window) =>
        window.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) =>
        {
            if (e.OriginalSource is ScrollViewer viewer) Update(viewer);
        }));

    static void Update(ScrollViewer viewer)
    {
        if (viewer.Template?.FindName("PART_ScrollContentPresenter", viewer) is not ScrollContentPresenter content) return;
        double length = content.ActualHeight, above = viewer.VerticalOffset, below = viewer.ScrollableHeight - above;
        if (SystemParameters.HighContrast || viewer.ScrollableHeight <= 0 || length < Band * 3)
        {
            content.ClearValue(UIElement.OpacityMaskProperty);
            return;
        }
        double start = Math.Clamp(above / Band, 0, 1), end = Math.Clamp(below / Band, 0, 1), band = Band / length;
        var stops = new GradientStopCollection();
        foreach (var (at, veil) in Curve) stops.Add(new GradientStop(Alpha(1 - veil * start), at * band));
        for (int i = Curve.Length - 1; i >= 0; i--) stops.Add(new GradientStop(Alpha(1 - Curve[i].Veil * end), 1 - Curve[i].At * band));
        // Absolute, because the content reaches past the visible part and a relative brush would stretch with it.
        var mask = new LinearGradientBrush(stops) { MappingMode = BrushMappingMode.Absolute, StartPoint = new Point(), EndPoint = new Point(0, length) };
        mask.Freeze();
        content.OpacityMask = mask;
    }

    static Color Alpha(double value) => Color.FromArgb((byte)Math.Round(255 * value), 255, 255, 255);
}
