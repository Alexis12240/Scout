using System;
using System.Windows;
using System.Windows.Media;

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

    readonly FrameworkElement menu;
    readonly FrameworkElement origin;
    readonly double corner;
    readonly RectangleGeometry clip = new();
    readonly ScaleTransform stretch = new(1, 1);
    IslandFrameClock clock;
    double time;
    Rect? start;
    bool running;
    bool closing;
    Rect closeFrom;
    Action? closed;

    LiquidMenuMorph(FrameworkElement menu, FrameworkElement origin, double corner)
    {
        this.menu = menu;
        this.origin = origin;
        this.corner = corner;
    }

    public static LiquidMenuMorph? Open(FrameworkElement menu, FrameworkElement origin, double corner)
    {
        if (!ScoutMotion.Enabled || !origin.IsVisible) return null;
        var morph = new LiquidMenuMorph(menu, origin, corner);
        morph.Begin();
        return morph;
    }

    void Begin()
    {
        running = true;
        menu.Clip = clip; // empty until the first frame knows where the menu landed
        menu.RenderTransform = stretch;
        clock.Reset();
        CompositionTarget.Rendering += OnFrame;
    }

    public void Stop()
    {
        if (!running) return;
        running = false;
        CompositionTarget.Rendering -= OnFrame;
        menu.Clip = null;
        menu.RenderTransform = Transform.Identity;
    }

    /// <summary>Goes back into the button without a bounce, from wherever the opening was. The caller is told when the
    /// menu can be removed. False when there is nothing to animate.</summary>
    public bool Close(Action done)
    {
        if (closing || !ScoutMotion.Enabled || !menu.IsLoaded || !origin.IsVisible || menu.ActualWidth < 1 || menu.ActualHeight < 1)
        {
            Stop();
            return false;
        }
        var end = new Rect(0, 0, menu.ActualWidth, menu.ActualHeight);
        closeFrom = running && start is not null ? clip.Rect : end;
        // The menu may have moved or changed size since it opened.
        if ((running ? start : Seed(end)) is not { } seed || closeFrom.IsEmpty)
        {
            Stop();
            return false;
        }
        start = seed;
        closing = true;
        closed = done;
        time = 0;
        clip.Rect = closeFrom;
        menu.Clip = clip;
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
        double t = Math.Min(1.0, time / CloseDuration);
        if (t >= 1.0 || !menu.IsVisible)
        {
            var done = closed;
            closed = null;
            menu.Visibility = Visibility.Collapsed;
            Stop();
            done?.Invoke();
            return;
        }
        // Height goes first and width follows: the opening, backwards.
        var shape = Shape(closeFrom, start!.Value, LiquidSpring.Smooth(t), LiquidSpring.Smooth(Math.Min(1.0, t * 1.35)));
        clip.Rect = shape;
        clip.RadiusX = clip.RadiusY = Math.Min(corner, Math.Min(shape.Width, shape.Height) / 2);
        stretch.ScaleX = stretch.ScaleY = 1.0;
        menu.Opacity = 1.0 - LiquidSpring.Smooth((t - 0.6) / 0.4);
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
            menu.RenderTransformOrigin = new Point((seed.X + seed.Width / 2) / end.Width, (seed.Y + seed.Height / 2) / end.Height);
        }
        time += elapsed;
        if (time >= Duration)
        {
            Stop();
            return;
        }
        double wide = Spring(time, WidthFrequency, WidthDamping);
        double tall = Spring(time, HeightFrequency, HeightDamping);
        var shape = Shape(start.Value, end, wide, tall);
        clip.Rect = shape;
        clip.RadiusX = clip.RadiusY = Math.Min(corner, Math.Min(shape.Width, shape.Height) / 2);
        // A clip cannot show anything past the edge, so the overshoot is a slight stretch away from the button.
        stretch.ScaleX = 1.0 + Math.Max(0.0, wide - 1.0) * 0.4;
        stretch.ScaleY = 1.0 + Math.Max(0.0, tall - 1.0) * 0.4;
    }

    /// <summary>The part of the menu nearest to the button.</summary>
    Rect? Seed(Rect end)
    {
        try
        {
            var button = origin.TransformToVisual(menu).TransformBounds(new Rect(origin.RenderSize));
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
