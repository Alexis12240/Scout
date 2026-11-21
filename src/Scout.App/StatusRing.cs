using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
namespace Scout;

/// <summary>Dotted coverage ring for the status page: LED-like cells inside an
/// annulus, the covered share lit in the accent colour, the rest as faint dots.
/// Changes ease in, and an active task shows a slow sweep. Cells are grouped into
/// a handful of geometries per frame, and it only animates while something moves.
/// A negative fraction means "not measured yet".</summary>
public sealed class StatusRing : FrameworkElement
{
    static FrameworkPropertyMetadata Render(object value,PropertyChangedCallback? changed=null)=>new(value,FrameworkPropertyMetadataOptions.AffectsRender,changed);
    public static readonly DependencyProperty FractionProperty=DependencyProperty.Register(nameof(Fraction),typeof(double),typeof(StatusRing),Render(-1d,(o,_)=>((StatusRing)o).Retarget()));
    public static readonly DependencyProperty AccentProperty=DependencyProperty.Register(nameof(Accent),typeof(Brush),typeof(StatusRing),Render(Brushes.LightSkyBlue));
    public static readonly DependencyProperty InkProperty=DependencyProperty.Register(nameof(Ink),typeof(Brush),typeof(StatusRing),Render(Brushes.White));
    public static readonly DependencyProperty IsDimmedProperty=DependencyProperty.Register(nameof(IsDimmed),typeof(bool),typeof(StatusRing),Render(false));
    public static readonly DependencyProperty IsActiveProperty=DependencyProperty.Register(nameof(IsActive),typeof(bool),typeof(StatusRing),Render(false,(o,_)=>((StatusRing)o).UpdateMotion()));
    public static readonly DependencyProperty AnimationsEnabledProperty=DependencyProperty.Register(nameof(AnimationsEnabled),typeof(bool),typeof(StatusRing),Render(true,(o,_)=>((StatusRing)o).UpdateMotion()));
    public double Fraction{get=>(double)GetValue(FractionProperty);set=>SetValue(FractionProperty,value);}
    public Brush Accent{get=>(Brush)GetValue(AccentProperty);set=>SetValue(AccentProperty,value);}
    public Brush Ink{get=>(Brush)GetValue(InkProperty);set=>SetValue(InkProperty,value);}
    /// <summary>Paused, disabled or "waiting" work keeps its share visible without the accent.</summary>
    public bool IsDimmed{get=>(bool)GetValue(IsDimmedProperty);set=>SetValue(IsDimmedProperty,value);}
    /// <summary>Work is running: a soft sweep circles the ring.</summary>
    public bool IsActive{get=>(bool)GetValue(IsActiveProperty);set=>SetValue(IsActiveProperty,value);}
    public bool AnimationsEnabled{get=>(bool)GetValue(AnimationsEnabledProperty);set=>SetValue(AnimationsEnabledProperty,value);}

    readonly record struct Cell(Rect Box,double Turn,double Grain);
    List<Cell> cells=[];Size laidOut;
    double shown=-1;            // eased fraction actually drawn
    double sweep;               // 0..1 turn of the active sweep head
    TimeSpan lastFrame,lastDraw;bool hooked;
    // The sweep turns once per 2.4 s; repainting every cell at display rate for it
    // cost a full ring geometry per frame. Easing a fraction change stays per frame.
    static readonly TimeSpan SweepFrame=TimeSpan.FromMilliseconds(50);
    FormattedText? label;string? labelText;double labelSize,labelDip;Brush? labelInk;Typeface? labelFace;
    readonly Dictionary<uint,SolidColorBrush> brushes=[];

