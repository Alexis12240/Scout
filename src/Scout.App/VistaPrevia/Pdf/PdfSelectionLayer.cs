using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Scout.Core;

namespace Scout;
public sealed class PdfSelectionLayer:FrameworkElement
{
    public static readonly DependencyProperty PageProperty=DependencyProperty.Register(nameof(Page),typeof(PdfSelectablePage),typeof(PdfSelectionLayer),new FrameworkPropertyMetadata(null,FrameworkPropertyMetadataOptions.AffectsRender,(owner,args)=>((PdfSelectionLayer)owner).Cursor=args.NewValue is PdfSelectablePage page&&page.Glyphs.Count>0?Cursors.IBeam:Cursors.Arrow));
    public static readonly DependencyProperty StartProperty=DependencyProperty.Register(nameof(Start),typeof(int),typeof(PdfSelectionLayer),new FrameworkPropertyMetadata(-1,FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty EndProperty=DependencyProperty.Register(nameof(End),typeof(int),typeof(PdfSelectionLayer),new FrameworkPropertyMetadata(-1,FrameworkPropertyMetadataOptions.AffectsRender));
    public PdfSelectablePage? Page{get=>(PdfSelectablePage?)GetValue(PageProperty);set=>SetValue(PageProperty,value);}
    public int Start{get=>(int)GetValue(StartProperty);set=>SetValue(StartProperty,value);}
    public int End{get=>(int)GetValue(EndProperty);set=>SetValue(EndProperty,value);}
    public PdfSelectionLayer(){Cursor=Cursors.Arrow;Focusable=false;}
    protected override void OnRender(DrawingContext drawing)
    {
        drawing.DrawRectangle(Brushes.Transparent,null,new Rect(RenderSize));
        if(Page is not {} page||Start<0||End<Start||page.Width<=0||page.Height<=0)return;
        var fill=new SolidColorBrush(Color.FromArgb(95,45,125,240));fill.Freeze();
        double sx=ActualWidth/page.Width,sy=ActualHeight/page.Height;
        Rect? run=null;PdfTextGlyph? previous=null;
        for(int i=Start;i<=End&&i<page.Glyphs.Count;i++)
        {
            var g=page.Glyphs[i];var box=new Rect(g.X*sx,g.Y*sy,Math.Max(1,g.Width*sx),Math.Max(1,g.Height*sy));
            if(run is {} current&&previous is {} p&&Math.Abs(g.BaselineY-p.BaselineY)<Math.Max(1,g.Height*.2)&&g.X>=p.X&&g.X-p.X-p.Width<Math.Max(3,g.Height*.6))run=Rect.Union(current,box);
            else{if(run is {} completed)drawing.DrawRectangle(fill,null,completed);run=box;}
            previous=g;
        }
        if(run is {} last)drawing.DrawRectangle(fill,null,last);
    }
    internal int Nearest(Point point)=>Page?.Nearest(point.X*Page.Width/Math.Max(1,ActualWidth),point.Y*Page.Height/Math.Max(1,ActualHeight))??-1;
}
