using System;
using System.Windows;

namespace Scout.Glass;

/// <summary>The light of the pointer on one island: where it falls, from the island's upper left corner, and how strong it is.</summary>
public readonly record struct GlassTouch(Point At, double Power)
{
    public const double Hover = 0.04, Pressed = 0.16;

    /// <summary>Distance, in DIPs, at which it has lost four tenths of its strength.</summary>
    public const double Reach = 52.0;

    /// <summary>What reaches the islands beside the one that is touched.</summary>
    const double Beside = 0.35;

    /// <summary>The light as an island of that size gets it. Too far away it is none, so the island is not drawn again for nothing.</summary>
    public static GlassTouch On(Size island, Point at, double power)
    {
        double x = Math.Max(Math.Max(-at.X, at.X - island.Width), 0.0), y = Math.Max(Math.Max(-at.Y, at.Y - island.Height), 0.0);
        double away = x * x + y * y;
        if (away > 0.0)
            power *= Beside;
        return power * Math.Exp(-away / (2.0 * Reach * Reach)) < 0.5 / 255.0 ? default : new(at, power);
    }
}

/// <summary>How that light comes, follows the pointer and goes.</summary>
public struct TouchLight
{
    const double In = 0.086, Out = 0.300, Lag = 0.060;
    double speed;

    public Point At { get; private set; }
    public double Power { get; private set; }
    public Point Target { get; private set; }
    public double TargetPower { get; private set; }

    public readonly bool Settled => Power == TargetPower && (Power == 0.0 || At == Target);

    public void Aim(Point at, double power)
    {
        if (Power == 0.0)
            At = at; // It is born under the pointer instead of travelling from where it last went out.
        Target = at;
        if (power == TargetPower)
            return;
        TargetPower = power;
        speed = Math.Abs(power - Power) / (power > Power ? In : Out);
    }

    public void Advance(double seconds)
    {
        double left = TargetPower - Power, step = speed * seconds;
        Power = Math.Abs(left) <= step ? TargetPower : Power + Math.Sign(left) * step;
        var way = Target - At;
        At = way.Length < 0.25 ? Target : At + way * (1.0 - Math.Exp(-seconds / Lag));
    }
}
