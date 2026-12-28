using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Scout.Glass;

/// <summary>Two rings that open around the microphone with the voice, so it is seen that it hears. In silence there are none.</summary>
internal sealed class MicRings : FrameworkElement
{
    // There is another button on each side: any wider, they would go over its icon.
    internal const double Near = 0.32, Far = 0.62;
    const double Thickness = 1.5, FarLight = 0.55;

    readonly FrameworkElement button;
    readonly SpringRun run;

    MicRings(FrameworkElement button)
    {
        this.button = button;
        IsHitTestVisible = false;
        run = new(_ => InvalidateVisual(), near: 0.004);
    }

    /// <summary>What is seen of the voice now, 0 to 1.</summary>
    internal double Open => Math.Max(0, run.At);

    /// <summary>Puts them in the row of the button, under it.</summary>
    internal static MicRings Around(FrameworkElement button)
    {
        var rings = new MicRings(button);
        var row = (Panel)button.Parent;
        Grid.SetColumn(rings, Grid.GetColumn(button)); Grid.SetRow(rings, Grid.GetRow(button));
        row.Children.Insert(row.Children.IndexOf(button), rings);
        return rings;
    }

    /// <param name="level">Of the voice, 0 to 1.</param>
    internal void Hear(double level)
    {
        level = Motion.Enabled ? Math.Clamp(level, 0, 1) : 0;
        if (level == 0 && Open == 0 && !run.Running) return;
        run.To(level, Spring.Response, run.At);
    }

    /// <summary>It stopped listening.</summary>
    internal void Rest()
    {
        if (Open == 0 && !run.Running) return;
        if (Motion.Enabled && IsVisible) { run.To(0, Spring.Shape with { Bounce = 0 }, run.At); return; }
        run.To(0, Spring.Response, run.At); run.Step(10);
    }

    /// <summary>Radius and light of each ring for a button of that size.</summary>
    internal static ((double Radius, double Light) Near, (double Radius, double Light) Far) Shape(double size, double open) =>
        ((size / 2 * (1 + open * Near), open), (size / 2 * (1 + open * Far), open * FarLight));

    protected override void OnRender(DrawingContext drawing)
    {
        double open = Open;
        if (open < 0.01 || TryFindResource("Accent") is not Brush brush || button.ActualWidth <= 0) return;
        // The button also has margins of its own inside its place.
        var centre = new Point(RenderSize.Width / 2 + (button.Margin.Left - button.Margin.Right) / 2, RenderSize.Height / 2 + (button.Margin.Top - button.Margin.Bottom) / 2);
        var (near, far) = Shape(Math.Min(button.ActualWidth, button.ActualHeight), open);
        var pen = new Pen(brush, Thickness);
        foreach (var (radius, light) in new[] { near, far })
        {
            drawing.PushOpacity(Math.Clamp(light, 0, 1));
            drawing.DrawEllipse(null, pen, centre, radius, radius);
            drawing.Pop();
        }
    }
}
