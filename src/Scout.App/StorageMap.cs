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
        ["Programs"]=Color.FromRgb(61,145,239),["Video"]=Color.FromRgb(161,108,240),["Audio"]=Color.FromRgb(232,174,53),
        ["Images"]=Color.FromRgb(239,99,152),["Documents"]=Color.FromRgb(49,187,184),["Development"]=Color.FromRgb(71,184,114),
        ["Archives"]=Color.FromRgb(213,139,70),["Caches"]=Color.FromRgb(245,125,50),["Scout"]=Color.FromRgb(133,113,242),
        ["OtherFiles"]=Color.FromRgb(133,143,157),["Other"]=Color.FromRgb(112,123,139),["Free"]=Color.FromRgb(163,173,185),
        ["Data"]=Color.FromRgb(37,167,202)
    };
    IReadOnlyList<StorageMapPart> parts=[];int[] tiles=[];string? selected,hover;
    internal StorageMap(){Loaded+=(_,_)=>ThemePalette.Changed+=RefreshTheme;Unloaded+=(_,_)=>ThemePalette.Changed-=RefreshTheme;IsVisibleChanged+=(_,_)=>InvalidateVisual();}
    void RefreshTheme()=>InvalidateVisual();
    const int Columns=100,Rows=12;
    internal event Action<string?>? Selected;
    internal void SetParts(IReadOnlyList<StorageMapPart> values)
    {
        parts=values;long total=values.Sum(p=>p.Bytes);tiles=new int[Columns*Rows];int part=0;double cumulative=values.Count>0?values[0].Bytes:0;
        for(int i=0;i<tiles.Length;i++){double position=(i+.5)*total/tiles.Length;while(part<values.Count-1&&position>cumulative)cumulative+=values[++part].Bytes;tiles[i]=part;}InvalidateVisual();
    }
    internal void Select(string? key){selected=key;InvalidateVisual();Selected?.Invoke(key);}
    internal static Brush Paint(string key)=>new SolidColorBrush(ColorsByKey.GetValueOrDefault(key,ColorsByKey["Other"]));
    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRoundedRectangle((Brush)FindResource("RaisedBrush"),new Pen((Brush)FindResource("BorderBrush"),.6),new Rect(RenderSize),8,8);
        if(parts.Count==0||tiles.Length==0)return;
        double cellX=Math.Max(.1,(ActualWidth-16)/Columns),cellY=Math.Max(.1,(ActualHeight-16)/Rows);
        var paints=new Dictionary<(string Key,byte Alpha),SolidColorBrush>();var strokes=new Dictionary<(string Key,byte Alpha),Pen>();
        for(int column=0;column<Columns;column++)for(int row=0;row<Rows;row++)
        {
            int i=column*Rows+row;var part=parts[tiles[i]];bool free=part.Key=="Free";
            string? focus=hover??selected;var color=ColorsByKey.GetValueOrDefault(part.Key,ColorsByKey["Other"]);color.A=(byte)(focus is not null&&focus!=part.Key?42:free?45:160+(i%3)*42);
            var key=(part.Key,color.A);
            if(!paints.TryGetValue(key,out var fill)){fill=new SolidColorBrush(color);fill.Freeze();paints[key]=fill;}
            var rect=new Rect(8+column*cellX+1,8+row*cellY+1,Math.Max(.4,cellX-2),Math.Max(.4,cellY-2));
            if(free){if(!strokes.TryGetValue(key,out var pen)){pen=new Pen(fill,.5);pen.Freeze();strokes[key]=pen;}dc.DrawRectangle(null,pen,rect);}
            else dc.DrawRectangle(fill,null,rect);
        }
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);if(parts.Count==0||tiles.Length==0)return;var p=e.GetPosition(this);
        int col=Math.Clamp((int)((p.X-8)/Math.Max(.1,ActualWidth-16)*Columns),0,Columns-1),row=Math.Clamp((int)((p.Y-8)/Math.Max(.1,ActualHeight-16)*Rows),0,Rows-1);
        var part=parts[tiles[col*Rows+row]];ToolTip=part.Label;Cursor=Cursors.Hand;if(hover!=part.Key){hover=part.Key;InvalidateVisual();}
    }
    protected override void OnMouseLeave(MouseEventArgs e){base.OnMouseLeave(e);hover=null;InvalidateVisual();}
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e){base.OnMouseLeftButtonDown(e);if(hover is not null)Select(hover);e.Handled=true;}
}
