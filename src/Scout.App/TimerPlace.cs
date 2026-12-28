using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
namespace Scout;

/// <summary>Where the timer rests on the screen: wherever it was put down, or where it was thrown, which is a corner or the middle of a
/// side. What is already there makes it slide along its edge, or go to the nearest free place.</summary>
internal static class TimerPlace
{
    /// <summary>All in the same measure.</summary>
    /// <param name="across">From 0, at the left, to 1.</param>
    /// <param name="height">From 0, at the top, to 1.</param>
    /// <param name="margin">To the left and right of the screen.</param>
    /// <param name="gap">To its top and bottom, and to anything else.</param>
    internal static (Point Corner,double Across) Find(Size size,Rect area,double across,double height,double margin,double gap,IReadOnlyCollection<Rect> taken)
    {
        var room=Room(size,area,margin,gap);
        var wanted=new Point(room.X+room.Width*Math.Clamp(across,0,1),room.Y+room.Height*Math.Clamp(height,0,1));
        double[] beside=[wanted.X,room.Left,room.Right,..taken.SelectMany(other=>new[]{other.Left-gap-size.Width,other.Right+gap})];
        double[] above=[wanted.Y,room.Top,room.Bottom,..taken.SelectMany(other=>new[]{other.Top-gap-size.Height,other.Bottom+gap})];
        Point? Nearest(IEnumerable<Point> places)=>places.Where(Free).OrderBy(place=>(place-wanted).LengthSquared).Select(place=>(Point?)place).FirstOrDefault();
        bool Free(Point at)=>at.X>=room.Left&&at.X<=room.Right&&at.Y>=room.Top&&at.Y<=room.Bottom
            &&!taken.Any(other=>BesideBar.Covers(new Rect(at.X-gap+1,at.Y-gap+1,size.Width+2*gap-2,size.Height+2*gap-2),other));
        // Against an edge it stays against it while there is room; a side that is full changes to the other one.
        var found=Nearest([wanted]);
        if(found is null&&across is <=0 or >=1)found=Nearest(above.Select(y=>new Point(wanted.X,y)))??Nearest(above.Select(y=>new Point(across<=0?room.Right:room.Left,y)));
        if(found is null&&height is <=0 or >=1)found=Nearest(beside.Select(x=>new Point(x,wanted.Y)));
        var corner=found??Nearest(beside.SelectMany(x=>above.Select(y=>new Point(x,y))))??wanted;
        return (corner,room.Width<=0?across:(corner.X-room.X)/room.Width);
    }

    /// <summary>Everywhere its corner can be.</summary>
    static Rect Room(Size size,Rect area,double margin,double gap)=>
        new(area.Left+margin,area.Top+gap,Math.Max(0,area.Width-2*margin-size.Width),Math.Max(0,area.Height-2*gap-size.Height));

    /// <summary>Slower than this when it is let go, in units a second, it was put down and not thrown.</summary>
    internal const double Throw=400;
    /// <summary>A hand is never that fast on purpose.</summary>
    internal const double Fastest=4200;
    /// <summary>How much further something that is thrown would go, braking as a list does: this many seconds at the speed it had.</summary>
    internal const double Reach=0.5;
    static readonly TimeSpan last=TimeSpan.FromMilliseconds(90);

    /// <summary>How fast it was going when it was let go, from its last places. Held still before that, it was not going anywhere.</summary>
    internal static Vector Speed(IReadOnlyList<(TimeSpan When,Point At)> path,TimeSpan now)
    {
        var recent=path.Where(one=>now-one.When<last).ToArray();
        if(recent.Length<2)return default;
        double seconds=(now-recent[0].When).TotalSeconds;
        return (recent[^1].At-recent[0].At)/Math.Max(0.008,seconds);
    }

    /// <summary>The corners and the middle of each side.</summary>
    static readonly (double Across,double Height)[] landings=[(0,0),(0.5,0),(1,0),(0,0.5),(1,0.5),(0,1),(0.5,1),(1,1)];

    /// <summary>What to keep of where the user let it go. Put down, it is that very place, and next to an edge it goes against it. Thrown, it
    /// is the landing nearest to where it was going, not to the hand.</summary>
    /// <param name="thrown">How much further it was sent.</param>
    internal static (double Across,double Height) Keep(Rect dropped,Vector thrown,Rect area,double margin,double gap)
    {
        var room=Room(dropped.Size,area,margin,gap);
        if(thrown!=default)
        {
            var going=dropped.TopLeft+thrown;
            return landings.MinBy(one=>(new Point(room.X+room.Width*one.Across,room.Y+room.Height*one.Height)-going).LengthSquared);
        }
        return (Part(dropped.X-room.X,room.Width),Part(dropped.Y-room.Y,room.Height));
        double Part(double at,double whole)=>at<=gap||whole<=0?0:at>=whole-gap?1:at/whole;
    }
}
