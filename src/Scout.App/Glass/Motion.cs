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

    /// <summary>A white sheet that comes into a dark panel: in the usual time it would be a flash.</summary>
    static readonly Duration PaperTime = TimeSpan.FromMilliseconds(180);

    /// <summary>The light of what is pressed, once it is let go.</summary>
    static readonly TimeSpan LightTime = TimeSpan.FromMilliseconds(260);

    /// <summary>Colors that change with the theme or with the transparency. Nothing moves with them, so it is the same without animations.</summary>
    static readonly TimeSpan BlendTime = TimeSpan.FromMilliseconds(200);

    /// <summary>The controls over a video and the dark layer under them.</summary>
    static readonly Duration VideoTime = TimeSpan.FromMilliseconds(200);

    /// <summary>Scout going away once it is no longer needed, and how long it is seen shrinking before it fades.</summary>
    static readonly Duration LeaveTime = TimeSpan.FromMilliseconds(90);
    static readonly TimeSpan GatherHold = TimeSpan.FromMilliseconds(50);

    /// <summary>A notice or a small window going away.</summary>
    internal const double FloatLeaveSeconds = 0.16;

    /// <summary>One icon turning into another, and the stroke of a check being drawn.</summary>
    internal static readonly TimeSpan IconTime = TimeSpan.FromMilliseconds(180), CheckTime = TimeSpan.FromMilliseconds(250);

    /// <summary>The first phrase of Scout: each letter, the most between two of them, and all of them. What goes with it comes in at once.</summary>
    internal static readonly TimeSpan LetterTime = TimeSpan.FromMilliseconds(400), LetterStep = TimeSpan.FromMilliseconds(31), PhraseTime = TimeSpan.FromMilliseconds(900);
    internal static readonly TimeSpan BesidePhraseTime = TimeSpan.FromMilliseconds(200);

    /// <summary>The words of a question, once there is room for them, and the question going back to its button.</summary>
    internal static readonly TimeSpan WordsWait = TimeSpan.FromMilliseconds(110), WordsTime = TimeSpan.FromMilliseconds(180), QuestionLeaveTime = TimeSpan.FromMilliseconds(190);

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

    internal static DoubleAnimation LeaveAway() => new() { To = 0.0, Duration = LeaveTime };

    internal static DoubleAnimation GatherAway() => new() { To = 0.0, Duration = FadeTime, BeginTime = GatherHold };

    internal static DoubleAnimation FadeVideo(double value) =>
        new() { To = value, Duration = Level == MotionLevel.None ? TimeSpan.Zero : VideoTime };

    /// <summary>The way back of a fade that was cut short: only what is left of it.</summary>
    internal static DoubleAnimation FadeBack(double from) =>
        new() { From = from, To = 1.0, Duration = FadeTime.TimeSpan * (1.0 - Math.Clamp(from, 0.0, 1.0)), FillBehavior = FillBehavior.Stop };

    /// <summary>The light of a very short click still reaches its peak before it goes.</summary>
    internal static AnimationTimeline LightOut()
    {
        var fade = new DoubleAnimationUsingKeyFrames();
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(FadeTime.TimeSpan)));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(FadeTime.TimeSpan + LightTime)));
        return fade;
    }

    internal static DoubleAnimation Blend(double value) => new() { To = value, Duration = BlendTime };

    internal static ColorAnimation Blend(Color from, Color to) =>
        new() { From = from, To = to, Duration = BlendTime, FillBehavior = FillBehavior.Stop };

    /// <summary>A movement told moment by moment, in milliseconds.</summary>
    internal static DoubleAnimationUsingKeyFrames Frames((double At, double Value)[] points, double scale)
    {
        var frames = new DoubleAnimationUsingKeyFrames();
        foreach (var (at, value) in points)
            frames.KeyFrames.Add(new LinearDoubleKeyFrame(value * scale, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(at))));
        return frames;
    }

    /// <summary>What stands for the birth and the way out of a small window or a notice when nothing may move.</summary>
    internal static DoubleAnimation FadeFloating(double value, double? from = null) =>
        new() { From = from, To = value, Duration = FloatingFadeTime };

    /// <summary>A white document appears. Nothing moves, so it is the same without animations.</summary>
    internal static void Paper(UIElement sheet)
    {
        if (Level != MotionLevel.None)
            sheet.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, PaperTime) { FillBehavior = FillBehavior.Stop });
    }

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
