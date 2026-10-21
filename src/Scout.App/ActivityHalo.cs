using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
namespace Scout;

public sealed class ActivityHalo : FrameworkElement
{
    public static readonly DependencyProperty AccentProperty=DependencyProperty.Register(nameof(Accent),typeof(Brush),typeof(ActivityHalo),new FrameworkPropertyMetadata(Brushes.LightSkyBlue,FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty AnimationsEnabledProperty=DependencyProperty.Register(nameof(AnimationsEnabled),typeof(bool),typeof(ActivityHalo),new FrameworkPropertyMetadata(true,FrameworkPropertyMetadataOptions.AffectsRender,StateChanged));
    public Brush Accent{get=>(Brush)GetValue(AccentProperty);set=>SetValue(AccentProperty,value);}
    public bool AnimationsEnabled{get=>(bool)GetValue(AnimationsEnabledProperty);set=>SetValue(AnimationsEnabledProperty,value);}
    public static readonly DependencyProperty IsActiveProperty=DependencyProperty.Register(nameof(IsActive),typeof(bool),typeof(ActivityHalo),new FrameworkPropertyMetadata(false,FrameworkPropertyMetadataOptions.AffectsRender,StateChanged));
    public static readonly DependencyProperty IsPausedProperty=DependencyProperty.Register(nameof(IsPaused),typeof(bool),typeof(ActivityHalo),new FrameworkPropertyMetadata(false,FrameworkPropertyMetadataOptions.AffectsRender,StateChanged));
    public static readonly DependencyProperty ProgressProperty=DependencyProperty.Register(nameof(Progress),typeof(double),typeof(ActivityHalo),new FrameworkPropertyMetadata(-1d,FrameworkPropertyMetadataOptions.AffectsRender,StateChanged));
    static readonly DependencyProperty AngleProperty=DependencyProperty.Register("Angle",typeof(double),typeof(ActivityHalo),new FrameworkPropertyMetadata(0d,FrameworkPropertyMetadataOptions.AffectsRender));
    public bool IsActive{get=>(bool)GetValue(IsActiveProperty);set=>SetValue(IsActiveProperty,value);}
    public bool IsPaused{get=>(bool)GetValue(IsPausedProperty);set=>SetValue(IsPausedProperty,value);}
    public double Progress{get=>(double)GetValue(ProgressProperty);set=>SetValue(ProgressProperty,value);}
    bool spinning;
    static void StateChanged(DependencyObject owner,DependencyPropertyChangedEventArgs args)=>((ActivityHalo)owner).UpdateMotion();
    public ActivityHalo()
    {
        IsHitTestVisible=false;
        SetResourceReference(AccentProperty,"Accent");SetResourceReference(AnimationsEnabledProperty,"UseAnimations");
        Loaded+=(_,_)=>{SystemParameters.StaticPropertyChanged+=ParametersChanged;UpdateMotion();};
        Unloaded+=(_,_)=>{SystemParameters.StaticPropertyChanged-=ParametersChanged;StopMotion();};
        IsVisibleChanged+=(_,_)=>UpdateMotion();
    }
    void ParametersChanged(object? sender,System.ComponentModel.PropertyChangedEventArgs args)=>UpdateMotion();
    void StopMotion(){BeginAnimation(AngleProperty,null);spinning=false;}
    void UpdateMotion()
    {
        bool animate=IsLoaded&&IsVisible&&IsActive&&!IsPaused&&Progress<0&&AnimationsEnabled&&SystemParameters.ClientAreaAnimation&&!SystemParameters.HighContrast;
        if(animate==spinning)return;
        if(!animate){StopMotion();return;}
        spinning=true;BeginAnimation(AngleProperty,new DoubleAnimation(0,360,TimeSpan.FromSeconds(1.6)){RepeatBehavior=RepeatBehavior.Forever});
    }
    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);if(!IsActive||ActualWidth<4||ActualHeight<4)return;
        double fraction=double.IsFinite(Progress)&&Progress>=0?Math.Clamp(Progress,0.01,0.999):0.24;
        double radius=Math.Min(ActualWidth,ActualHeight)/2-2;
        var center=new Point(ActualWidth/2,ActualHeight/2);double angle=(double)GetValue(AngleProperty)-90;
        Point At(double degrees)=>new(center.X+radius*Math.Cos(degrees*Math.PI/180),center.Y+radius*Math.Sin(degrees*Math.PI/180));
        var geometry=new StreamGeometry();using(var path=geometry.Open()){path.BeginFigure(At(angle),false,false);path.ArcTo(At(angle+360*fraction),new Size(radius,radius),0,fraction>.5,SweepDirection.Clockwise,true,false);}geometry.Freeze();
        var brush=IsPaused?Brushes.Gray:Accent;
        drawing.DrawGeometry(null,new Pen(brush,1.7){StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round},geometry);
    }
}
