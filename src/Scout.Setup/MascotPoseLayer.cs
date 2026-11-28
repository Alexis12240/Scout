#nullable enable
using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Scout.Core;

namespace Scout.Setup;

/// <summary>The app mascot's life in the installer. The same MascotReaction
/// state machine that drives Scout's header mascot (greeting, idle gestures,
/// typing, selection, search attention, found, error, launch) is sampled
/// here and applied to a separate pose layer of the large installer mascot, so
/// it composes with the existing per-phase keyframe gestures instead of
/// fighting them. It renders via CompositionTarget.Rendering only while a
/// reaction or smooth pointer gaze is active, and stays still when Windows
/// animations are off or high contrast is on.</summary>
internal sealed class MascotPoseLayer : IDisposable
{
    readonly MascotReaction reaction=new();
    readonly ScaleTransform scale,eyeHeight;readonly RotateTransform tilt;readonly TranslateTransform bob,eyes;
    readonly Window window;readonly FrameworkElement rig;
    readonly Path? eyeShapes,happyEyeShapes;
    readonly DispatcherTimer idle=new(){Interval=TimeSpan.FromMilliseconds(MascotReaction.FirstIdleDelay)};
    long revision,lastRenderTicks;
    double targetGazeX,targetGazeY,currentGazeX,currentGazeY;
    double targetHover,currentHover;
    bool hovering,pointerTrackingEnabled=true,started,renderingSubscribed,disposed;

    internal MascotPoseLayer(Window window,FrameworkElement rig,ScaleTransform scale,RotateTransform tilt,TranslateTransform bob,ScaleTransform eyeHeight,TranslateTransform eyes,Path? eyeShapes=null,Path? happyEyeShapes=null)
    {
        this.window=window;this.rig=rig;this.scale=scale;this.tilt=tilt;this.bob=bob;this.eyeHeight=eyeHeight;this.eyes=eyes;
        this.eyeShapes=eyeShapes??rig.FindName("EyeShapes") as Path;
        this.happyEyeShapes=happyEyeShapes??rig.FindName("HappyEyeShapes") as Path;
        // Block 3 · B rhythm: each glance schedules the next one of the 28 s cycle.
        idle.Tick+=(_,_)=>Play(now=>idle.Interval=TimeSpan.FromMilliseconds(reaction.IdleGesture(now)));
        // The mascot sits under decorative, hit-test-free layers: greet on hover
        // and track pointer gaze by testing the pointer against rig bounds.
        window.PreviewMouseMove+=OnWindowMouseMove;
        window.MouseLeave+=OnWindowMouseLeave;
        SystemParameters.StaticPropertyChanged+=MotionChanged;
    }
    static bool Enabled=>SystemParameters.ClientAreaAnimation&&!SystemParameters.HighContrast;
    internal void Start()
    {
        if(disposed||!Enabled)return;
        if(!idle.IsEnabled)idle.Start();
        if(!started){started=true;Greet();}
    }
    internal void SetPointerTracking(bool enabled)
    {
        if(disposed||pointerTrackingEnabled==enabled)return;
        pointerTrackingEnabled=enabled;
        if(!enabled)
        {
            targetGazeX=0;targetGazeY=0;targetHover=0;
            if(Enabled)StartRendering();
        }
    }
    internal void SetControlHover(bool hovered)
    {
        if(disposed||!Enabled)return;
        double next=hovered&&pointerTrackingEnabled?1.0:0.0;
        if(Math.Abs(targetHover-next)<0.001)return;
        targetHover=next;
        StartRendering();
    }
    internal void Greet()=>Play(now=>reaction.Greet(now));
    internal void Typing()=>Play(now=>reaction.Type(now));
    internal void Selection()=>Play(now=>reaction.Selection(now));
    internal void Launch()=>Play(now=>reaction.Launch(now));
    internal void InstallBegin(){revision++;long current=revision;Play(now=>reaction.Begin(current,now));}
    internal void InstallFinished()=>Play(now=>reaction.Publish(revision,1,false,true,now));
    internal void InstallFailed()=>Play(now=>reaction.Fail(revision,now));
    internal void InstallCancelled()=>Play(now=>reaction.Cancel(revision,now));

