#nullable enable
using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Scout.Core;

namespace Scout.Setup;

/// <summary>The app mascot's life in the installer. The same MascotReaction
/// state machine that drives Scout's header mascot (greeting, idle gestures,
/// typing, selection, search attention, found/happy, error, launch) is sampled
/// here and applied to a separate pose layer of the large installer mascot, so
/// it composes with the existing per-phase keyframe gestures instead of
/// fighting them. It only ticks while a reaction is playing, and stays still
/// when Windows animations are off or high contrast is on.</summary>
internal sealed class MascotPoseLayer : IDisposable
{
    readonly MascotReaction reaction=new();
    readonly ScaleTransform scale,eyeHeight;readonly RotateTransform tilt;readonly TranslateTransform bob,eyes;
    readonly UIElement eyeShapes,smile;readonly FrameworkElement rig;
    readonly DispatcherTimer frame=new(DispatcherPriority.Render){Interval=TimeSpan.FromMilliseconds(33)};
    readonly DispatcherTimer idle=new(){Interval=TimeSpan.FromMilliseconds(4900)};
    long revision;bool hovering,disposed;

    internal MascotPoseLayer(Window window,FrameworkElement rig,ScaleTransform scale,RotateTransform tilt,TranslateTransform bob,ScaleTransform eyeHeight,TranslateTransform eyes,UIElement eyeShapes,UIElement smile)
    {
        this.rig=rig;this.scale=scale;this.tilt=tilt;this.bob=bob;this.eyeHeight=eyeHeight;this.eyes=eyes;this.eyeShapes=eyeShapes;this.smile=smile;
        frame.Tick+=(_,_)=>Advance();
        idle.Tick+=(_,_)=>Play(now=>reaction.IdleGesture(now));
        // The mascot sits under decorative, hit-test-free layers: greet on hover
        // by testing the pointer against its bounds instead of taking input.
        window.PreviewMouseMove+=Hover;window.MouseLeave+=(_,_)=>hovering=false;
        SystemParameters.StaticPropertyChanged+=MotionChanged;
    }
    static bool Enabled=>SystemParameters.ClientAreaAnimation&&!SystemParameters.HighContrast;
    internal void Start(){if(disposed||!Enabled)return;idle.Start();Greet();}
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
        if(!frame.IsEnabled)frame.Start();
    }
    void Hover(object sender,MouseEventArgs e)
    {
        if(disposed||!rig.IsVisible)return;
        var point=e.GetPosition(rig);
        bool inside=point.X>=40&&point.Y>=20&&point.X<=216&&point.Y<=236;
        if(inside&&!hovering)Greet();
        hovering=inside;
    }
    void Advance()
    {
        if(disposed||!Enabled){Reset();return;}
        Apply(reaction.Sample(Environment.TickCount64));
    }
    void Apply(MascotPose pose)
    {
        scale.ScaleX=pose.ScaleX;scale.ScaleY=pose.ScaleY;
        tilt.Angle=pose.Tilt;bob.Y=pose.Bob;
        eyes.X=pose.EyeX;eyes.Y=pose.EyeY-2.4*pose.Curious;
        eyeHeight.ScaleY=Math.Clamp(pose.EyeHeight/48.0,0.08,1.4);
        eyeShapes.Opacity=1-pose.Happy;smile.Opacity=pose.Happy;
        if(pose.Phase==MascotPhase.Idle)frame.Stop();
    }
    void Reset(){frame.Stop();reaction.Reset();Apply(MascotPose.Neutral);}
    void MotionChanged(object? sender,System.ComponentModel.PropertyChangedEventArgs args)
    {
        if(args.PropertyName is not ("ClientAreaAnimation" or "HighContrast"))return;
        if(Enabled){if(!disposed)idle.Start();}else{idle.Stop();Reset();}
    }
    public void Dispose()
    {
        if(disposed)return;disposed=true;
        frame.Stop();idle.Stop();SystemParameters.StaticPropertyChanged-=MotionChanged;
    }
}
