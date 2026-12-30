using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Scout;
internal sealed record StorageMapPart(string Key,string Label,long Bytes);
/// <summary>The drive as one thin bar, each part with its color and its real share.
/// Partial measurements ease in as they arrive, a light sweeps it while the scan
/// continues, and pointing at a part dims the others. It only animates while
/// something is moving.</summary>
internal sealed class StorageMap:FrameworkElement
{
    internal static readonly Dictionary<string,Color> ColorsByKey=new()
    {
        ["Programs"]=Color.FromRgb(55,151,226),["Video"]=Color.FromRgb(151,91,231),["Audio"]=Color.FromRgb(220,183,45),
        ["Images"]=Color.FromRgb(225,91,161),["Documents"]=Color.FromRgb(49,174,186),["Development"]=Color.FromRgb(66,177,111),
        ["Archives"]=Color.FromRgb(211,141,78),["Caches"]=Color.FromRgb(231,158,103),["Scout"]=Color.FromRgb(133,113,242),
        ["OtherFiles"]=Color.FromRgb(133,143,157),["Other"]=Color.FromRgb(112,123,139),["Free"]=Color.FromRgb(163,173,185),
        ["Data"]=Color.FromRgb(65,137,184)
        ,["Trash"]=Color.FromRgb(224,96,111)
    };
    const double Thickness=10,Gap=3;
    IReadOnlyList<StorageMapPart> parts=[];string? selected,hover;
    // Eased display state: bytes per key and how strongly the focus dims others.
    readonly Dictionary<string,double> shown=new();readonly List<string> order=[];
    double focusShown;string? focusDrawn;double sweep=-1;
    TimeSpan lastFrame;bool hooked,scanning;
    readonly Dictionary<uint,SolidColorBrush> brushes=[];

    internal StorageMap()
    {
        Loaded+=(_,_)=>{ThemePalette.Changed-=RefreshTheme;ThemePalette.Changed+=RefreshTheme;UpdateMotion();};
        Unloaded+=(_,_)=>{ThemePalette.Changed-=RefreshTheme;Unhook();};
        IsVisibleChanged+=(_,_)=>UpdateMotion();
    }
    void RefreshTheme()=>InvalidateVisual();
    internal event Action<string?>? Selected;
    internal event Action<string?>? Highlighted;
    internal string? ActiveKey=>hover??selected;
    internal string? SelectedKey=>selected;
    /// <summary>The drive is still being measured: a soft sweep shows progress.</summary>
    internal bool Scanning{get=>scanning;set{if(scanning==value)return;scanning=value;if(!value)sweep=-1;UpdateMotion();InvalidateVisual();}}
    bool Animate=>(TryFindResource("UseAnimations") as bool? ?? true)&&SystemParameters.ClientAreaAnimation&&!SystemParameters.HighContrast&&IsLoaded&&IsVisible;

    internal void SetParts(IReadOnlyList<StorageMapPart> values)
    {
        parts=values.Where(p=>p.Bytes>=0).ToArray();
        if(!parts.Any(p=>p.Key==selected))selected=null;
        if(!parts.Any(p=>p.Key==hover))hover=null;
        // Keep a stable category order; new categories grow in from zero.
        foreach(var part in parts)if(!order.Contains(part.Key)){order.Add(part.Key);shown.TryAdd(part.Key,0);}
        order.Sort((a,b)=>Rank(a).CompareTo(Rank(b)));
        if(!Animate)foreach(var key in order)shown[key]=Target(key);
        ToolTip=parts.FirstOrDefault(p=>p.Key==ActiveKey)?.Label;UpdateMotion();InvalidateVisual();
    }
    int Rank(string key){int index=-1;for(int i=0;i<parts.Count;i++)if(parts[i].Key==key){index=i;break;}return index<0?int.MaxValue:index;}
    double Target(string key){foreach(var part in parts)if(part.Key==key)return part.Bytes;return 0;}
    internal void Select(string? key){selected=key;UpdateMotion();InvalidateVisual();Selected?.Invoke(key);}
    internal void Highlight(string? key){if(hover==key)return;hover=key;UpdateMotion();InvalidateVisual();Highlighted?.Invoke(key??selected);}
    internal static Brush Paint(string key){var brush=new SolidColorBrush(ColorsByKey.GetValueOrDefault(key,ColorsByKey["Other"]));brush.Freeze();return brush;}

