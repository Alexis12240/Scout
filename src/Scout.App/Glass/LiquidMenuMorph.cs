using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;

namespace Scout.Glass;

/// <summary>Opens a menu out of the button that asked for it: a drop at the button that widens first, then grows tall,
/// uncovering rows that already are in their final place.</summary>
internal sealed class LiquidMenuMorph
{
    // Width runs ahead of height, as measured on Apple's menus, but half as long because a pointer is waiting.
    const double WidthFrequency = 18.0, WidthDamping = 0.68;
    const double HeightFrequency = 12.0, HeightDamping = 0.74;
    internal const double Duration = 0.62;
    internal const double CloseDuration = 0.20;

    // With the keyboard nobody follows it from the button: width and height go together, without a bounce.
    internal const double KeysDuration = 0.18, KeysCloseDuration = 0.09;

    // The rows come into focus together, once there is a menu to hold them.
    const double RowsFrom = 0.15, RowsTo = 0.33, RowsBlur = 6.0;

    // The button and the menu are one piece of glass: one goes while the other comes, in the same place.
    const double MeltSeconds = 0.06;
    const double FoldMeltFrom = 0.6;

    readonly FrameworkElement menu;
    readonly FrameworkElement origin;
    readonly double corner;
    readonly bool keys;
    readonly ContactShadow? shadow;
    bool buttonGone;
    bool keepButton;
    readonly UIElement? rows;
    BlurEffect? haze;
    readonly RectangleGeometry clip = new();
    readonly ScaleTransform stretch = new(1, 1);
    IslandFrameClock clock;
    double time;
    Rect? start;
    bool running;
    bool closing;
    double closeSeconds = CloseDuration;
    // How far it is out of its button, across and down, and how fast it goes.
    double wide, tall, widePace, tallPace;
    double seen;
    double wideFrom, tallFrom, seenFrom;
    Action? closed;

    LiquidMenuMorph(FrameworkElement menu, FrameworkElement origin, double corner, bool keys, UIElement? rows, ContactShadow? shadow)
    {
        this.shadow = shadow;
        this.keys = keys;
        this.rows = keys ? null : rows;
        this.menu = menu;
        this.origin = origin;
        this.corner = corner;
    }

    /// <param name="keys">Asked for with the keyboard.</param>
    /// <param name="rows">What comes into focus while the menu grows.</param>
    /// <param name="keepButton">The menu is born under its button and not in its place, so the button stays.</param>
    /// <param name="shadow">Its shadow, as large as the menu and outside it, which grows with it.</param>
    public static LiquidMenuMorph? Open(FrameworkElement menu, FrameworkElement origin, double corner, bool keys = false, UIElement? rows = null, ContactShadow? shadow = null, bool keepButton = false)
    {
        if (!ScoutMotion.Enabled || !origin.IsVisible) return null;
        var morph = new LiquidMenuMorph(menu, origin, corner, keys, rows, shadow) { keepButton = keepButton };
        morph.Begin();
        return morph;
    }

    void Begin()
    {
        running = true;
        menu.Clip = clip; // empty until the first frame knows where the menu landed
        menu.RenderTransform = stretch;
        if (rows is not null)
            rows.Effect = haze = new BlurEffect { Radius = RowsBlur, RenderingBias = RenderingBias.Performance };
        if (shadow is not null)
        {
            shadow.RenderTransform = stretch;
            shadow.Opacity = 0.0;
        }
        menu.Unloaded += OnGone;
        clock.Reset();
        CompositionTarget.Rendering += OnFrame;
    }

    // Whatever way the menu goes, its button is there again.
    void OnGone(object sender, RoutedEventArgs e) => Release();

    /// <summary>Ends any animation with the whole menu in sight, and gives the button back.</summary>
    public void Release()
    {
        Stop();
        menu.Unloaded -= OnGone;
        ShowButton(MeltSeconds);
    }

