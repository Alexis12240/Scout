using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Scout.Glass;

/// <summary>Draws the check of something done from end to end, once, the way it is written by hand.</summary>
internal static class CheckTrace
{
    internal static readonly Duration Time = TimeSpan.FromMilliseconds(250);

    // The middle of the stroke of the drawing, whose box is 24 by 24.
    static readonly Point start = new(4.12, 12.70), turn = new(9.0, 17.59), end = new(20.30, 6.30);
    static readonly double first = (turn - start).Length, whole = first + (end - turn).Length;

    static readonly DependencyProperty DrawnProperty =
        DependencyProperty.RegisterAttached("Drawn", typeof(double), typeof(CheckTrace), new PropertyMetadata(1.0, (d, e) => Show((Path)d, (double)e.NewValue)));

    /// <param name="check">With the drawing of the check already in it.</param>
    internal static void Draw(Path check)
    {
        if (!Motion.Enabled) { Leave(check); return; }
        Leave(check);
        check.Clip = Geometry.Empty;
        // Where the stroke falls is known once it has been laid out.
        check.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (!check.IsVisible) { check.Clip = null; return; }
            check.BeginAnimation(DrawnProperty, new DoubleAnimation(0, 1, Time) { EasingFunction = SmoothEase.Shared, FillBehavior = FillBehavior.Stop });
        });
    }

    /// <summary>The path holds another drawing now, and it is seen whole.</summary>
    internal static void Leave(Path icon)
    {
        icon.BeginAnimation(DrawnProperty, null);
        icon.Clip = null;
    }

    static void Show(Path check, double part) => check.Clip = part >= 1.0 ? null : Until(part, check.GeometryTransform.Value);

    /// <summary>What there is of the stroke at one moment.</summary>
    internal static Geometry Until(double part, Matrix place)
    {
        double length = whole * Math.Clamp(part, 0.0, 1.0);
        if (length <= 0.0) return Geometry.Empty;
        // It begins a little before the drawing, so the first corner is not cut.
        var line = new PathFigure { StartPoint = start - (turn - start) / first, IsFilled = false };
        line.Segments.Add(new LineSegment(length < first ? start + (turn - start) * (length / first) : turn, true));
        if (length > first) line.Segments.Add(new LineSegment(turn + (end - turn) * ((length - first) / (whole - first)), true));
        // Wider than the drawing: the clip only decides how far it goes.
        var stroke = new PathGeometry([line]).GetWidenedPathGeometry(new Pen(Brushes.Black, 3.2) { LineJoin = PenLineJoin.Miter });
        stroke.Transform = new MatrixTransform(place);
        stroke.Freeze();
        return stroke;
    }
}
