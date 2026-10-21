using System;
using System.ComponentModel;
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
    public MascotView()
    {
        IsHitTestVisible=false;Loaded+=(_,_)=>{SystemParameters.StaticPropertyChanged+=MotionChanged;ScheduleBlink();};Unloaded+=(_,_)=>{SystemParameters.StaticPropertyChanged-=MotionChanged;StopMotion();};
        blinkTimer.Tick+=(_,_)=>{blinkTimer.Stop();if(ScoutMotion.Enabled){var blink=new DoubleAnimationUsingKeyFrames();blink.KeyFrames.Add(new LinearDoubleKeyFrame(1,KeyTime.FromTimeSpan(TimeSpan.Zero)));blink.KeyFrames.Add(new LinearDoubleKeyFrame(.10,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(85))));blink.KeyFrames.Add(new LinearDoubleKeyFrame(1,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(175))));BeginAnimation(BlinkProperty,blink);}ScheduleBlink();};
        idleTimer.Tick+=(_,_)=>{idleTimer.Stop();Look(0);};
        IsVisibleChanged+=(_,_)=>{if(IsVisible)ScheduleBlink();else{StopMotion();}};
    }
    void MotionChanged(object? sender,PropertyChangedEventArgs args){if(args.PropertyName is "ClientAreaAnimation" or "HighContrast"){StopMotion();ScheduleBlink();}}
    void StopMotion(){blinkTimer.Stop();idleTimer.Stop();BeginAnimation(GazeProperty,null);BeginAnimation(BlinkProperty,null);Gaze=0;Blink=1;}
    internal void RefreshMotion(){StopMotion();ScheduleBlink();InvalidateVisual();}
    internal void SetColor(string name){bodyBrush=BrandArt.Paint(name);InvalidateVisual();}
    void ScheduleBlink(){if(IsVisible&&ScoutMotion.Enabled){blinkTimer.Interval=TimeSpan.FromMilliseconds(Random.Shared.Next(2400,5200));blinkTimer.Start();}}
    internal void Greet(){if(!IsVisible||!ScoutMotion.Enabled)return;idleTimer.Stop();Look(.8);idleTimer.Start();}
    internal void Typing(bool hasText){if(!IsVisible)return;if(!ScoutMotion.Enabled){StopMotion();return;}idleTimer.Stop();Look(hasText?1:0);if(hasText)idleTimer.Start();}
    void Look(double target){if(!ScoutMotion.Enabled){BeginAnimation(GazeProperty,null);Gaze=0;return;}if(Math.Abs(Gaze-target)>.01)BeginAnimation(GazeProperty,new DoubleAnimation(target,TimeSpan.FromMilliseconds(target==0?240:130)){EasingFunction=new QuadraticEase{EasingMode=EasingMode.EaseOut}});}
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);dc.PushTransform(new ScaleTransform(ActualWidth/256,ActualHeight/256));
        dc.PushTransform(new RotateTransform(5*Gaze,128,128));dc.DrawGeometry(bodyBrush,null,body);
        var height=Math.Max(4,48*(ScoutMotion.Enabled?Blink:1));
        dc.DrawRoundedRectangle(eyeBrush,null,new Rect(98+19*Gaze,127-height/2,17,height),8.5,8.5);
        dc.DrawRoundedRectangle(eyeBrush,null,new Rect(139+19*Gaze,127-height/2,17,height),8.5,8.5);
        dc.Pop();dc.Pop();
    }
}
