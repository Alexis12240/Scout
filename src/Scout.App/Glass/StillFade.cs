using System;
using System.Windows;

namespace Scout.Glass;

/// <summary>How an island or a menu comes and goes when animations are off: it fades in its place, without moving. Everything
/// that belongs to it fades together, and it can change its mind half way.</summary>
internal sealed class StillFade(params UIElement?[] parts)
{
    int turn;

    /// <summary>For a menu, which takes a little less.</summary>
    internal bool Menu { get; init; }

    /// <summary>True from <see cref="Leave"/> until it is gone or comes back.</summary>
    internal bool Leaving { get; private set; }

    internal void Come()
    {
        turn++;
        bool returning = Leaving;
        Leaving = false;
        foreach (var part in parts)
        {
            if (part is null)
                continue;
            if (Motion.Level == MotionLevel.None)
            {
                part.BeginAnimation(UIElement.OpacityProperty, null);
                continue;
            }
            var fade = Motion.Fade(1.0, returning ? part.Opacity : 0.0, Menu);
            fade.FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop;
            part.BeginAnimation(UIElement.OpacityProperty, fade);
        }
    }

    /// <param name="gone">Takes it away for good. Not called if it comes back first.</param>
    internal void Leave(Action gone)
    {
        int mine = ++turn;
        bool seen = false;
        if (Motion.Level != MotionLevel.None)
            foreach (var part in parts)
            {
                if (part is not { IsVisible: true })
                    continue;
                var fade = Motion.Fade(0.0, menu: Menu);
                if (!seen)
                    fade.Completed += (_, _) => { if (mine == turn) End(mine, gone); };
                seen = true;
                part.BeginAnimation(UIElement.OpacityProperty, fade);
            }
        Leaving = true;
        if (!seen)
            End(mine, gone);
    }

    /// <summary>Forgets what was going on and leaves everything in sight.</summary>
    internal void Stop()
    {
        turn++;
        Leaving = false;
        foreach (var part in parts)
            part?.BeginAnimation(UIElement.OpacityProperty, null);
    }

    void End(int mine, Action gone)
    {
        Leaving = false;
        gone();
        // Only now that it cannot be seen; and what it was waiting for may have brought it back.
        if (mine == turn)
            Stop();
    }
}
