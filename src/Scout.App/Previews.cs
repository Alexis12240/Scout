using System;
using System.Linq;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Scout.Core;
namespace Scout;
public partial class MainWindow
{
    PreviewView? preview;
    string? previewPath;
    bool previewOpen;
    string? previewSignature;
    CancellationTokenSource? previewCardCancellation;
    string? thumbnailPath;long thumbnailStamp;BitmapSource? thumbnailCache;
    readonly DispatcherTimer previewSelectionTimer=new(){Interval=TimeSpan.FromMilliseconds(100)};
    bool previewTimerReady;
    string? selectionCardSignature;
    string SelectionCardSignature(ResultItem item)
    {
        var signature=PreviewSignature(item);
        try{var file=new FileInfo(item.Hit.Path);return signature+"\n"+file.LastWriteTimeUtc.Ticks+"/"+file.Length;}catch{return signature;}
    }
    string PreviewSignature(ResultItem item)=>item.Hit.Path+"\n"+QueryBox.Text+"\n"+item.Hit.Preview;
    async Task ShowPreview()
    {
        if(previewOpen){ClosePreview();return;}
        if(Results.SelectedItem is not ResultItem item||item.Hit.Kind is not (HitKinds.File or HitKinds.App or HitKinds.Folder)){Notify(UiText.Get(UiStrings.SelectApplicationFileView));return;}
        if(item.Hit.Kind!=HitKinds.File){ShowResultDetails(item);return;}
        if(!await EnsureIndexReady()||!await Task.Run(()=>store.CanAccessPath(item.Hit.Path)))
        {Notify(UiText.Get(UiStrings.FileNoLongerAvailable));return;}
        string requested=PreviewSignature(item);
        if((!LocalHtmlDocument.Supports(item.Hit.Path)&&!await EnsureIndexReady())||!IsVisible||Results.SelectedItem is not ResultItem current||PreviewSignature(current)!=requested)return;
        previewCardCancellation?.Cancel();previewOpen=true;OpenPreviewPanel();
        var signature=PreviewSignature(item);
        if(preview is not null&&previewSignature==signature)
        {PreviewHost.Children.Clear();PreviewHost.Children.Add(preview);preview.ResumePlayback();preview.Focus();return;}
        preview?.Dispose();preview=new PreviewView(settings);previewPath=item.Hit.Path;previewSignature=signature;
        var view=preview;view.CloseRequested+=ClosePreview;view.MaximizeRequested+=()=>WindowState=WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized;
        PreviewHost.Children.Clear();PreviewHost.Children.Add(view);view.Focus();await view.Load(item.Hit,store,Scout.Core.SearchQuery.Parse(QueryBox.Text).Text);
    }
    void RefreshSelectionPreview()
    {
        if(previewOpen||webVisible||internalPageOpen)return;
        if(Results.SelectedItem is not ResultItem { Hit.Kind: HitKinds.File }){preview?.Dispose();preview=null;previewPath=previewSignature=null;HidePreviewCard();return;}
        if(Results.SelectedItem is ResultItem selected&&PreviewHost.Visibility==Visibility.Visible&&selectionCardSignature==SelectionCardSignature(selected))return;
        if(!previewTimerReady)
        {
            previewTimerReady=true;
            previewSelectionTimer.Tick+=async(_,_)=>{previewSelectionTimer.Stop();if(!previewOpen&&!webVisible&&!internalPageOpen&&!exiting)await ShowSelectionCard();};
        }
        previewSelectionTimer.Stop();previewSelectionTimer.Start();
    }
    void OpenPreviewPanel()
    {
        PreviewColumn.Width=new GridLength(0);Grid.SetColumn(PreviewHost,0);Grid.SetColumnSpan(PreviewHost,2);PreviewHost.Visibility=Visibility.Visible;
        showSuggestions=true;UpdateLauncherLayout();LauncherPanel.Visibility=Visibility.Collapsed;ScoutMotion.Reveal(PreviewHost);
    }
    internal void PausePreviewUpdates(){previewSelectionTimer.Stop();previewCardCancellation?.Cancel();preview?.PausePlayback();}
    internal void HidePreviewCard()
    {
        previewSelectionTimer.Stop();previewCardCancellation?.Cancel();selectionCardSignature=null;PreviewHost.Visibility=Visibility.Collapsed;PreviewColumn.Width=new GridLength(0);
    }
    async Task ShowSelectionCard()
    {
        previewCardCancellation?.Cancel();previewCardCancellation?.Dispose();var tokenSource=previewCardCancellation=new CancellationTokenSource();var token=tokenSource.Token;
        if(Results.SelectedItem is not ResultItem item||item.Hit.Kind!=HitKinds.File||compact||webVisible||internalPageOpen){HidePreviewCard();return;}
        bool allowed;
        try{allowed=await EnsureIndexReady()&&await Task.Run(()=>store.CanAccessPath(item.Hit.Path),token);}
        catch(OperationCanceledException){return;}
        catch{allowed=false;}
        if(token.IsCancellationRequested||!ReferenceEquals(Results.SelectedItem,item))return;
        if(!allowed){HidePreviewCard();return;}
        Scout.Core.IndexedContentEvidence? evidence=null;
        try{evidence=await Task.Run(()=>store.ContentEvidenceFor(item.Hit.Path,item.Hit.Preview),token);}
        catch(OperationCanceledException){return;}
        catch{ /* Missing metadata must not hide an otherwise eligible file. */ }
        if(token.IsCancellationRequested||!ReferenceEquals(Results.SelectedItem,item))return;
        if(previewSignature!=PreviewSignature(item)){preview?.Dispose();preview=null;previewPath=null;previewSignature=null;}
        previewCardBuilds++;selectionCardSignature=SelectionCardSignature(item);
        Grid.SetColumn(PreviewHost,1);Grid.SetColumnSpan(PreviewHost,1);PreviewColumn.Width=new GridLength(.82,GridUnitType.Star);PreviewHost.Children.Clear();PreviewHost.Visibility=Visibility.Visible;
        var panel=new StackPanel{Margin=new Thickness(16,18,12,12)};
        var image=new Image{Height=item.Hit.Kind==HitKinds.File?138:72,Stretch=Stretch.Uniform,Margin=new Thickness(0,0,0,14),HorizontalAlignment=HorizontalAlignment.Stretch};
        image.SetBinding(Image.SourceProperty,new Binding(nameof(ResultItem.Icon)){Source=item});panel.Children.Add(image);
        if(Path.GetExtension(item.Hit.Path).Equals(".pdf",StringComparison.OrdinalIgnoreCase))panel.Children.Add(new TextBlock{Text=UiText.Get(UiStrings.ThumbnailFirstPage),FontSize=11,HorizontalAlignment=HorizontalAlignment.Center,Margin=new Thickness(0,-8,0,12)}.UseTheme(TextBlock.ForegroundProperty,"Muted"));
        panel.Children.Add(new TextBlock{Text=item.Title,FontSize=17,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap});
        void Line(string value,bool muted=false){if(!string.IsNullOrWhiteSpace(value))panel.Children.Add(new TextBlock{Text=value,TextWrapping=TextWrapping.Wrap,FontSize=12,Margin=new Thickness(0,10,0,0)}.UseTheme(TextBlock.ForegroundProperty,muted?"Muted":"Ink"));}
        Line(item.Hit.Path,true);
        if(evidence is not null&&item.Hit.Media is null)
        {
            var coverage=evidence.State switch
            {
                "changed"=>UiText.Get(UiStrings.FileChangedTextPending),
                "needs_refresh"=>UiText.Get(UiStrings.PreviousTextExtractionPending),
                "legacy"=>UiText.Get(UiStrings.LegacyTextCoverageWas),
                "evidence_invalid"=>UiText.Get(UiStrings.MatchLocationUnavailable),
                "current" when evidence.Coverage=="Partial"=>UiText.Get(UiStrings.ContentPartiallyAnalyzed),
                "current" when evidence.Coverage is "Skipped" or "Unsupported"=>UiText.Get(UiStrings.ContentNotAnalyzedYet),
                "current" when evidence.Coverage=="Empty"=>UiText.Get(UiStrings.NoTextFoundAnalyzed),
                _=>""
            };
            Line(coverage,true);
            var pages=evidence.Units.Where(u=>u.Page.HasValue).Select(u=>u.Page!.Value).Distinct().Take(3).ToArray();
            if(pages.Length>0)Line(UiText.Get(UiStrings.PagePrefix)+string.Join(", ",pages),true);
            var timed=evidence.Media.FirstOrDefault(m=>m.StartSeconds.HasValue);
            if(timed is not null)Line(UiText.Get(UiStrings.AudioMatch)+TimeSpan.FromSeconds(timed.StartSeconds!.Value).ToString(@"hh\:mm\:ss"),true);
        }
        if(item.Hit.Kind==HitKinds.File)
        {
            try{var info=new FileInfo(item.Hit.Path);Line($"{info.Extension.TrimStart('.').ToUpperInvariant()} · {FormatPreviewSize(info.Length)} · {info.LastWriteTime:g}",true);}
            catch{ /* Optional metadata line: the file may vanish or deny access between search and preview. */ }
            var preview=ResultText.Preview(item.Hit);Line(string.IsNullOrWhiteSpace(preview)?UiText.Get(UiStrings.ExpandReadFileContents):preview.Length>900?preview[..900]+"…":preview);
        }
        else Line(item.Hit.Kind,true);
        var buttons=new WrapPanel{Margin=new Thickness(0,18,0,0)};
        var expand=new Button{Content=item.Hit.Kind==HitKinds.File?UiText.Get(UiStrings.ExpandSpace):UiText.Get(UiStrings.Information),Margin=new Thickness(0,0,6,6)};expand.Click+=async(_,_)=>await ShowPreview();buttons.Children.Add(expand);
        var open=new Button{Content=UiText.Get(UiStrings.ActionOpen),Margin=new Thickness(0,0,6,6)};open.Click+=async(_,_)=>await ExecuteItem(item);buttons.Children.Add(open);
        if(File.Exists(item.Hit.Path)||Directory.Exists(item.Hit.Path))
        {var location=new Button{Content=UiText.Get(UiStrings.ShowLocation),Margin=new Thickness(0,0,6,6)};location.Click+=(_,_)=>{try{Launcher.Reveal(item.Hit.Path);}catch(Exception ex){Notify(ex.Message);}};buttons.Children.Add(location);}
        panel.Children.Add(buttons);
        PreviewHost.Children.Add(new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
        if(item.Hit.Kind!=HitKinds.File)return;
        try
        {
            long stamp=File.GetLastWriteTimeUtc(item.Hit.Path).Ticks;
            var bitmap=thumbnailPath==item.Hit.Path&&thumbnailStamp==stamp?thumbnailCache:await PreviewThumbnail.Load(item.Hit.Path,token);
            if(!token.IsCancellationRequested&&bitmap is not null){thumbnailPath=item.Hit.Path;thumbnailStamp=stamp;thumbnailCache=bitmap;BindingOperations.ClearBinding(image,Image.SourceProperty);image.Source=bitmap;}
        }
        catch(OperationCanceledException){}catch{ /* The result card remains useful if its thumbnail cannot load. */ }
    }
    static string FormatPreviewSize(long bytes)=>bytes>=1024L*1024*1024?$"{bytes/(1024.0*1024*1024):0.#} GB":bytes>=1024*1024?$"{bytes/(1024.0*1024):0.#} MB":bytes>=1024?$"{bytes/1024.0:0.#} KB":$"{bytes} B";
    void ShowResultDetails(ResultItem item)
    {
        previewCardCancellation?.Cancel();preview?.Dispose();preview=null;previewPath=item.Hit.Path;previewSignature=PreviewSignature(item);previewOpen=true;PreviewHost.Children.Clear();OpenPreviewPanel();
        var panel=new StackPanel{Margin=new Thickness(24)};
        var close=new Button{Content=UiText.Get(UiStrings.BackEsc),HorizontalAlignment=HorizontalAlignment.Right};close.Click+=(_,_)=>ClosePreview();panel.Children.Add(close);
        var icon=new Image{Width=72,Height=72,HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,18,0,16)};icon.SetBinding(Image.SourceProperty,new Binding(nameof(ResultItem.Icon)){Source=item});panel.Children.Add(icon);
        panel.Children.Add(new TextBlock{Text=item.Title,FontSize=22,TextWrapping=TextWrapping.Wrap});
        void Detail(UiString label,string value){if(string.IsNullOrWhiteSpace(value))return;panel.Children.Add(new TextBlock{Text=UiText.Get(label),FontSize=11,Margin=new Thickness(0,16,0,5)}.UseTheme(TextBlock.ForegroundProperty,"Muted"));panel.Children.Add(new TextBox{Text=value,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,Background=Brushes.Transparent,Padding=new Thickness(0),BorderThickness=new Thickness(0)});}
        Detail(UiStrings.Type,item.Kind);Detail(UiStrings.Location,item.Hit.Path);
        if(item.Hit.Kind==HitKinds.App){try{var metadata=ShortcutMetadata.Read(item.Hit.Path);if(!string.Equals(metadata.Target,item.Hit.Path,StringComparison.OrdinalIgnoreCase))Detail(UiStrings.Target,metadata.Target);}
            catch{ /* Optional detail: arbitrary .lnk files can fail shell-link parsing in many ways. */ }}
        Detail(UiStrings.Information,ResultText.Preview(item.Hit));
        var open=new Button{Content=UiText.Get(UiStrings.ActionOpen),HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,20,0,0)};open.Click+=async(_,_)=>await ExecuteItem(item);panel.Children.Add(open);
        PreviewHost.Children.Add(new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
    }
    void ClosePreview()
    {
        previewSelectionTimer.Stop();previewCardCancellation?.Cancel();previewOpen=false;if(preview?.IsHtml==true){preview.Dispose();preview=null;previewPath=previewSignature=null;}else preview?.PausePlayback();PreviewHost.Children.Clear();PreviewHost.Visibility=Visibility.Collapsed;PreviewColumn.Width=new GridLength(0);Grid.SetColumn(PreviewHost,1);Grid.SetColumnSpan(PreviewHost,1);
        if(!webVisible)LauncherPanel.Visibility=Visibility.Visible;UpdateLauncherLayout();QueryBox.Focus();if(IsVisible&&!webVisible&&!internalPageOpen)RefreshSelectionPreview();
    }
}
internal static class PreviewThumbnail
{
    internal static async Task<BitmapSource?> Load(string path,CancellationToken token)
    {
        var extension=Path.GetExtension(path).ToLowerInvariant();
        if(extension==".pdf")
        {
            var file=await Windows.Storage.StorageFile.GetFileFromPathAsync(path).AsTask(token);var document=await Windows.Data.Pdf.PdfDocument.LoadFromFileAsync(file).AsTask(token);
            if(document.PageCount==0)return null;
            using var page=document.GetPage(0);using var stream=new Windows.Storage.Streams.InMemoryRandomAccessStream();
            double scale=360/Math.Max(page.Size.Width,page.Size.Height);
            await page.RenderToStreamAsync(stream,new Windows.Data.Pdf.PdfPageRenderOptions{DestinationWidth=(uint)Math.Max(1,page.Size.Width*scale),DestinationHeight=(uint)Math.Max(1,page.Size.Height*scale)}).AsTask(token);
            token.ThrowIfCancellationRequested();stream.Seek(0);using var bytes=stream.AsStreamForRead();var image=new BitmapImage();image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;image.StreamSource=bytes;image.EndInit();image.Freeze();return image;
        }
        if(extension is not (".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".tif" or ".tiff" or ".ico"))return null;
        if(new FileInfo(path).Length>40*1024*1024)return null;
        return await Task.Run(()=>BoundedPreviewImage.Load(path,360,token).Bitmap,token);
    }
}
