using System;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Scout.Glass;
namespace Scout;

/// <summary>The light under the pointer. It is born inside the glass and spills over the island, its edge and, fainter, the
/// islands beside it. It only takes frames while it moves.</summary>
public partial class MainWindow
{
    TouchLight touch;
    IslandFrameClock touchClock;
    bool touchTicking;
    ButtonBase? touchKeyed;

    void AttachTouch()
    {
        Stage.PreviewMouseMove+=(_,_)=>FollowTouch();
        Stage.MouseLeave+=(_,_)=>FollowTouch();
        // The button underneath may keep the event, so ask for it even if it was handled.
        Stage.AddHandler(UIElement.PreviewMouseDownEvent,new MouseButtonEventHandler((_,_)=>FollowTouch()),true);
        Stage.AddHandler(UIElement.PreviewMouseUpEvent,new MouseButtonEventHandler((_,_)=>FollowTouch()),true);
        Stage.AddHandler(UIElement.PreviewKeyDownEvent,new KeyEventHandler((_,e)=>
        {
            if(e.Key is not (Key.Enter or Key.Space)||Keyboard.FocusedElement is not ButtonBase {IsEnabled:true} button||!Stage.IsAncestorOf(button))return;
            touchKeyed=button;
            FollowTouch();
        }),true);
        LiquidPress.SlippedChanged+=FollowTouch;
        PreviewKeyUp+=(_,_)=>ReleaseTouchKey();
        Deactivated+=(_,_)=>ReleaseTouchKey();
    }
    void ReleaseTouchKey()
    {
        if(touchKeyed is null)return;
        touchKeyed=null;
        FollowTouch();
    }

    // Writing and answering have their own light, and there is never more than one.
    bool TouchAllowed=>glassLive&&!windowDragging&&!exiting&&IsVisible&&BarGlow.Visibility!=Visibility.Visible&&Motion.Level!=MotionLevel.None;

    void FollowTouch()
    {
        double power=0.0;
        var at=touch.Target;
        if(TouchAllowed)
        {
            if(touchKeyed is {IsVisible:true} button&&Stage.IsAncestorOf(button))
            {
                at=button.TranslatePoint(new Point(button.ActualWidth*0.5,button.ActualHeight*0.5),Stage);
                power=GlassTouch.Pressed;
            }
            else
            {
                var pointer=Mouse.GetPosition(Stage);
                bool pressed=Mouse.LeftButton==MouseButtonState.Pressed&&Stage.IsMouseOver;
                if(OnGlass(pointer)&&Stage.IsMouseOver&&!LiquidPress.Slipped)
                {
                    at=pointer;
                    power=pressed?GlassTouch.Pressed:GlassTouch.Hover;
                }
            }
        }
        touch.Aim(at,power);
        if(touchTicking||touch.Settled)return;
        touchTicking=true;
        touchClock.Reset();
        CompositionTarget.Rendering+=OnTouchFrame;
    }

    void OnTouchFrame(object? sender,EventArgs e)
    {
        double dt=touchClock.Advance(e);
        if(dt==0)return;
        if(!TouchAllowed&&touch.TargetPower>0)touch.Aim(touch.Target,0.0);
        touch.Advance(dt);
        ShowTouch();
        if(!touch.Settled)return;
        touchTicking=false;
        CompositionTarget.Rendering-=OnTouchFrame;
    }

    static readonly GlassTouch NoTouch=default;
    void ShowTouch()
    {
        foreach(var island in new[]{barGlass,playerGlass,panelGlass})
        {
            if(touch.Power<=0||!island.Lens.IsVisible){island.Touch=NoTouch;continue;}
            var at=Stage.TranslatePoint(touch.At,island.Lens);
            island.Touch=GlassTouch.On(new Size(island.Lens.ActualWidth,island.Lens.ActualHeight),at,touch.Power);
        }
        if(islandsTicking)DrawIslands();
    }

    bool OnGlass(Point at)
    {
        foreach(var island in new[]{barGlass,playerGlass,panelGlass})
            if(island.Lens.IsVisible&&new Rect(island.Lens.RenderSize).Contains(Stage.TranslatePoint(at,island.Lens)))return true;
        return false;
    }
}
