using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Scout.Core;

namespace Scout;
public partial class PreviewView
{
    readonly Dictionary<int,Task<PdfSelectablePage>> pdfTextLoads=new();
    readonly Dictionary<int,PdfSelectablePage> pdfOcrSelections=new();
    readonly System.Threading.SemaphoreSlim pdfTextGate=new(2);
    (int Page,int Glyph)? selectionAnchor,selectionHead;
    bool selectingPdf,pdfSelectionReady;
    readonly System.Windows.Threading.DispatcherTimer pdfSelectionScroll=new(){Interval=TimeSpan.FromMilliseconds(50)};
    internal Func<string,Task> PdfClipboardWrite=text=>SharedClipboard.SetText(text);
    void InitializePdfSelection()
    {
        if(pdfSelectionReady)return;pdfSelectionReady=true;
        PdfPages.PreviewMouseLeftButtonDown+=Pdf_SelectDown;
        PdfPages.PreviewMouseMove+=Pdf_SelectMove;
        PdfPages.PreviewMouseLeftButtonUp+=(_,e)=>{if(selectingPdf){selectingPdf=false;pdfSelectionScroll.Stop();PdfPages.ReleaseMouseCapture();e.Handled=true;PlacePdfCopy();}};
        PdfPages.LostMouseCapture+=(_,_)=>{selectingPdf=false;pdfSelectionScroll.Stop();};
        pdfSelectionScroll.Tick+=(_,_)=>{if(!selectingPdf||Mouse.LeftButton!=MouseButtonState.Pressed||!IsVisible||suspended){pdfSelectionScroll.Stop();return;}ExtendPdfDrag(Mouse.GetPosition(PdfPages));};
        PreviewKeyDown+=async(_,e)=>
        {
            if(PdfPanel.Visibility!=Visibility.Visible||PdfPageInput.IsKeyboardFocusWithin||e.OriginalSource is TextBox||Keyboard.Modifiers!=ModifierKeys.Control)return;
            if(e.Key==Key.C){e.Handled=true;await CopyPdfSelection();}
            else if(e.Key==Key.A){e.Handled=true;SelectPdfPage();}
        };
        var menu=new ContextMenu();var copy=new MenuItem{Header=UiText.Get(UiStrings.PdfCopySelection)};copy.Click+=async(_,_)=>await CopyPdfSelection();menu.Items.Add(copy);
        var all=new MenuItem{Header=UiText.Get(UiStrings.PdfSelectPage)};all.Click+=(_,_)=>SelectPdfPage();menu.Items.Add(all);
        menu.Opened+=(_,_)=>{copy.IsEnabled=selectionAnchor is not null;all.IsEnabled=pageIndex>=0&&pageIndex<pdfItems.Count&&pdfItems[pageIndex].TextPage?.Glyphs.Count>0;};PdfPages.ContextMenu=menu;
    }
    async Task LoadPdfSelectableText(PdfPageItem item,int generation)
    {
        if(item.TextPage is not null)return;
        if(pdfOcrSelections.TryGetValue(item.Number,out var recognized)){item.TextPage=recognized;UpdatePdfSelection();UpdatePdfOcrAction();return;}
        try
        {
            if(!pdfTextLoads.TryGetValue(item.Number,out var loading))
            {
                string path=pdfPath;long stamp=pdfStamp;
                loading=Task.Run(async()=>
                {
                    await pdfTextGate.WaitAsync(cancellation.Token);
                    try
                    {
                        if(File.GetLastWriteTimeUtc(path).Ticks!=stamp)throw new IOException(UiText.Get(UiStrings.PdfChanged));
                        var page=PdfSelectableText.Read(path,item.Number,cancellation.Token);
                        if(File.GetLastWriteTimeUtc(path).Ticks!=stamp)throw new IOException(UiText.Get(UiStrings.PdfChanged));
                        return page;
                    }
                    finally{pdfTextGate.Release();}
                },cancellation.Token);pdfTextLoads[item.Number]=loading;
            }
            var text=await loading;
            if(cancellation.IsCancellationRequested||generation!=pdfGeneration)return;
            item.TextPage=text;UpdatePdfSelection();
            UpdatePdfOcrAction();
            if(text.Glyphs.Count==0&&item.Number==pageIndex+1)Note.Text=UiText.Get(UiStrings.PdfNoSelectableText);
            foreach(var stale in pdfItems.Where(p=>p.TextPage is not null&&Math.Abs(p.Number-item.Number)>6))
            {stale.TextPage=null;pdfTextLoads.Remove(stale.Number);}
        }
        catch(OperationCanceledException){}
        // The failed attempt is forgotten, so the next time the page comes into view it is tried again.
        catch(Exception error){pdfTextLoads.Remove(item.Number);if(!cancellation.IsCancellationRequested&&generation==pdfGeneration)Note.Text=UiText.Get(UiStrings.PdfTextUnavailable)+" "+error.Message;}
    }
    static PdfSelectionLayer? SelectionLayer(DependencyObject? source)
    {
        while(source is not null){if(source is PdfSelectionLayer layer)return layer;source=source is Visual?VisualTreeHelper.GetParent(source):null;}return null;
    }
    void Pdf_SelectDown(object sender,MouseButtonEventArgs e)
    {
        var layer=SelectionLayer(e.OriginalSource as DependencyObject);
        if(layer is null||!BeginPdfSelection(layer,e.GetPosition(layer),Keyboard.Modifiers==ModifierKeys.Shift,e.ClickCount==2))return;
        PdfPages.Focus();selectingPdf=true;PdfPages.CaptureMouse();e.Handled=true;
    }
    bool BeginPdfSelection(PdfSelectionLayer layer,Point point,bool extend,bool word)
    {
        if(layer.DataContext is not PdfPageItem item||layer.Page is not {} page||page.Glyphs.Count==0)return false;
        int index=layer.Nearest(point);if(index<0)return false;pageIndex=item.Number-1;
        if(!extend||selectionAnchor is null)selectionAnchor=(item.Number,index);
        selectionHead=(item.Number,index);
        if(word)
        {
            int first=index,last=index;
            while(first>0&&!string.IsNullOrWhiteSpace(page.Glyphs[first-1].Value)&&Math.Abs(page.Glyphs[first-1].Y-page.Glyphs[index].Y)<page.Glyphs[index].Height*.65&&page.Glyphs[first].X-page.Glyphs[first-1].X-page.Glyphs[first-1].Width<page.Glyphs[index].Height*.25)first--;
            while(last+1<page.Glyphs.Count&&!string.IsNullOrWhiteSpace(page.Glyphs[last+1].Value)&&Math.Abs(page.Glyphs[last+1].Y-page.Glyphs[index].Y)<page.Glyphs[index].Height*.65&&page.Glyphs[last+1].X-page.Glyphs[last].X-page.Glyphs[last].Width<page.Glyphs[index].Height*.25)last++;
            selectionAnchor=(item.Number,first);selectionHead=(item.Number,last);
        }
        UpdatePdfSelection();return true;
    }
    void Pdf_SelectMove(object sender,MouseEventArgs e)
    {
        if(!selectingPdf||e.LeftButton!=MouseButtonState.Pressed)return;
        ExtendPdfDrag(e.GetPosition(PdfPages));e.Handled=true;
    }
    void ExtendPdfDrag(Point location)
    {
        bool edge=location.Y<25||location.Y>PdfPages.ActualHeight-25;
        if(edge)pdfSelectionScroll.Start();else pdfSelectionScroll.Stop();
        if(pdfViewer is not null){if(location.Y<25)pdfViewer.ScrollToVerticalOffset(pdfViewer.VerticalOffset-22);else if(location.Y>PdfPages.ActualHeight-25)pdfViewer.ScrollToVerticalOffset(pdfViewer.VerticalOffset+22);}
        location=new Point(Math.Clamp(location.X,1,Math.Max(1,PdfPages.ActualWidth-22)),Math.Clamp(location.Y,1,Math.Max(1,PdfPages.ActualHeight-2)));
        var layer=SelectionLayer(PdfPages.InputHitTest(location) as DependencyObject);
        if(layer?.DataContext is PdfPageItem item&&layer.Page is not null){int index=layer.Nearest(PdfPages.TranslatePoint(location,layer));if(index>=0){selectionHead=(item.Number,index);UpdatePdfSelection();}}
    }
    void SelectPdfPage()
    {
        if(pdfItems.Count==0||pdfItems[Math.Clamp(pageIndex,0,pdfItems.Count-1)].TextPage is not {} page||page.Glyphs.Count==0)return;
        selectionAnchor=(page.Number,0);selectionHead=(page.Number,page.Glyphs.Count-1);UpdatePdfSelection();
    }
    void UpdatePdfSelection()
    {
        var start=selectionAnchor;var end=selectionHead;
        if(start is {} a&&end is {} b&&(a.Page>b.Page||a.Page==b.Page&&a.Glyph>b.Glyph))(start,end)=(end,start);
        foreach(var item in pdfItems)
        {
            int first=start is {} s&&end is {} t&&item.Number>=s.Page&&item.Number<=t.Page?(item.Number==s.Page?s.Glyph:0):-1;
            int last=start is {} s2&&end is {} t2&&item.Number>=s2.Page&&item.Number<=t2.Page?(item.Number==t2.Page?t2.Glyph:(item.TextPage?.Glyphs.Count??0)-1):-1;
            if(item.SelectionStart!=first){item.SelectionStart=first;item.Changed(nameof(item.SelectionStart));}
            if(item.SelectionEnd!=last){item.SelectionEnd=last;item.Changed(nameof(item.SelectionEnd));}
        }
        PdfCopyButton.IsEnabled=start is not null;PlacePdfCopy();
    }
    async Task CopyPdfSelection()
    {
        if(selectionAnchor is not {} start||selectionHead is not {} end)return;
        if(start.Page>end.Page||start.Page==end.Page&&start.Glyph>end.Glyph)(start,end)=(end,start);
        if(end.Page-start.Page>255){Note.Text=UiText.Get(UiStrings.PdfSelectionLimit);return;}
        try
        {
            string path=pdfPath;long stamp=pdfStamp;int generation=pdfGeneration;
            var recognized=new Dictionary<int,PdfSelectablePage>(pdfOcrSelections);
            var result=await Task.Run(()=>
            {
                var selected=new StringBuilder();
                for(int number=start.Page;number<=end.Page;number++)
                {
                    cancellation.Token.ThrowIfCancellationRequested();var page=recognized.TryGetValue(number,out var ocr)?ocr:PdfSelectableText.Read(path,number,cancellation.Token);
                    if(selected.Length>0)selected.AppendLine();selected.Append(page.Selected(number==start.Page?start.Glyph:0,number==end.Page?end.Glyph:page.Glyphs.Count-1));
                    if(selected.Length>2_000_000)throw new InvalidDataException(UiText.Get(UiStrings.PdfSelectionLimit));
                }
                return selected.ToString();
            },cancellation.Token);
            if(cancellation.IsCancellationRequested||generation!=pdfGeneration)return;
            if(await PdfStampOf(path)!=stamp)throw new IOException(UiText.Get(UiStrings.PdfChanged));
            if(result.Length==0){Note.Text=UiText.Get(UiStrings.PdfNoSelectableText);return;}
            await PdfClipboardWrite(result);Note.Text=UiText.Get(UiStrings.PdfCopied);
        }
        catch(OperationCanceledException){}
        catch(Exception error){Note.Text=UiText.Get(UiStrings.PdfCopyFailed)+" "+error.Message;}
    }
    async void Pdf_Copy(object sender,RoutedEventArgs e)=>await CopyPdfSelection();
    void ClearPdfSelection(){selectingPdf=false;pdfSelectionScroll.Stop();if(PdfPages.IsMouseCaptured)PdfPages.ReleaseMouseCapture();selectionAnchor=null;selectionHead=null;pdfTextLoads.Clear();pdfOcrSelections.Clear();PdfCopyButton.IsEnabled=false;PlacePdfCopy();}
}
