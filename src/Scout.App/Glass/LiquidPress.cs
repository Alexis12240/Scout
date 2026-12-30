using System;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Scout.Glass;

/// <summary>Buttons give way under the pointer: they swell a little and light up from the point that was pressed, then
/// settle back. The click itself never waits for it. Slid off the button before letting go, it settles there and then: what is
/// not lit is not going to happen.</summary>
internal static class LiquidPress
{
    static bool registered;

    /// <summary>How far past its edge a button that is held still counts as pressed: a hand is not that exact.</summary>
    internal const double Around = 12.0;
    static Button? held;
    static bool away;

    /// <summary>The button that is held is no longer under the pointer: letting go now does nothing.</summary>
    internal static bool Slipped => held is not null && away;
    internal static event Action? SlippedChanged;

    /// <summary>True when the glass under the button lights up by itself; then only the filled buttons need their own light.</summary>
    internal static Func<Button, bool>? LitByIsland { get; set; }

    static readonly DependencyProperty ScaleProperty =
        DependencyProperty.RegisterAttached("Scale", typeof(ScaleTransform), typeof(LiquidPress));
    static readonly DependencyProperty GlowProperty =
        DependencyProperty.RegisterAttached("Glow", typeof(PressGlow), typeof(LiquidPress));

    public static void Register()
    {
        if (registered) return;
        registered = true;
        QuestionBirth.Watch();
        EventManager.RegisterClassHandler(typeof(Button), UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(OnDown), true);
        EventManager.RegisterClassHandler(typeof(Button), UIElement.PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler(OnUp), true);
        EventManager.RegisterClassHandler(typeof(Button), UIElement.PreviewMouseMoveEvent, new MouseEventHandler(OnMove), true);
        EventManager.RegisterClassHandler(typeof(Button), UIElement.LostMouseCaptureEvent, new MouseEventHandler(OnLost), true);
    }

