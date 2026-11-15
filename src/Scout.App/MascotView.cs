using System;
using System.ComponentModel;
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
    static Geometry CreateBody(){var value=Geometry.Parse(BrandArt.Body);value.Freeze();return value;}
    static Brush CreateEyes(){var value=new SolidColorBrush(Color.FromRgb(23,35,51));value.Freeze();return value;}
    readonly DispatcherTimer blinkTimer=new(),idleTimer=new(){Interval=TimeSpan.FromMilliseconds(1400)};
    Brush bodyBrush=Brushes.DodgerBlue;
    readonly MascotReaction reaction=new();
    MascotPose pose=MascotPose.Neutral;
    readonly DispatcherTimer reactionTimer=new(DispatcherPriority.Render){Interval=TimeSpan.FromMilliseconds(33)};
    public MascotView()
    {
        IsHitTestVisible=true;MouseEnter+=(_,_)=>Greet();
        reactionTimer.Tick+=(_,_)=>AdvanceReaction();Loaded+=(_,_)=>{SystemParameters.StaticPropertyChanged+=MotionChanged;ScheduleBlink();};Unloaded+=(_,_)=>{SystemParameters.StaticPropertyChanged-=MotionChanged;StopMotion();};
        blinkTimer.Tick+=(_,_)=>{blinkTimer.Stop();if(ScoutMotion.Enabled){var blink=new DoubleAnimationUsingKeyFrames();blink.KeyFrames.Add(new LinearDoubleKeyFrame(1,KeyTime.FromTimeSpan(TimeSpan.Zero)));blink.KeyFrames.Add(new LinearDoubleKeyFrame(.10,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(85))));blink.KeyFrames.Add(new LinearDoubleKeyFrame(1,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(175))));BeginAnimation(BlinkProperty,blink);}ScheduleBlink();};
        IsVisibleChanged+=(_,_)=>{if(IsVisible)ScheduleBlink();else{StopMotion();}};
    }
    void MotionChanged(object? sender,PropertyChangedEventArgs args){if(args.PropertyName is "ClientAreaAnimation" or "HighContrast"){StopMotion();ScheduleBlink();}}
    void StopMotion(){blinkTimer.Stop();idleTimer.Stop();reactionTimer.Stop();reaction.Reset();pose=MascotPose.Neutral;BeginAnimation(GazeProperty,null);BeginAnimation(BlinkProperty,null);Gaze=0;Blink=1;InvalidateVisual();}
    internal void RefreshMotion(){StopMotion();ScheduleBlink();InvalidateVisual();}
    internal void SetColor(string name){bodyBrush=BrandArt.Paint(name);InvalidateVisual();}
    void ScheduleBlink(){if(IsVisible&&ScoutMotion.Enabled){blinkTimer.Interval=TimeSpan.FromMilliseconds(Random.Shared.Next(2400,5200));blinkTimer.Start();}}
    internal void Greet(){if(!IsVisible||!ScoutMotion.Enabled)return;reaction.Greet(Environment.TickCount64);reactionTimer.Start();}
    internal void Typing(bool hasText){if(!IsVisible||!ScoutMotion.Enabled){StopMotion();return;}if(hasText)Greet();else{reaction.Cancel(reaction.Revision,Environment.TickCount64);reactionTimer.Start();}}
    internal void SearchBegin(long revision,bool continuing=false){if(!IsVisible||!ScoutMotion.Enabled)return;if(continuing)reaction.Continue(revision,Environment.TickCount64);else reaction.Begin(revision,Environment.TickCount64);reactionTimer.Start();}
    internal void SearchPublished(long revision,int count,bool changed,bool complete){if(!IsVisible||!ScoutMotion.Enabled)return;reaction.Publish(revision,count,changed,complete,Environment.TickCount64);reactionTimer.Start();}
    internal void SearchFailed(long revision){if(!IsVisible||!ScoutMotion.Enabled)return;reaction.Fail(revision,Environment.TickCount64);reactionTimer.Start();}
    void AdvanceReaction()
    {
        if(!IsVisible||!ScoutMotion.Enabled){StopMotion();return;}
        pose=reaction.Sample(Environment.TickCount64);InvalidateVisual();if(pose.Phase==MascotPhase.Idle)reactionTimer.Stop();
    }
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);dc.PushTransform(new ScaleTransform(ActualWidth/256,ActualHeight/256));
        dc.PushTransform(new RotateTransform(pose.Tilt,128,128));dc.PushTransform(new ScaleTransform(pose.ScaleX,pose.ScaleY,128,128));dc.DrawGeometry(bodyBrush,null,body);
        dc.PushClip(body);
        var height=Math.Max(4,(ScoutMotion.Enabled?pose.EyeHeight*Blink:48));
        dc.DrawRoundedRectangle(eyeBrush,null,new Rect(98+pose.EyeX,127+pose.EyeY-height/2,17,height),8.5,8.5);
        dc.DrawRoundedRectangle(eyeBrush,null,new Rect(139+pose.EyeX,127+pose.EyeY-height/2,17,height),8.5,8.5);
        dc.Pop();dc.Pop();dc.Pop();dc.Pop();
    }
}
