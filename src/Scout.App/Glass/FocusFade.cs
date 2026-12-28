using System;
using System.Windows;

namespace Scout.Glass;

/// <summary>How much a piece that stays open beside Scout has the focus: 1 while Scout is in use and 0 while another
/// application is, with a short way between them. The piece asks for frames only while it changes.</summary>
internal sealed class FocusFade
{
    internal const double Seconds = 0.20;

    double target = 1.0;
    bool watching;

    internal double Value { get; private set; } = 1.0;
    internal bool Settled => Value == target;

    /// <summary>Text and icons go down to half. In high contrast they are always whole.</summary>
    internal double Content => SystemParameters.HighContrast ? 1.0 : 0.5 + 0.5 * Value;

    /// <summary>It has to change; <see cref="Advance"/> takes it there.</summary>
    internal event Action? Unsettled;

    /// <summary>It changed at once, because nothing may move.</summary>
    internal event Action? Jumped;

    /// <summary>From when the piece is seen until it goes. A piece opens with all of its light.</summary>
    internal void Watch(bool on)
    {
        if (watching == on || Application.Current is not { } app)
            return;
        watching = on;
        Value = target = 1.0;
        // Of the application and not of the window: its own small windows and dialogs do not take the focus away from Scout.
        if (on)
        {
            app.Activated += OnBack;
            app.Deactivated += OnGone;
        }
        else
        {
            app.Activated -= OnBack;
            app.Deactivated -= OnGone;
        }
    }

    void OnBack(object? sender, EventArgs e) => Aim(1.0);
    void OnGone(object? sender, EventArgs e) => Aim(0.0);

    internal void Aim(double next)
    {
        if (target == next)
            return;
        target = next;
        if (Motion.Level != MotionLevel.None)
        {
            Unsettled?.Invoke();
            return;
        }
        Value = next;
        Jumped?.Invoke();
    }

    internal void Advance(double elapsed)
    {
        double step = elapsed / Seconds, left = target - Value;
        Value = Math.Abs(left) <= step ? target : Value + Math.Sign(left) * step;
    }
}
