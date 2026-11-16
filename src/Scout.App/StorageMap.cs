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
    internal string? ActiveKey=>hover??selected;
    internal string? SelectedKey=>selected;
    internal void SetParts(IReadOnlyList<StorageMapPart> values)
    {
        parts=values.Where(p=>p.Bytes>=0).ToArray();
        if(!parts.Any(p=>p.Key==selected))selected=null;
        if(!parts.Any(p=>p.Key==hover))hover=null;
        ToolTip=parts.FirstOrDefault(p=>p.Key==ActiveKey)?.Label;InvalidateVisual();
    }
    internal void Select(string? key){selected=key;InvalidateVisual();Selected?.Invoke(key);}
    internal void Highlight(string? key){if(hover==key)return;hover=key;InvalidateVisual();Highlighted?.Invoke(key??selected);}
    internal static Brush Paint(string key){var brush=new SolidColorBrush(ColorsByKey.GetValueOrDefault(key,ColorsByKey["Other"]));brush.Freeze();return brush;}
    internal string? HitCategory(Point point)
    {
        if(point.X<0||point.Y<0||point.X>=ActualWidth||point.Y>=ActualHeight)return null;
        double total=parts.Sum(p=>(double)p.Bytes);if(total<=0)return null;
        const double inset=8;
        if(point.X<inset||point.Y<inset||point.X>=ActualWidth-inset||point.Y>=ActualHeight-inset)return null;
        int columns=Math.Max(1,(int)((ActualWidth-inset*2)/6)),rows=Math.Max(1,(int)((ActualHeight-inset*2)/10));
        int col=Math.Min(columns-1,(int)((point.X-inset)/(ActualWidth-inset*2)*columns)),row=Math.Min(rows-1,(int)((point.Y-inset)/(ActualHeight-inset*2)*rows));
        double position=(col*rows+row+.5)/(columns*(double)rows)*total,cumulative=0;
        foreach(var part in parts){cumulative+=part.Bytes;if(position<cumulative)return part.Key;}
        return null;
    }
    protected override void OnRender(DrawingContext dc)
    {
        double width=ActualWidth,height=ActualHeight,total=parts.Sum(p=>(double)p.Bytes);
        if(width<=0||height<=0)return;
        var outer=new Rect(0,0,width,height);dc.PushClip(new RectangleGeometry(outer,9,9));
        dc.DrawRectangle((Brush)FindResource("RaisedBrush"),null,outer);
        // Cells approximate measured proportions; they do not represent individual files.
        string? focus=hover??selected;
        const double inset=8,pitchX=6,pitchY=10;
        int columns=Math.Max(1,(int)((width-inset*2)/pitchX)),rows=Math.Max(1,(int)((height-inset*2)/pitchY));
        double cellWidth=(width-inset*2)/columns,cellHeight=(height-inset*2)/rows;
        for(int col=0;col<columns;col++)for(int row=0;row<rows;row++)
        {
            double position=total*(col*rows+row+.5)/(columns*rows),sum=0;
            var part=parts.FirstOrDefault(p=>{sum+=p.Bytes;return position<sum;});
            if(part is null)continue;
            bool free=part.Key=="Free",dimmed=focus is not null&&focus!=part.Key;
            var color=ColorsByKey.GetValueOrDefault(part.Key,ColorsByKey["Other"]);
            byte alpha=free?(byte)24:dimmed?(byte)45:(byte)205;
            var brush=new SolidColorBrush(Color.FromArgb(alpha,color.R,color.G,color.B));brush.Freeze();
            dc.DrawRectangle(brush,null,new Rect(inset+col*cellWidth,inset+row*cellHeight,Math.Max(1,cellWidth-2),Math.Max(1,cellHeight-2)));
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
