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
    double width,height;BitmapSource? image,thumbnail;
    public double Width {get=>width;set{width=value;Changed(nameof(Width));}}
    public double Height {get=>height;set{height=value;Changed(nameof(Height));}}
    public BitmapSource? Image {get=>image;set{image=value;Changed(nameof(Image));Changed(nameof(LoadingLabel));}}
    public BitmapSource? Thumbnail {get=>thumbnail;set{thumbnail=value;Changed(nameof(Thumbnail));}}
    public string LoadingLabel=>Image is null?$"Página {Number}":"";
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
    string pdfPath="";long pdfStamp;int pageIndex,pdfGeneration;bool rendering,sidebar,changingPdf;
    double zoom=1;double[] pageOffsets=[];
    bool pdfTimersReady;
    SmoothScroll? pdfSmooth;
    async Task LoadPdf(Hit hit,string query)
    {
        Text.Visibility=Visibility.Collapsed;PdfPanel.Visibility=Visibility.Visible;Note.Text="Cargando PDF local…";
        pdfPath=hit.Path;pdfStamp=File.GetLastWriteTimeUtc(hit.Path).Ticks;
        var file=await StorageFile.GetFileFromPathAsync(hit.Path);var loaded=await PdfDocument.LoadFromFileAsync(file);
        if(cancellation.IsCancellationRequested)return;
        if(loaded.PageCount==0||loaded.PageCount>20000)throw new IOException("El documento no tiene un número de páginas compatible con esta vista.");
        pdf=loaded;
        // Page placeholders have only geometry. Raster images are loaded near the viewport.
        for(uint i=0;i<pdf.PageCount;i++){using var page=pdf.GetPage(i);pdfItems.Add(new(){Number=(int)i+1,Aspect=page.Size.Height/Math.Max(1,page.Size.Width)});}
        PdfPages.ItemsSource=pdfItems;PdfThumbnails.ItemsSource=pdfItems;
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
        if(!pdfTimersReady)
        {
            pdfTimersReady=true;pdfRenderTimer.Tick+=async(_,_)=>{pdfRenderTimer.Stop();await RenderVisiblePdf();};
            pdfSizeTimer.Tick+=(_,_)=>{pdfSizeTimer.Stop();LayoutPdf(true);};
        }
        PdfViewPosition? saved=null;preferences?.PdfPositions.TryGetValue(hit.Path,out saved);
        if(saved is not null&&saved.Stamp==pdfStamp){zoom=Math.Clamp(saved.Zoom,.5,2.5);sidebar=saved.Sidebar;}
        ApplySidebar();LayoutPdf(false);PdfPages.UpdateLayout();pdfViewer=SmoothScroll.Find<ScrollViewer>(PdfPages);
        if(pdfViewer is not null)pdfSmooth=new SmoothScroll(pdfViewer){Enabled=preferences?.SmoothScrolling??true};
        int target=evidence?.Boxes.Count>0?evidence.Page-1:saved is not null&&saved.Stamp==pdfStamp?saved.Page:0;
        double fraction=evidence?.Boxes.Count>0||saved?.Stamp!=pdfStamp?0:saved?.Fraction??0;
        JumpPdf(target,fraction);
        Note.Text=!hasContent?"Vista del documento · Desplázate para leer":evidence?.Label??"Vista del documento · No se pudo localizar el fragmento";
        await RenderVisiblePdf();
    }
    void LayoutPdf(bool preserve)
    {
        if(pdfItems.Count==0||cancellation.IsCancellationRequested)return;
        int anchor=pageIndex;double fraction=0;
        if(preserve&&pdfViewer is not null&&pageOffsets.Length>anchor)fraction=(pdfViewer.VerticalOffset-pageOffsets[anchor])/Math.Max(1,pdfItems[anchor].Height+PdfNavigation.Gap);
        pdfGeneration++;
        double width=Math.Clamp((PdfPages.ActualWidth>100?PdfPages.ActualWidth-28:580)*zoom,180,2400);
        foreach(var page in pdfItems)
        {
            page.Width=width;page.Height=width*page.Aspect;page.Image=null;
            page.Highlights=evidence is not null&&page.Number==evidence.Page?evidence.Boxes.Select(b=>new EvidenceBox(b.X/evidence.Width*width,b.Y/evidence.Height*page.Height,b.Width/evidence.Width*width,b.Height/evidence.Height*page.Height)).ToArray():Array.Empty<EvidenceBox>();page.Changed(nameof(PdfPageItem.Highlights));
        }
        pageOffsets=PdfNavigation.Offsets(pdfItems.Select(p=>p.Height));PdfZoomLabel.Text=$"{zoom*100:F0}%";
        if(preserve)JumpPdf(anchor,fraction);
        SchedulePdfRender();
    }
    void JumpPdf(int index,double fraction=0)
    {
        if(pdfItems.Count==0)return;pageIndex=Math.Clamp(index,0,pdfItems.Count-1);pdfSmooth?.Stop();
        PdfPages.ScrollIntoView(pdfItems[pageIndex]);PdfPages.UpdateLayout();pdfViewer??=SmoothScroll.Find<ScrollViewer>(PdfPages);
        pdfViewer?.ScrollToVerticalOffset(pageOffsets[pageIndex]+Math.Clamp(fraction,0,.99)*(pdfItems[pageIndex].Height+PdfNavigation.Gap));UpdatePdfPage();SchedulePdfRender();
    }
    void UpdatePdfPage()
    {
        changingPdf=true;if(!PdfPageInput.IsKeyboardFocusWithin)PdfPageInput.Text=(pageIndex+1).ToString();PdfPageLabel.Text=$"de {pdfItems.Count}";changingPdf=false;
    }
    void SchedulePdfRender(){if(pdf is null||cancellation.IsCancellationRequested)return;if(!pdfRenderTimer.IsEnabled)pdfRenderTimer.Start();}
    void Pdf_Scrolled(object sender,ScrollChangedEventArgs e)
    {
        if(pdf is null||pdfItems.Count==0)return;
        pdfViewer??=SmoothScroll.Find<ScrollViewer>(PdfPages);if(pdfViewer is null)return;
        pageIndex=PdfNavigation.PageAt(pageOffsets,pdfViewer.VerticalOffset+Math.Min(40,pdfViewer.ViewportHeight/4));UpdatePdfPage();SchedulePdfRender();
    }
    void Pdf_ThumbScrolled(object sender,ScrollChangedEventArgs e){if(e.VerticalChange!=0||e.ExtentHeightChange!=0)SchedulePdfRender();}
    async Task<BitmapSource> PdfBitmap(int index,uint width)
    {
        var document=pdf??throw new InvalidOperationException("El documento se cerró.");
        using var page=document.GetPage((uint)index);using var stream=new InMemoryRandomAccessStream();
        await page.RenderToStreamAsync(stream,new PdfPageRenderOptions{DestinationWidth=width});
        using var bytes=stream.AsStreamForRead();var image=new BitmapImage();image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;image.StreamSource=bytes;image.EndInit();image.Freeze();return image;
    }
    async Task RenderVisiblePdf()
    {
        if(rendering||pdf is null||cancellation.IsCancellationRequested)return;rendering=true;int generation=pdfGeneration,renderedPage=pageIndex;
        try
        {
            int current=pageIndex,last=pdfViewer is null?current:PdfNavigation.PageAt(pageOffsets,pdfViewer.VerticalOffset+pdfViewer.ViewportHeight);
            int first=Math.Max(0,current-1),end=Math.Min(pdfItems.Count-1,Math.Min(current+4,last+1));
            for(int i=0;i<pdfItems.Count;i++)if(i<first||i>end)pdfItems[i].Image=null;
            for(int i=current;i<=end;i++)await Render(i);
            if(first<current)await Render(first);
            async Task Render(int index)
            {
                if(cancellation.IsCancellationRequested||generation!=pdfGeneration)return;
                var item=pdfItems[index];if(item.Image is not null)return;
                var bitmap=await PdfBitmap(index,(uint)Math.Clamp(item.Width,240,1600));
                if(cancellation.IsCancellationRequested||generation!=pdfGeneration)return;item.Image=bitmap;
            }
            if(sidebar)
            {
                var visible=Enumerable.Range(0,pdfItems.Count).Where(i=>PdfThumbnails.ItemContainerGenerator.ContainerFromIndex(i) is not null).Take(12).ToArray();
                foreach(int i in visible){if(cancellation.IsCancellationRequested||generation!=pdfGeneration)return;if(pdfItems[i].Thumbnail is null)pdfItems[i].Thumbnail=await PdfBitmap(i,112);}
                for(int i=0;i<pdfItems.Count;i++)if(!visible.Contains(i)&&Math.Abs(i-current)>16)pdfItems[i].Thumbnail=null;
            }
        }
        catch(Exception ex){if(!cancellation.IsCancellationRequested)Note.Text="No se pudo mostrar una página: "+ex.Message;}
        finally{rendering=false;if(!cancellation.IsCancellationRequested&&(generation!=pdfGeneration||renderedPage!=pageIndex))SchedulePdfRender();}
    }
    void Pdf_SizeChanged(object sender,SizeChangedEventArgs e){if(pdf is null||Math.Abs(e.NewSize.Width-e.PreviousSize.Width)<1)return;pdfSizeTimer.Stop();pdfSizeTimer.Start();}
    void Pdf_PageKey(object sender,KeyEventArgs e)
    {
        if(e.Key!=Key.Enter)return;e.Handled=true;
        if(int.TryParse(PdfPageInput.Text,out int number)&&number>=1&&number<=pdfItems.Count){JumpPdf(number-1);PdfPages.Focus();}
        else{Note.Text=$"Escribe una página entre 1 y {pdfItems.Count}.";PdfPageInput.SelectAll();}
    }
    void ApplySidebar(){PdfSidebar.Visibility=sidebar?Visibility.Visible:Visibility.Collapsed;PdfSidebarColumn.Width=new GridLength(sidebar?190:0);}
    void Pdf_Sidebar(object sender,RoutedEventArgs e){sidebar=!sidebar;ApplySidebar();pdfSizeTimer.Stop();pdfSizeTimer.Start();SchedulePdfRender();}
    void Pdf_ThumbnailSelected(object sender,SelectionChangedEventArgs e){if(!changingPdf&&PdfThumbnails.SelectedItem is PdfPageItem item)JumpPdf(item.Number-1);}
    void Pdf_BookmarkSelected(object sender,SelectionChangedEventArgs e){if(PdfBookmarks.SelectedItem is PdfBookmark bookmark)JumpPdf(bookmark.Page-1);}
    void Pdf_ZoomIn(object sender,RoutedEventArgs e){zoom=Math.Min(2.5,zoom+.25);LayoutPdf(true);}
    void Pdf_ZoomOut(object sender,RoutedEventArgs e){zoom=Math.Max(.5,zoom-.25);LayoutPdf(true);}
    void Pdf_Fit(object sender,RoutedEventArgs e){zoom=1;LayoutPdf(true);}
    void Pdf_Match(object sender,RoutedEventArgs e){if(evidence?.Boxes.Count>0)JumpPdf(evidence.Page-1);}
    void DisposePdf()
    {
        if(pdf is not null&&preferences is not null&&pdfItems.Count>0)
        {
            try{double fraction=pdfViewer is null?0:(pdfViewer.VerticalOffset-pageOffsets[pageIndex])/Math.Max(1,pdfItems[pageIndex].Height+PdfNavigation.Gap);preferences.PdfPositions.Remove(pdfPath);preferences.PdfPositions[pdfPath]=new(pdfStamp,pageIndex,Math.Clamp(fraction,0,.99),zoom,sidebar);while(preferences.PdfPositions.Count>100)preferences.PdfPositions.Remove(preferences.PdfPositions.Keys.First());preferences.Save();}catch{}
        }
        pdfRenderTimer.Stop();pdfSizeTimer.Stop();pdfSmooth?.Dispose();pdfSmooth=null;pdfGeneration++;pdf=null;
        foreach(var page in pdfItems){page.Image=null;page.Thumbnail=null;}PdfPages.ItemsSource=null;PdfThumbnails.ItemsSource=null;
    }
}
