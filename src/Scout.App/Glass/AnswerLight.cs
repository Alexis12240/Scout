using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Scout.Glass;

/// <summary>The end of an answer: a band of accent light falls from the bar into the results and goes out on the row that
/// holds it. It lies between the glass and the rows, and is collapsed the rest of the time.</summary>
public sealed class AnswerLight : FrameworkElement
{
    const double Seconds = 0.43, Strength = 0.34, HalfBand = 11.0;
    const int Steps = 6;

    static readonly DependencyProperty FallProperty = DependencyProperty.Register("Fall", typeof(double), typeof(AnswerLight),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Radius { get; set; } = 23;
    double target;
    int falls;
    bool falling;

    public AnswerLight()
    {
        IsHitTestVisible = false;
        Focusable = false;
        Visibility = Visibility.Collapsed;
    }

    /// <param name="y">Centre of the row that holds the answer, from the top of the results.</param>
    public void Deliver(double y)
    {
        target = y;
        falling = true;
        int mine = ++falls;
        Visibility = Visibility.Visible;
        var fall = new DoubleAnimation(0.0, 1.0, TimeSpan.FromSeconds(Seconds))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        Timeline.SetDesiredFrameRate(fall, 60);
        fall.Completed += (_, _) =>
        {
            if (mine != falls) return;
            falling = false;
            Visibility = Visibility.Collapsed;
        };
        BeginAnimation(FallProperty, fall, HandoffBehavior.SnapshotAndReplace);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double t = (double)GetValue(FallProperty);
        if (!falling || ActualWidth < 1.0)
            return;
        double strength = Strength * (1.0 - 0.7 * t) * Math.Min(1.0, (1.0 - t) * 5.0);
        var accent = LiquidBrushes.GetAccentColor();
        var brush = new LinearGradientBrush { StartPoint = new Point(), EndPoint = new Point(0, 1) };
        for (int i = -Steps; i <= Steps; i++)
        {
            double x = 2.0 * i / Steps, light = i is -Steps or Steps ? 0.0 : strength * Math.Exp(-x * x);
            brush.GradientStops.Add(new GradientStop(Color.FromArgb((byte)Math.Round(light * 255.0), accent.R, accent.G, accent.B), (x + 2.0) / 4.0));
        }
        brush.Freeze();
        dc.PushClip(new RectangleGeometry(new Rect(RenderSize), Radius, Radius));
        dc.DrawRectangle(brush, null, new Rect(0, t * target - HalfBand * 2.0, ActualWidth, HalfBand * 4.0));
        dc.Pop();
    }
}
