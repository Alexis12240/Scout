using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Scout.Core;
namespace Scout;
public partial class PreviewView
{
    HwndSource? pdfInputSource;
    double? pdfZoomTarget;
    Point pdfZoomPoint;
    bool pdfZoomFramePending,pdfZoomActive;
    readonly DispatcherTimer pdfZoomIdleTimer=new(){Interval=TimeSpan.FromMilliseconds(160)};
    void InitializePdfInput()
    {
        Loaded+=(_,_)=>AttachPdfInput();
        Unloaded+=(_,_)=>DetachPdfInput();
        PdfPages.PreviewMouseWheel+=Pdf_Wheel;
        PdfPages.PreviewMouseWheel+=(_,_)=>pdfJumpRevision++;
        PdfPages.PreviewMouseDown+=(_,_)=>pdfJumpRevision++;
        PdfPages.PreviewKeyDown+=(_,_)=>pdfJumpRevision++;
        PreviewKeyDown+=Pdf_Key;
        pdfZoomIdleTimer.Tick+=(_,_)=>{pdfZoomIdleTimer.Stop();pdfZoomActive=false;SchedulePdfRender();};
    }
    void AttachPdfInput()
    {
        if(pdfInputSource is not null||cancellation.IsCancellationRequested)return;
        pdfInputSource=PresentationSource.FromVisual(this) as HwndSource;
        pdfInputSource?.AddHook(Pdf_InputMessage);
    }
    void DetachPdfInput()
    {
        pdfInputSource?.RemoveHook(Pdf_InputMessage);pdfInputSource=null;
        if(pdfZoomFramePending)CompositionTarget.Rendering-=Pdf_ZoomFrame;
        pdfZoomFramePending=false;pdfZoomTarget=null;pdfZoomActive=false;pdfZoomIdleTimer.Stop();
    }
    IntPtr Pdf_InputMessage(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam,ref bool handled)
    {
        const int WM_MOUSEWHEEL=0x020A,WM_MOUSEHWHEEL=0x020E,MK_CONTROL=0x0008;
        if(handled||message is not (WM_MOUSEWHEEL or WM_MOUSEHWHEEL)||pdfItems.Count==0||suspended||!IsVisible||PdfPanel.Visibility!=Visibility.Visible)return IntPtr.Zero;
        // Precision touchpads usually reach a WPF HWND through Windows' legacy wheel
        // compatibility path. The synthetic MK_CONTROL flag may not appear in Keyboard.Modifiers.
        // Do not register WM_POINTER input: doing so would suppress that compatibility path.
        var point=PdfPages.PointFromScreen(new Point(PdfZoomMath.LowSignedWord(lParam.ToInt64()),PdfZoomMath.HighSignedWord(lParam.ToInt64())));
        if(point.X<0||point.Y<0||point.X>PdfPages.ActualWidth||point.Y>PdfPages.ActualHeight)return IntPtr.Zero;
        int delta=PdfZoomMath.HighSignedWord(wParam.ToInt64());
        if(message==WM_MOUSEWHEEL&&(wParam.ToInt64()&MK_CONTROL)!=0)
        {QueuePdfZoom(delta,point);handled=true;return IntPtr.Zero;}
        // WPF does not consistently forward horizontal wheel input to ScrollViewer.
        // Vertical two-finger scrolling remains on its existing pixel/smooth-scroll path.
        if(message==WM_MOUSEHWHEEL)
        {
            pdfViewer??=SmoothScroll.Find<ScrollViewer>(PdfPages);
            if(pdfViewer is not null&&pdfViewer.ScrollableWidth>0)
            {pdfViewer.ScrollToHorizontalOffset(pdfViewer.HorizontalOffset+delta/120.0*64);handled=true;}
        }
        return IntPtr.Zero;
    }
    void Pdf_Wheel(object sender,MouseWheelEventArgs e)
    {
        if(e.Handled||pdfItems.Count==0||suspended||(Keyboard.Modifiers&ModifierKeys.Control)==0)return;
        QueuePdfZoom(e.Delta,e.GetPosition(PdfPages));e.Handled=true;
    }
    void QueuePdfZoom(int delta,Point point)
    {
        if(delta==0)return;
        MovedByHand();pdfSmooth?.Stop();pdfZoomActive=true;pdfRenderTimer.Stop();
        pdfZoomTarget=PdfZoomMath.FromWheel(pdfZoomTarget??zoom,delta);pdfZoomPoint=point;
        pdfZoomIdleTimer.Stop();pdfZoomIdleTimer.Start();
        if(pdfZoomFramePending)return;
        pdfZoomFramePending=true;CompositionTarget.Rendering+=Pdf_ZoomFrame;
    }
    void Pdf_ZoomFrame(object? sender,EventArgs e)
    {
        CompositionTarget.Rendering-=Pdf_ZoomFrame;pdfZoomFramePending=false;
        var target=pdfZoomTarget;pdfZoomTarget=null;
        if(target is null||pdfItems.Count==0||suspended||!IsVisible)return;
        SetPdfZoom(target.Value,pdfZoomPoint);
    }
    void SetPdfZoom(double requested,Point? viewportPoint=null)
    {
        double next=PdfZoomMath.Clamp(requested);
        if(pdfItems.Count==0||Math.Abs(next-zoom)<.00001)return;
        pdfViewer??=SmoothScroll.Find<ScrollViewer>(PdfPages);
        if(pdfViewer is null){zoom=next;LayoutPdf(true);return;}
        pdfSmooth?.Stop();
        var point=viewportPoint is Point local?PdfPages.TranslatePoint(local,pdfViewer):new Point(pdfViewer.ViewportWidth/2,pdfViewer.ViewportHeight/2);
        int index=Math.Clamp(PdfNavigation.PageAt(pageOffsets,pdfViewer.VerticalOffset+point.Y),0,pdfItems.Count-1);
        Rect bounds=default;bool realized=false;
        foreach(int visible in VisiblePdfPages(PdfPages))
        {
            if(PdfPages.ItemContainerGenerator.ContainerFromIndex(visible) is not ListBoxItem candidate)continue;
            var visual=(FrameworkElement?)SmoothScroll.Find<Grid>(candidate)??candidate;
            var area=visual.TransformToAncestor(pdfViewer).TransformBounds(new Rect(visual.RenderSize));
            if(point.Y>=area.Top&&point.Y<=area.Bottom){index=visible;bounds=area;realized=true;break;}
        }
        if(!realized)
        {
            var page=pdfItems[index];
            bounds=new Rect(Math.Max(0,(pdfViewer.ViewportWidth-page.ShownWidth)/2)-pdfViewer.HorizontalOffset,pageOffsets[index]-pdfViewer.VerticalOffset,page.ShownWidth,page.ShownHeight);
        }
        double x=PdfZoomMath.Fraction(point.X,bounds.Left,pdfItems[index].ShownWidth),y=PdfZoomMath.Fraction(point.Y,bounds.Top,pdfItems[index].ShownHeight);
        zoom=next;LayoutPdf(false);
        PdfPages.ScrollIntoView(pdfItems[index]);PdfPages.UpdateLayout();
        if(PdfPages.ItemContainerGenerator.ContainerFromIndex(index) is ListBoxItem container)
        {
            var visual=(FrameworkElement?)SmoothScroll.Find<Grid>(container)??container;
            var updated=visual.TransformToAncestor(pdfViewer).TransformBounds(new Rect(visual.RenderSize));
            double vertical=PdfZoomMath.AnchoredOffset(pdfViewer.VerticalOffset,updated.Top,y,pdfItems[index].ShownHeight,point.Y);
            double horizontal=PdfZoomMath.AnchoredOffset(pdfViewer.HorizontalOffset,updated.Left,x,pdfItems[index].ShownWidth,point.X);
            pdfViewer.ScrollToVerticalOffset(vertical);pdfViewer.ScrollToHorizontalOffset(horizontal);
        }
        pageIndex=index;UpdatePdfPage();SchedulePdfRender();
    }
}
