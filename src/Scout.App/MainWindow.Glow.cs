using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Scout.Glass;
namespace Scout;

public partial class MainWindow
{
    // An empty bar is almost clear; with text in it the desktop calms down so that only the text is read.
    const double EmptyBarBlur=0.6,TypedBarBlur=2.0,BarBlurSeconds=0.18;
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
