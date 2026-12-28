using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
namespace Scout;

/// <summary>Where the timer rests on the screen: against a side, at the height the user left it. What is already there makes
/// it slide along the edge, and with that side full it goes to the other one.</summary>
internal static class TimerPlace
{
    /// <summary>All in the same measure.</summary>
    /// <param name="height">From 0, at the top, to 1.</param>
    /// <param name="margin">To the side of the screen.</param>
    /// <param name="gap">To anything else.</param>
    internal static (Point Corner,bool Left) Find(Size size,Rect area,bool left,double height,double margin,double gap,IReadOnlyCollection<Rect> taken)
    {
        double top=area.Top+gap,low=Math.Max(top,area.Bottom-gap-size.Height),wanted=top+(low-top)*Math.Clamp(height,0,1);
        foreach(bool side in new[]{left,!left})
        {
            double x=side?area.Left+margin:area.Right-margin-size.Width;
            var free=taken.SelectMany(other=>new[]{other.Top-gap-size.Height,other.Bottom+gap}).Append(wanted)
                .Where(y=>y>=top&&y<=low&&!taken.Any(other=>BesideBar.Covers(new Rect(x-gap+1,y-gap+1,size.Width+2*gap-2,size.Height+2*gap-2),other)))
                .OrderBy(y=>Math.Abs(y-wanted)).ToArray();
            if(free.Length>0)return (new(x,free[0]),side);
        }
        return (new(left?area.Left+margin:area.Right-margin-size.Width,wanted),left);
    }

    /// <summary>What to keep of where the user let it go.</summary>
    internal static (bool Left,double Height) Keep(Rect dropped,Rect area,double gap)
    {
        double room=area.Height-2*gap-dropped.Height;
        return (dropped.Left+dropped.Width/2<area.Left+area.Width/2,room<=0?0:Math.Clamp((dropped.Top-area.Top-gap)/room,0,1));
    }
}
