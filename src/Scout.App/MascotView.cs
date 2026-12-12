using System;
using System.ComponentModel;
using System.Diagnostics;
using Scout.Core;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
namespace Scout;
internal static class ScoutMotion
{
    internal static bool Enabled=>SystemParameters.ClientAreaAnimation&&!SystemParameters.HighContrast&&Application.Current?.TryFindResource("UseAnimations") is not false;
    internal static void Reveal(UIElement element)
    {
        if(!Enabled)return;
        var duration=TimeSpan.FromMilliseconds(150);
        element.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(0,1,duration){FillBehavior=FillBehavior.Stop});
        if(element is FrameworkElement frame)
        {
            var move=new TranslateTransform();frame.RenderTransform=move;
            move.BeginAnimation(TranslateTransform.YProperty,new DoubleAnimation(5,0,duration){EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop});
        }
    }
}
public sealed class MascotView : FrameworkElement
{
    public static readonly DependencyProperty GazeProperty=DependencyProperty.Register(nameof(Gaze),typeof(double),typeof(MascotView),new FrameworkPropertyMetadata(0d,FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty BlinkProperty=DependencyProperty.Register(nameof(Blink),typeof(double),typeof(MascotView),new FrameworkPropertyMetadata(1d,FrameworkPropertyMetadataOptions.AffectsRender));
    public double Gaze{get=>(double)GetValue(GazeProperty);set=>SetValue(GazeProperty,value);}
    public double Blink{get=>(double)GetValue(BlinkProperty);set=>SetValue(BlinkProperty,value);}
    static readonly Geometry body=CreateBody();
    static readonly Brush eyeBrush=CreateEyes();
    static readonly Pen smilePen=CreateSmilePen();
    static Geometry CreateBody(){var value=Geometry.Parse(BrandArt.Body);value.Freeze();return value;}
    static Brush CreateEyes(){var value=new SolidColorBrush(Color.FromRgb(23,35,51));value.Freeze();return value;}
    static Pen CreateSmilePen(){var pen=new Pen(eyeBrush,5){StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round};pen.Freeze();return pen;}
    readonly DispatcherTimer blinkTimer=new(),idleTimer=new(){Interval=TimeSpan.FromMilliseconds(MascotReaction.FirstIdleDelay)};
    Brush bodyBrush=Brushes.DodgerBlue;
    readonly MascotReaction reaction=new();
    MascotPose pose=MascotPose.Neutral;
    bool reactionRendering;
    TimeSpan lastRenderingTime=TimeSpan.MinValue;
    long lastRenderTimestamp,lastPaintedTimestamp;
    MascotPose lastPaintedPose=MascotPose.Neutral;
    double lastPaintedBlink=1,lastPaintedGaze;
    MascotPhase lastPaintedPhase=MascotPhase.Idle;
    readonly ScaleTransform viewScale=new(),bodyScale=new(1,1,128,128);
    readonly TranslateTransform bodyMove=new();
    readonly RotateTransform bodyTilt=new(0,128,128);
    Window? hostWindow;
    bool CanAnimate=>IsVisible&&ScoutMotion.Enabled&&(hostWindow is null||hostWindow.IsVisible&&hostWindow.IsActive);
    public MascotView()
    {
        IsHitTestVisible=true;MouseEnter+=(_,_)=>Greet();
        // Block 3 · B: each glance sets the delay to the next one in its 28 s cycle.
        idleTimer.Tick+=(_,_)=>{if(CanAnimate){idleTimer.Interval=TimeSpan.FromMilliseconds(reaction.IdleGesture(Environment.TickCount64));StartReaction();}};
        Loaded+=(_,_)=>{AttachHost();SystemParameters.StaticPropertyChanged+=MotionChanged;ScheduleBlink();};
        Unloaded+=(_,_)=>{DetachHost();SystemParameters.StaticPropertyChanged-=MotionChanged;StopMotion();};
        blinkTimer.Tick+=(_,_)=>{blinkTimer.Stop();if(CanAnimate){var blink=new DoubleAnimationUsingKeyFrames();blink.KeyFrames.Add(new LinearDoubleKeyFrame(1,KeyTime.FromTimeSpan(TimeSpan.Zero)));blink.KeyFrames.Add(new LinearDoubleKeyFrame(.10,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(85))));blink.KeyFrames.Add(new LinearDoubleKeyFrame(1,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(175))));BeginAnimation(BlinkProperty,blink);}ScheduleBlink();};
        IsVisibleChanged+=(_,_)=>{if(IsVisible){ScheduleBlink();if(pose.Phase!=MascotPhase.Idle)StartReaction();}else{StopMotion();}};
    }
    void AttachHost()
    {
        var window=Window.GetWindow(this);
        if(ReferenceEquals(hostWindow,window))return;
        DetachHost();
        hostWindow=window;
        if(hostWindow is not null)
        {
            hostWindow.Activated+=HostActivated;
            hostWindow.Deactivated+=HostDeactivated;
        }
    }
    void DetachHost()
    {
        if(hostWindow is null)return;
        hostWindow.Activated-=HostActivated;
        hostWindow.Deactivated-=HostDeactivated;
        hostWindow=null;
    }
    void HostActivated(object? sender,EventArgs e)
    {
        ScheduleBlink();
        if(pose.Phase!=MascotPhase.Idle)StartReaction();
    }
    void HostDeactivated(object? sender,EventArgs e){blinkTimer.Stop();idleTimer.Stop();StopReaction();}
    void StartReaction()
    {
        if(!IsVisible||!ScoutMotion.Enabled||(hostWindow is not null&&!hostWindow.IsVisible))return;
        if(!reactionRendering)
        {
            reactionRendering=true;
            lastRenderingTime=TimeSpan.MinValue;
            lastRenderTimestamp=Stopwatch.GetTimestamp();
            CompositionTarget.Rendering+=OnCompositionRendering;
        }
    }
    void StopReaction()
    {
        if(!reactionRendering)return;
        reactionRendering=false;
        CompositionTarget.Rendering-=OnCompositionRendering;
    }
    void OnCompositionRendering(object? sender,EventArgs e)
    {
        if(e is RenderingEventArgs rendering)
        {
            if(rendering.RenderingTime==lastRenderingTime)return;
            lastRenderingTime=rendering.RenderingTime;
        }
        long now=Stopwatch.GetTimestamp();
        _=(now-lastRenderTimestamp)*1000.0/Stopwatch.Frequency;
        lastRenderTimestamp=now;
        AdvanceReaction();
    }
    void MotionChanged(object? sender,PropertyChangedEventArgs args){if(args.PropertyName is "ClientAreaAnimation" or "HighContrast"){StopMotion();ScheduleBlink();}}
    void StopMotion(){blinkTimer.Stop();idleTimer.Stop();idleTimer.Interval=TimeSpan.FromMilliseconds(MascotReaction.FirstIdleDelay);StopReaction();reaction.Reset();pose=MascotPose.Neutral;BeginAnimation(GazeProperty,null);BeginAnimation(BlinkProperty,null);Gaze=0;Blink=1;InvalidateVisual();}
    internal void RefreshMotion(){StopMotion();ScheduleBlink();InvalidateVisual();}
    internal void SetColor(string name){bodyBrush=BrandArt.Paint(name);InvalidateVisual();}
    void ScheduleBlink(){if(IsVisible&&ScoutMotion.Enabled){idleTimer.Start();blinkTimer.Interval=TimeSpan.FromMilliseconds(Random.Shared.Next(2400,5200));blinkTimer.Start();}}
    internal void Greet(){if(!IsVisible||!ScoutMotion.Enabled)return;reaction.Greet(Environment.TickCount64);StartReaction();}
    internal void Typing(bool hasText){if(!IsVisible||!ScoutMotion.Enabled){StopMotion();return;}if(hasText){reaction.Type(Environment.TickCount64);StartReaction();}else{reaction.Cancel(reaction.Revision,Environment.TickCount64);StartReaction();}}
    internal void Selection(){if(!IsVisible||!ScoutMotion.Enabled)return;reaction.Selection(Environment.TickCount64);StartReaction();}
    internal void Launch(){if(!IsVisible||!ScoutMotion.Enabled)return;reaction.Launch(Environment.TickCount64);StartReaction();}
    internal void SearchBegin(long revision,bool continuing=false){if(!IsVisible||!ScoutMotion.Enabled)return;if(continuing)reaction.Continue(revision,Environment.TickCount64);else reaction.Begin(revision,Environment.TickCount64);StartReaction();}
    internal void SearchPublished(long revision,int count,bool changed,bool complete){if(!IsVisible||!ScoutMotion.Enabled)return;reaction.Publish(revision,count,changed,complete,Environment.TickCount64);StartReaction();}
    internal void SearchFailed(long revision){if(!IsVisible||!ScoutMotion.Enabled)return;reaction.Fail(revision,Environment.TickCount64);StartReaction();}
    void AdvanceReaction()
    {
        if(!IsVisible||!ScoutMotion.Enabled){StopMotion();return;}
        long nowTicks=Environment.TickCount64;
        var next=reaction.Sample(nowTicks);
        bool stopping=next.Phase==MascotPhase.Idle||(hostWindow is not null&&(!hostWindow.IsVisible||!hostWindow.IsActive)&&next.Phase!=MascotPhase.Attention);
        // Pace active mascot animations smoothly (~30 Hz) and skip subpixel-identical frames so DWM Acrylic doesn't recompose at 60-165 Hz.
        bool phaseChanged=next.Phase!=lastPaintedPhase;
        bool frameDue=nowTicks-lastPaintedTimestamp>=33||stopping||phaseChanged;
        if(frameDue)
        {
            bool visualChanged=phaseChanged
                ||Math.Abs(next.BodyX-lastPaintedPose.BodyX)>0.04
                ||Math.Abs(next.Bob-lastPaintedPose.Bob)>0.04
                ||Math.Abs(next.Tilt-lastPaintedPose.Tilt)>0.04
                ||Math.Abs(next.ScaleX-lastPaintedPose.ScaleX)>0.002
                ||Math.Abs(next.ScaleY-lastPaintedPose.ScaleY)>0.002
                ||Math.Abs(next.EyeX-lastPaintedPose.EyeX)>0.04
                ||Math.Abs(next.EyeY-lastPaintedPose.EyeY)>0.04
                ||Math.Abs(next.EyeHeight-lastPaintedPose.EyeHeight)>0.05
                ||Math.Abs(next.Curious-lastPaintedPose.Curious)>0.005
                ||Math.Abs(next.Happy-lastPaintedPose.Happy)>0.005
                ||Math.Abs(Blink-lastPaintedBlink)>0.005
                ||Math.Abs(Gaze-lastPaintedGaze)>0.005;
            pose=next;
            if(visualChanged)
            {
                lastPaintedTimestamp=nowTicks;
                lastPaintedPose=next;
                lastPaintedPhase=next.Phase;
                lastPaintedBlink=Blink;
                lastPaintedGaze=Gaze;
                InvalidateVisual();
            }
        }
        else pose=next;
        if(stopping)StopReaction();
    }
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        viewScale.ScaleX=ActualWidth/256;viewScale.ScaleY=ActualHeight/256;
        bodyMove.X=pose.BodyX;bodyMove.Y=pose.Bob;
        bodyTilt.Angle=pose.Tilt;
        bodyScale.ScaleX=pose.ScaleX;bodyScale.ScaleY=pose.ScaleY;
        dc.PushTransform(viewScale);
        dc.PushTransform(bodyMove);dc.PushTransform(bodyTilt);dc.PushTransform(bodyScale);dc.DrawGeometry(bodyBrush,null,body);
        dc.PushClip(body);
        var height=Math.Max(4,(ScoutMotion.Enabled?pose.EyeHeight*Blink:48));
        for(int i=0;i<2;i++)
        {
            double x=(i==0?106.5:147.5)+pose.EyeX,y=127+pose.EyeY-(i==1?4.8*pose.Curious:0);
            dc.PushOpacity(1-pose.Happy);dc.DrawRoundedRectangle(eyeBrush,null,new Rect(x-8.5,y-height/2,17*(1-(i==1?.13:0)*pose.Curious),height),8.5,8.5);dc.Pop();
            if(pose.Happy>0)
            {
                var smile=new StreamGeometry();using(var path=smile.Open()){path.BeginFigure(new Point(x-10,y+3),false,false);path.QuadraticBezierTo(new Point(x,y-10*Blink),new Point(x+10,y+3),true,false);}smile.Freeze();
                dc.PushOpacity(pose.Happy);dc.DrawGeometry(null,smilePen,smile);dc.Pop();
            }
        }
        dc.Pop();dc.Pop();dc.Pop();dc.Pop();dc.Pop();
    }
}
