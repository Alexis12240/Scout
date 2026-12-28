using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Scout.Glass;

/// <summary>The solid material laid over one piece of glass while it takes its place, or gives it back. The glass under it stays
/// alive until nothing of it is seen, so the desktop never shows sharp through a half-dressed island.</summary>
internal sealed class GlassVeil : Grid
{
    readonly Panel host;
    Action? covered;
    int turn;

    /// <param name="tint">The tint of that piece. The veil goes right over it, with its corner.</param>
    /// <param name="solid">What it is solid with.</param>
    /// <param name="edge">Light of its flat line.</param>
    GlassVeil(Panel host, Border tint, Brush solid, double edge)
    {
        this.host = host;
        IsHitTestVisible = false;
        Opacity = 0.0;
        var line = new GlassRim { Flat = true, Radius = tint.CornerRadius.TopLeft };
        Children.Add(new Border { Background = solid, CornerRadius = tint.CornerRadius });
        Children.Add(line);
        line.Show(edge);
        host.Children.Insert(host.Children.IndexOf(tint) + 1, this);
    }

    internal static GlassVeil? Over(Border tint, Brush solid, double edge) =>
        tint is { IsVisible: true, Parent: Panel host } ? new(host, tint, solid, edge) : null;

    /// <summary>All of it from the first frame.</summary>
    internal void Cover()
    {
        turn++;
        BeginAnimation(OpacityProperty, null);
        Opacity = 1.0;
    }

    internal void Come(Action? done)
    {
        covered = done;
        Go(1.0, () => covered?.Invoke());
    }

    /// <summary>From wherever it was.</summary>
    internal void Lift()
    {
        covered = null;
        Go(0.0, Drop);
    }

    internal void Drop()
    {
        turn++;
        covered = null;
        BeginAnimation(OpacityProperty, null);
        host.Children.Remove(this);
    }

    void Go(double target, Action done)
    {
        int mine = ++turn;
        var blend = Motion.Blend(target);
        blend.Completed += (_, _) => { if (mine == turn) done(); };
        BeginAnimation(OpacityProperty, blend);
    }
}