    public StatusRing()
    {
        Width=Height=84;IsHitTestVisible=false;
        SetResourceReference(AccentProperty,"Accent");SetResourceReference(InkProperty,"Ink");SetResourceReference(AnimationsEnabledProperty,"UseAnimations");
        Loaded+=(_,_)=>UpdateMotion();Unloaded+=(_,_)=>Unhook();IsVisibleChanged+=(_,_)=>UpdateMotion();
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

    bool Animate=>AnimationsEnabled&&SystemParameters.ClientAreaAnimation&&!SystemParameters.HighContrast&&IsLoaded&&IsVisible;
    void Retarget()
    {
        double target=Fraction;
        if(target<0||!Animate||shown<0){shown=target;InvalidateVisual();UpdateMotion();return;}
        UpdateMotion();
    }
    void UpdateMotion()
    {
        bool moving=Animate&&(IsActive||(Fraction>=0&&Math.Abs(shown-Fraction)>0.0005));
        if(moving&&!hooked){hooked=true;lastFrame=TimeSpan.Zero;CompositionTarget.Rendering+=Frame;}
        else if(!moving)Unhook();
        if(!Animate&&shown!=Fraction){shown=Fraction;InvalidateVisual();}
    }
    void Unhook(){if(hooked){hooked=false;CompositionTarget.Rendering-=Frame;}}
    void Frame(object? sender,EventArgs e)
    {
        var now=((RenderingEventArgs)e).RenderingTime;if(now==lastFrame)return;
        double dt=lastFrame==TimeSpan.Zero?1/60.0:Math.Min(0.1,(now-lastFrame).TotalSeconds);lastFrame=now;
        double target=Fraction;
        if(target>=0)shown=Math.Abs(target-shown)<0.0005?target:shown+(target-shown)*(1-Math.Exp(-dt*7));
        if(IsActive)sweep=(sweep+dt/2.4)%1;
        bool easing=target>=0&&shown!=target;
        if(easing||now-lastDraw>=SweepFrame||now<lastDraw){lastDraw=now;InvalidateVisual();}
        if(!IsActive&&(target<0||shown==target))Unhook();
    }

    void Layout(Size size)
    {
        if(size==laidOut)return;laidOut=size;cells=[];
        double side=Math.Min(size.Width,size.Height);if(side<16)return;
        double pitch=Math.Clamp(side/30,2.6,6),cell=pitch*0.74;
        double outer=side/2-1,inner=outer*0.66;var center=new Point(size.Width/2,size.Height/2);
        int steps=(int)Math.Ceiling(outer/pitch);
        for(int y=-steps;y<=steps;y++)for(int x=-steps;x<=steps;x++)
        {
            double cx=x*pitch,cy=y*pitch,r=Math.Sqrt(cx*cx+cy*cy);
            if(r<inner||r>outer-cell/2)continue;
            double turn=(Math.Atan2(cx,-cy)/(2*Math.PI)+1)%1;   // 0 at top, clockwise
            uint h=(uint)(x*73856093^y*19349663);h^=h>>13;h*=0x5bd1e995;h^=h>>15;
            cells.Add(new(new Rect(center.X+cx-cell/2,center.Y+cy-cell/2,cell,cell),turn,(h&1023)/1023.0));
        }
    }
    SolidColorBrush Brush(Color color,double alpha)
    {
        byte a=(byte)Math.Clamp(alpha*255,0,255);uint key=(uint)a<<24|(uint)color.R<<16|(uint)color.G<<8|color.B;
        if(!brushes.TryGetValue(key,out var brush)){brush=new SolidColorBrush(Color.FromArgb(a,color.R,color.G,color.B));brush.Freeze();brushes[key]=brush;}
        return brush;
    }
    static Color ColorOf(Brush brush)=>brush is SolidColorBrush solid?solid.Color:Colors.White;

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);var size=new Size(ActualWidth,ActualHeight);Layout(size);if(cells.Count==0)return;
        var lit=IsDimmed?Color.FromRgb(140,140,150):ColorOf(Accent);var ink=ColorOf(Ink);
        double fraction=shown;bool active=IsActive&&Animate;
        // Few buckets: lit cells at three grain levels, faint dots, sweep glints.
        var buckets=new Dictionary<SolidColorBrush,StreamGeometryContextHolder>();
        void Add(SolidColorBrush brush,Rect box)
        {
            if(!buckets.TryGetValue(brush,out var holder)){holder=new StreamGeometryContextHolder();buckets[brush]=holder;}
            holder.Add(box);
        }
        foreach(var c in cells)
        {
            bool on=fraction>0&&(c.Turn<fraction||fraction>=1);
            double glow=0;
            if(active){double behind=(sweep-c.Turn+1)%1;if(behind<0.08)glow=1-behind/0.08;}
            if(on)
            {
                double level=c.Grain<0.33?0.62:c.Grain<0.75?0.82:1.0;
                Add(Brush(lit,Math.Min(1,level+glow*0.25)),c.Box);
            }
            else
            {
                double alpha=c.Grain>0.985?0.38:0.11;
                Add(Brush(glow>0?lit:ink,glow>0?0.16+glow*0.32:alpha),c.Box);
            }
        }
        foreach(var (brush,holder) in buckets)dc.DrawGeometry(brush,null,holder.Close());
        var typeface=new Typeface(TryFindResource("UiFont") as FontFamily??SystemFonts.MessageFontFamily,FontStyles.Normal,FontWeights.SemiBold,FontStretches.Normal);
        double side=Math.Min(size.Width,size.Height);
        string percent=Percent(Fraction);double fontSize=Math.Max(11,side*0.17),dip=VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if(label is null||labelText!=percent||labelSize!=fontSize||labelDip!=dip||!ReferenceEquals(labelInk,Ink)||!Equals(labelFace,typeface))
        {labelFace=typeface;labelText=percent;labelSize=fontSize;labelDip=dip;labelInk=Ink;label=new FormattedText(percent,CultureInfo.CurrentUICulture,FlowDirection.LeftToRight,typeface,fontSize,Ink,dip);}
        var text=label;
        dc.DrawText(text,new Point(size.Width/2-text.Width/2,size.Height/2-text.Height/2));
    }

    sealed class StreamGeometryContextHolder
    {
        readonly StreamGeometry geometry=new(){FillRule=FillRule.Nonzero};readonly StreamGeometryContext context;
        internal StreamGeometryContextHolder()=>context=geometry.Open();
        internal void Add(Rect r)
        {
            context.BeginFigure(r.TopLeft,true,true);
            context.PolyLineTo(new[]{r.TopRight,r.BottomRight,r.BottomLeft},false,false);
        }
        internal StreamGeometry Close(){context.Close();geometry.Freeze();return geometry;}
    }
}