    void HideButton()
    {
        if (keepButton)
            return;
        buttonGone = true;
        origin.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.0, TimeSpan.FromSeconds(MeltSeconds)));
    }

    void ShowButton(double seconds)
    {
        if (!buttonGone)
            return;
        buttonGone = false;
        // Without a target it goes to the opacity that the button has of its own.
        origin.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation
        {
            Duration = TimeSpan.FromSeconds(seconds),
            FillBehavior = FillBehavior.Stop
        }, HandoffBehavior.SnapshotAndReplace);
    }

    /// <param name="there">How much of the menu is seen over its button.</param>
    void Draw(Rect shape, double there)
    {
        clip.Rect = shape;
        clip.RadiusX = clip.RadiusY = Math.Min(corner, Math.Min(shape.Width, shape.Height) / 2);
        menu.Opacity = there;
        // A clip cannot show anything past the edge, so the overshoot is a slight stretch away from the button.
        stretch.ScaleX = 1.0 + Math.Max(0.0, wide - 1.0) * 0.4;
        stretch.ScaleY = 1.0 + Math.Max(0.0, tall - 1.0) * 0.4;
        seen = there;
        if (shadow is null)
            return;
        shadow.Area = shape;
        shadow.Opacity = there;
    }

    public void Stop()
    {
        if (!running) return;
        running = false;
        CompositionTarget.Rendering -= OnFrame;
        menu.Clip = null;
        menu.RenderTransform = Transform.Identity;
        menu.Opacity = 1.0;
        if (shadow is not null)
        {
            shadow.RenderTransform = Transform.Identity;
            shadow.Area = Rect.Empty;
            shadow.Opacity = 1.0;
        }
        ClearRows();
    }

    void ClearRows()
    {
        if (haze is null)
            return;
        haze = null;
        rows!.Effect = null;
    }

    /// <summary>Goes back into the button without a bounce, from wherever the opening was and with the speed that it had.
    /// The caller is told when the menu can be removed. False when there is nothing to animate.</summary>
    /// <param name="withKeys">Asked for with the keyboard: it takes half as long.</param>
    public bool Close(Action done, bool withKeys = false)
    {
        if (closing || !ScoutMotion.Enabled || !menu.IsLoaded || !origin.IsVisible || menu.ActualWidth < 1 || menu.ActualHeight < 1)
        {
            Stop();
            return false;
        }
        var end = new Rect(0, 0, menu.ActualWidth, menu.ActualHeight);
        bool opening = running && start is not null;
        // The menu may have moved or changed size since it opened.
        if ((running ? start : Seed(end)) is not { } seed)
        {
            Stop();
            return false;
        }
        start = seed;
        closing = true;
        if (!opening)
        {
            wide = tall = seen = 1.0;
            widePace = tallPace = 0.0;
        }
        (wideFrom, tallFrom, seenFrom) = (wide, tall, seen);
        closeSeconds = withKeys ? KeysCloseDuration : CloseDuration;
        closed = done;
        time = 0;
        menu.Clip = clip;
        menu.RenderTransform = stretch;
        if (shadow is not null)
            shadow.RenderTransform = stretch;
        Draw(Shape(seed, end, wide, tall), seen);
        clock.Reset();
        if (!running)
        {
            running = true;
            CompositionTarget.Rendering += OnFrame;
        }
        return true;
    }

    void Fold(double elapsed)
    {
        time += elapsed;
        double t = Math.Min(1.0, time / closeSeconds);
        if (t >= 1.0 || !menu.IsVisible)
        {
            var done = closed;
            closed = null;
            Stop();
            menu.Visibility = Visibility.Collapsed;
            if (shadow is not null)
                shadow.Visibility = Visibility.Collapsed;
            done?.Invoke();
            return;
        }
        if (t >= FoldMeltFrom)
            ShowButton(closeSeconds * (1.0 - FoldMeltFrom));
        // Height goes first and width follows: the opening, backwards.
        wide = Back(wideFrom, widePace, time, closeSeconds);
        tall = Back(tallFrom, tallPace, time, closeSeconds / 1.35);
        var shape = Shape(start!.Value, new Rect(0, 0, menu.ActualWidth, menu.ActualHeight), wide, tall);
        Draw(shape, seenFrom * (1.0 - LiquidSpring.Smooth((t - FoldMeltFrom) / (1.0 - FoldMeltFrom))));
    }

    /// <summary>The way back to zero in a fixed time, leaving with the speed that it had.</summary>
    internal static double Back(double from, double pace, double time, double seconds)
    {
        double t = Math.Clamp(time / seconds, 0.0, 1.0);
        return from * (1.0 - LiquidSpring.Smooth(t)) + pace * seconds * t * (1.0 - t) * (1.0 - t);
    }

    void OnFrame(object? sender, EventArgs e)
    {
        double elapsed = clock.Advance(e);
        if (elapsed <= 0) return;
        if (closing)
        {
            Fold(elapsed);
            return;
        }
        if (!menu.IsLoaded || menu.ActualWidth < 1 || menu.ActualHeight < 1)
        {
            // Never leave a menu invisible if it does not get a layout.
            if ((time += elapsed) > Duration) Stop();
            return;
        }
        var end = new Rect(0, 0, menu.ActualWidth, menu.ActualHeight);
        if (start is null)
        {
            time = 0;
            if (Seed(end) is not { } seed)
            {
                Stop();
                return;
            }
            start = seed;
            HideButton();
            menu.RenderTransformOrigin = new Point((seed.X + seed.Width / 2) / end.Width, (seed.Y + seed.Height / 2) / end.Height);
            if (shadow is not null)
                shadow.RenderTransformOrigin = menu.RenderTransformOrigin;
        }
        time += elapsed;
        if (haze is not null)
        {
            haze.Radius = RowsBlur * (1.0 - LiquidSpring.Smooth((time - RowsFrom) / (RowsTo - RowsFrom)));
            if (time >= RowsTo)
                ClearRows();
        }
        if (time >= (keys ? KeysDuration : Duration))
        {
            Stop();
            return;
        }
        double even = 1.0 - Math.Pow(1.0 - time / KeysDuration, 3.0);
        double wideNow = keys ? even : Spring(time, WidthFrequency, WidthDamping);
        double tallNow = keys ? even : Spring(time, HeightFrequency, HeightDamping);
        (widePace, tallPace) = ((wideNow - wide) / elapsed, (tallNow - tall) / elapsed);
        (wide, tall) = (wideNow, tallNow);
        var shape = Shape(start.Value, end, wide, tall);
        Draw(shape, LiquidSpring.Smooth(time / MeltSeconds));
    }

    /// <summary>The part of the menu nearest to the button.</summary>
    Rect? Seed(Rect end)
    {
        try
        {
            // A menu in a window of its own only shares the screen with its button.
            var button = PresentationSource.FromVisual(origin) == PresentationSource.FromVisual(menu)
                ? origin.TransformToVisual(menu).TransformBounds(new Rect(origin.RenderSize))
                : new Rect(menu.PointFromScreen(origin.PointToScreen(new Point())), menu.PointFromScreen(origin.PointToScreen(new Point(origin.ActualWidth, origin.ActualHeight))));
            return Nearest(button, end);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    internal static Rect Nearest(Rect button, Rect end)
    {
        double width = Math.Clamp(button.Width, 1, end.Width), height = Math.Clamp(button.Height, 1, end.Height);
        return new Rect(
            Math.Clamp(button.X + (button.Width - width) / 2, end.Left, end.Right - width),
            Math.Clamp(button.Y + (button.Height - height) / 2, end.Top, end.Bottom - height),
            width, height);
    }

    internal static Rect Shape(Rect from, Rect to, double wide, double tall)
    {
        wide = Math.Clamp(wide, 0.0, 1.0);
        tall = Math.Clamp(tall, 0.0, 1.0);
        double left = from.Left + (to.Left - from.Left) * wide, right = from.Right + (to.Right - from.Right) * wide;
        double top = from.Top + (to.Top - from.Top) * tall, bottom = from.Bottom + (to.Bottom - from.Bottom) * tall;
        return new Rect(new Point(left, top), new Point(right, bottom));
    }

    /// <summary>Response of an underdamped spring from 0 to 1.</summary>
    internal static double Spring(double seconds, double frequency, double damping)
    {
        double damped = frequency * Math.Sqrt(1.0 - damping * damping);
        return 1.0 - Math.Exp(-damping * frequency * seconds)
            * (Math.Cos(damped * seconds) + damping * frequency / damped * Math.Sin(damped * seconds));
    }
}
