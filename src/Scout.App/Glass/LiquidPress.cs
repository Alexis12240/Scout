using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Scout.Glass;

/// <summary>Buttons give way under the pointer: they swell a little and light up from the point that was pressed, then
/// settle back. The click itself never waits for it.</summary>
internal static class LiquidPress
{
    static readonly TimeSpan PressTime = TimeSpan.FromMilliseconds(120);
    static readonly TimeSpan ReleaseTime = TimeSpan.FromMilliseconds(320);
    static bool registered;

    static readonly DependencyProperty ScaleProperty =
        DependencyProperty.RegisterAttached("Scale", typeof(ScaleTransform), typeof(LiquidPress));
    static readonly DependencyProperty GlowProperty =
        DependencyProperty.RegisterAttached("Glow", typeof(PressGlow), typeof(LiquidPress));

    public static void Register()
    {
        if (registered) return;
        registered = true;
        EventManager.RegisterClassHandler(typeof(Button), UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(OnDown), true);
        EventManager.RegisterClassHandler(typeof(Button), UIElement.PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler(OnUp), true);
        EventManager.RegisterClassHandler(typeof(Button), UIElement.LostMouseCaptureEvent, new MouseEventHandler(OnLost), true);
    }

    static void OnDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Button button || !button.IsEnabled || !ScoutMotion.Enabled || button.ActualHeight < 8) return;
        if (Scale(button) is { } scale)
        {
            double size = Math.Max(button.ActualWidth, button.ActualHeight);
            // At most three units per side, so a wide button does not run over its neighbours.
            double grown = 1.0 + Math.Min(button.ActualHeight <= 48 ? 0.05 : 0.02, 6.0 / Math.Max(1.0, size));
            Animate(scale, grown, PressTime, new CubicEase { EasingMode = EasingMode.EaseOut });
        }
        Glow(button)?.Light(e.GetPosition(button));
    }

    static void OnUp(object sender, MouseButtonEventArgs e) => Release(sender);
    static void OnLost(object sender, MouseEventArgs e) => Release(sender);

    static void Release(object sender)
    {
        if (sender is not Button button) return;
        if (button.GetValue(ScaleProperty) is ScaleTransform scale)
        {
            if (!ScoutMotion.Enabled) Clear(scale);
            else Animate(scale, 1.0, ReleaseTime, new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.9 });
        }
        if (button.GetValue(GlowProperty) is PressGlow glow) glow.Fade();
    }

    static ScaleTransform? Scale(Button button)
    {
        if (button.GetValue(ScaleProperty) is ScaleTransform own && ReferenceEquals(button.RenderTransform, own)) return own;
        // Some buttons already move by themselves.
        if (button.RenderTransform is { } existing && !existing.Value.IsIdentity) return null;
        var scale = new ScaleTransform(1, 1);
        button.RenderTransformOrigin = new Point(0.5, 0.5);
        button.RenderTransform = scale;
        button.SetValue(ScaleProperty, scale);
        return scale;
    }

    static void Animate(ScaleTransform scale, double to, TimeSpan time, IEasingFunction ease)
    {
        var animation = new DoubleAnimation(to, time) { EasingFunction = ease };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, animation);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, animation);
    }

    static void Clear(ScaleTransform scale)
    {
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
    }

    static PressGlow? Glow(Button button)
    {
        if (button.GetValue(GlowProperty) is PressGlow previous) previous.Remove();
        if (AdornerLayer.GetAdornerLayer(button) is not { } layer) return null;
        var glow = new PressGlow(button, layer);
        button.SetValue(GlowProperty, glow);
        layer.Add(glow);
        return glow;
    }

    sealed class PressGlow : Adorner
    {
        readonly AdornerLayer layer;
        readonly double corner;
        readonly FrameworkElement? chrome;
        readonly RadialGradientBrush light;
        bool fading;

        public PressGlow(Button button, AdornerLayer layer) : base(button)
        {
            this.layer = layer;
            IsHitTestVisible = false;
            Opacity = 0;
            chrome = button.Template?.FindName("Chrome", button) as Border;
            corner = chrome is Border shape ? shape.CornerRadius.TopLeft : 10.0;
            bool dark = Window.GetWindow(button) is MainWindow ? ThemePalette.GlassIsDark : ThemePalette.IsDark;
            byte strength = dark ? (byte)64 : (byte)120;
            light = new RadialGradientBrush(Color.FromArgb(strength, 255, 255, 255), Color.FromArgb(0, 255, 255, 255))
            {
                MappingMode = BrushMappingMode.Absolute
            };
        }

        public void Light(Point at)
        {
            double radius = Math.Max(16.0, AdornedElement.RenderSize.Height * 1.6);
            light.Center = light.GradientOrigin = at;
            light.RadiusX = light.RadiusY = radius;
            BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(100)));
        }

        public void Fade()
        {
            if (fading) return;
            fading = true;
            // After a very short click the light still reaches its peak before it goes.
            var fade = new DoubleAnimationUsingKeyFrames();
            fade.KeyFrames.Add(new LinearDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(60))));
            fade.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(360))));
            fade.Completed += (_, _) => Remove();
            BeginAnimation(OpacityProperty, fade);
        }

        public void Remove()
        {
            layer.Remove(this);
            if (ReferenceEquals(AdornedElement.GetValue(GlowProperty), this)) AdornedElement.ClearValue(GlowProperty);
        }

        protected override void OnRender(DrawingContext dc)
        {
            // Some buttons answer over a larger area than the one they draw.
            var drawn = chrome is not null && AdornedElement.IsAncestorOf(chrome)
                ? chrome.TransformToAncestor(AdornedElement).TransformBounds(new Rect(chrome.RenderSize))
                : new Rect(AdornedElement.RenderSize);
            dc.DrawRoundedRectangle(light, null, drawn, corner, corner);
        }
    }
}
