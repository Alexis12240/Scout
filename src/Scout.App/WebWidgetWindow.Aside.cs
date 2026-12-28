using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Scout.Glass;
namespace Scout;

/// <summary>A pinned page makes room for Scout: it goes beside the bar, or behind when there is no room, and is back in
/// its place once Scout leaves.</summary>
internal sealed partial class WebWidgetWindow
{
    const uint NoMove=2,NoOwner=0x200;
    IslandFrameClock glideFrames;
    Point glideTo;
    Drift drift;
    bool gliding;
    /// <summary>Corner of the window where the user had it, in pixels, while it is aside.</summary>
    Point? home;

    /// <summary>The user chose this place with Scout in view: it is left alone until Scout leaves.</summary>
    internal bool Held{get;private set;}
    internal bool Behind{get;private set;}

    /// <summary>The glass without the room of its shadow, on the screen and in pixels. On its way, where it is going.</summary>
    internal Rect GlassBounds
    {
        get
        {
            if(PresentationSource.FromVisual(this) is null)return Rect.Empty;
            if(turning)return OnScreen(turnTo);
            double room=Room*VisualTreeHelper.GetDpi(this).DpiScaleX;
            var bounds=new Rect(PointToScreen(new Point(Room,Room)),PointToScreen(new Point(Width-Room,Height-Room)));
            return gliding?new(new Point(glideTo.X+room,glideTo.Y+room),bounds.Size):bounds;
        }
    }

    /// <param name="corner">Of the glass, in pixels.</param>
    internal void StepAside(Point corner)
    {
        EndTurn();
        double room=Room*VisualTreeHelper.GetDpi(this).DpiScaleX;
        home??=gliding?glideTo:PointToScreen(new Point());
        ToFront();
        Glide(new(corner.X-room,corner.Y-room));
    }

    /// <summary>Under Scout, in its own place.</summary>
    internal void StepBehind(IntPtr scout)
    {
        if(page is null)return;
        Behind=true;
        Topmost=false;
        // The browser is in a window of its own, right above this one.
        SetWindowPos(page.Handle,scout,0,0,0,0,NoMove|NoSize|NoActivate|NoOwner);
        SetWindowPos(Handle,page.Handle,0,0,0,0,NoMove|NoSize|NoActivate|NoOwner);
    }

    /// <summary>Scout left: everything as the user had it.</summary>
    internal void StepBack()
    {
        Held=false;
        ToFront();
        if(home is not {} place)return;
        EndTurn();
        home=null;
        Glide(InSight(place));
    }

    void ToFront(){if(!Behind)return;Behind=false;Topmost=true;}

    /// <summary>Taken by the user, its new place is the good one.</summary>
    void Taken(){StopGliding();home=null;Held=true;}

    /// <summary>Touched while it was behind; it goes back there when Scout is touched.</summary>
    void Touched()=>ToFront();

    void WatchTouch(IntPtr browser)
    {
        Activated+=(_,_)=>Touched();
        HwndSource.FromHwnd(browser)?.AddHook((IntPtr _,int message,IntPtr how,IntPtr _,ref bool _)=>
        {
            if(message==ActivateMessage&&(how.ToInt64()&0xFFFF)!=0)Dispatcher.BeginInvoke(Touched);
            return IntPtr.Zero;
        });
    }

    /// <summary>Closed while it was aside, it opens again where the user had it.</summary>
    void ForgetAside()
    {
        StopGliding();
        ToFront();Held=false;
        if(home is not {} place)return;
        home=null;
        MoveTo(InSight(place));
    }

    /// <summary>Its screen may have gone while it was aside.</summary>
    Point InSight(Point corner)
    {
        double scale=VisualTreeHelper.GetDpi(this).DpiScaleX,room=Room*scale;
        var glass=new Rect(corner.X+room,corner.Y+room,(Width-Room*2)*scale,(Height-Room*2)*scale);
        var inside=BesideBar.Inside(glass.TopLeft,glass.Size,ScreenAt(glass));
        return new(inside.X-room,inside.Y-room);
    }

    void Glide(Point to)
    {
        if(!ScoutMotion.Enabled||!IsVisible){StopGliding();MoveTo(to);return;}
        // Sent somewhere else before it had arrived, it turns round without stopping.
        var from=gliding?glideTo:PointToScreen(new Point());
        glideTo=to;
        if(from==to)return;
        drift.Leave(to-from);
        if(gliding)return;
        gliding=true;glideFrames.Reset();
        CompositionTarget.Rendering+=OnGlide;
    }

    void StopGliding()
    {
        if(!gliding)return;
        gliding=false;drift.Stop();
        CompositionTarget.Rendering-=OnGlide;
    }

    void OnGlide(object? sender,EventArgs e)
    {
        double dt=glideFrames.Advance(e);
        if(dt<=0)return;
        drift.Step(dt,Spring.Shape);
        MoveTo(glideTo+drift.Behind);
        if(!drift.Moving)StopGliding();
    }

    void MoveTo(Point corner)=>SetWindowPos(Handle,IntPtr.Zero,(int)Math.Round(corner.X),(int)Math.Round(corner.Y),0,0,NoSize|NoZOrder|NoActivate);

    const int ActivateMessage=0x0006;
}
