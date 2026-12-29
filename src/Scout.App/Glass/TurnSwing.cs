using System;
using System.Windows;
using Scout.Glass;
namespace Scout;

/// <summary>Four numbers of a piece of glass: its corner and its size.</summary>
internal readonly record struct Swing(double X,double Y,double Width,double Height);

/// <summary>A glass that is sent to another size before it had arrived goes on with the speed it had, and that speed dies away
/// with the same spring that takes it to its new size. In place of it, it would stop for an instant.</summary>
internal struct TurnSwing(Swing pace)
{
    /// <summary>The furthest that a unit of speed takes it: a critically damped spring reaches this at its first turn.</summary>
    static readonly double Reach=Spring.Page.Duration/(2*Math.PI*Math.E);

    readonly Swing pace=pace;
    double at,speed=1;
    bool gone=pace==default;

    internal readonly bool Settled=>gone||pace==default;
    /// <summary>How far that speed keeps it from the way it would follow without it.</summary>
    internal readonly Swing Now=>Settled?default:new(pace.X*at,pace.Y*at,pace.Width*at,pace.Height*at);

    internal void Step(double dt)
    {
        if(Settled)return;
        for(double left=dt;left>0;left-=0.004)
        {
            double step=Math.Min(left,0.004);
            speed-=(Spring.Page.Stiffness*at+Spring.Page.Damping*speed)*step;
            at+=speed*step;
        }
        double most=Math.Max(Math.Max(Math.Abs(pace.X),Math.Abs(pace.Y)),Math.Max(Math.Abs(pace.Width),Math.Abs(pace.Height)));
        if(Math.Abs(speed)<1&&most*Math.Abs(at)<0.3)gone=true;
    }

    /// <summary>The room it needs, which is more than from one size to the other.</summary>
    internal readonly Rect Around(Rect way,double scale)
    {
        if(Settled)return way;
        double most=Reach*scale;
        double left=Math.Min(0,pace.X)*most,top=Math.Min(0,pace.Y)*most,right=Math.Max(0,pace.X+pace.Width)*most,bottom=Math.Max(0,pace.Y+pace.Height)*most;
        return new(way.X+left,way.Y+top,way.Width+right-left,way.Height+bottom-top);
    }

    internal static Swing Pace(Rect before,Rect now,double dt)=>
        new((now.X-before.X)/dt,(now.Y-before.Y)/dt,(now.Width-before.Width)/dt,(now.Height-before.Height)/dt);
}
