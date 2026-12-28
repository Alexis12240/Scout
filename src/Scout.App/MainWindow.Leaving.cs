using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Scout.Core;
using Scout.Glass;
namespace Scout;

/// <summary>How Scout comes and goes, as chosen in the settings. Once a result is chosen, its row lights up while the window
/// fades, so it is clear that the choice was understood. Going never keeps anyone waiting: the application behind has the
/// keyboard from the first frame.</summary>
public partial class MainWindow
{
    const double GatheredScale=0.955;
    int leaving,leavingTurn;
    bool gathering;
    /// <summary>Shrinks on its way out, and grows back to its place, without stopping, when it is asked for again meanwhile.</summary>
    SpringRun? gather;

    bool barMoving,barLeaving,barSwallows;
    double barOpen=1.0,barSpeed,barLeaveSeconds;
    readonly TranslateTransform mascotShift=new();
    readonly SolidColorBrush noticeVeil=new(Colors.Black);
    readonly RectangleGeometry barClip=new();

    /// <summary>What was chosen, or the calmer way that what is on the screen allows.</summary>
    string Entrance()
    {
        if(Motion.Level==MotionLevel.None)return EntranceModes.None;
        string chosen=EntranceModes.Normalize(settings.Entrance);
        if(chosen==EntranceModes.None)return chosen;
        // A web page is a window of its own: it cannot shrink or fade with the glass around it.
        if(webVisible)return EntranceModes.None;
        if(!Motion.Enabled)return EntranceModes.Fade;
        return chosen==EntranceModes.Capsule&&(internalPageOpen||previewOpen||actionPanelOpen)?EntranceModes.Gather:chosen;
    }

    void HideAfterChoosing(ResultItem chosen)
    {
        if(!Motion.Enabled||!IsVisible||exiting||leaving!=0){Hide();return;}
        if(Results.IsVisible&&Results.ItemContainerGenerator.ContainerFromItem(chosen) is FrameworkElement {IsVisible:true} row)
            ResultsAnswer.Choose(new Rect(row.TranslatePoint(new Point(),ResultsIsland),row.RenderSize));
        FadeAway(++leavingTurn,Motion.LeaveAway());
    }

    /// <summary>Esc, the shortcut and the cross.</summary>
    void LeaveScout()
    {
        shortcutActivationRevision++;pendingSelectAllRevision=0;
        if(leaving!=0)return;
        string mode=IsVisible&&!exiting?Entrance():EntranceModes.None;
        if(mode==EntranceModes.None){Hide();return;}
        // From where it was, if it was still coming.
        double scale=ReferenceEquals(Stage.RenderTransform,arriveScale)?arriveScale.ScaleX:1.0;
        arriving=false;if(mode!=EntranceModes.Gather)gather?.Stop();
        ShowPresence();
        int mine=leaving=++leavingTurn;
        Stage.IsHitTestVisible=false;
        widgetsPanel?.Leave(atOnce:true);
        GiveKeyboardBack();
        switch(mode)
        {
            case EntranceModes.Capsule:CloseCapsule();break;
            case EntranceModes.Gather:Gather(mine,scale);break;
            default:FadeAway(mine,Motion.LeaveAway());break;
        }
    }

    /// <summary>What is typed from now on belongs to the application behind. Scout stays above it until it has gone.</summary>
    void GiveKeyboardBack()
    {
        if(!ScoutOwnsForeground||!Native.IsWindowVisible(previous.Handle)||!Native.ValidExternal(previous)||Native.Minimized(previous.Handle))return;
        Topmost=true;
        Native.SetForegroundWindow(previous.Handle);
    }

    void FadeAway(int mine,DoubleAnimation fade)
    {
        leaving=mine;
        fade.Completed+=(_,_)=>{if(leaving==mine)EndLeaving();};
        Stage.BeginAnimation(OpacityProperty,fade);
    }

    void Gather(int mine,double from)
    {
        gathering=true;
        (gather??=new(_=>ShowScale())).To(GatheredScale,Spring.Shape.Exit,from);
        FadeAway(mine,Motion.GatherAway());
    }

    void EndLeaving(){Hide();StopLeaving();}

    /// <summary>Asked for again before it had gone, or already hidden: everything is as it was. In sight, it goes back from
    /// how far it had gone.</summary>
    void StopLeaving()
    {
        if(leaving==0)return;
        leaving=0;
        bool seen=IsVisible&&!exiting&&Motion.Level!=MotionLevel.None;
        double opacity=Stage.Opacity;
        Stage.IsHitTestVisible=true;
        Stage.BeginAnimation(OpacityProperty,null);Stage.Opacity=1.0;
        bool shrunk=gathering;double scale=arriveScale.ScaleX;
        gathering=false;
        if(Topmost)Topmost=false;
        ResultsAnswer.Clear();
        if(seen&&opacity<1.0)
            Stage.BeginAnimation(OpacityProperty,Motion.FadeBack(opacity));
        if(seen&&Motion.Enabled&&shrunk)gather!.To(1.0,Spring.Shape with{Bounce=0},scale);
        else gather?.Stop();
        // Still on the screen, the capsule opens again from where it was.
        if(barLeaving){if(IsVisible)ReopenCapsule();else RestoreBar();}
        ShowPresence();
    }

