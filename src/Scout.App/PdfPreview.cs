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
internal sealed record PdfOutlineItem(PdfBookmark Bookmark)
{
    public string Title=>Bookmark.Title;
    public int Page=>Bookmark.Page;
    public string PageLabel=>UiText.Get(UiStrings.PageNumberShort,Bookmark.Page);
    public Thickness Indent=>new(Math.Clamp(Bookmark.Depth,0,4)*8,0,0,0);
    public FontWeight TitleWeight=>Bookmark.Depth==0?FontWeights.SemiBold:FontWeights.Normal;
}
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
    public string LoadingLabel=>Image is not null?"":Error is not null?UiText.Get(UiStrings.PageCouldNotLoad,Number):UiText.Get(UiStrings.LoadingPage,Number);
    public IReadOnlyList<EvidenceBox> Highlights {get;set;}=Array.Empty<EvidenceBox>();
    PdfSelectablePage? textPage;
    public PdfSelectablePage? TextPage{get=>textPage;set{textPage=value;Changed(nameof(TextPage));}}
    public int SelectionStart{get;set;}=-1;
    public int SelectionEnd{get;set;}=-1;
    public event PropertyChangedEventHandler? PropertyChanged;
    public void Changed(string property)=>PropertyChanged?.Invoke(this,new(property));
}
public partial class PreviewView
{
    PdfDocument? pdf;
    NativeMediaReader? nativePdfPreview;
    PdfEvidencePage? evidence;
    int? pdfMatchedPage;
    readonly List<PdfPageItem> pdfItems=[];
    readonly DispatcherTimer pdfRenderTimer=new(){Interval=TimeSpan.FromMilliseconds(100)};
    readonly DispatcherTimer pdfSizeTimer=new(){Interval=TimeSpan.FromMilliseconds(160)};
    ScrollViewer? pdfViewer;
    string pdfPath="";long pdfStamp;int pageIndex,pdfGeneration;bool sidebar,changingPdf;
    double zoom=1;double[] pageOffsets=[];
    bool pdfTimersReady;
    int pdfJumpRevision;
    readonly PdfRenderQueue pdfRenderQueue=new();
    readonly HashSet<Task> pdfPhysicalRenders=new();
    const int PageBitmapCacheCapacity=14,ThumbBitmapCacheCapacity=64;
    BitmapLruCache<(int Index,uint Width)>? pageBitmapCache;
    BitmapLruCache<int>? thumbBitmapCache;
    int activeFirstVisiblePage,activeLastVisiblePage;
    sealed class BitmapLruCache<TKey>(int capacity,Action<TKey>? onEvict=null) where TKey : notnull
    {
        readonly Dictionary<TKey,LinkedListNode<(TKey Key,BitmapSource Bitmap)>> map=new();
        readonly LinkedList<(TKey Key,BitmapSource Bitmap)> order=new();
        public bool TryGet(TKey key,out BitmapSource bitmap)
        {
            if(map.TryGetValue(key,out var node))
            {
                order.Remove(node);order.AddFirst(node);
                bitmap=node.Value.Bitmap;
                return true;
            }
            bitmap=null!;
            return false;
        }
        public void Put(TKey key,BitmapSource bitmap)
        {
            if(map.TryGetValue(key,out var existing))
            {
                order.Remove(existing);
                existing.Value=(key,bitmap);
                order.AddFirst(existing);
                return;
            }
            var node=new LinkedListNode<(TKey Key,BitmapSource Bitmap)>((key,bitmap));
            order.AddFirst(node);map[key]=node;
            while(map.Count>capacity&&order.Last is { } oldest)
            {
                order.RemoveLast();map.Remove(oldest.Value.Key);
                onEvict?.Invoke(oldest.Value.Key);
            }
        }
        public void Clear(){map.Clear();order.Clear();}
    }
    void EnsurePdfCaches()
    {
        pageBitmapCache??=new(PageBitmapCacheCapacity,evicted=>
        {
            if(evicted.Index>=0&&evicted.Index<pdfItems.Count&&(evicted.Index<activeFirstVisiblePage||evicted.Index>activeLastVisiblePage))
            {
                var item=pdfItems[evicted.Index];
                if(item.RenderWidth==evicted.Width)item.Image=null;
            }
        });
        thumbBitmapCache??=new(ThumbBitmapCacheCapacity,evicted=>
        {
            if(evicted>=0&&evicted<pdfItems.Count)pdfItems[evicted].Thumbnail=null;
        });
    }
    internal async Task DrainPdfRendering(){try{await Task.WhenAll(pdfPhysicalRenders.ToArray());}catch(Exception){ /* Rendering already reports failures; retirement still drains native handles. */ }}
    SmoothScroll? pdfSmooth;
    async Task LoadPdf(Hit hit,string query)
    {
        InitializePdfSelection();
        EnsurePdfCaches();
        ShowSurface(PreviewSurface.Pdf);Note.Text=UiText.Get(UiStrings.LoadingLocalPDF);
        pdfPath=hit.Path;pdfStamp=File.GetLastWriteTimeUtc(hit.Path).Ticks;pdfMatchedPage=hit.Media?.Page;
        if(hit.Media is {Page:int ocrPage,Region:MediaRegion region})evidence=new(ocrPage,region.BitmapWidth,region.BitmapHeight,[new(region.X,region.Y,region.Width,region.Height)],UiText.Get(UiStrings.OCRPage)+ocrPage);
        var tools=preferences is null?null:await Task.Run(()=>NativeMediaTools.Load(NativeSemanticEngineAdapter.ResolveRuntimePaths(new SemanticEngineOptions(preferences.SemanticBackend,preferences.SemanticDevice,preferences.SemanticNativeDevice,preferences.SemanticNativeRuntimePath,preferences.SemanticNativeModelPath,preferences.SemanticMode),AppContext.BaseDirectory).ModelPath),cancellation.Token);
        if(tools?.Pdf is not null)
        {
            nativePdfPreview=new NativeMediaReader(new MediaOptions(),Environment.ProcessPath!,tools.Ffmpeg,tools.Ffprobe,tools.Pdf);
            await nativePdfPreview.VerifyPdfTools(cancellation.Token);
            List<double> geometry;
            try
            {
                // Windows exposes page geometry without interpreting every page's
                // content stream. Keep native Poppler rendering for compatibility.
                var geometryFile=await StorageFile.GetFileFromPathAsync(hit.Path).AsTask(cancellation.Token);
                var geometryDocument=await PdfDocument.LoadFromFileAsync(geometryFile).AsTask(cancellation.Token);
                if(geometryDocument.PageCount is <1 or >20000)throw new IOException(UiText.Get(UiStrings.UnsupportedPDFPageCount));
                geometry=new List<double>((int)geometryDocument.PageCount);
                for(uint i=0;i<geometryDocument.PageCount;i++)
                {
                    using var page=geometryDocument.GetPage(i);geometry.Add(page.Size.Height/Math.Max(1,page.Size.Width));
                    if(i%64==63)await Dispatcher.Yield(DispatcherPriority.Background);
                }
            }
            catch(OperationCanceledException){throw;}
            catch
            {
                geometry=await Task.Run(()=>
                {
                    using var source=UglyToad.PdfPig.PdfDocument.Open(hit.Path);
                    if(source.NumberOfPages is <1 or >20000)throw new IOException(UiText.Get(UiStrings.UnsupportedPDFPageCount));
                    var sizes=new List<double>();
                    for(int i=1;i<=source.NumberOfPages;i++){cancellation.Token.ThrowIfCancellationRequested();var page=source.GetPage(i);sizes.Add(page.Height/Math.Max(1,page.Width));}
                    return sizes;
                },cancellation.Token);
            }
            foreach(double aspect in geometry)pdfItems.Add(new(){Number=pdfItems.Count+1,Aspect=aspect});
        }
        else
        {
        var file=await StorageFile.GetFileFromPathAsync(hit.Path).AsTask(cancellation.Token);var loaded=await PdfDocument.LoadFromFileAsync(file).AsTask(cancellation.Token);
        if(cancellation.IsCancellationRequested)return;
        if(loaded.PageCount==0||loaded.PageCount>20000)throw new IOException(UiText.Get(UiStrings.DocumentHasPageCount));
        pdf=loaded;
        // Page placeholders have only geometry. Raster images are loaded near the viewport.
        for(uint i=0;i<pdf.PageCount;i++)
        {
            if(cancellation.IsCancellationRequested)return;
            using var page=pdf.GetPage(i);pdfItems.Add(new(){Number=(int)i+1,Aspect=page.Size.Height/Math.Max(1,page.Size.Width)});
            if(i%64==63)await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Background);
        }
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
        int target=hit.Media?.Page is int resultPage?resultPage-1:saved is not null&&saved.Stamp==pdfStamp?saved.Page:0;
        double fraction=hit.Media?.Page is not null||saved?.Stamp!=pdfStamp?0:saved?.Fraction??0;
        JumpPdf(target,fraction);
        Note.Text=UiText.Get(UiStrings.DocumentViewScrollRead);
        PdfMatchButton.IsEnabled=false;
        await RenderVisiblePdf();
        // Text matching can inspect hundreds of pages. Never block the first raster on it.
        double initialOffset=pdfViewer?.VerticalOffset??0;
        bool hasContent=!string.IsNullOrWhiteSpace(hit.Preview)&&!System.Text.RegularExpressions.Regex.IsMatch(query.Trim(),@"^\.[\p{L}\p{N}]{1,12}$");
        // Multimedia coverage labels identify the result, not a source passage.
        string fragment=hit.Media?.Channel=="pdf_visual"||hit.Preview.StartsWith("Texto PDF · página ",StringComparison.Ordinal)||hit.Preview.StartsWith("Texto OCR de página · página ",StringComparison.Ordinal)?"":hit.Preview;
        if(hasContent&&evidence is null){try{evidence=await Task.Run(()=>PdfEvidence.Locate(hit.Path,fragment,query,cancellation.Token,hit.Media?.Page),cancellation.Token);}catch(OperationCanceledException){return;}catch{evidence=null;}}
        if(cancellation.IsCancellationRequested)return;
        IReadOnlyList<PdfBookmark> bookmarks;
        try{bookmarks=await Task.Run(()=>PdfNavigation.Bookmarks(hit.Path,cancellation.Token),cancellation.Token);}
        catch(OperationCanceledException){return;}
        catch{bookmarks=Array.Empty<PdfBookmark>();}
        if(cancellation.IsCancellationRequested)return;
        PdfBookmarks.ItemsSource=bookmarks.Select(bookmark=>new PdfOutlineItem(bookmark)).ToArray();PdfNoBookmarks.Visibility=bookmarks.Count==0?Visibility.Visible:Visibility.Collapsed;
        PresentPdfMatch(hit,hasContent);
        RefreshPdfHighlights();
        // Opened from a result, the located passage wins over the saved reading position:
        // that position only restored the top of the page, often far above the match.
        // A scroll the user made while the evidence was being located is kept.
        if(evidence?.Boxes.Count>0&&Math.Abs((pdfViewer?.VerticalOffset??0)-initialOffset)<1)JumpToPdfEvidence();
    }
    void PresentPdfMatch(Hit hit,bool hasContent)
    {
        bool located=evidence?.Boxes.Count>0;
        PdfMatchButton.IsEnabled=located||pdfMatchedPage.HasValue;
        PdfMatchButton.Content=located?UiText.Get(UiStrings.GoMatch):pdfMatchedPage.HasValue?UiText.Get(UiStrings.GoPage):UiText.Get(UiStrings.GoMatch);
        PdfMatchButton.ToolTip=located?evidence!.Label:pdfMatchedPage.HasValue?UiText.Get(UiStrings.ReturnToResultPage):UiText.Get(UiStrings.MatchHasNotBeen);
        if(pdfMatchedPage is int page)
        {
            string kind=hit.Media?.Channel=="pdf_visual"?UiText.Get(UiStrings.VisualMatch):UiText.Get(UiStrings.TextMatch);
            Note.Text=located?UiText.Get(UiStrings.TitleAtPage,evidence!.Label,page):UiText.Get(UiStrings.PageNoLocatedPassage,kind,page);
        }
        else Note.Text=!hasContent?UiText.Get(UiStrings.DocumentViewScrollRead):evidence?.Label??UiText.Get(UiStrings.DocumentViewCouldNot);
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
        SettlePdfJump(target,fraction,++pdfJumpRevision).Observe("pdf-jump");
    }
    async Task SettlePdfJump(int target,double fraction,int revision)
    {
        // A virtualized panel revises its estimated extent after realizing a
        // distant page. Correct against that page's actual container after layout.
        for(int attempt=0;attempt<4;attempt++)
        {
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            if(revision!=pdfJumpRevision||cancellation.IsCancellationRequested||suspended||target>=pdfItems.Count||pdfViewer is null)return;
            PdfPages.ScrollIntoView(pdfItems[target]);PdfPages.UpdateLayout();
            if(PdfPages.ItemContainerGenerator.ContainerFromIndex(target) is not ListBoxItem container)continue;
            var bounds=container.TransformToAncestor(pdfViewer).TransformBounds(new Rect(container.RenderSize));
            double delta=bounds.Top+Math.Clamp(fraction,0,.99)*(pdfItems[target].Height+PdfNavigation.Gap);
            if(Math.Abs(delta)>.5)pdfViewer.ScrollToVerticalOffset(pdfViewer.VerticalOffset+delta);
            pageIndex=target;UpdatePdfPage();SchedulePdfRender();
        }
    }
    void UpdatePdfPage()
    {
        UpdatePdfOcrAction();
        changingPdf=true;if(!PdfPageInput.IsKeyboardFocusWithin)PdfPageInput.Text=(pageIndex+1).ToString();PdfPageLabel.Text=UiText.Get(UiStrings.PageCountOf,pdfItems.Count);changingPdf=false;
    }
    void SchedulePdfRender(){if(pdfItems.Count==0||cancellation.IsCancellationRequested||suspended)return;if(pdfZoomActive){pdfZoomIdleTimer.Stop();pdfZoomIdleTimer.Start();return;}pdfRenderQueue.Request();if(!pdfRenderTimer.IsEnabled)pdfRenderTimer.Start();}
    void Pdf_Scrolled(object sender,ScrollChangedEventArgs e)
    {
        if(pdfItems.Count==0||pdfItems.Count==0||(e.VerticalChange==0&&e.ViewportHeightChange==0&&e.ViewportWidthChange==0&&e.ExtentHeightChange==0))return;
        pdfViewer??=SmoothScroll.Find<ScrollViewer>(PdfPages);if(pdfViewer is null)return;
        pageIndex=PdfNavigation.PageAt(pageOffsets,pdfViewer.VerticalOffset+Math.Min(40,pdfViewer.ViewportHeight/4));UpdatePdfPage();SchedulePdfRender();
    }
    void Pdf_ThumbScrolled(object sender,ScrollChangedEventArgs e){if(e.VerticalChange!=0||e.ExtentHeightChange!=0)SchedulePdfRender();}
    async Task<BitmapSource> PdfBitmap(int index,uint width)
    {
        EnsurePdfCaches();
        bool isThumb=width<=160;
        if(isThumb&&thumbBitmapCache!.TryGet(index,out var cachedThumb))return cachedThumb;
        if(!isThumb&&pageBitmapCache!.TryGet((index,width),out var cachedPage))return cachedPage;

        BitmapSource decoded;
        if(nativePdfPreview is not null)
        {
            string work=Path.Combine(Path.GetTempPath(),"Scout-pdf-preview-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(work);
            try
            {
                if(File.GetLastWriteTimeUtc(pdfPath).Ticks!=pdfStamp)throw new IOException(UiText.Get(UiStrings.PDFChangedReopenPreview));
                var reader=nativePdfPreview;
                var rendering=reader.RenderPdfPage(pdfPath,index,work,pdfItems.Count,cancellation.Token,(int)width,preview:true,aspect:pdfItems[index].Aspect);pdfPhysicalRenders.Add(rendering);
                try{await rendering;}finally{pdfPhysicalRenders.Remove(rendering);}
                byte[] png=await File.ReadAllBytesAsync(Path.Combine(work,"image.png"),cancellation.Token);
                if(File.GetLastWriteTimeUtc(pdfPath).Ticks!=pdfStamp)throw new IOException(UiText.Get(UiStrings.PDFChangedDuringPreview));
                decoded=await Task.Run(()=>{using var input=new MemoryStream(png);var image=new BitmapImage();image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;image.StreamSource=input;image.EndInit();image.Freeze();return (BitmapSource)image;},cancellation.Token);
            }
            finally{try{File.Delete(Path.Combine(work,"image.png"));Directory.Delete(work);}catch(IOException){}catch(UnauthorizedAccessException){}}
        }
        else
        {
            // Windows' PDF codec must not share a Direct3D device lifetime with
            // WPF. Run the fallback in the existing supervised visual worker too.
            string isolated=Path.Combine(Path.GetTempPath(),"Scout-pdf-preview-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(isolated);
            try
            {
                var reader=new NativeMediaReader(new MediaOptions(),Environment.ProcessPath!,new MediaArtifact(),new MediaArtifact());
                if(File.GetLastWriteTimeUtc(pdfPath).Ticks!=pdfStamp)throw new IOException(UiText.Get(UiStrings.PdfChanged));
                var rendering=reader.RenderWindowsPdfPreview(pdfPath,index,isolated,(int)width,cancellation.Token);pdfPhysicalRenders.Add(rendering);
                try{await rendering;}finally{pdfPhysicalRenders.Remove(rendering);}
                byte[] png=await File.ReadAllBytesAsync(Path.Combine(isolated,"image.png"),cancellation.Token);
                if(File.GetLastWriteTimeUtc(pdfPath).Ticks!=pdfStamp)throw new IOException(UiText.Get(UiStrings.PdfChanged));
                decoded=await Task.Run(()=>{using var input=new MemoryStream(png);var image=new BitmapImage();image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;image.StreamSource=input;image.EndInit();image.Freeze();return (BitmapSource)image;},cancellation.Token);
            }
            finally
            {
                foreach(string name in new[]{"request.json","response.json","image.png"})try{File.Delete(Path.Combine(isolated,name));}catch(IOException){}catch(UnauthorizedAccessException){}
                try{Directory.Delete(isolated);}catch(IOException){}catch(UnauthorizedAccessException){}
            }
        }
        if(isThumb)thumbBitmapCache!.Put(index,decoded);
        else pageBitmapCache!.Put((index,width),decoded);
        return decoded;
    }
    async Task RenderVisiblePdf()
    {
        if(pdfItems.Count==0||suspended||cancellation.IsCancellationRequested||!pdfRenderQueue.TryBegin(out long revision))return;
        EnsurePdfCaches();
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
            activeFirstVisiblePage=first;activeLastVisiblePage=end;
            for(int i=current;i<=end&&Current();i++)await Render(i);
            if(first<current&&Current())await Render(first);
            async Task Render(int index)
            {
                if(!Current())return;
                var item=pdfItems[index];uint renderWidth=(uint)Math.Clamp(item.Width*VisualTreeHelper.GetDpi(this).DpiScaleX,240,4800);
                if(item.TextPage is null&&!pdfTextLoads.ContainsKey(item.Number))_ = LoadPdfSelectableText(item,generation);
                if((item.Image is not null&&item.RenderWidth==renderWidth)||item.Error is not null)return;
                if(pageBitmapCache!.TryGet((index,renderWidth),out var cached))
                {
                    item.Image=cached;item.RenderWidth=renderWidth;item.Error=null;
                    return;
                }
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
                    Note.Text=UiText.Get(UiStrings.CouldNotLoadPageNumber,item.Number,ex.Message);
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
                        if(thumbBitmapCache!.TryGet(i,out var cachedThumb)){pdfItems[i].Thumbnail=cachedThumb;continue;}
                        try{var thumbnail=await PdfBitmap(i,112);if(Current())pdfItems[i].Thumbnail=thumbnail;}
                        catch(OperationCanceledException){}
                        catch{ /* A failed thumbnail must not prevent full pages from loading. */ }
                    }
                }
            }
        }
        catch(Exception ex)
        {
            if(!cancellation.IsCancellationRequested){Note.Text=UiText.Get(UiStrings.CouldNotRefreshPDF)+ex.Message;PdfRetryButton.Visibility=Visibility.Visible;}
        }
        finally
        {
            // Scroll, thumbnail and size requests received during awaits must never be lost.
            if(pdfRenderQueue.Complete(revision)&&!suspended&&!cancellation.IsCancellationRequested&&pdfItems.Count>0&&!pdfRenderTimer.IsEnabled)pdfRenderTimer.Start();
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
        foreach(int page in pdfTextLoads.Where(p=>p.Value.IsFaulted||p.Value.IsCanceled).Select(p=>p.Key).ToArray())pdfTextLoads.Remove(page);
        pageBitmapCache?.Clear();thumbBitmapCache?.Clear();
        foreach(var item in pdfItems)item.Error=null;
        PdfRetryButton.Visibility=Visibility.Collapsed;Note.Text=UiText.Get(UiStrings.RetryingVisiblePages);SchedulePdfRender();
    }
    void Pdf_SizeChanged(object sender,SizeChangedEventArgs e){if(pdfItems.Count==0||suspended||Math.Abs(e.NewSize.Width-e.PreviousSize.Width)<1)return;pdfSizeTimer.Stop();pdfSizeTimer.Start();}
    void Pdf_PageKey(object sender,KeyEventArgs e)
    {
        if(e.Key!=Key.Enter)return;e.Handled=true;
        if(int.TryParse(PdfPageInput.Text,out int number)&&number>=1&&number<=pdfItems.Count){JumpPdf(number-1);PdfPages.Focus();}
        else{Note.Text=UiText.Get(UiStrings.EnterPageBetween,pdfItems.Count);PdfPageInput.SelectAll();}
    }
    void ApplySidebar(){PdfSidebarButton.SetResourceReference(ContentProperty,"Ui."+(sidebar?UiStrings.HideSidebar:UiStrings.ShowSidebar).Key);PdfSidebar.Visibility=sidebar?Visibility.Visible:Visibility.Collapsed;PdfSidebarColumn.Width=new GridLength(sidebar?Math.Clamp(PdfPanel.ActualWidth*.32,180,280):0);}
    void Pdf_Sidebar(object sender,RoutedEventArgs e){sidebar=!sidebar;ApplySidebar();pdfSizeTimer.Stop();pdfSizeTimer.Start();SchedulePdfRender();}
    void Pdf_ThumbnailSelected(object sender,SelectionChangedEventArgs e){if(!changingPdf&&PdfThumbnails.SelectedItem is PdfPageItem item)JumpPdf(item.Number-1);}
    void Pdf_BookmarkSelected(object sender,SelectionChangedEventArgs e){if(PdfBookmarks.SelectedItem is PdfOutlineItem bookmark)JumpPdf(bookmark.Page-1);}
    void Pdf_ZoomIn(object sender,RoutedEventArgs e)=>SetPdfZoom(zoom+.25);
    void Pdf_ZoomOut(object sender,RoutedEventArgs e)=>SetPdfZoom(zoom-.25);
    void Pdf_Fit(object sender,RoutedEventArgs e)=>SetPdfZoom(1);
    void JumpToPdfEvidence()
    {
        if(evidence is null||evidence.Boxes.Count==0||evidence.Height<=0)return;
        int page=evidence.Page-1;if(page<0||page>=pdfItems.Count)return;
        double top=evidence.Boxes.Min(b=>b.Y)/evidence.Height;
        // Keep context above the first box, using current page scale and viewport.
        double context=(pdfViewer?.ViewportHeight??0)*.25/Math.Max(1,pdfItems[page].Height);
        JumpPdf(page,Math.Clamp(top-context,0,.99));
    }
    void Pdf_Match(object sender,RoutedEventArgs e)
    {
        if(evidence?.Boxes.Count>0)JumpToPdfEvidence();
        else if(pdfMatchedPage is int matched)JumpPdf(matched-1);
    }
    void DisposePdf()
    {
        ClearPdfSelection();
        if(pdfItems.Count>0&&preferences is not null&&pdfItems.Count>0)
        {
            try{double fraction=PdfFraction(pageIndex);preferences.PdfPositions.Remove(pdfPath);preferences.PdfPositions[pdfPath]=new(pdfStamp,pageIndex,Math.Clamp(fraction,0,.99),zoom,sidebar);while(preferences.PdfPositions.Count>100)preferences.PdfPositions.Remove(preferences.PdfPositions.Keys.First());preferences.Save();}
            catch(Exception error){FailureLog.RecordTolerated(error,"pdf-position-save");}
        }
        evidence=null;pdfMatchedPage=null;pdfJumpRevision++;pdfRenderTimer.Stop();pdfSizeTimer.Stop();pdfSmooth?.Dispose();pdfSmooth=null;pdfGeneration++;pdf=null;nativePdfPreview=null;
        pageBitmapCache?.Clear();thumbBitmapCache?.Clear();
        foreach(var page in pdfItems){page.Image=null;page.Thumbnail=null;}PdfPages.ItemsSource=null;PdfThumbnails.ItemsSource=null;PdfBookmarks.ItemsSource=null;pdfItems.Clear();pageOffsets=[];
    }
}
