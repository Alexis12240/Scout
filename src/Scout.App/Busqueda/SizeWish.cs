using System;
namespace Scout;

/// <summary>One measure of a window that has to fit in its screen. What a small screen takes away comes back in a larger one,
/// instead of staying as if the user had chosen it. No WPF, so it can be checked anywhere.</summary>
internal sealed class SizeWish
{
    double wished=double.NaN,cut=double.NaN;

    /// <summary>The size it would have with room for it.</summary>
    internal double Of(double now)=>Math.Abs(now-cut)<0.5?wished:now;

    /// <summary>The size it can have in this room.</summary>
    internal double Fit(double now,double room)
    {
        double wish=Of(now);
        if(wish<=room){wished=cut=double.NaN;return wish;}
        wished=wish;
        return cut=room;
    }
}
