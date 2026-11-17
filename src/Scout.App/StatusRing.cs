using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
namespace Scout;

/// <summary>Donut chart for one coverage figure in the status page. Uses the live
/// accent/track/ink resources, so it follows the Windows accent and theme like
/// the rest of Scout. A negative fraction means "not measured yet".</summary>
public sealed class StatusRing : FrameworkElement
{
    static FrameworkPropertyMetadata Render(object value)=>new(value,FrameworkPropertyMetadataOptions.AffectsRender);
    public static readonly DependencyProperty FractionProperty=DependencyProperty.Register(nameof(Fraction),typeof(double),typeof(StatusRing),Render(-1d));
    public static readonly DependencyProperty AccentProperty=DependencyProperty.Register(nameof(Accent),typeof(Brush),typeof(StatusRing),Render(Brushes.LightSkyBlue));
    public static readonly DependencyProperty TrackProperty=DependencyProperty.Register(nameof(Track),typeof(Brush),typeof(StatusRing),Render(Brushes.DimGray));
    public static readonly DependencyProperty InkProperty=DependencyProperty.Register(nameof(Ink),typeof(Brush),typeof(StatusRing),Render(Brushes.White));
    public static readonly DependencyProperty IsDimmedProperty=DependencyProperty.Register(nameof(IsDimmed),typeof(bool),typeof(StatusRing),Render(false));
    public double Fraction{get=>(double)GetValue(FractionProperty);set=>SetValue(FractionProperty,value);}
    public Brush Accent{get=>(Brush)GetValue(AccentProperty);set=>SetValue(AccentProperty,value);}
    public Brush Track{get=>(Brush)GetValue(TrackProperty);set=>SetValue(TrackProperty,value);}
    public Brush Ink{get=>(Brush)GetValue(InkProperty);set=>SetValue(InkProperty,value);}
    /// <summary>Paused or disabled work keeps its share visible without the accent.</summary>
    public bool IsDimmed{get=>(bool)GetValue(IsDimmedProperty);set=>SetValue(IsDimmedProperty,value);}
    public StatusRing()
    {
        Width=Height=72;IsHitTestVisible=false;
        SetResourceReference(AccentProperty,"Accent");SetResourceReference(TrackProperty,"BorderBrush");SetResourceReference(InkProperty,"Ink");
    }
    internal static string Percent(double fraction)
    {
        if(fraction<0||!double.IsFinite(fraction))return "—";
        double value=Math.Clamp(fraction,0,1)*100;
        // Never round unfinished work up to 100% or started work down to 0%.
        if(value>99&&value<100)return "99%";
        if(value>0&&value<1)return "<1%";
        return value.ToString("F0",CultureInfo.CurrentCulture)+"%";
    }
    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);if(ActualWidth<8||ActualHeight<8)return;
        const double thickness=7;
        double radius=Math.Min(ActualWidth,ActualHeight)/2-thickness/2-1;
        var center=new Point(ActualWidth/2,ActualHeight/2);
        drawing.DrawEllipse(null,new Pen(Track,thickness),center,radius,radius);
        double fraction=Fraction;
        if(fraction>0&&double.IsFinite(fraction))
        {
            var pen=new Pen(IsDimmed?Brushes.Gray:Accent,thickness){StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round};
            if(fraction>=1)drawing.DrawEllipse(null,pen,center,radius,radius);
            else
            {
                double sweep=Math.Max(360*Math.Clamp(fraction,0,1),2);
                Point At(double degrees)=>new(center.X+radius*Math.Cos((degrees-90)*Math.PI/180),center.Y+radius*Math.Sin((degrees-90)*Math.PI/180));
                var geometry=new StreamGeometry();
                using(var path=geometry.Open()){path.BeginFigure(At(0),false,false);path.ArcTo(At(sweep),new Size(radius,radius),0,sweep>180,SweepDirection.Clockwise,true,false);}
                geometry.Freeze();drawing.DrawGeometry(null,pen,geometry);
            }
        }
        var typeface=new Typeface(TextElementFont(),FontStyles.Normal,FontWeights.SemiBold,FontStretches.Normal);
        var text=new FormattedText(Percent(fraction),CultureInfo.CurrentUICulture,FlowDirection.LeftToRight,typeface,15,Ink,VisualTreeHelper.GetDpi(this).PixelsPerDip);
        drawing.DrawText(text,new Point(center.X-text.Width/2,center.Y-text.Height/2));
    }
    FontFamily TextElementFont()=>TryFindResource("UiFont") as FontFamily??SystemFonts.MessageFontFamily;
}
