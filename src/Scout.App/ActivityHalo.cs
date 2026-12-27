using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
namespace Scout;

public sealed class ActivityHalo : FrameworkElement
{
    const double SpinPeriodSeconds=1.6;
    const double MinRenderSize=4;
    const double HaloInset=2;
    const double StartAngleDegrees=-90;
    const double StrokeWidth=1.7;
    // Keep starting/low determinate progress as a visible arc rather than a 1px speck above the mascot's horn.
    const double MinimumArcFraction=0.14;
    const double MaximumArcFraction=0.999;
    const double IndeterminateArcFraction=0.24;

    public static readonly DependencyProperty AccentProperty=DependencyProperty.Register(nameof(Accent),typeof(Brush),typeof(ActivityHalo),new FrameworkPropertyMetadata(Brushes.LightSkyBlue,FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty AnimationsEnabledProperty=DependencyProperty.Register(nameof(AnimationsEnabled),typeof(bool),typeof(ActivityHalo),new FrameworkPropertyMetadata(true,FrameworkPropertyMetadataOptions.AffectsRender,StateChanged));
    public Brush Accent{get=>(Brush)GetValue(AccentProperty);set=>SetValue(AccentProperty,value);}
    public bool AnimationsEnabled{get=>(bool)GetValue(AnimationsEnabledProperty);set=>SetValue(AnimationsEnabledProperty,value);}
    public static readonly DependencyProperty IsActiveProperty=DependencyProperty.Register(nameof(IsActive),typeof(bool),typeof(ActivityHalo),new FrameworkPropertyMetadata(false,FrameworkPropertyMetadataOptions.AffectsRender,StateChanged));
    public static readonly DependencyProperty IsPausedProperty=DependencyProperty.Register(nameof(IsPaused),typeof(bool),typeof(ActivityHalo),new FrameworkPropertyMetadata(false,FrameworkPropertyMetadataOptions.AffectsRender,StateChanged));
    public static readonly DependencyProperty ProgressProperty=DependencyProperty.Register(nameof(Progress),typeof(double),typeof(ActivityHalo),new FrameworkPropertyMetadata(-1d,FrameworkPropertyMetadataOptions.AffectsRender,StateChanged));
    public bool IsActive{get=>(bool)GetValue(IsActiveProperty);set=>SetValue(IsActiveProperty,value);}
    public bool IsPaused{get=>(bool)GetValue(IsPausedProperty);set=>SetValue(IsPausedProperty,value);}
    public double Progress{get=>(double)GetValue(ProgressProperty);set=>SetValue(ProgressProperty,value);}
    bool spinning;
    // The arc is drawn once; spinning animates this transform, so a frame never
    // re-runs OnRender or rebuilds the arc geometry and pen.
    readonly RotateTransform spin=new();
    Pen? pen;Brush? penBrush;
    static void StateChanged(DependencyObject owner,DependencyPropertyChangedEventArgs args)=>((ActivityHalo)owner).UpdateMotion();
    public ActivityHalo()
    {
        IsHitTestVisible=false;RenderTransformOrigin=new Point(.5,.5);RenderTransform=spin;
        SetResourceReference(AccentProperty,"Accent");SetResourceReference(AnimationsEnabledProperty,"UseAnimations");
        Loaded+=(_,_)=>{SystemParameters.StaticPropertyChanged-=ParametersChanged;SystemParameters.StaticPropertyChanged+=ParametersChanged;UpdateMotion();};
        Unloaded+=(_,_)=>{SystemParameters.StaticPropertyChanged-=ParametersChanged;StopMotion();};
        IsVisibleChanged+=(_,_)=>UpdateMotion();
    }
    void ParametersChanged(object? sender,System.ComponentModel.PropertyChangedEventArgs args)=>UpdateMotion();
    void StopMotion(){spin.BeginAnimation(RotateTransform.AngleProperty,null);spin.Angle=0;spinning=false;}
    void UpdateMotion()
    {
        bool animate=IsLoaded&&IsVisible&&IsActive&&!IsPaused&&Progress<0&&AnimationsEnabled&&SystemParameters.ClientAreaAnimation&&!SystemParameters.HighContrast;
        if(animate==spinning)return;
        if(!animate){StopMotion();return;}
        spinning=true;spin.BeginAnimation(RotateTransform.AngleProperty,new DoubleAnimation(0,360,TimeSpan.FromSeconds(SpinPeriodSeconds)){RepeatBehavior=RepeatBehavior.Forever});
    }
    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);if(!IsActive||ActualWidth<MinRenderSize||ActualHeight<MinRenderSize)return;
        double radius=Math.Min(ActualWidth,ActualHeight)/2-HaloInset;
        if(radius<=0)return;
        double fraction=double.IsFinite(Progress)&&Progress>=0?Math.Clamp(Progress,MinimumArcFraction,MaximumArcFraction):IndeterminateArcFraction;
        var center=new Point(ActualWidth/2,ActualHeight/2);
        Point At(double degrees)=>new(center.X+radius*Math.Cos(degrees*Math.PI/180),center.Y+radius*Math.Sin(degrees*Math.PI/180));
        var geometry=new StreamGeometry();using(var path=geometry.Open()){path.BeginFigure(At(StartAngleDegrees),false,false);path.ArcTo(At(StartAngleDegrees+360*fraction),new Size(radius,radius),0,fraction>.5,SweepDirection.Clockwise,true,false);}geometry.Freeze();
        var brush=IsPaused?Brushes.Gray:Accent;
        if(pen is null||!ReferenceEquals(penBrush,brush)){penBrush=brush;pen=new Pen(brush,StrokeWidth){StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round};if(pen.CanFreeze)pen.Freeze();}
        drawing.DrawGeometry(null,pen,geometry);
    }
}