    bool Settled()
    {
        foreach(var key in order)if(Math.Abs(shown[key]-Target(key))>Math.Max(1,Target(key)*0.001))return false;
        string? focus=hover??selected;return focus==focusDrawn&&Math.Abs(focusShown-(focus is null?0:1))<0.01;
    }
    void UpdateMotion()
    {
        bool moving=Animate&&(scanning||!Settled());
        if(moving&&!hooked){hooked=true;lastFrame=TimeSpan.Zero;CompositionTarget.Rendering+=Frame;}
        else if(!moving)
        {
            Unhook();
            foreach(var key in order)shown[key]=Target(key);
            focusDrawn=hover??selected;focusShown=focusDrawn is null?0:1;
        }
    }
    void Unhook(){if(hooked){hooked=false;CompositionTarget.Rendering-=Frame;}}
    void Frame(object? sender,EventArgs e)
    {
        var now=((RenderingEventArgs)e).RenderingTime;if(now==lastFrame)return;
        double dt=lastFrame==TimeSpan.Zero?1/60.0:Math.Min(0.1,(now-lastFrame).TotalSeconds);lastFrame=now;
        double ease=1-Math.Exp(-dt*6);
        foreach(var key in order){double target=Target(key),value=shown[key];shown[key]=Math.Abs(target-value)<=Math.Max(1,target*0.001)?target:value+(target-value)*ease;}
        // Focus fades out on the old category before fading in on the new one.
        string? focus=hover??selected;double step=dt*9;
        if(focus!=focusDrawn){focusShown=Math.Max(0,focusShown-step);if(focusShown==0)focusDrawn=focus;}
        else focusShown=Math.Clamp(focusShown+(focus is null?-step:step),0,1);
        if(scanning)sweep=(sweep<0?0:sweep+dt/2.2)%1;
        InvalidateVisual();
        if(!scanning&&Settled())Unhook();
    }

    /// <summary>The whole height answers to the pointer, because the bar itself is thin.</summary>
    internal string? HitCategory(Point point)
    {
        if(point.X<0||point.Y<0||point.X>=ActualWidth||point.Y>=ActualHeight)return null;
        double total=parts.Sum(p=>(double)p.Bytes);if(total<=0)return null;
        double position=point.X/ActualWidth*total,cumulative=0;
        foreach(var part in parts){cumulative+=part.Bytes;if(position<cumulative)return part.Key;}
        return null;
    }
    SolidColorBrush Brush(Color color,double alpha)
    {
        byte a=(byte)Math.Clamp(alpha*255,0,255);uint key=(uint)a<<24|(uint)color.R<<16|(uint)color.G<<8|color.B;
        if(!brushes.TryGetValue(key,out var brush)){brush=new SolidColorBrush(Color.FromArgb(a,color.R,color.G,color.B));brush.Freeze();brushes[key]=brush;}
        return brush;
    }
    protected override void OnRender(DrawingContext dc)
    {
        double width=ActualWidth,height=ActualHeight;if(width<=0||height<=0)return;
        dc.DrawRectangle(Brushes.Transparent,null,new Rect(0,0,width,height));
        var bar=new Rect(0,(height-Thickness)/2,width,Thickness);dc.PushClip(new RectangleGeometry(bar,Thickness/2,Thickness/2));
        double total=0;foreach(var key in order)total+=shown[key];
        // Before anything is known the bar is already there, empty.
        if(total<=0)dc.DrawRectangle(Brush(Colors.White,.12),null,bar);
        double left=0;
        foreach(var key in order)
        {
            if(total<=0)break;double share=shown[key]/total*width;if(share<=0)continue;
            bool free=key=="Free";double alpha=free?.12:.95;
            if(focusDrawn is not null&&key!=focusDrawn)alpha*=1-.7*focusShown;else if(focusDrawn==key&&free)alpha+=.16*focusShown;
            alpha=Math.Round(alpha*48)/48;
            dc.DrawRectangle(Brush(free?Colors.White:ColorsByKey.GetValueOrDefault(key,ColorsByKey["Other"]),alpha),null,new Rect(left,bar.Y,Math.Max(1,share-(share>Gap*2?Gap:0)),Thickness));left+=share;
        }
        if(sweep>=0)
        {
            double band=width*.16,x=sweep*(width+band)-band;
            dc.DrawRectangle(new LinearGradientBrush(new GradientStopCollection{new(Color.FromArgb(0,255,255,255),0),new(Color.FromArgb(130,255,255,255),.5),new(Color.FromArgb(0,255,255,255),1)},0),null,new Rect(x,bar.Y,band,Thickness));
        }
        dc.Pop();
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);string? key=HitCategory(e.GetPosition(this));
        ToolTip=parts.FirstOrDefault(p=>p.Key==key)?.Label;Cursor=key is null?Cursors.Arrow:Cursors.Hand;Highlight(key);
    }
    protected override void OnMouseLeave(MouseEventArgs e){base.OnMouseLeave(e);Highlight(null);}
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e){base.OnMouseLeftButtonDown(e);Select(HitCategory(e.GetPosition(this)));e.Handled=true;}
}
