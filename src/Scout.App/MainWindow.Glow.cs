using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Scout.Glass;
namespace Scout;

public partial class MainWindow
{
    // Lines of text behind must not be readable through the bar; with text in it the desktop calms down further.
    const double EmptyBarBlur=BackdropCopy.Blur,TypedBarBlur=LiquidBackdropCapture.PanelBlur,BarBlurSeconds=0.18;
    double barBlur=EmptyBarBlur,barBlurTarget=EmptyBarBlur;
    IslandFrameClock barBlurClock;
    bool barBlurTicking,caretLightQueued;

    void CalmBarGlass(bool hasText)
    {
        barBlurTarget=hasText?TypedBarBlur:EmptyBarBlur;
        if(barBlurTicking||barBlur==barBlurTarget)return;
        if(!LiquidSpring.MotionEnabled||!IsVisible){SetBarBlur(barBlurTarget);return;}
        barBlurTicking=true;
        barBlurClock.Reset();
        CompositionTarget.Rendering+=OnBarBlurFrame;
    }
    void OnBarBlurFrame(object? sender,EventArgs e)
    {
        double dt=barBlurClock.Advance(e);
        if(dt==0)return;
        double step=(TypedBarBlur-EmptyBarBlur)*dt/BarBlurSeconds,left=barBlurTarget-barBlur;
        if(IsVisible&&Math.Abs(left)>step){SetBarBlur(barBlur+Math.Sign(left)*step);return;}
        SetBarBlur(barBlurTarget);
        StopBarBlur();
    }
    void SetBarBlur(double blur)
    {
        barBlur=blur;
        if(liquidBackdrop is not null)liquidBackdrop.BarBlur=blur;
    }
    void StopBarBlur()
    {
        if(!barBlurTicking)return;
        barBlurTicking=false;
        CompositionTarget.Rendering-=OnBarBlurFrame;
    }

    internal void FollowCapture(IntPtr window)=>liquidBackdrop?.Follow(window);

    /// <summary>Lets the light of the bar fall on the row that holds the answer; the first one when none is given.</summary>
    void DeliverAnswer(ResultItem? answer=null)
    {
        if(!glassLive||windowDragging||!LiquidSpring.MotionEnabled||SystemParameters.IsRemoteSession)return;
        // The rows of this answer get their place in the next layout.
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>
        {
            if(exiting||!Results.IsVisible||Results.Items.Count==0||panelMoving&&!panelOpening)return;
            var row=(answer is null?Results.ItemContainerGenerator.ContainerFromIndex(0):Results.ItemContainerGenerator.ContainerFromItem(answer)) as FrameworkElement;
            if(row is not {IsVisible:true})return;
            ResultsAnswer.Deliver(row.TranslatePoint(new Point(0,row.ActualHeight*0.5),ResultsIsland).Y);
        }));
    }

    /// <summary>Lights the rim under the caret. Waits for the layout the key caused, where the caret already is in its new place.</summary>
    void LightCaret()
    {
        if(caretLightQueued)return;
        caretLightQueued=true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>
        {
            caretLightQueued=false;
            if(exiting||!QueryBox.IsVisible)return;
            var caret=QueryBox.GetRectFromCharacterIndex(QueryBox.CaretIndex);
            if(caret.IsEmpty)return;
            double x=QueryBox.TranslatePoint(new Point(Math.Clamp(caret.X,0,QueryBox.ActualWidth),0),BarIsland).X;
            BarGlow.Key(x-BarIsland.ActualWidth*0.5);
        }));
    }
}
