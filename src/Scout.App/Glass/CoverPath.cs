using System;
using System.Windows;

namespace Scout.Glass;

/// <summary>The way of the cover from the button to the island: down with the drop first, and then across. The same way back.</summary>
public static class CoverPath
{
    static double Smooth(double t)
    {
        t = Math.Clamp(t, 0.0, 1.0);
        return t * t * (3.0 - 2.0 * t);
    }

    /// <summary>Waits for the drop to hang on the way out, and for the neck to close on the way back.</summary>
    /// <param name="closing">0 on the way out, 1 on the way back; see <see cref="LiquidIslandMotion.Player"/>.</param>
    public static double Along(double progress, double closing)
    {
        double leave = Smooth((progress - 0.12) / 0.50), back = Smooth((progress - 0.30) / 0.60);
        return leave + (back - leave) * closing;
    }

    public static (Point Centre, double Size) At(double along, Point from, double fromSize, Point to, double toSize)
    {
        double down = Smooth(along / 0.60), across = Smooth((along - 0.25) / 0.75);
        return (new Point(from.X + (to.X - from.X) * across, from.Y + (to.Y - from.Y) * down), fromSize + (toSize - fromSize) * along);
    }
}
