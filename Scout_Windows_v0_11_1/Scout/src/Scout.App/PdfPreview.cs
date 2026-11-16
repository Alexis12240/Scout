using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Media;
using System.Windows.Threading;
using Windows.Data.Pdf;
using Windows.Storage;
using Windows.Storage.Streams;
using Scout.Core;
namespace Scout;
internal sealed class PdfPageItem : INotifyPropertyChanged
{
    public int Number {get;init;}
    public double Aspect {get;init;}
    public uint RenderWidth {get;set;}
    double width,height;BitmapSource? image,thumbnail;string? error;
    public double Width {get=>width;set{width=value;Changed(nameof(Width));}}
    public double Height {get=>height;set{height=value;Changed(nameof(Height));}}
    public BitmapSource? Image {get=>image;set{if(ReferenceEquals(image,value))return;image=value;Changed(nameof(Image));Changed(nameof(LoadingLabel));}}
    public BitmapSource? Thumbnail {get=>thumbnail;set{if(ReferenceEquals(thumbnail,value))return;thumbnail=value;Changed(nameof(Thumbnail));}}
    public string? Error {get=>error;set{if(error==value)return;error=value;Changed(nameof(Error));Changed(nameof(LoadingLabel));}}
    public string LoadingLabel=>Image is not null?"":Error is not null?$"Página {Number} · No se pudo cargar\nUsa Reintentar":$"Cargando página {Number}…";
    public IReadOnlyList<EvidenceBox> Highlights {get;set;}=Array.Empty<EvidenceBox>();
    public event PropertyChangedEventHandler? PropertyChanged;
    public void Changed(string property)=>PropertyChanged?.Invoke(this,new(property));
}
public partial class PreviewView
{
    PdfDocument? pdf;
    PdfEvidencePage? evidence;
    readonly List<PdfPageItem> pdfItems=[];
    readonly DispatcherTimer pdfRenderTimer=new(){Interval=TimeSpan.FromMilliseconds(100)};
    readonly DispatcherTimer pdfSizeTimer=new(){Interval=TimeSpan.FromMilliseconds(160)};
    ScrollViewer? pdfViewer;
    string pdfPath="";long pdfStamp;int pageIndex,pdfGeneration;bool sidebar,changingPdf;
    double zoom=1;double[] pageOffsets=[];
    bool pdfTimersReady;
    readonly PdfRenderQueue pdfRenderQueue=new();
    SmoothScroll? pdfSmooth;
    async Task LoadPdf(Hit hit,string query)
    {
        Text.Visibility=Visibility.Collapsed;PdfPanel.Visibility=Visibility.Visible;Note.Text="Cargando PDF local…";
        pdfPath=hit.Path;pdfStamp=File.GetLastWriteTimeUtc(hit.Path).Ticks;
        var file=await StorageFile.GetFileFromPathAsync(hit.Path).AsTask(cancellation.Token);var loaded=await PdfDocument.LoadFromFileAsync(file).AsTask(cancellation.Token);
        if(cancellation.IsCancellationRequested)return;
        if(loaded.PageCount==0||loaded.PageCount>20000)throw new IOException("El documento no tiene un número de páginas compatible con esta vista.");
        pdf=loaded;
        // Page placeholders have only geometry. Raster images are loaded near the viewport.
        for(uint i=0;i<pdf.PageCount;i++)
        {
            if(cancellation.IsCancellationRequested)return;
            using var page=pdf.GetPage(i);pdfItems.Add(new(){Number=(int)i+1,Aspect=page.Size.Height/Math.Max(1,page.Size.Width)});
            if(i%64==63)await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Background);
        }
        PdfPages.ItemsSource=pdfItems;PdfThumbnails.ItemsSource=pdfItems;
        if(!pdfTimersReady)
        {
            pdfTimersReady=true;pdfRenderTimer.Tick+=async(_,_)=>{pdfRenderTimer.Stop();await RenderVisiblePdf();};
            pdfSizeTimer.Tick+=(_,_)=>{pdfSizeTimer.Stop();LayoutPdf(true);};
        }
        PdfViewPosition? saved=null;preferences?.PdfPositions.TryGetValue(hit.Path,out saved);
        if(saved is not null&&saved.Stamp==pdfStamp){zoom=PdfZoomMath.Clamp(saved.Zoom);sidebar=saved.Sidebar;}
        ApplySidebar();LayoutPdf(false);PdfPages.UpdateLayout();pdfViewer=SmoothScroll.Find<ScrollViewer>(PdfPages);
        if(pdfViewer is not null)pdfSmooth=new SmoothScroll(pdfViewer){Enabled=preferences?.SmoothScrolling??true};
        int target=saved is not null&&saved.Stamp==pdfStamp?saved.Page:0;
        double fraction=saved?.Stamp!=pdfStamp?0:saved?.Fraction??0;
        JumpPdf(target,fraction);
        Note.Text="Vista del documento · Desplázate para leer";
        PdfMatchButton.IsEnabled=false;
        await RenderVisiblePdf();
        // Text matching can inspect hundreds of pages. Never block the first raster on it.
        double initialOffset=pdfViewer?.VerticalOffset??0;
        bool hasContent=!string.IsNullOrWhiteSpace(hit.Preview)&&!System.Text.RegularExpressions.Regex.IsMatch(query.Trim(),@"^\.[\p{L}\p{N}]{1,12}$");
        if(hasContent){try{evidence=await Task.Run(()=>PdfEvidence.Locate(hit.Path,hit.Preview,query,cancellation.Token),cancellation.Token);}catch(OperationCanceledException){return;}catch{evidence=null;}}
        if(cancellation.IsCancellationRequested)return;
        IReadOnlyList<PdfBookmark> bookmarks;
        try{bookmarks=await Task.Run(()=>PdfNavigation.Bookmarks(hit.Path,cancellation.Token),cancellation.Token);}
        catch(OperationCanceledException){return;}
        catch{bookmarks=Array.Empty<PdfBookmark>();}
        if(cancellation.IsCancellationRequested)return;
        PdfBookmarks.ItemsSource=bookmarks;PdfNoBookmarks.Visibility=bookmarks.Count==0?Visibility.Visible:Visibility.Collapsed;
        PdfMatchButton.IsEnabled=evidence?.Boxes.Count>0;
        RefreshPdfHighlights();
        if(saved is null&&evidence?.Boxes.Count>0&&Math.Abs((pdfViewer?.VerticalOffset??0)-initialOffset)<1)JumpPdf(evidence.Page-1);
        Note.Text=!hasContent?"Vista del documento · Desplázate para leer":evidence?.Label??"Vista del documento · No se pudo localizar el fragmento";
    }
    void LayoutPdf(bool preserve)
    {
        if(pdfItems.Count==0||cancellation.IsCancellationRequested||suspended)return;
        ApplySidebar();
        int anchor=pageIndex;double fraction=0;
        if(preserve)fraction=PdfFraction(anchor);
        pdfGeneration++;
        double width=Math.Clamp((PdfPages.ActualWidth>100?PdfPages.ActualWidth-28:580)*zoom,180,4800);
        foreach(var page in pdfItems)
        {
            page.Width=width;page.Height=width*page.Aspect;page.Error=null;
            
        }
        RefreshPdfHighlights();
        pageOffsets=PdfNavigation.Offsets(pdfItems.Select(p=>p.Height));PdfZoomLabel.Text=$"{zoom*100:F0}%";
        if(preserve)JumpPdf(anchor,fraction);
        SchedulePdfRender();
    }
    void RefreshPdfHighlights()
    {
        foreach(var page in pdfItems)
        {
            page.Highlights=evidence is not null&&page.Number==evidence.Page?evidence.Boxes.Select(b=>new EvidenceBox(b.X/evidence.Width*page.Width,b.Y/evidence.Height*page.Height,b.Width/evidence.Width*page.Width,b.Height/evidence.Height*page.Height)).ToArray():Array.Empty<EvidenceBox>();
            page.Changed(nameof(PdfPageItem.Highlights));
        }
    }
    double PdfFraction(int index)
    {
        if(pdfViewer is null||index<0||index>=pdfItems.Count)return 0;
        if(PdfPages.ItemContainerGenerator.ContainerFromIndex(index) is ListBoxItem container)
        {
            var bounds=container.TransformToAncestor(pdfViewer).TransformBounds(new Rect(container.RenderSize));
            return Math.Clamp(-bounds.Top/Math.Max(1,pdfItems[index].Height+PdfNavigation.Gap),0,.99);
        }
        return pageOffsets.Length>index?Math.Clamp((pdfViewer.VerticalOffset-pageOffsets[index])/Math.Max(1,pdfItems[index].Height+PdfNavigation.Gap),0,.99):0;
    }
    void JumpPdf(int index,double fraction=0)
    {
        if(pdfItems.Count==0)return;
        int target=Math.Clamp(index,0,pdfItems.Count-1);pdfSmooth?.Stop();
        PdfPages.ScrollIntoView(pdfItems[target]);PdfPages.UpdateLayout();pdfViewer??=SmoothScroll.Find<ScrollViewer>(PdfPages);
        double offset=pageOffsets[target];
        if(pdfViewer is not null&&PdfPages.ItemContainerGenerator.ContainerFromIndex(target) is ListBoxItem container)
        {
            var bounds=container.TransformToAncestor(pdfViewer).TransformBounds(new Rect(container.RenderSize));
            offset=pdfViewer.VerticalOffset+bounds.Top;
        }
        pdfViewer?.ScrollToVerticalOffset(offset+Math.Clamp(fraction,0,.99)*(pdfItems[target].Height+PdfNavigation.Gap));
        pageIndex=target;UpdatePdfPage();SchedulePdfRender();
    }
    void UpdatePdfPage()
    {
        changingPdf=true;if(!PdfPageInput.IsKeyboardFocusWithin)PdfPageInput.Text=(pageIndex+1).ToString();PdfPageLabel.Text=$"de {pdfItems.Count}";changingPdf=false;
    }
    void SchedulePdfRender(){if(pdf is null||cancellation.IsCancellationRequested||suspended)return;if(pdfZoomActive){pdfZoomIdleTimer.Stop();pdfZoomIdleTimer.Start();return;}pdfRenderQueue.Request();if(!pdfRenderTimer.IsEnabled)pdfRenderTimer.Start();}
    void Pdf_Scrolled(object sender,ScrollChangedEventArgs e)
    {
        if(pdf is null||pdfItems.Count==0||(e.VerticalChange==0&&e.ViewportHeightChange==0&&e.ViewportWidthChange==0&&e.ExtentHeightChange==0))return;
        pdfViewer??=SmoothScroll.Find<ScrollViewer>(PdfPages);if(pdfViewer is null)return;
        pageIndex=PdfNavigation.PageAt(pageOffsets,pdfViewer.VerticalOffset+Math.Min(40,pdfViewer.ViewportHeight/4));UpdatePdfPage();SchedulePdfRender();
    }
    void Pdf_ThumbScrolled(object sender,ScrollChangedEventArgs e){if(e.VerticalChange!=0||e.ExtentHeightChange!=0)SchedulePdfRender();}
    async Task<BitmapSource> PdfBitmap(int index,uint width)
    {
        var document=pdf??throw new InvalidOperationException("El documento se cerró.");
        using var page=document.GetPage((uint)index);using var stream=new InMemoryRandomAccessStream();
        await page.RenderToStreamAsync(stream,new PdfPageRenderOptions{DestinationWidth=width,DestinationHeight=(uint)Math.Max(1,width*page.Size.Height/Math.Max(1,page.Size.Width))}).AsTask(cancellation.Token);
        cancellation.Token.ThrowIfCancellationRequested();
        stream.Seek(0);
        using var bytes=stream.AsStreamForRead();var image=new BitmapImage();image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;image.StreamSource=bytes;image.EndInit();image.Freeze();return image;
    }
    async Task RenderVisiblePdf()
    {
        if(pdf is null||suspended||cancellation.IsCancellationRequested||!pdfRenderQueue.TryBegin(out long revision))return;
        int generation=pdfGeneration;
        bool Current()=>!pdfZoomActive&&!suspended&&!cancellation.IsCancellationRequested&&generation==pdfGeneration&&pdfRenderQueue.IsCurrent(revision);
        try
        {
            int current=pageIndex,last=pdfViewer is null?current:PdfNavigation.PageAt(pageOffsets,pdfViewer.VerticalOffset+pdfViewer.ViewportHeight);
            // Variable-height virtualized panels estimate offsets for unrealized pages. Use the
            // actual realized viewport whenever available, rather than rendering an estimated page.
            var realized=VisiblePdfPages(PdfPages);
            if(realized.Length>0){current=realized[0];last=realized[^1];pageIndex=current;UpdatePdfPage();}
            // Every visible page is rendered, even at low zoom on a tall display. Prefetch is bounded.
            int first=Math.Max(0,current-1),end=Math.Min(pdfItems.Count-1,last+1);
            for(int i=0;i<pdfItems.Count;i++)if(i<first||i>end)pdfItems[i].Image=null;
            for(int i=current;i<=end&&Current();i++)await Render(i);
            if(first<current&&Current())await Render(first);
            async Task Render(int index)
            {
                if(!Current())return;
                var item=pdfItems[index];uint renderWidth=(uint)Math.Clamp(item.Width,240,1600);
                if((item.Image is not null&&item.RenderWidth==renderWidth)||item.Error is not null)return;
                try
                {
                    var bitmap=await PdfBitmap(index,renderWidth);
                    if(cancellation.IsCancellationRequested||generation!=pdfGeneration)return;
                    item.Image=bitmap;item.RenderWidth=renderWidth;item.Error=null;
                }
                catch(OperationCanceledException){}
                catch(Exception ex)
                {
                    if(cancellation.IsCancellationRequested||generation!=pdfGeneration)return;
                    item.Error=ex.Message;PdfRetryButton.Visibility=Visibility.Visible;
                    Note.Text=$"No se pudo cargar la página {item.Number}: {ex.Message}";
                }
            }
            if(sidebar&&Current())
            {
                var visible=VisiblePdfPages(PdfThumbnails).Take(16).ToArray();
                foreach(int i in visible)
                {
                    if(!Current())break;
                    if(pdfItems[i].Thumbnail is null)
                    {
                        try{var thumbnail=await PdfBitmap(i,112);if(Current())pdfItems[i].Thumbnail=thumbnail;}
                        catch(OperationCanceledException){}
                        catch{ /* A failed thumbnail must not prevent full pages from loading. */ }
                    }
                }
                for(int i=0;i<pdfItems.Count;i++)if(!visible.Contains(i))pdfItems[i].Thumbnail=null;
            }
        }
        catch(Exception ex)
        {
            if(!cancellation.IsCancellationRequested){Note.Text="No se pudo actualizar la vista PDF: "+ex.Message;PdfRetryButton.Visibility=Visibility.Visible;}
        }
        finally
        {
            // Scroll, thumbnail and size requests received during awaits must never be lost.
            if(pdfRenderQueue.Complete(revision)&&!suspended&&!cancellation.IsCancellationRequested&&pdf is not null&&!pdfRenderTimer.IsEnabled)pdfRenderTimer.Start();
        }
    }
    int[] VisiblePdfPages(ListBox list)
    {
        var panel=SmoothScroll.Find<VirtualizingStackPanel>(list);if(panel is null)return [];
        var viewport=new Rect(0,0,list.ActualWidth,list.ActualHeight);var visible=new List<int>();
        for(int child=0;child<VisualTreeHelper.GetChildrenCount(panel);child++)
        {
            if(VisualTreeHelper.GetChild(panel,child) is not ListBoxItem container)continue;
            int index=list.ItemContainerGenerator.IndexFromContainer(container);if(index<0)continue;
            var bounds=container.TransformToAncestor(list).TransformBounds(new Rect(container.RenderSize));
            if(bounds.IntersectsWith(viewport))visible.Add(index);
        }
        return visible.OrderBy(i=>i).ToArray();
    }
    void Pdf_Retry(object sender,RoutedEventArgs e)
    {
        foreach(var item in pdfItems)item.Error=null;
        PdfRetryButton.Visibility=Visibility.Collapsed;Note.Text="Reintentando páginas visibles…";SchedulePdfRender();
    }
    void Pdf_SizeChanged(object sender,SizeChangedEventArgs e){if(pdf is null||suspended||Math.Abs(e.NewSize.Width-e.PreviousSize.Width)<1)return;pdfSizeTimer.Stop();pdfSizeTimer.Start();}
    void Pdf_PageKey(object sender,KeyEventArgs e)
    {
        if(e.Key!=Key.Enter)return;e.Handled=true;
        if(int.TryParse(PdfPageInput.Text,out int number)&&number>=1&&number<=pdfItems.Count){JumpPdf(number-1);PdfPages.Focus();}
        else{Note.Text=$"Escribe una página entre 1 y {pdfItems.Count}.";PdfPageInput.SelectAll();}
    }
    void ApplySidebar(){PdfSidebar.Visibility=sidebar?Visibility.Visible:Visibility.Collapsed;PdfSidebarColumn.Width=new GridLength(sidebar?Math.Clamp(PdfPanel.ActualWidth*.3,130,190):0);}
    void Pdf_Sidebar(object sender,RoutedEventArgs e){sidebar=!sidebar;ApplySidebar();pdfSizeTimer.Stop();pdfSizeTimer.Start();SchedulePdfRender();}
    void Pdf_ThumbnailSelected(object sender,SelectionChangedEventArgs e){if(!changingPdf&&PdfThumbnails.SelectedItem is PdfPageItem item)JumpPdf(item.Number-1);}
    void Pdf_BookmarkSelected(object sender,SelectionChangedEventArgs e){if(PdfBookmarks.SelectedItem is PdfBookmark bookmark)JumpPdf(bookmark.Page-1);}
    void Pdf_ZoomIn(object sender,RoutedEventArgs e)=>SetPdfZoom(zoom+.25);
    void Pdf_ZoomOut(object sender,RoutedEventArgs e)=>SetPdfZoom(zoom-.25);
    void Pdf_Fit(object sender,RoutedEventArgs e)=>SetPdfZoom(1);
    void Pdf_Match(object sender,RoutedEventArgs e){if(evidence?.Boxes.Count>0)JumpPdf(evidence.Page-1);}
    void DisposePdf()
    {
        if(pdf is not null&&preferences is not null&&pdfItems.Count>0)
        {
            try{double fraction=PdfFraction(pageIndex);preferences.PdfPositions.Remove(pdfPath);preferences.PdfPositions[pdfPath]=new(pdfStamp,pageIndex,Math.Clamp(fraction,0,.99),zoom,sidebar);while(preferences.PdfPositions.Count>100)preferences.PdfPositions.Remove(preferences.PdfPositions.Keys.First());preferences.Save();}catch{}
        }
        pdfRenderTimer.Stop();pdfSizeTimer.Stop();pdfSmooth?.Dispose();pdfSmooth=null;pdfGeneration++;pdf=null;
        foreach(var page in pdfItems){page.Image=null;page.Thumbnail=null;}PdfPages.ItemsSource=null;PdfThumbnails.ItemsSource=null;PdfBookmarks.ItemsSource=null;pdfItems.Clear();pageOffsets=[];
    }
}
