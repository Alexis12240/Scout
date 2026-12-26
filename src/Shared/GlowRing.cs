using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
namespace Scout;

/// <summary>A share drawn as an arc whose light spills on what surrounds it. The spill is a gradient behind the arc, not a
/// blur, and nothing is drawn while the share stays the same. The installer and the app use this same file.</summary>
public sealed class GlowRing : FrameworkElement
{
    const double TrackOpacity=0.35,HaloOpacity=0.20,GlideSeconds=0.28;
    /// <summary>How far the light reaches past each side of the arc, in strokes.</summary>
    const double Reach=1.5;
    const double TurnShare=0.25,TurnSeconds=1.4;

    static readonly DependencyProperty ShownProperty=DependencyProperty.Register("Shown",typeof(double),typeof(GlowRing),
        new FrameworkPropertyMetadata(0d,FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ColorBrushProperty=DependencyProperty.Register(nameof(ColorBrush),typeof(Brush),typeof(GlowRing),
        new FrameworkPropertyMetadata(Brushes.LightSkyBlue,FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty RadiusProperty=DependencyProperty.Register(nameof(Radius),typeof(double),typeof(GlowRing),
        new FrameworkPropertyMetadata(22d,FrameworkPropertyMetadataOptions.AffectsMeasure|FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty StrokeProperty=DependencyProperty.Register(nameof(Stroke),typeof(double),typeof(GlowRing),
        new FrameworkPropertyMetadata(6d,FrameworkPropertyMetadataOptions.AffectsMeasure|FrameworkPropertyMetadataOptions.AffectsRender));

    public Brush ColorBrush{get=>(Brush)GetValue(ColorBrushProperty);set=>SetValue(ColorBrushProperty,value);}
    /// <summary>To the middle of the stroke.</summary>
    public double Radius{get=>(double)GetValue(RadiusProperty);set=>SetValue(RadiusProperty,value);}
    public double Stroke{get=>(double)GetValue(StrokeProperty);set=>SetValue(StrokeProperty,value);}
    /// <summary>The share it shows or is on its way to, from 0 to 1.</summary>
    public double Share{get;private set;}

    /// <summary>True while it turns because there is nothing to measure yet.</summary>
    public bool Turning{get;private set;}

    double Spread=>Stroke*(0.5+Reach);

    public GlowRing(){IsHitTestVisible=false;Focusable=false;}

    public void Show(double share,bool glide)
    {
        share=double.IsFinite(share)?Math.Clamp(share,0,1):0;
        if(glide&&share==Share&&!Turning)return;
        if(Turning)
        {
            Turning=false;RenderTransform=Transform.Identity;
            BeginAnimation(ShownProperty,null);SetValue(ShownProperty,0d);
        }
        Share=share;
        double from=(double)GetValue(ShownProperty);
        SetValue(ShownProperty,share);
        if(!glide){BeginAnimation(ShownProperty,null);return;}
        var move=new DoubleAnimation(from,share,TimeSpan.FromSeconds(GlideSeconds)){EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop};
        Timeline.SetDesiredFrameRate(move,60);
        BeginAnimation(ShownProperty,move);
    }

    /// <summary>A quarter of the ring goes round until <see cref="Show"/> brings a share. The whole element turns, so it is
    /// drawn once. Without <paramref name="move"/> it stays still.</summary>
    public void Turn(bool move)
    {
        if(Turning)return;
        Turning=true;Share=0;
        BeginAnimation(ShownProperty,null);SetValue(ShownProperty,TurnShare);
        if(!move)return;
        var turn=new RotateTransform();
        RenderTransformOrigin=new Point(0.5,0.5);RenderTransform=turn;
        var round=new DoubleAnimation(0,360,TimeSpan.FromSeconds(TurnSeconds)){RepeatBehavior=RepeatBehavior.Forever};
        Timeline.SetDesiredFrameRate(round,60);
        turn.BeginAnimation(RotateTransform.AngleProperty,round);
    }

    protected override Size MeasureOverride(Size available)
    {
        double side=2*(Radius+Spread);
        return new Size(side,side);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double shown=(double)GetValue(ShownProperty),radius=Radius,stroke=Stroke;
        if(radius<=stroke||stroke<=0)return;
        var center=new Point(ActualWidth/2,ActualHeight/2);
        var color=ColorBrush is SolidColorBrush solid?solid.Color:Colors.LightSkyBlue;
        dc.DrawEllipse(null,PenOf(Fade(color,TrackOpacity),stroke),center,radius,radius);
        if(shown<=0.0005)return;
        bool whole=shown>=0.9995,lit=!SystemParameters.HighContrast;
        Point At(double share){double angle=share*2*Math.PI;return new Point(center.X+radius*Math.Sin(angle),center.Y-radius*Math.Cos(angle));}
        var arc=new StreamGeometry();
        using(var path=arc.Open())
        {
            path.BeginFigure(At(0),false,whole);
            if(whole)path.ArcTo(At(0.5),new Size(radius,radius),0,false,SweepDirection.Clockwise,true,true);
            path.ArcTo(At(whole?1:shown),new Size(radius,radius),0,!whole&&shown>0.5,SweepDirection.Clockwise,true,true);
        }
        arc.Freeze();
        if(lit)
        {
            dc.DrawGeometry(null,PenOf(Halo(color,center,radius-Spread,radius,radius+Spread),Spread*2,PenLineCap.Flat),arc);
            // The light also goes around both ends.
            if(!whole){DrawEnd(dc,color,At(0),0,false);DrawEnd(dc,color,At(shown),shown,true);}
        }
        dc.DrawGeometry(null,PenOf(new SolidColorBrush(color),stroke),arc);
    }

    void DrawEnd(DrawingContext dc,Color color,Point end,double share,bool after)
    {
        double angle=share*2*Math.PI,x=Math.Sin(angle)*Spread,y=-Math.Cos(angle)*Spread;
        var half=new StreamGeometry();
        using(var path=half.Open())
        {
            path.BeginFigure(new Point(end.X+x,end.Y+y),true,true);
            path.ArcTo(new Point(end.X-x,end.Y-y),new Size(Spread,Spread),0,false,after?SweepDirection.Clockwise:SweepDirection.Counterclockwise,false,false);
        }
        half.Freeze();
        dc.DrawGeometry(Halo(color,end,0,0,Spread),null,half);
    }

    /// <summary>Light that is strongest at <paramref name="peak"/> from the centre and gone at both sides.</summary>
    static Brush Halo(Color color,Point center,double inner,double peak,double outer)
    {
        const int steps=5;
        var brush=new RadialGradientBrush{MappingMode=BrushMappingMode.Absolute,Center=center,GradientOrigin=center,RadiusX=outer,RadiusY=outer};
        for(int i=peak>inner?-steps:0;i<=steps;i++)
        {
            double t=Math.Abs(i)/(double)steps,light=HaloOpacity*(1-t)*(1-t)*(1+2*t);
            brush.GradientStops.Add(new GradientStop(Alpha(color,light),(peak+(i<0?peak-inner:outer-peak)*i/steps)/outer));
        }
        brush.Freeze();
        return brush;
    }

    static Color Alpha(Color color,double opacity)=>Color.FromArgb((byte)Math.Round(255*opacity),color.R,color.G,color.B);
    static Brush Fade(Color color,double opacity)=>new SolidColorBrush(Alpha(color,opacity));
    static Pen PenOf(Brush brush,double width,PenLineCap cap=PenLineCap.Round)
    {
        var pen=new Pen(brush,width){StartLineCap=cap,EndLineCap=cap};
        pen.Freeze();
        return pen;
    }
}