    void Play(Action<long> react)
    {
        if(disposed||!Enabled)return;
        react(Environment.TickCount64);
        StartRendering();
    }
    void OnWindowMouseMove(object sender,MouseEventArgs e)
    {
        if(disposed||!Enabled||!rig.IsVisible||PresentationSource.FromVisual(rig) is null)return;
        Point point;
        try{point=e.GetPosition(rig);}catch(InvalidOperationException){return;}
        bool inside=point.X>=40&&point.Y>=20&&point.X<=216&&point.Y<=236;
        if(inside&&!hovering)Greet();
        hovering=inside;
        if(!pointerTrackingEnabled)return;
        double nextX=Math.Clamp((point.X-128.0)/42.0,-7.5,7.5);
        double nextY=Math.Clamp((point.Y-127.0)/48.0,-4.5,4.5);
        if(Math.Abs(targetGazeX-nextX)>0.05||Math.Abs(targetGazeY-nextY)>0.05)
        {
            targetGazeX=nextX;targetGazeY=nextY;
            StartRendering();
        }
    }
    void OnWindowMouseLeave(object? sender,MouseEventArgs e)
    {
        hovering=false;
        if(disposed)return;
        targetGazeX=0;targetGazeY=0;targetHover=0;
        if(Enabled)StartRendering();
    }
    void StartRendering()
    {
        if(disposed||renderingSubscribed)return;
        renderingSubscribed=true;
        lastRenderTicks=0;
        CompositionTarget.Rendering+=OnRendering;
    }
    void StopRendering()
    {
        if(!renderingSubscribed)return;
        renderingSubscribed=false;
        lastRenderTicks=0;
        CompositionTarget.Rendering-=OnRendering;
    }
    void OnRendering(object? sender,EventArgs e)
    {
        if(disposed||!Enabled){Reset();return;}
        long nowTicks=Stopwatch.GetTimestamp();
        double dt=lastRenderTicks==0?1.0/60.0:Math.Clamp((nowTicks-lastRenderTicks)/(double)Stopwatch.Frequency,0.0,0.05);
        lastRenderTicks=nowTicks;
        var basePose=reaction.Sample(Environment.TickCount64);
        bool idlePhase=basePose.Phase==MascotPhase.Idle;
        double weight=idlePhase&&pointerTrackingEnabled?1.0:0.0;
        double goalX=targetGazeX*weight,goalY=targetGazeY*weight,goalHover=targetHover*weight;
        double alpha=1.0-Math.Exp(-11.0*dt);
        currentGazeX+=(goalX-currentGazeX)*alpha;
        currentGazeY+=(goalY-currentGazeY)*alpha;
        currentHover+=(goalHover-currentHover)*alpha;
        bool settled=idlePhase&&Math.Abs(goalX-currentGazeX)<0.02&&Math.Abs(goalY-currentGazeY)<0.02&&Math.Abs(goalHover-currentHover)<0.01;
        if(settled){currentGazeX=goalX;currentGazeY=goalY;currentHover=goalHover;}
        var effective=basePose with
        {
            EyeX=basePose.EyeX+currentGazeX,
            EyeY=basePose.EyeY+currentGazeY,
            Tilt=basePose.Tilt+currentHover*0.65,
            EyeHeight=basePose.EyeHeight*(1.0+0.03*currentHover)
        };
        Apply(effective);
        if(settled)StopRendering();
    }
    internal void Apply(MascotPose pose)
    {
        scale.ScaleX=pose.ScaleX;scale.ScaleY=pose.ScaleY;
        tilt.Angle=pose.Tilt;bob.X=pose.BodyX;bob.Y=pose.Bob;
        eyes.X=pose.EyeX;eyes.Y=pose.EyeY-2.4*pose.Curious;
        eyeHeight.ScaleY=Math.Clamp(pose.EyeHeight/48.0,0.08,1.4);
        double happy=Math.Clamp(pose.Happy,0,1);
        if(eyeShapes is not null)
        {
            eyeShapes.Opacity=1-happy;
            eyeShapes.Visibility=happy>=1?Visibility.Collapsed:Visibility.Visible;
        }
        if(happyEyeShapes is not null)
        {
            happyEyeShapes.Opacity=happy;
            happyEyeShapes.Visibility=happy>0?Visibility.Visible:Visibility.Collapsed;
        }
    }
    void Reset()
    {
        StopRendering();reaction.Reset();
        targetGazeX=targetGazeY=currentGazeX=currentGazeY=targetHover=currentHover=0;
        Apply(MascotPose.Neutral);
    }
    void MotionChanged(object? sender,System.ComponentModel.PropertyChangedEventArgs args)
    {
        if(args.PropertyName is not ("ClientAreaAnimation" or "HighContrast"))return;
        if(Enabled){if(!disposed&&!idle.IsEnabled)idle.Start();}
        else{idle.Stop();Reset();}
    }
    public void Dispose()
    {
        if(disposed)return;disposed=true;
        StopRendering();idle.Stop();
        window.PreviewMouseMove-=OnWindowMouseMove;
        window.MouseLeave-=OnWindowMouseLeave;
        SystemParameters.StaticPropertyChanged-=MotionChanged;
    }
}
