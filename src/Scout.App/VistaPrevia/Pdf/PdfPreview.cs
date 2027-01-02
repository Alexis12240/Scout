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
    public BitmapSource? Image {get=>image;set{if(ReferenceEquals(image,value))return;image=value;Changed(nameof(Image));Changed(nameof(Waiting));Changed(nameof(Failed));}}
    public BitmapSource? Thumbnail {get=>thumbnail;set{if(ReferenceEquals(thumbnail,value))return;thumbnail=value;Changed(nameof(Thumbnail));}}
    public string? Error {get=>error;set{if(error==value)return;error=value;Changed(nameof(Error));Changed(nameof(Waiting));Changed(nameof(Failed));}}
    // A page that is still coming is only its white paper, at its size.
    bool waiting;
    /// <summary>It is taking long enough to be noticed. Without a sign, its paper would be taken for an empty page.</summary>
    public bool Waiting {get=>waiting&&image is null&&error is null;set{if(waiting==value)return;waiting=value;Changed(nameof(Waiting));}}
    public bool Failed=>Image is null&&Error is not null;
    public string LoadingLabel=>UiText.Get(UiStrings.PageCouldNotLoad,Number);
    public IReadOnlyList<PdfHighlight> Highlights {get;set;}=Array.Empty<PdfHighlight>();
    int turn,found;bool current;
    /// <summary>Quarter turns to the right. Width and Height stay as if the page were not turned.</summary>
    public int Turn {get=>turn;set{turn=value&3;Changed(nameof(Angle));}}
    public double Angle=>turn*90;
    public double ShownHeight=>turn%2==0?Height:Width;
    public double ShownWidth=>turn%2==0?Width:Height;
    /// <summary>How many matches the page has.</summary>
    public int Found {get=>found;set{if(found==value)return;found=value;Changed(nameof(Found));Changed(nameof(HasFound));}}
    public bool HasFound=>found>0;
    public bool IsCurrent {get=>current;set{if(current==value)return;current=value;Changed(nameof(IsCurrent));}}
    PdfSelectablePage? textPage;
    public PdfSelectablePage? TextPage{get=>textPage;set{textPage=value;Changed(nameof(TextPage));}}
    public int SelectionStart{get;set;}=-1;
    public int SelectionEnd{get;set;}=-1;
    public event PropertyChangedEventHandler? PropertyChanged;
    public void Changed(string property)=>PropertyChanged?.Invoke(this,new(property));
}
public partial class PreviewView
{
    /// <summary>The reader of PDFs that comes with Scout, once it is known to be whole; nothing when it is missing.</summary>
    Task<NativeMediaReader?> pdfReader=Task.FromResult<NativeMediaReader?>(null);
    /// <summary>Told once, when the first page of the document is drawn: until then lasts the wait that is felt.</summary>
    Action? pdfFirstSeen;
    PdfEvidencePage? evidence;
    int? pdfMatchedPage;
    readonly List<PdfPageItem> pdfItems=[];
    readonly DispatcherTimer pdfRenderTimer=new(){Interval=TimeSpan.FromMilliseconds(100)};
    readonly DispatcherTimer pdfSizeTimer=new(){Interval=TimeSpan.FromMilliseconds(160)};
    ScrollViewer? pdfViewer;
    string pdfPath="";long pdfStamp;int pageIndex,pdfGeneration;bool sidebar,changingPdf;
    double zoom=1;double[] pageOffsets=[];
    bool pdfTimersReady;
    /// <summary>It has just been made big or gone back to the side: its pages take the new size at once.</summary>
    bool pdfTakesSize;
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
    /// <summary>When the file last changed, asked off the window: a folder of a network can take long to answer.</summary>
    static Task<long> PdfStampOf(string path)=>Task.Run(()=>File.GetLastWriteTimeUtc(path).Ticks);
    async Task LoadPdf(Hit hit,IndexStore store,string query)
    {
        InitializePdfSelection();
        EnsurePdfCaches();
        ShowSurface(PreviewSurface.Pdf);Note.Text=UiText.Get(UiStrings.LoadingLocalPDF);
        OpenFind(query,(typed,token)=>FindInPdfAsync(hit,query,typed,token));
        var token=cancellation.Token;long asked=System.Diagnostics.Stopwatch.GetTimestamp();
        // Nothing of this needs the rest, and each one reads the disk: together they take what the slowest takes.
        var reader=pdfReader=Task.Run(()=>OpenPdfReader(token),token);reader.Observe("pdf-reader");
        var sizes=ReadPdfGeometryAsync(hit.Path,token);sizes.Observe("pdf-sizes");
        var place=hit.Media?.Page is int known?Task.FromResult<int?>(known):MediaChannels.IsPdfCoveragePreview(hit.Preview,hit.Media?.Channel)?Task.FromResult<int?>(null):Task.Run(()=>store.IndexedPageOf(hit.Path,hit.Preview,query,token),token);place.Observe("pdf-place");
        long stamp=await PdfStampOf(hit.Path);token.ThrowIfCancellationRequested();
        pdfPath=hit.Path;pdfStamp=stamp;
        pdfMatchedPage=await place;double placed=Elapsed();
        token.ThrowIfCancellationRequested();
        if(hit.Media is {Page:int ocrPage,Region:MediaRegion region})evidence=new(ocrPage,region.BitmapWidth,region.BitmapHeight,[new(region.X,region.Y,region.Width,region.Height)],UiText.Get(UiStrings.OCRPage)+ocrPage);
        // Never load Windows.Data.Pdf in the WPF UI process: use CPU-only PDFium,
        // pure managed PdfPig, or the out-of-proc visual worker as last fallback.
        List<double> geometry=await sizes;token.ThrowIfCancellationRequested();double sized=Elapsed();
        double Elapsed()=>System.Diagnostics.Stopwatch.GetElapsedTime(asked).TotalMilliseconds;
        foreach(double aspect in geometry)pdfItems.Add(new(){Number=pdfItems.Count+1,Aspect=aspect});
        PdfPages.ItemsSource=pdfItems;PdfThumbnails.ItemsSource=pdfItems;
        ShowFact(Counted(pdfItems.Count,UiStrings.PreviewOnePage,UiStrings.PreviewPages));
        if(!pdfTimersReady)
        {
            pdfTimersReady=true;pdfRenderTimer.Tick+=async(_,_)=>{pdfRenderTimer.Stop();await RenderVisiblePdf();};
            pdfSizeTimer.Tick+=(_,_)=>{pdfSizeTimer.Stop();LayoutPdf(true);};
        }
        PdfViewPosition? saved=null;preferences?.PdfPositions.TryGetValue(hit.Path,out saved);
        if(saved is not null&&saved.Stamp==pdfStamp){zoom=PdfZoomMath.Clamp(saved.Zoom);sidebar=saved.Sidebar;}
        ApplySidebar();LayoutPdf(false);Glass.Motion.Paper(PdfPages);PdfPages.UpdateLayout();pdfViewer=SmoothScroll.Find<ScrollViewer>(PdfPages);
        if(pdfViewer is not null)pdfSmooth=new SmoothScroll(pdfViewer){Enabled=preferences?.SmoothScrolling??true};
        int target=pdfMatchedPage is int resultPage?resultPage-1:saved is not null&&saved.Stamp==pdfStamp?saved.Page:0;
        double fraction=pdfMatchedPage is not null||saved?.Stamp!=pdfStamp?0:saved?.Fraction??0;
        JumpPdf(target,fraction);
        Note.Text=UiText.Get(UiStrings.DocumentViewScrollRead);
        bool bundled=await reader is not null;double opened=Elapsed();
        pdfFirstSeen=()=>PerformanceLog.Add("pdf-page",bundled?"reader":"worker",Elapsed(),null,("place",placed),("sizes",sized),("reader",opened),("pages",pdfItems.Count));
        await RenderVisiblePdf();
        // Text matching can inspect hundreds of pages. Never block the first raster on it.
        double initialOffset=pdfViewer?.VerticalOffset??0;int movesBefore=moves;
        bool hasContent=!string.IsNullOrWhiteSpace(hit.Preview)&&!System.Text.RegularExpressions.Regex.IsMatch(query.Trim(),@"^\.[\p{L}\p{N}]{1,12}$");
        // Multimedia coverage labels identify the result, not a source passage.
        string fragment=MediaChannels.IsPdfCoveragePreview(hit.Preview,hit.Media?.Channel)?"":hit.Preview;
        if(hasContent&&evidence is null){try{evidence=await Task.Run(()=>LocatePdfPassage(hit.Path,fragment,query,pdfMatchedPage,hit.Media?.Page is null,cancellation.Token),cancellation.Token);}catch(OperationCanceledException){return;}catch{evidence=null;}}
        if(cancellation.IsCancellationRequested)return;
        IReadOnlyList<PdfBookmark> bookmarks;
        try{bookmarks=await Task.Run(()=>PdfNavigation.Bookmarks(hit.Path,cancellation.Token),cancellation.Token);}
        catch(OperationCanceledException){return;}
        catch{bookmarks=Array.Empty<PdfBookmark>();}
        if(cancellation.IsCancellationRequested)return;
        PdfBookmarks.ItemsSource=bookmarks.Select(bookmark=>new PdfOutlineItem(bookmark)).ToArray();PdfNoBookmarks.Visibility=bookmarks.Count==0?Visibility.Visible:Visibility.Collapsed;
        PresentPdfMatch(hit,hasContent);
        // Opened from a result, the located passage wins over the saved reading position:
        // that position only restored the top of the page, often far above the match.
        // A scroll the user made while the evidence was being located is kept.
        pdfGoesToWords=evidence?.Boxes.Count is null or 0&&pdfMatchedPage is null&&(hasContent||saved?.Stamp!=pdfStamp);
        // What moves only because the pages are laid out, or have another size, is not a scroll of the user.
        pdfKeepsPlace=moves!=movesBefore&&Math.Abs((pdfViewer?.VerticalOffset??0)-initialOffset)>=1;
        // Another word may have been written while the document was opening.
        SearchDocument(find.Term);
    }
    async Task<NativeMediaReader?> OpenPdfReader(System.Threading.CancellationToken token)
    {
        if(preferences is null)return null;
        var tools=NativeMediaTools.Load(NativeSemanticEngineAdapter.ResolveRuntimePaths(new SemanticEngineOptions(preferences.SemanticBackend,preferences.SemanticDevice,preferences.SemanticNativeDevice,preferences.SemanticNativeRuntimePath,preferences.SemanticNativeModelPath,preferences.SemanticMode),AppContext.BaseDirectory).ModelPath);
        if(tools?.Pdf is null)return null;
        var reader=new NativeMediaReader(new MediaOptions(),Environment.ProcessPath!,tools.Ffmpeg,tools.Ffprobe,tools.Pdf);
        await reader.VerifyPdfTools(token).ConfigureAwait(false);return reader;
    }
    /// <summary>The page that the index says is read first, and alone. Only when the passage is not in it are the others read.</summary>
    static PdfEvidencePage LocatePdfPassage(string path,string fragment,string query,int? page,bool guessed,System.Threading.CancellationToken token)
    {
        var there=PdfEvidence.Locate(path,fragment,query,token,page);
        if(page is null||!guessed||there.Boxes.Count>0)return there;
        // A page without letters is a picture: the words were read in it, and they are not going to be in another.
        if(!PdfEvidence.HasText(path,page.Value))return there;
        return PdfEvidence.Locate(path,fragment,query,token) is {Boxes.Count:>0} other?other:there;
    }
    static async Task<List<double>> ReadPdfGeometryAsync(string path,System.Threading.CancellationToken token)
    {
        List<double> parsed=await Task.Run(()=>
        {
            token.ThrowIfCancellationRequested();
            if(PdfiumNative.TryGetPageAspects(path,out var pdfiumAspects))return pdfiumAspects;
            try
            {
                using var source=UglyToad.PdfPig.PdfDocument.Open(SharedFile.ReadAllBytes(path));
                if(source.NumberOfPages is <1 or >20000)throw new IOException(UiText.Get(UiStrings.UnsupportedPDFPageCount));
                var sizes=new List<double>(source.NumberOfPages);
                for(int i=1;i<=source.NumberOfPages;i++){token.ThrowIfCancellationRequested();var page=source.GetPage(i);sizes.Add(page.Height/Math.Max(1,page.Width));}
                return sizes;
            }
            catch(OperationCanceledException){throw;}
            catch{return [];}
        },token);
        if(parsed.Count>0)return parsed;
        var reader=new NativeMediaReader(new MediaOptions(),Environment.ProcessPath!,new MediaArtifact(),new MediaArtifact());
        return await reader.ReadWindowsPdfGeometryAsync(path,token);
    }
    void PresentPdfMatch(Hit hit,bool hasContent)
    {
        bool located=evidence?.Boxes.Count>0;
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
        bool found=preserve&&Keeps&&CurrentPdfMatchIndex>=0;
        int anchor=pageIndex;double fraction=0;
        if(preserve)fraction=PdfFraction(anchor);
        pdfGeneration++;
        double width=Math.Clamp((PdfPages.ActualWidth>100?PdfPages.ActualWidth-28:580)*(beside?1:zoom),180,4800);
        foreach(var page in pdfItems)
        {
            // Turned on its side, what fills the width of the reader is the height of the page.
            page.Turn=pdfTurn;page.Width=pdfTurn%2==0?width:width/Math.Max(.05,page.Aspect);page.Height=page.Width*page.Aspect;page.Error=null;
        }
        RefreshPdfHighlights();
        pageOffsets=PdfNavigation.Offsets(pdfItems.Select(p=>p.ShownHeight));PdfZoomButton.Content=$"{zoom*100:F0}%";
        if(found)JumpToPdfMatch(CurrentPdfMatchIndex);
        else if(preserve)JumpPdf(anchor,fraction);
        SchedulePdfRender();
    }
    double PdfFraction(int index)
    {
        if(pdfViewer is null||index<0||index>=pdfItems.Count)return 0;
        if(PdfPages.ItemContainerGenerator.ContainerFromIndex(index) is ListBoxItem container)
        {
            var bounds=container.TransformToAncestor(pdfViewer).TransformBounds(new Rect(container.RenderSize));
            return Math.Clamp(-bounds.Top/Math.Max(1,pdfItems[index].ShownHeight+PdfNavigation.Gap),0,.99);
        }
        return pageOffsets.Length>index?Math.Clamp((pdfViewer.VerticalOffset-pageOffsets[index])/Math.Max(1,pdfItems[index].ShownHeight+PdfNavigation.Gap),0,.99):0;
    }
    void JumpPdf(int index,double fraction=0)
    {
        if(pdfItems.Count==0)return;
        int target=Math.Clamp(index,0,pdfItems.Count-1);pdfSmooth?.Stop();keep=null;
        PdfPages.ScrollIntoView(pdfItems[target]);PdfPages.UpdateLayout();pdfViewer??=SmoothScroll.Find<ScrollViewer>(PdfPages);
        double offset=pageOffsets[target];
        if(pdfViewer is not null&&PdfPages.ItemContainerGenerator.ContainerFromIndex(target) is ListBoxItem container)
        {
            var bounds=container.TransformToAncestor(pdfViewer).TransformBounds(new Rect(container.RenderSize));
            offset=pdfViewer.VerticalOffset+bounds.Top;
        }
        pdfViewer?.ScrollToVerticalOffset(offset+Math.Clamp(fraction,0,.99)*(pdfItems[target].ShownHeight+PdfNavigation.Gap));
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
            double delta=bounds.Top+Math.Clamp(fraction,0,.99)*(pdfItems[target].ShownHeight+PdfNavigation.Gap);
            if(Math.Abs(delta)>.5)pdfViewer.ScrollToVerticalOffset(pdfViewer.VerticalOffset+delta);
            pageIndex=target;UpdatePdfPage();SchedulePdfRender();
        }
    }
    void UpdatePdfPage()
    {
        UpdatePdfOcrAction();MarkCurrentPdfPage();
        changingPdf=true;if(!PdfPageInput.IsKeyboardFocusWithin)PdfPageInput.Text=(pageIndex+1).ToString();PdfPageLabel.Text=UiText.Get(UiStrings.PageCountOf,pdfItems.Count);changingPdf=false;PaintPlace();
    }
    void SchedulePdfRender(){if(pdfItems.Count==0||cancellation.IsCancellationRequested||suspended)return;if(pdfZoomActive){pdfZoomIdleTimer.Stop();pdfZoomIdleTimer.Start();return;}pdfRenderQueue.Request();if(!pdfRenderTimer.IsEnabled)pdfRenderTimer.Start();}
    void Pdf_Scrolled(object sender,ScrollChangedEventArgs e)
    {
        if(pdfItems.Count==0||pdfItems.Count==0||(e.VerticalChange==0&&e.ViewportHeightChange==0&&e.ViewportWidthChange==0&&e.ExtentHeightChange==0))return;
        pdfViewer??=SmoothScroll.Find<ScrollViewer>(PdfPages);if(pdfViewer is null)return;
        pageIndex=PdfNavigation.PageAt(pageOffsets,pdfViewer.VerticalOffset+Math.Min(40,pdfViewer.ViewportHeight/4));UpdatePdfPage();SchedulePdfRender();PlacePdfCopy();
    }
    void Pdf_ThumbScrolled(object sender,ScrollChangedEventArgs e){if(e.VerticalChange!=0||e.ExtentHeightChange!=0)SchedulePdfRender();}
    async Task<BitmapSource> PdfBitmap(int index,uint width)
    {
        EnsurePdfCaches();
        bool isThumb=width<=160;
        if(isThumb&&thumbBitmapCache!.TryGet(index,out var cachedThumb))return cachedThumb;
        if(!isThumb&&pageBitmapCache!.TryGet((index,width),out var cachedPage))return cachedPage;

        BitmapSource decoded;var token=cancellation.Token;string path=pdfPath;double aspect=pdfItems[index].Aspect;
        var bundledReader=await pdfReader;token.ThrowIfCancellationRequested();
        var rendering=DrawAsync(bundledReader);pdfPhysicalRenders.Add(rendering);
        try{decoded=await rendering;}finally{pdfPhysicalRenders.Remove(rendering);}
        // Another document may be there by now, with pages of the same number.
        token.ThrowIfCancellationRequested();
        if(isThumb)thumbBitmapCache!.Put(index,decoded);
        else pageBitmapCache!.Put((index,width),decoded);
        return decoded;

        async Task<BitmapSource> DrawAsync(NativeMediaReader? bundled)
        {
            if(await PdfStampOf(path)!=pdfStamp)throw new IOException(UiText.Get(UiStrings.PDFChangedReopenPreview));
            BitmapSource page;
            if(bundled is null)
            {
                // Windows' PDF codec must not share a Direct3D device lifetime with
                // WPF. Run the fallback in the supervised visual worker too.
                var reader=new NativeMediaReader(new MediaOptions(),Environment.ProcessPath!,new MediaArtifact(),new MediaArtifact());
                var(reply,data)=await reader.DrawWindowsPdfPage(path,index,(int)width,token);
                page=await Task.Run(()=>PdfRaster.FromWorker(reply,data),token);
            }
            else
            {
                string work=Path.Combine(Path.GetTempPath(),"Scout-pdf-preview-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(work);
                try
                {
                    string drawn=await bundled.DrawPdfPage(path,index,work,(int)width,aspect,token);
                    page=await Task.Run(()=>PdfRaster.ReadPpm(drawn,bundled.MaxPixels),token);
                }
                finally{try{Directory.Delete(work,true);}catch(IOException){}catch(UnauthorizedAccessException){}}
            }
            if(await PdfStampOf(path)!=pdfStamp)throw new IOException(UiText.Get(UiStrings.PDFChangedDuringPreview));
            return page;
        }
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
                    item.Image=cached;item.RenderWidth=renderWidth;item.Error=null;ShowPdfMatches(item);
                    return;
                }
                var asked=PdfBitmap(index,renderWidth);
                NoticeWait(item,asked).Observe("pdf-wait");
                try
                {
                    var bitmap=await asked;
                    if(cancellation.IsCancellationRequested||generation!=pdfGeneration)return;
                    item.Image=bitmap;item.RenderWidth=renderWidth;item.Error=null;ShowPdfMatches(item);
                    pdfFirstSeen?.Invoke();pdfFirstSeen=null;
                }
                catch(OperationCanceledException){}
                catch(Exception ex)
                {
                    if(cancellation.IsCancellationRequested||generation!=pdfGeneration)return;
                    item.Error=ex.Message;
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
                        try{var thumbnail=await PdfBitmap(i,160);if(Current())pdfItems[i].Thumbnail=thumbnail;}
                        catch(OperationCanceledException){}
                        catch{ /* A failed thumbnail must not prevent full pages from loading. */ }
                    }
                }
            }
        }
        catch(Exception ex)
        {
            if(!cancellation.IsCancellationRequested){Note.Text=UiText.Get(UiStrings.CouldNotRefreshPDF)+ex.Message;}
        }
        finally
        {
            // Scroll, thumbnail and size requests received during awaits must never be lost.
            if(pdfRenderQueue.Complete(revision)&&!suspended&&!cancellation.IsCancellationRequested&&pdfItems.Count>0&&!pdfRenderTimer.IsEnabled)pdfRenderTimer.Start();
        }
    }
    static async Task NoticeWait(PdfPageItem page,Task drawing)
    {
        if(page.Image is not null||await Task.WhenAny(drawing,Task.Delay(150))==drawing)return;
        page.Waiting=true;
        // Its failure belongs to who asked for the page.
        try{await drawing;}catch(Exception){}
        page.Waiting=false;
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
        Note.Text=UiText.Get(UiStrings.RetryingVisiblePages);SchedulePdfRender();
    }
    void Pdf_SizeChanged(object sender,SizeChangedEventArgs e){if(pdfItems.Count==0||suspended||!Matters(e)||Math.Abs(e.NewSize.Width-e.PreviousSize.Width)<1&&!Keeps)return;pdfSizeTimer.Stop();if(!pdfTakesSize){pdfSizeTimer.Start();return;}pdfTakesSize=false;Dispatcher.BeginInvoke(DispatcherPriority.Loaded,()=>LayoutPdf(true));}
    void Pdf_PageKey(object sender,KeyEventArgs e)
    {
        if(e.Key!=Key.Enter)return;e.Handled=true;moves++;
        if(int.TryParse(PdfPageInput.Text,out int number)&&number>=1&&number<=pdfItems.Count){JumpPdf(number-1);PdfPages.Focus();}
        else{Note.Text=UiText.Get(UiStrings.EnterPageBetween,pdfItems.Count);PdfPageInput.SelectAll();}
    }
    void ApplySidebar(){if(sidebar)PdfSidebarButton.SetResourceReference(BackgroundProperty,"SelectionBrush");else PdfSidebarButton.ClearValue(BackgroundProperty);PdfSidebarButton.SetResourceReference(System.Windows.Automation.AutomationProperties.NameProperty,"Ui."+(sidebar?UiStrings.HideSidebar:UiStrings.ShowSidebar).Key);PdfSidebar.Visibility=sidebar&&!beside?Visibility.Visible:Visibility.Collapsed;PdfSidebarColumn.Width=new GridLength(sidebar&&!beside?Math.Clamp(PdfPanel.ActualWidth*.26,176,240):0);}
    void Pdf_Sidebar(object sender,RoutedEventArgs e){sidebar=!sidebar;ApplySidebar();pdfSizeTimer.Stop();pdfSizeTimer.Start();SchedulePdfRender();}
    void Pdf_ThumbnailSelected(object sender,SelectionChangedEventArgs e){if(!changingPdf&&PdfThumbnails.SelectedItem is PdfPageItem item)JumpPdf(item.Number-1);}
    void Pdf_BookmarkSelected(object sender,SelectionChangedEventArgs e){if(PdfBookmarks.SelectedItem is PdfOutlineItem bookmark)JumpPdf(bookmark.Page-1);}
    void Pdf_ZoomIn(object sender,RoutedEventArgs e)=>SetPdfZoom(zoom+.25);
    void Pdf_ZoomOut(object sender,RoutedEventArgs e)=>SetPdfZoom(zoom-.25);
    /// <summary>Back to where the result was, after reading somewhere else.</summary>
    void Pdf_Match(object sender,RoutedEventArgs e)
    {
        if(pdfResult is {} result&&pdfMatches.Contains(result))JumpToPdfMatch(pdfMatches.IndexOf(result));
        else if(pdfMatchedPage is int matched)JumpPdf(matched-1);
    }
    void DisposePdf()
    {
        ClearPdfSelection();
        if(pdfItems.Count>0&&preferences is not null&&!glance)
        {
            try{double fraction=PdfFraction(pageIndex);preferences.PdfPositions.Remove(pdfPath);preferences.PdfPositions[pdfPath]=new(pdfStamp,pageIndex,Math.Clamp(fraction,0,.99),zoom,sidebar,pdfItems.Count,DateTime.UtcNow);while(preferences.PdfPositions.Count>100)preferences.PdfPositions.Remove(preferences.PdfPositions.Keys.First());preferences.Save();}
            catch(Exception error){FailureLog.RecordTolerated(error,"pdf-position-save");}
        }
        ForgetPdfMatches();evidence=null;pdfMatchedPage=null;pdfJumpRevision++;pdfRenderTimer.Stop();pdfSizeTimer.Stop();pdfSmooth?.Dispose();pdfSmooth=null;pdfGeneration++;pdfReader=Task.FromResult<NativeMediaReader?>(null);pdfFirstSeen=null;
        pageBitmapCache?.Clear();thumbBitmapCache?.Clear();
        foreach(var page in pdfItems){page.Image=null;page.Thumbnail=null;}PdfPages.ItemsSource=null;PdfThumbnails.ItemsSource=null;PdfBookmarks.ItemsSource=null;pdfItems.Clear();pageOffsets=[];
    }
}
