using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
namespace Scout;

internal enum TimerSide { Left, Middle, Right }

/// <summary>Where the timer rests on the screen: against a side, at the height the user left it, or below, in the middle. What is
/// already there makes it slide along that edge, and with it full it goes to another one.</summary>
internal static class TimerPlace
{
    /// <summary>All in the same measure.</summary>
    /// <param name="height">From 0, at the top, to 1.</param>
    /// <param name="margin">To the side of the screen.</param>
    /// <param name="gap">To anything else.</param>
    internal static (Point Corner,TimerSide Side) Find(Size size,Rect area,TimerSide side,double height,double margin,double gap,IReadOnlyCollection<Rect> taken)
    {
        bool Free(double x,double y)=>!taken.Any(other=>BesideBar.Covers(new Rect(x-gap+1,y-gap+1,size.Width+2*gap-2,size.Height+2*gap-2),other));
        double first=area.Left+margin,end=area.Right-margin-size.Width;
        if(side==TimerSide.Middle)
        {
            double middle=area.Left+(area.Width-size.Width)/2,y=area.Bottom-gap-size.Height;
            var along=taken.SelectMany(other=>new[]{other.Left-gap-size.Width,other.Right+gap}).Append(middle)
                .Where(x=>x>=first&&x<=end&&Free(x,y)).OrderBy(x=>Math.Abs(x-middle)).ToArray();
            if(along.Length>0||middle<first)return (new(along.Length>0?along[0]:middle,y),side);
            side=TimerSide.Right;height=1;
        }
        double top=area.Top+gap,low=Math.Max(top,area.Bottom-gap-size.Height),wanted=top+(low-top)*Math.Clamp(height,0,1);
        foreach(var one in side==TimerSide.Left?new[]{TimerSide.Left,TimerSide.Right}:[TimerSide.Right,TimerSide.Left])
        {
            double x=one==TimerSide.Left?first:end;
            var free=taken.SelectMany(other=>new[]{other.Top-gap-size.Height,other.Bottom+gap}).Append(wanted)
                .Where(y=>y>=top&&y<=low&&Free(x,y))
                .OrderBy(y=>Math.Abs(y-wanted)).ToArray();
            if(free.Length>0)return (new(x,free[0]),one);
        }
        return (new(side==TimerSide.Left?first:end,wanted),side);
    }

    /// <summary>Slower than this when it is let go, in units a second, it was put down and not thrown.</summary>
    internal const double Throw=250;
    /// <summary>How much further something that is thrown would go: this many seconds at the speed it had.</summary>
    internal const double Reach=0.3;
    static readonly TimeSpan last=TimeSpan.FromMilliseconds(90);

    /// <summary>How fast it was going when it was let go, from its last places. Held still before that, it was not going anywhere.</summary>
    internal static Vector Speed(IReadOnlyList<(TimeSpan When,Point At)> path,TimeSpan now)
    {
        var recent=path.Where(one=>now-one.When<last).ToArray();
        if(recent.Length<2)return default;
        double seconds=(now-recent[0].When).TotalSeconds;
        return (recent[^1].At-recent[0].At)/Math.Max(0.008,seconds);
    }

    /// <summary>What to keep of where the user let it go. Below and around the middle it stays there: that takes the middle third of the
    /// width and the last of the height.</summary>
    internal static (TimerSide Side,double Height) Keep(Rect dropped,Rect area,double gap)
    {
        double room=area.Height-2*gap-dropped.Height,x=dropped.Left+dropped.Width/2,y=dropped.Top+dropped.Height/2;
        if(Math.Abs(x-area.Left-area.Width/2)<area.Width/6&&y>area.Bottom-area.Height/3)return (TimerSide.Middle,1);
        return (x<area.Left+area.Width/2?TimerSide.Left:TimerSide.Right,room<=0?0:Math.Clamp((dropped.Top-area.Top-gap)/room,0,1));
    }
}
