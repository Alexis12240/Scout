using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Scout.Glass;

/// <summary>How much Scout moves.</summary>
public enum MotionLevel
{
    /// <summary>High contrast: everything changes at once.</summary>
    None,
    /// <summary>Animations are off in Windows or in Scout: nothing changes place or size, it only fades.</summary>
    Reduced,
    Full
}

/// <summary>What the user lets move, and the few animations that WPF runs by itself, always made from <see cref="Spring"/>.</summary>
public static class Motion
{
    /// <summary>Fading in or out, on its own and even.</summary>
    static readonly Duration FadeTime = TimeSpan.FromMilliseconds(80);

    /// <summary>What stands for a movement when nothing may move.</summary>
    static readonly Duration StillFadeTime = TimeSpan.FromMilliseconds(120);

    static readonly Duration FloatingFadeTime = TimeSpan.FromMilliseconds(100);

    /// <summary>A notice or a small window going away.</summary>
    internal const double FloatLeaveSeconds = 0.16;

    public static MotionLevel Level =>
        SystemParameters.HighContrast ? MotionLevel.None
        : SystemParameters.ClientAreaAnimation && Application.Current?.TryFindResource("UseAnimations") is not false ? MotionLevel.Full
        : MotionLevel.Reduced;

    /// <summary>True when things may change place and size.</summary>
    public static bool Enabled => Level == MotionLevel.Full;

    /// <summary>Goes to a value with a spring. Only for what nobody can interrupt half way: it always starts still.</summary>
    internal static DoubleAnimation To(double value, Spring spring, double? from = null) =>
        new() { From = from, To = value, Duration = TimeSpan.FromSeconds(spring.Settle), EasingFunction = new SpringEase(spring) };

    /// <param name="menu">Menus are small and used in a row: they take the short time also when nothing moves.</param>
    internal static DoubleAnimation Fade(double value, double? from = null, bool menu = false) =>
        new() { From = from, To = value, Duration = Enabled || menu ? FadeTime : StillFadeTime };

    /// <summary>What stands for the birth and the way out of a small window or a notice when nothing may move.</summary>
    internal static DoubleAnimation FadeFloating(double value, double? from = null) =>
        new() { From = from, To = value, Duration = FloatingFadeTime };

    /// <summary>A notice grows out of the piece above it.</summary>
    internal static void Float(FrameworkElement element)
    {
        if (Level == MotionLevel.None)
            return;
        var fade = Enabled ? Fade(1, 0) : FadeFloating(1, 0);
        fade.FillBehavior = FillBehavior.Stop;
        element.BeginAnimation(UIElement.OpacityProperty, fade);
        if (!Enabled)
            return;
        var scale = new ScaleTransform();
        element.RenderTransformOrigin = new Point(0.5, 0);
        element.RenderTransform = scale;
        var grow = To(1, Spring.Floating, 0.7);
        grow.FillBehavior = FillBehavior.Stop;
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
    }

    /// <summary>A page or a menu that takes the place of another.</summary>
    internal static void Reveal(UIElement element, bool menu = false)
    {
        if (Level == MotionLevel.None)
            return;
        var fade = Fade(1, 0, menu);
        fade.FillBehavior = FillBehavior.Stop;
        element.BeginAnimation(UIElement.OpacityProperty, fade);
        if (!Enabled || element is not FrameworkElement frame)
            return;
        var move = new TranslateTransform();
        frame.RenderTransform = move;
        var rise = To(0, Spring.Shape, 5);
        rise.FillBehavior = FillBehavior.Stop;
        move.BeginAnimation(TranslateTransform.YProperty, rise);
    }

    sealed class SpringEase(Spring spring) : IEasingFunction
    {
        public double Ease(double progress) => progress >= 1.0 ? 1.0 : spring.At(progress * spring.Settle);
    }
}
