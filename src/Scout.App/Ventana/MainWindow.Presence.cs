using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Scout.Core;
using Scout.Glass;
namespace Scout;

/// <summary>How much of the glass there is: it lights up as Scout opens, dims while another application has the focus, and
/// the edge of the bar makes room for the light that answers a key or a search. It only takes frames while it changes.</summary>
public partial class MainWindow
{
    const double FocusSeconds=0.20;
    IslandFrameClock presenceClock;
    readonly ScaleTransform arriveScale=new(1,1);
    bool presenceTicking,arriving,arriveSeen,arriveGathered;
    double arriveSeconds,focus=1.0,focusTarget=1.0,barLit;

    void AttachPresence()
    {
        BarGlow.Lit+=OnBarLit;
        QueryBox.TextChanged+=(_,_)=>FinishArrival();
        if(Application.Current is not {} app)return;
        // Of the application and not of the window: its own small windows and dialogs do not take the focus away from Scout.
        app.Activated+=OnFocusBack;
        app.Deactivated+=OnFocusGone;
    }
    void DetachPresence()
    {
        BarGlow.Lit-=OnBarLit;
        StopPresence();
        if(Application.Current is not {} app)return;
        app.Activated-=OnFocusBack;
        app.Deactivated-=OnFocusGone;
    }

    /// <summary>Before the window is shown. The text and the tint are complete from the first frame; only the glass around
    /// them lights up, and the time starts to count in the first frame that is seen.</summary>
    void Arrive()
    {
        focus=focusTarget=1.0;
        string mode=Entrance();
        arriving=Motion.Enabled&&mode!=EntranceModes.None;
        arriveGathered=mode==EntranceModes.Gather;
        if(mode==EntranceModes.Capsule)OpenCapsule();
        arriveSeen=false;
        arriveSeconds=0.0;
        ShowPresence();
        if(arriving)StartPresence();
        else if(presenceTicking)StopPresence();
    }
    /// <summary>Whoever is already writing is not made to wait.</summary>
    void FinishArrival()
    {
        if(barMoving&&!barLeaving)FinishBar();
        if(!arriving)return;
        arriving=false;
        ShowPresence();
    }

    void OnBarLit(double lit){barLit=lit;ShowPresence();}
    void OnFocusBack(object? sender,EventArgs e){AimFocus(1.0);UpdatePlayingBars();}
    void OnFocusGone(object? sender,EventArgs e){AimFocus(0.0);PutWidgetsAway();}
    void AimFocus(double target)
    {
        if(exiting||focusTarget==target)return;
        focusTarget=target;
        if(IsVisible&&Motion.Level!=MotionLevel.None){StartPresence();return;}
        focus=target;
        ShowPresence();
    }

    void StartPresence()
    {
        if(presenceTicking)return;
        presenceTicking=true;
        presenceClock.Reset();
        CompositionTarget.Rendering+=OnPresenceFrame;
    }
    void StopPresence()
    {
        if(!presenceTicking)return;
        presenceTicking=false;
        CompositionTarget.Rendering-=OnPresenceFrame;
    }
    void OnPresenceFrame(object? sender,EventArgs e)
    {
        double dt=presenceClock.Advance(e);
        if(dt==0)return;
        if(!IsVisible){arriving=false;focus=focusTarget;}
        else if(arriving)
        {
            if(arriveSeen)arriveSeconds+=dt;
            arriveSeen=true;
            arriving=arriveSeconds<(arriveGathered?Spring.Shape.Settle:GlassPresence.ArriveSeconds);
        }
        double step=dt/FocusSeconds,left=focusTarget-focus;
        focus=Math.Abs(left)<=step?focusTarget:focus+Math.Sign(left)*step;
        ShowPresence();
        if(!arriving&&focus==focusTarget)StopPresence();
    }

    void ShowPresence()
    {
        // What goes away does not dim on its way because another application already has the focus.
        if(leaving!=0)return;
        double arrived=arriving?GlassPresence.Arrived(arriveSeconds):1.0;
        var presence=GlassPresence.Arriving(arrived)*GlassPresence.Focused(focus);
        barGlass.Presence=presence with{Light=presence.Light*(1.0-(1.0-GlassPresence.EdgeBesideLight)*barLit)};
        playerGlass.Presence=panelGlass.Presence=presence;

        bool scaled=ShowScale(arrived);

        // Text and icons go down to half. What is being looked at in the preview does not.
        double content=0.5+0.5*focus;
        foreach(var part in new UIElement[]{HeaderDragRegion,LauncherPanel,InternalPageHost,Footer})
            if(part.Opacity!=content)part.Opacity=content;
        NowPlayingStrip.ContentStrength=content;
        if(islandsTicking)DrawIslands();
        else if(scaled)liquidBackdrop?.UpdateCrops();
    }

    void ShowScale(){if(ShowScale(1.0)&&!islandsTicking)liquidBackdrop?.UpdateCrops();}

    /// <summary>It grows and shrinks from the middle of the bar, which neither rises nor falls. True when it changed.</summary>
    /// <param name="arrived">How much of the glass is there.</param>
    bool ShowScale(double arrived)
    {
        arriveScale.CenterX=Stage.ActualWidth*0.5;arriveScale.CenterY=CompactBarHeight*0.5;
        bool back=gathering||gather is {Running:true};
        double scale=back?gather!.At:!arriving||barMoving?1.0:arriveGathered?GatheredScale+(1.0-GatheredScale)*Spring.Shape.At(arriveSeconds):0.985+0.015*arrived;
        bool scaled=arriveScale.ScaleX!=scale;
        arriveScale.ScaleX=arriveScale.ScaleY=scale;
        var transform=arriving||back?arriveScale:Transform.Identity;
        if(!ReferenceEquals(Stage.RenderTransform,transform))Stage.RenderTransform=transform;
        return scaled;
    }
}