    bool PlayerShown=>NowPlayingStrip.Visibility==Visibility.Visible;
    bool PanelShown=>ResultsIsland.Visibility==Visibility.Visible;

    /// <summary>Before the window is shown. The islands that were out come out again as drops.</summary>
    void OpenCapsule()
    {
        barMoving=true;barLeaving=false;barOpen=barSpeed=0.0;
        if(PlayerShown&&NowPlayingStrip.IsExpanded)
        {
            playerMoving=true;playerProgress=playerClosing=0.0;
            NowPlayingStrip.ShowProgress(0.0001,IslandPose.None,0.0);
        }
        if(PanelShown&&resultsCollapseCompleted is null){panelMoving=panelOpening=true;panelProgress=panelClosing=0.0;}
        ownGlass=0.0;
        StartIslandMotion();
    }

    void CloseCapsule()
    {
        barMoving=barLeaving=true;barLeaveSeconds=0.0;
        barSwallows=PlayerShown||PanelShown;
        if(PlayerShown&&!playerMoving){playerMoving=true;playerProgress=playerClosing=1.0;}
        if(PanelShown)
        {
            if(!panelMoving)panelProgress=panelClosing=1.0;
            panelMoving=true;panelOpening=false;
        }
        ownGlass=0.0;
        StartIslandMotion();
    }

    void ReopenCapsule()
    {
        barLeaving=false;
        if(panelMoving&&resultsCollapseCompleted is null)panelOpening=true;
    }

    /// <summary>One frame of the bar. False when Scout has just gone.</summary>
    bool MoveBar(double dt)
    {
        if(!barMoving)return true;
        if(!IsVisible||exiting||!Motion.Enabled)
        {
            if(barLeaving){EndLeaving();return false;}
            FinishBar();
            return true;
        }
        if(barLeaving)
        {
            barLeaveSeconds+=dt;
            bool waits=barSwallows&&barLeaveSeconds<CapsuleMotion.SwallowHold;
            LiquidSpring.Step(ref barOpen,ref barSpeed,waits?1.0:0.0,CapsuleMotion.Close,dt);
            Stage.Opacity=CapsuleMotion.LeaveOpacity(barLeaveSeconds,barSwallows);
            if(barLeaveSeconds<CapsuleMotion.LeaveSeconds(barSwallows))return true;
            EndLeaving();
            return false;
        }
        LiquidSpring.Step(ref barOpen,ref barSpeed,1.0,CapsuleMotion.Open,dt);
        if(barOpen==1.0&&barSpeed==0.0)FinishBar();
        return true;
    }
    /// <summary>Nothing comes out of the bar until there is room for it.</summary>
    bool BarHoldsDrops=>barMoving&&!barLeaving&&barOpen<CapsuleMotion.RoomForDrops;

    void FinishBar()
    {
        barMoving=barLeaving=false;barOpen=1.0;barSpeed=0.0;
        ShowBar();
    }

    /// <summary>Hidden half closed: every island goes back to its place, ready for the next time.</summary>
    void RestoreBar()
    {
        FinishBar();
        if(playerMoving)
        {
            playerMoving=false;
            NowPlayingStrip.ShowProgress(NowPlayingStrip.IsExpanded?1.0:0.0,IslandPose.None,0.0);
            EndCoverTravel();
        }
        if(panelMoving)
        {
            var done=resultsCollapseCompleted;
            StopResultsIslandReveal();
            done?.Invoke();
        }
        ResultsShift.Y=0.0;
        StopIslandMotion();
    }

    Rect BarBox=>CapsuleMotion.Box(barMoving?barOpen:1.0,new Size(BarIsland.ActualWidth,BarIsland.ActualHeight));

    /// <summary>The mascot and the text go with the round end of the bar, and the rest is only seen when it fits.</summary>
    void ShowBar()
    {
        bool whole=!barMoving;
        double content=whole?1.0:CapsuleMotion.Content(barOpen);
        foreach(UIElement part in HeaderDragRegion.Children)
            if(!ReferenceEquals(part,WindowDragHandle))
            {
                if(whole)part.ClearValue(OpacityProperty);
                else part.Opacity=content;
            }
        BarGlow.Opacity=content;
        if(whole)
        {
            foreach(var part in new FrameworkElement[]{WindowDragHandle,SearchHeader,PageHeader})part.RenderTransform=Transform.Identity;
            ToastHost.OpacityMask=null;
            Surface.Clip=BarGlass.Clip=null;
            return;
        }
        var box=BarBox;
        mascotShift.X=box.X;
        if(!ReferenceEquals(WindowDragHandle.RenderTransform,mascotShift))
            foreach(var part in new FrameworkElement[]{WindowDragHandle,SearchHeader,PageHeader})part.RenderTransform=mascotShift;
        // A notice that hangs under the bar does not stay alone while the bar closes.
        noticeVeil.Opacity=content;
        if(NoticeHangs&&ToastHost.OpacityMask is null)ToastHost.OpacityMask=noticeVeil;
        barClip.Rect=box;barClip.RadiusX=barClip.RadiusY=LiquidIslandMotion.BarCornerRadius;
        if(!ReferenceEquals(Surface.Clip,barClip))Surface.Clip=barClip;
        // Without the shader the bar draws its own glass, cut to the same shape.
        var own=islandsFused?null:barClip;
        if(!ReferenceEquals(BarGlass.Clip,own))BarGlass.Clip=own;
    }
}
