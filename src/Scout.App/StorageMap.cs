using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Scout;
internal sealed record StorageMapPart(string Key,string Label,long Bytes);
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
    IReadOnlyList<StorageMapPart> parts=[];string? selected,hover;
    internal StorageMap(){Loaded+=(_,_)=>ThemePalette.Changed+=RefreshTheme;Unloaded+=(_,_)=>ThemePalette.Changed-=RefreshTheme;}
    void RefreshTheme()=>InvalidateVisual();
    internal event Action<string?>? Selected;
    internal event Action<string?>? Highlighted;
    internal void SetParts(IReadOnlyList<StorageMapPart> values)
    {
        parts=values.Where(p=>p.Bytes>=0).ToArray();
        selected=hover=null;InvalidateVisual();
    }
    internal void Select(string? key){selected=key;InvalidateVisual();Selected?.Invoke(key);}
    internal void Highlight(string? key){if(hover==key)return;hover=key;InvalidateVisual();Highlighted?.Invoke(key??selected);}
    internal static Brush Paint(string key){var brush=new SolidColorBrush(ColorsByKey.GetValueOrDefault(key,ColorsByKey["Other"]));brush.Freeze();return brush;}
    internal string? HitCategory(Point point)
    {
        if(point.X<0||point.Y<0||point.X>=ActualWidth||point.Y>=ActualHeight)return null;
        double total=parts.Sum(p=>(double)p.Bytes);if(total<=0)return null;
        double position=point.X/ActualWidth*total,cumulative=0;
        foreach(var part in parts){cumulative+=part.Bytes;if(position<cumulative)return part.Key;}
        return null;
    }
    protected override void OnRender(DrawingContext dc)
    {
        double width=ActualWidth,height=ActualHeight,total=parts.Sum(p=>(double)p.Bytes);
        if(width<=0||height<=0)return;
        var outer=new Rect(0,0,width,height);dc.PushClip(new RectangleGeometry(outer,9,9));
        dc.DrawRectangle((Brush)FindResource("RaisedBrush"),null,outer);
        // Continuous band widths encode bytes. Dots are decorative texture,
        // never individual files or allocated/reclaimable storage claims.
        double left=0;string? focus=hover??selected;
        foreach(var part in parts)
        {
            double bandWidth=total>0?width*part.Bytes/total:0;
            if(bandWidth<=0)continue;
            bool free=part.Key=="Free",dimmed=focus is not null&&focus!=part.Key;
            var color=ColorsByKey.GetValueOrDefault(part.Key,ColorsByKey["Other"]);
            SolidColorBrush Tint(byte alpha){var brush=new SolidColorBrush(Color.FromArgb((byte)(dimmed?alpha*.23:alpha),color.R,color.G,color.B));brush.Freeze();return brush;}
            var faint=Tint(free?(byte)40:(byte)47);var strong=Tint(free?(byte)40:(byte)220);
            var rect=new Rect(left+.6,.6,Math.Max(0,bandWidth-1.2),Math.Max(0,height-1.2));
            dc.DrawRoundedRectangle(Tint(free?(byte)0:(byte)15),new Pen(Tint(free?(byte)20:(byte)145),.8),rect,free?0:3,free?0:3);
            dc.PushClip(new RectangleGeometry(rect,free?0:3,free?0:3));
            const double pitch=3.5;
            int first=(int)Math.Ceiling((left+1)/pitch),last=(int)((left+bandWidth-1)/pitch),rows=Math.Max(1,(int)(height/pitch));
            for(int col=first;col<=last;col++)for(int row=0;row<rows;row++)
            {
                uint seed=unchecked((uint)(col*73856093)^((uint)row*19349663));
                double density=.1+.85*Math.Pow(1-(double)row/rows,3);
                bool bright=!free&&(seed%997)/997.0<density;
                dc.DrawRectangle(bright?strong:faint,null,new Rect(col*pitch,row*pitch+1.5,1.9,1.9));
            }
            dc.Pop();left+=bandWidth;
        }
        dc.Pop();dc.DrawRoundedRectangle(null,new Pen((Brush)FindResource("BorderBrush"),.6),outer,9,9);
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);string? key=HitCategory(e.GetPosition(this));
        ToolTip=parts.FirstOrDefault(p=>p.Key==key)?.Label;Cursor=key is null?Cursors.Arrow:Cursors.Hand;Highlight(key);
    }
    protected override void OnMouseLeave(MouseEventArgs e){base.OnMouseLeave(e);Highlight(null);}
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e){base.OnMouseLeftButtonDown(e);Select(HitCategory(e.GetPosition(this)));e.Handled=true;}
}
