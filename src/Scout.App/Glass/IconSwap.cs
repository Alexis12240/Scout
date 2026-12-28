using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;

namespace Scout.Glass;

/// <summary>An icon that becomes another one: the first goes out of focus while the second comes into it, in the same place, instead
/// of one being taken away and the other put there.</summary>
internal static class IconSwap
{
    internal static readonly TimeSpan Time = TimeSpan.FromMilliseconds(180);
    const double LeaveUntil = 0.55, ArriveFrom = 0.30, Small = 0.7, Blur = 5.0;

    static readonly DependencyProperty LeavingProperty =
        DependencyProperty.RegisterAttached("Leaving", typeof(Leaving), typeof(IconSwap));

    /// <param name="target">A button that has an icon and no text, or the icon itself.</param>
    /// <param name="change">Puts the new icon. It always runs, at once, also when nothing may move.</param>
    internal static void Turn(FrameworkElement target, Action change)
    {
        var icon = Motion.Enabled && target.IsVisible ? target is Button ? IconBend.Icon(target) : target : null;
        if (icon is not { ActualWidth: > 0, ActualHeight: > 0 } || AdornerLayer.GetAdornerLayer(icon) is not { } layer)
        {
            change();
            return;
        }
        (icon.GetValue(LeavingProperty) as Leaving)?.Remove();
        var before = GlassHandOver.Picture(icon, VisualTreeHelper.GetDpi(icon).DpiScaleX);
        change();
        var leaving = new Leaving(icon, before, layer);
        icon.SetValue(LeavingProperty, leaving);
        layer.Add(leaving);
        leaving.Start();
        Arrive(icon);
    }

    /// <summary>The second one, on its own when there was nothing before it.</summary>
    static void Arrive(FrameworkElement icon)
    {
        var blur = new BlurEffect { Radius = 0, RenderingBias = RenderingBias.Performance };
        var scale = new ScaleTransform();
        icon.Effect = blur;
        icon.RenderTransformOrigin = new Point(0.5, 0.5);
        icon.RenderTransform = scale;
        var clear = Part(Blur, 0, ArriveFrom, 1.0);
        clear.Completed += (_, _) =>
        {
            // Touched again in the meantime, the effect is already the next one's.
            if (ReferenceEquals(icon.Effect, blur)) icon.Effect = null;
            if (ReferenceEquals(icon.RenderTransform, scale)) icon.ClearValue(UIElement.RenderTransformProperty);
        };
        icon.BeginAnimation(UIElement.OpacityProperty, Part(0, 1, ArriveFrom, 1.0));
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, Part(Small, 1, ArriveFrom, 1.0));
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, Part(Small, 1, ArriveFrom, 1.0));
        blur.BeginAnimation(BlurEffect.RadiusProperty, clear);
    }

    /// <summary>A stretch of the whole time, still at the first value until it begins.</summary>
    static DoubleAnimationUsingKeyFrames Part(double from, double to, double begin, double end)
    {
        var part = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop, Duration = Time };
        part.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        if (begin > 0) part.KeyFrames.Add(new LinearDoubleKeyFrame(from, KeyTime.FromTimeSpan(Time * begin)));
        part.KeyFrames.Add(new EasingDoubleKeyFrame(to, KeyTime.FromTimeSpan(Time * end), SmoothEase.Shared));
        return part;
    }

    /// <summary>The picture of the first icon, over the second.</summary>
    sealed class Leaving : Adorner
    {
        readonly AdornerLayer layer;
        readonly Image picture;
        readonly BlurEffect blur = new() { Radius = 0, RenderingBias = RenderingBias.Performance };
        readonly ScaleTransform scale = new();

        internal Leaving(FrameworkElement icon, ImageSource before, AdornerLayer layer) : base(icon)
        {
            this.layer = layer;
            IsHitTestVisible = false;
            picture = new Image { Source = before, Width = icon.ActualWidth, Height = icon.ActualHeight, Stretch = Stretch.Fill, Effect = blur, RenderTransform = scale, RenderTransformOrigin = new Point(0.5, 0.5) };
            AddVisualChild(picture);
        }

        internal void Start()
        {
            var away = Part(1, 0, 0, LeaveUntil);
            away.FillBehavior = FillBehavior.HoldEnd;
            away.Completed += (_, _) => Remove();
            blur.BeginAnimation(BlurEffect.RadiusProperty, Part(0, Blur, 0, LeaveUntil));
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, Part(1, Small, 0, LeaveUntil));
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, Part(1, Small, 0, LeaveUntil));
            picture.BeginAnimation(OpacityProperty, away);
        }

        internal void Remove()
        {
            layer.Remove(this);
            if (ReferenceEquals(AdornedElement.GetValue(LeavingProperty), this)) AdornedElement.ClearValue(LeavingProperty);
        }

        /// <summary>The second icon grows as it comes; the first one stays where it was.</summary>
        public override GeneralTransform GetDesiredTransform(GeneralTransform transform)
        {
            if (VisualTreeHelper.GetParent(AdornedElement) is not Visual parent || VisualTreeHelper.GetParent(layer) is not Visual root || !root.IsAncestorOf(parent))
                return transform;
            var offset = VisualTreeHelper.GetOffset(AdornedElement);
            var place = new GeneralTransformGroup();
            place.Children.Add(new TranslateTransform(offset.X, offset.Y));
            if (!ReferenceEquals(parent, root)) place.Children.Add(parent.TransformToAncestor(root));
            return place;
        }

        protected override int VisualChildrenCount => 1;
        protected override Visual GetVisualChild(int index) => picture;
        protected override Size MeasureOverride(Size constraint) { picture.Measure(constraint); return AdornedElement.RenderSize; }
        protected override Size ArrangeOverride(Size size) { picture.Arrange(new Rect(new Size(picture.Width, picture.Height))); return size; }
    }
}

/// <summary>Starts and ends still.</summary>
internal sealed class SmoothEase : IEasingFunction
{
    internal static readonly SmoothEase Shared = new();
    public double Ease(double progress) => LiquidSpring.Smooth(progress);
}
