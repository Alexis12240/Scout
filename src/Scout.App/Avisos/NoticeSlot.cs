using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
namespace Scout;

/// <summary>Where a capsule goes beside the bar without covering anything of Scout. All in the same measure.</summary>
internal static class NoticeSlot
{
    /// <param name="islands">What is open under the bar: the music, the results or a short notice.</param>
    /// <param name="row">How many capsules are already there.</param>
    internal static Point Find(Size size,Rect area,Rect bar,IReadOnlyCollection<Rect> islands,int row,double gap)
    {
        double step=row*(size.Height+gap);
        double x=Math.Clamp(bar.Right-size.Width,area.Left,Math.Max(area.Left,area.Right-size.Width));
        double above=bar.Top-gap-size.Height-step;
        double under=islands.Append(bar).Max(island=>island.Bottom)+gap+step;
        bool Fits(double top)=>top>=area.Top&&top+size.Height<=area.Bottom;
        foreach(double top in islands.Count==0?new[]{under,above}:new[]{above,under})if(Fits(top))return new(x,top);
        double beside=bar.Top+step;
        if(Fits(beside))
        {
            if(bar.Right+gap+size.Width<=area.Right)return new(bar.Right+gap,beside);
            if(bar.Left-gap-size.Width>=area.Left)return new(bar.Left-gap-size.Width,beside);
        }
        // No room anywhere: over the end of what is open, never over the bar.
        return new(x,Math.Max(area.Top,area.Bottom-size.Height-step));
    }
}