    static void OnDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Button button || !button.IsEnabled || !ScoutMotion.Enabled || button.ActualHeight < 8) return;
        Hold(button, e.GetPosition(button));
    }

    internal static void Hold(Button button, Point at)
    {
        held = button;
        away = false;
        Press(button, at);
    }

    static void OnMove(object sender, MouseEventArgs e)
    {
        if (ReferenceEquals(sender, held) && e.LeftButton == MouseButtonState.Pressed) Slide(e.GetPosition(held));
    }

    /// <summary>The pointer moves without letting go of the button. Out of it, it goes off; back in it, it lights up again.</summary>
    internal static void Slide(Point at)
    {
        if (held is not { } button) return;
        // It has to come all the way back, so it does not blink along the edge.
        if (Near(button, at, away ? 0.0 : Around) != away) return;
        away = !away;
        if (away) Settle(button);
        else Press(button, at);
        SlippedChanged?.Invoke();
    }

    static bool Near(Button button, Point at, double around) => Rect.Inflate(new Rect(button.RenderSize), around, around).Contains(at);

    internal static void Press(Button button, Point at)
    {
        if (Scale(button) is { } scale)
        {
            // Pressed again before it had settled, it goes on from the same side.
            var (grown, origin) = Growth(button);
            if (scale.ScaleX == 1.0) button.RenderTransformOrigin = origin;
            Animate(scale, grown, Spring.Response);
        }
        if (LitByIsland?.Invoke(button) != true || Filled(button)) Glow(button)?.Light(at);
    }

    /// <summary>How much a button swells: at most three units per side, so a wide one does not run over its neighbours.</summary>
    internal static double Swell(Button button) =>
        1.0 + Math.Min(button.ActualHeight <= 48 ? 0.05 : 0.02, 6.0 / Math.Max(1.0, Math.Max(button.ActualWidth, button.ActualHeight)));

    /// <summary>The size it swells to and the point it swells from. Next to the edge of a list or a page it leans towards
    /// the free side: from its centre, that edge would cut it.</summary>
    internal static (double Scale, Point Origin) Growth(Button button)
    {
        double width = Math.Max(1.0, button.ActualWidth), height = Math.Max(1.0, button.ActualHeight), more = Swell(button) - 1.0;
        var free = Room(button);
        double left = Math.Max(0.0, -free.Left), right = Math.Max(0.0, free.Right - width);
        double above = Math.Max(0.0, -free.Top), below = Math.Max(0.0, free.Bottom - height);
        more = Math.Min(more, Math.Min((left + right) / width, (above + below) / height));
        return (1.0 + more, new Point(Side(more * width, left, right), Side(more * height, above, below)));

        // Share of the growth that goes to the first side: half, unless one of them has no room for it.
        static double Side(double extra, double before, double after) =>
            extra <= 0.0 ? 0.5 : Math.Clamp(extra * 0.5, Math.Max(0.0, extra - after), Math.Max(before, extra - after)) / extra;
    }

    /// <summary>What can be drawn around a button without anything cutting it, measured from the button.</summary>
    internal static Rect Room(Button button)
    {
        var free = new Rect(-1e4, -1e4, 2e4, 2e4);
        for (var parent = VisualTreeHelper.GetParent(button) as Visual; parent is not null; parent = VisualTreeHelper.GetParent(parent) as Visual)
        {
            // Outside the window there is nothing either.
            var clip = VisualTreeHelper.GetClip(parent)?.Bounds
                ?? (VisualTreeHelper.GetParent(parent) is null && parent is UIElement root ? new Rect(root.RenderSize) : Rect.Empty);
            if (clip.IsEmpty || button.TransformToAncestor(parent).Inverse is not { } back) continue;
            free.Intersect(back.TransformBounds(clip));
            if (free.IsEmpty) return new Rect();
        }
        return free;
    }

    static void OnUp(object sender, MouseButtonEventArgs e)
    {
        // Still lit, but past the edge, where WPF no longer counts it.
        if (sender is Button { IsEnabled: true, ClickMode: ClickMode.Release } button && ReferenceEquals(button, held) && !away && button.IsMouseCaptured)
        {
            var at = e.GetPosition(button);
            if (!Near(button, at, 0.0) && Near(button, at, Around)) ((IInvokeProvider)new ButtonAutomationPeer(button)).Invoke();
        }
        Release(sender);
    }
    static void OnLost(object sender, MouseEventArgs e) => Release(sender);

    static void Release(object sender)
    {
        if (sender is not Button button) return;
        if (ReferenceEquals(button, held))
        {
            held = null;
            if (away) { away = false; SlippedChanged?.Invoke(); }
        }
        Settle(button);
    }

    static void Settle(Button button)
    {
        if (button.GetValue(ScaleProperty) is ScaleTransform scale)
        {
            if (!ScoutMotion.Enabled) Clear(scale);
            else Animate(scale, 1.0, Spring.Shape);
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

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ScaleTransform, SpringRun> runs = new();

    static void Animate(ScaleTransform scale, double to, Spring spring)
    {
        // A short press turns round before it is all the way in: it keeps its speed.
        var run = runs.GetValue(scale, static moved => new(now => moved.ScaleX = moved.ScaleY = now));
        run.To(to, spring, scale.ScaleX);
    }

    static void Clear(ScaleTransform scale)
    {
        if (runs.TryGetValue(scale, out var run)) run.Stop();
        scale.ScaleX = scale.ScaleY = 1;
    }

    // Paint that hides the glass also hides the light in it.
    static bool Filled(Button button) => button.Template?.FindName("Chrome", button) is Border { Background: SolidColorBrush { Color.A: > 127 } or GradientBrush };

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
        readonly ScaleTransform? swell;
        bool fading;

        public PressGlow(Button button, AdornerLayer layer) : base(button)
        {
            this.layer = layer;
            // The light goes with the button when what it opens takes its place.
            button.IsVisibleChanged += OnSeen;
            if (button.GetValue(ScaleProperty) is ScaleTransform own && ReferenceEquals(button.RenderTransform, own)) swell = own;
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
            BeginAnimation(OpacityProperty, Motion.Fade(1.0));
        }

        public void Fade()
        {
            if (fading) return;
            fading = true;
            var fade = Motion.LightOut();
            fade.Completed += (_, _) => Remove();
            BeginAnimation(OpacityProperty, fade);
        }

        public void Remove()
        {
            AdornedElement.IsVisibleChanged -= OnSeen;
            layer.Remove(this);
            if (ReferenceEquals(AdornedElement.GetValue(GlowProperty), this)) AdornedElement.ClearValue(GlowProperty);
        }

        void OnSeen(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (!AdornedElement.IsVisible) Remove();
        }

        /// <summary>Where the button is without its growth. The layer would only read that growth now and then, and the light
        /// would stay smaller than the button; it is drawn with it instead.</summary>
        public override GeneralTransform GetDesiredTransform(GeneralTransform transform)
        {
            // Its button may already be out of the window, taken away by what it did.
            if (swell is null || VisualTreeHelper.GetParent(layer) is not Visual root || VisualTreeHelper.GetParent(AdornedElement) is not Visual parent || !root.IsAncestorOf(parent))
                return transform;
            var offset = VisualTreeHelper.GetOffset(AdornedElement);
            var place = new GeneralTransformGroup();
            place.Children.Add(new TranslateTransform(offset.X, offset.Y));
            if (!ReferenceEquals(parent, root)) place.Children.Add(parent.TransformToAncestor(root));
            return place;
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (swell is not null)
            {
                double x = AdornedElement.RenderTransformOrigin.X * AdornedElement.RenderSize.Width, y = AdornedElement.RenderTransformOrigin.Y * AdornedElement.RenderSize.Height;
                dc.PushTransform(new TranslateTransform(x, y));
                dc.PushTransform(swell);
                dc.PushTransform(new TranslateTransform(-x, -y));
            }
            // Some buttons answer over a larger area than the one they draw.
            var drawn = chrome is not null && AdornedElement.IsAncestorOf(chrome)
                ? chrome.TransformToAncestor(AdornedElement).TransformBounds(new Rect(chrome.RenderSize))
                : new Rect(AdornedElement.RenderSize);
            dc.DrawRoundedRectangle(light, null, drawn, corner, corner);
        }
    }
}
