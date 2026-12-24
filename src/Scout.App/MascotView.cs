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
    internal readonly record struct SpringToken(double Stiffness,double Damping,int DurationMs,double DampingRatio);

    internal const int StaggerStepMs=18;
    internal const int MaxStaggerMs=90;
    internal const int RapidTypingWindowMs=250;

    internal static readonly TimeSpan OpticalEnterDuration=TimeSpan.FromMilliseconds(120);
    internal static readonly TimeSpan OpticalExitDuration=TimeSpan.FromMilliseconds(90);
    internal static readonly TimeSpan ReducedMotionCrossfadeMax=TimeSpan.FromMilliseconds(80);

    internal static readonly SpringToken Snappy=new(685.39,47.12,240,0.90);
    internal static readonly SpringToken SnappyExit=new(1218.47,69.81,180,1.00);
    internal static readonly SpringToken Smooth=new(341.51,35.48,340,0.96);
    internal static readonly SpringToken SmoothExit=new(607.13,49.28,255,1.00);
    internal static readonly SpringToken Fluid=new(246.74,25.13,400,0.80);
    internal static readonly SpringToken FluidExit=new(438.65,39.79,300,0.95);
    internal static readonly SpringToken Micro=new(2014.21,85.27,140,0.95);
    internal static readonly SpringToken MicroExit=new(3580.81,119.68,105,1.00);

    internal static bool Enabled=>SystemParameters.ClientAreaAnimation&&!SystemParameters.HighContrast&&Application.Current?.TryFindResource("UseAnimations") is not false;

    internal static int ComputeStaggerMs(int index,bool isRapidTyping)
    {
        if(!Enabled||isRapidTyping||index<=0)return 0;
        return Math.Min(MaxStaggerMs,index*StaggerStepMs);
    }

    internal static IEasingFunction DecelerateEase()=>new CubicEase{EasingMode=EasingMode.EaseOut};
    internal static IEasingFunction AccelerateEase()=>new CubicEase{EasingMode=EasingMode.EaseIn};

    internal static DoubleAnimation OpticalEnter(double from,double to)=>new(from,to,OpticalEnterDuration)
        {EasingFunction=DecelerateEase(),FillBehavior=FillBehavior.Stop};
    internal static DoubleAnimation OpticalExit(double from,double to)=>new(from,to,OpticalExitDuration)
        {EasingFunction=AccelerateEase(),FillBehavior=FillBehavior.Stop};

    internal static void Arrive(FrameworkElement stage)
    {
        if(!Enabled){stage.RenderTransform=Transform.Identity;return;}
        var scale=new ScaleTransform(1,1);
        var move=new TranslateTransform();
        stage.RenderTransformOrigin=new Point(.5,0);
        stage.RenderTransform=new TransformGroup{Children={scale,move}};
        DoubleAnimation Ease(double from,double to)=>new(from,to,TimeSpan.FromMilliseconds(145))
            {EasingFunction=DecelerateEase(),FillBehavior=FillBehavior.Stop};
        scale.BeginAnimation(ScaleTransform.ScaleXProperty,Ease(.977,1));
        scale.BeginAnimation(ScaleTransform.ScaleYProperty,Ease(.977,1));
        move.BeginAnimation(TranslateTransform.YProperty,Ease(4,0));
    }
    internal static void Reveal(UIElement element)=>Reveal(element,0,false);
    internal static void Reveal(UIElement element,int staggerIndex,bool isRapidTyping)
    {
        if(!Enabled)return;
        var begin=TimeSpan.FromMilliseconds(ComputeStaggerMs(staggerIndex,isRapidTyping));
        var duration=TimeSpan.FromMilliseconds(150);
        element.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(0,1,OpticalEnterDuration){BeginTime=begin,EasingFunction=DecelerateEase(),FillBehavior=FillBehavior.Stop});
        if(element is FrameworkElement frame)
        {
            var move=new TranslateTransform();frame.RenderTransform=move;
            move.BeginAnimation(TranslateTransform.YProperty,new DoubleAnimation(5,0,duration){BeginTime=begin,EasingFunction=DecelerateEase(),FillBehavior=FillBehavior.Stop});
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
    static readonly Point[] starOutline=CreateStarOutline();
    static readonly Brush eyeBrush=CreateEyes();
    static readonly Pen smilePen=CreateSmilePen();
    static Geometry CreateBody(){var value=Geometry.Parse(BrandArt.Body);value.Freeze();return value;}
    static Point[] CreateStarOutline()
    {
        var flat=body.GetFlattenedPathGeometry(0.12,ToleranceType.Absolute);
        var pts=new Point[132];
        for(int i=0;i<pts.Length;i++)
            flat.GetPointAtFractionLength(i/(double)pts.Length,out pts[i],out _);
        return pts;
    }
    static Brush CreateEyes(){var value=new SolidColorBrush(Color.FromRgb(23,35,51));value.Freeze();return value;}
    static Pen CreateSmilePen(){var pen=new Pen(eyeBrush,5){StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round};pen.Freeze();return pen;}
    static double Smoothstep(double t){t=Math.Clamp(t,0.0,1.0);return t*t*(3.0-2.0*t);}
    readonly DispatcherTimer blinkTimer=new(),idleTimer=new(){Interval=TimeSpan.FromMilliseconds(MascotReaction.FirstIdleDelay)};
    Brush bodyBrush=Brushes.DodgerBlue;
    Color bodyBaseColor=Color.FromRgb(66,156,255);
    readonly MascotReaction reaction=new();
    MascotPose pose=MascotPose.Neutral;
    bool reactionRendering;
    bool searchActive;
    long searchAnimRevision;
    double analyzeBlend,analyzePhase;
    long lastAnalyzeTick,dotsUntil;
    TimeSpan lastRenderingTime=TimeSpan.MinValue;
    long lastRenderTimestamp,lastPaintedTimestamp;
    MascotPose lastPaintedPose=MascotPose.Neutral;
    double lastPaintedBlink=1,lastPaintedGaze;
    MascotPhase lastPaintedPhase=MascotPhase.Idle;
    readonly ScaleTransform viewScale=new(),bodyScale=new(1,1,128,128);
    readonly TranslateTransform bodyMove=new();
    readonly RotateTransform bodyTilt=new(0,128,128);
    Window? hostWindow;
    bool IsAnalyzing=>searchActive||analyzeBlend>0.001||Environment.TickCount64<dotsUntil;
    bool CanAnimate=>IsVisible&&ScoutMotion.Enabled&&(hostWindow is null||hostWindow.IsVisible&&hostWindow.IsActive);
    public MascotView()
    {
        IsHitTestVisible=true;MouseEnter+=(_,_)=>Greet();
        // Block 3 · B: each glance sets the delay to the next one in its 28 s cycle.
        idleTimer.Tick+=(_,_)=>{if(CanAnimate){idleTimer.Interval=TimeSpan.FromMilliseconds(reaction.IdleGesture(Environment.TickCount64));StartReaction();}};
        Loaded+=(_,_)=>{AttachHost();SystemParameters.StaticPropertyChanged+=MotionChanged;ScheduleBlink();};
        Unloaded+=(_,_)=>{DetachHost();SystemParameters.StaticPropertyChanged-=MotionChanged;StopMotion();};
        blinkTimer.Tick+=(_,_)=>{blinkTimer.Stop();if(CanAnimate&&!IsAnalyzing){var blink=new DoubleAnimationUsingKeyFrames();blink.KeyFrames.Add(new LinearDoubleKeyFrame(1,KeyTime.FromTimeSpan(TimeSpan.Zero)));blink.KeyFrames.Add(new LinearDoubleKeyFrame(.10,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(85))));blink.KeyFrames.Add(new LinearDoubleKeyFrame(1,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(175))));BeginAnimation(BlinkProperty,blink);}ScheduleBlink();};
        IsVisibleChanged+=(_,_)=>{if(IsVisible){ScheduleBlink();if(pose.Phase!=MascotPhase.Idle||IsAnalyzing){lastAnalyzeTick=Environment.TickCount64;StartReaction();}}else{StopMotion();}};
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
        if(pose.Phase!=MascotPhase.Idle||IsAnalyzing){lastAnalyzeTick=Environment.TickCount64;StartReaction();}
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
            lastAnalyzeTick=Environment.TickCount64;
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
    void StopMotion(){blinkTimer.Stop();idleTimer.Stop();idleTimer.Interval=TimeSpan.FromMilliseconds(MascotReaction.FirstIdleDelay);StopReaction();searchActive=false;dotsUntil=0;analyzeBlend=0;analyzePhase=0;reaction.Reset();pose=MascotPose.Neutral;BeginAnimation(GazeProperty,null);BeginAnimation(BlinkProperty,null);Gaze=0;Blink=1;InvalidateVisual();}
    internal void RefreshMotion(){StopMotion();ScheduleBlink();InvalidateVisual();}
    internal void SetColor(string name){bodyBrush=BrandArt.Paint(name);bodyBaseColor=bodyBrush is SolidColorBrush scb?scb.Color:Color.FromRgb(66,156,255);InvalidateVisual();}
    void ScheduleBlink(){if(IsVisible&&ScoutMotion.Enabled){idleTimer.Start();blinkTimer.Interval=TimeSpan.FromMilliseconds(Random.Shared.Next(2400,5200));blinkTimer.Start();}}
    internal void Greet(){if(!IsVisible||!ScoutMotion.Enabled)return;reaction.Greet(Environment.TickCount64);StartReaction();}
    internal void Typing(bool hasText){if(!IsVisible||!ScoutMotion.Enabled){StopMotion();return;}if(hasText){
            long now=Environment.TickCount64;
            // One uninterrupted wave per burst, even if each query completes immediately.
            dotsUntil=now+460;
            searchActive=false;
            reaction.Type(now);
            StartReaction();
        }else{dotsUntil=0;searchActive=false;reaction.Cancel(reaction.Revision,Environment.TickCount64);StartReaction();}}
    internal void Selection(){if(!IsVisible||!ScoutMotion.Enabled)return;reaction.Selection(Environment.TickCount64);StartReaction();}
    internal void Launch(){if(!IsVisible||!ScoutMotion.Enabled)return;dotsUntil=0;searchActive=false;reaction.Launch(Environment.TickCount64);StartReaction();}
    internal void SearchBegin(long revision,bool continuing=false){if(!IsVisible||!ScoutMotion.Enabled)return;searchAnimRevision=revision;if(!searchActive&&analyzeBlend<.01)dotsUntil=Math.Max(dotsUntil,Environment.TickCount64+380);searchActive=true;if(continuing)reaction.Continue(revision,Environment.TickCount64);else reaction.Begin(revision,Environment.TickCount64);StartReaction();}
    internal void SearchPublished(long revision,int count,bool changed,bool complete){if(!IsVisible||!ScoutMotion.Enabled)return;if(complete&&revision==searchAnimRevision)searchActive=false;reaction.Publish(revision,count,changed,complete,Environment.TickCount64);StartReaction();}
    internal void FinishSearchAnimation(long revision)
    {
        // A cancelled or superseded query may never publish a final batch.
        if(revision==searchAnimRevision)searchActive=false;
    }
    internal void SearchComplete(long revision){if(!IsVisible||!ScoutMotion.Enabled)return;if(revision==searchAnimRevision)searchActive=false;reaction.Publish(revision,1,false,true,Environment.TickCount64);StartReaction();}
    internal void SearchFailed(long revision){if(!IsVisible||!ScoutMotion.Enabled)return;if(revision==searchAnimRevision)searchActive=false;reaction.Fail(revision,Environment.TickCount64);StartReaction();}
    void AdvanceReaction()
    {
        if(!IsVisible||!ScoutMotion.Enabled){StopMotion();return;}
        long nowTicks=Environment.TickCount64;
        double dtSec=Math.Clamp((nowTicks-lastAnalyzeTick)/1000.0,0.001,0.05);
        lastAnalyzeTick=nowTicks;
        if(searchActive||nowTicks<dotsUntil)
        {
            analyzeBlend=Math.Min(1.0,analyzeBlend+dtSec/0.155);
            analyzePhase+=dtSec*6.8;
        }
        else if(analyzeBlend>0.0)
        {
            analyzeBlend=Math.Max(0.0,analyzeBlend-dtSec/0.22);
            analyzePhase+=dtSec*6.8;
        }
        bool analyzingNow=IsAnalyzing;
        var next=reaction.Sample(nowTicks);
        bool hostInactive=hostWindow is not null&&(!hostWindow.IsVisible||!hostWindow.IsActive);
        bool stopping=(!analyzingNow&&next.Phase==MascotPhase.Idle)||(hostInactive&&next.Phase!=MascotPhase.Attention);
        // 60 Hz during crisp analyzing morph/wave; ~30 Hz for subtle idle/eye reactions.
        long minFrameMs=analyzingNow?16:33;
        bool phaseChanged=next.Phase!=lastPaintedPhase;
        bool frameDue=nowTicks-lastPaintedTimestamp>=minFrameMs||stopping||phaseChanged;
        if(frameDue)
        {
            bool visualChanged=analyzingNow||stopping||phaseChanged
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
    SolidColorBrush CreateGlowBrush(double shine)
    {
        double s=Math.Clamp(shine,0.0,1.0);
        byte r=(byte)(bodyBaseColor.R+(255-bodyBaseColor.R)*s);
        byte g=(byte)(bodyBaseColor.G+(255-bodyBaseColor.G)*s);
        byte b=(byte)(bodyBaseColor.B+(255-bodyBaseColor.B)*s);
        var brush=new SolidColorBrush(Color.FromRgb(r,g,b));
        brush.Freeze();
        return brush;
    }
    void RenderAnalyzing(DrawingContext dc)
    {
        double morph=Smoothstep(analyzeBlend);
        double dotOpacity=Smoothstep(analyzeBlend*1.6);
        double spread=70.0*Smoothstep((analyzeBlend-0.14)/0.86);
        double eyeOpacity=1.0-Smoothstep(analyzeBlend*1.45);
        double waveGain=Smoothstep((analyzeBlend-0.35)/0.65);

        double WavePulse(int idx)
        {
            double s=0.5+0.5*Math.Sin(analyzePhase-idx*1.15);
            return s*s;
        }

        double pLeft=WavePulse(0),pCenter=WavePulse(1),pRight=WavePulse(2);
        double centerTargetR=14.5+7.6*(pCenter*waveGain+(1.0-waveGain));
        double centerR=94.0*(1.0-morph)+centerTargetR*morph;

        dc.PushTransform(viewScale);

        if(dotOpacity>0.01)
        {
            dc.PushOpacity(dotOpacity);
            double rLeft=13.0+((14.5+7.6*pLeft)-13.0)*waveGain;
            double rRight=13.0+((14.5+7.6*pRight)-13.0)*waveGain;
            dc.DrawEllipse(CreateGlowBrush((0.07+0.30*pLeft)*waveGain),null,new Point(128.0-spread,128.0),rLeft,rLeft);
            dc.DrawEllipse(CreateGlowBrush((0.07+0.30*pRight)*waveGain),null,new Point(128.0+spread,128.0),rRight,rRight);
            dc.Pop();
        }

        if(morph>=1.0)
        {
            dc.DrawEllipse(CreateGlowBrush(0.12*pCenter),null,new Point(128,128),centerR,centerR);
            dc.Pop();
            return;
        }
        var morphed=new StreamGeometry();
        using(var path=morphed.Open())
        {
            var center=new Point(128.0,128.0);
            for(int i=0;i<starOutline.Length;i++)
            {
                Vector v=starOutline[i]-center;
                double len=v.Length;
                Point pt=len>0.001?center+v*(1.0-morph+morph*centerR/len):center;
                if(i==0)path.BeginFigure(pt,true,true);
                else path.LineTo(pt,true,false);
            }
        }
        morphed.Freeze();

        bodyTilt.Angle=-1.6*Math.Sin(Math.PI*morph);
        dc.PushTransform(bodyTilt);
        dc.DrawGeometry(CreateGlowBrush(0.12*waveGain*pCenter),null,morph<=0.001?body:morphed);
        if(eyeOpacity>0.01)
        {
            dc.PushClip(morphed);
            dc.PushOpacity(eyeOpacity);
            double eyeH=Math.Max(4.0,48.0*Blink);
            for(int i=0;i<2;i++)
            {
                double x=i==0?106.5:147.5;
                dc.DrawRoundedRectangle(eyeBrush,null,new Rect(x-8.5,127.0-eyeH/2.0,17.0,eyeH),8.5,8.5);
            }
            dc.Pop();
            dc.Pop();
        }
        dc.Pop();
        dc.Pop();
    }
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        viewScale.ScaleX=ActualWidth/256;viewScale.ScaleY=ActualHeight/256;
        if(analyzeBlend>0.001&&ScoutMotion.Enabled)
        {
            RenderAnalyzing(dc);
            return;
        }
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
