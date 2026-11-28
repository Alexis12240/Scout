using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Scout.Core;
namespace Scout;
public partial class PreviewView : UserControl,IDisposable
{
    internal event Action? CloseRequested;
    internal event Action? MaximizeRequested;
    bool resumeVideo,suspended;
    HtmlPreview? html;
    internal bool IsHtml=>html is not null;
    internal void PausePlayback(){suspended=true;html?.Pause();pdfRenderTimer.Stop();pdfSizeTimer.Stop();if(Video.Source is not null){resumeVideo=playing;Video.Pause();timer.Stop();}}
    internal void ResumePlayback(){suspended=false;html?.Resume();if(pdfItems.Count>0){pdfSizeTimer.Start();SchedulePdfRender();}if(Video.Source is not null){if(resumeVideo)Video.Play();timer.Start();}}
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(350)};
    readonly ScoutSettings? preferences;
    readonly CancellationTokenSource cancellation=new();bool playing,updating;
    TimeSpan? initialMediaPosition;
    public PreviewView(ScoutSettings? settings=null){preferences=settings;InitializeComponent();InitializePdfInput();Loaded+=TrackWindowState;Unloaded+=UntrackWindowState;timer.Tick+=(_,_)=>{if(Video.NaturalDuration.HasTimeSpan){updating=true;Seek.Value=Video.Position.TotalSeconds;Time.Text=$"{Video.Position:mm\\:ss} / {Video.NaturalDuration.TimeSpan:mm\\:ss}";updating=false;}};}
    internal async Task Load(Hit hit,IndexStore store,string query="")
    {
        Heading.Text=hit.Title;Note.Text=hit.Path;var ext=Path.GetExtension(hit.Path).ToLowerInvariant();
        try
        {
            if(hit.Kind==HitKinds.Folder)
            {
                if(!await Task.Run(()=>store.CanAccessDirectory(hit.Path),cancellation.Token))throw new IOException(UiText.Get(UiStrings.FolderNoLongerAvailable));
                Text.Text=UiText.Get(UiStrings.Folder)+hit.Path+UiText.Get(UiStrings.PressEnterResultsOpen);
                Note.Text=UiText.Get(UiStrings.LocalFolder);return;
            }
            if(!File.Exists(hit.Path))throw new IOException(UiText.Get(UiStrings.FileUnavailable));
            if(!await Task.Run(()=>store.CanAccessPath(hit.Path),cancellation.Token))throw new IOException(UiText.Get(UiStrings.FileNoLongerAvailableWithin));
            if(LocalHtmlDocument.Supports(hit.Path))
            {
                html=new HtmlPreview();html.CloseRequested+=()=>CloseRequested?.Invoke();HtmlHost.Children.Add(html);HtmlHost.Visibility=Visibility.Visible;Text.Visibility=Visibility.Collapsed;
                Note.Text=UiText.Get(UiStrings.HTMLDocumentBrowsingInside);
                await html.LoadAsync(hit.Path);if(suspended)html.Pause();return;
            }
            if(ext==".pdf"){await LoadPdf(hit,query);return;}
            if(MediaFormats.IsAudioVideo(hit.Path))
            {
                var evidence=await Task.Run(()=>store.ContentEvidenceFor(hit.Path,hit.Preview),cancellation.Token);
                var time=hit.Media?.StartSeconds??evidence.Media.FirstOrDefault(m=>m.StartSeconds.HasValue)?.StartSeconds;
                initialMediaPosition=time.HasValue?TimeSpan.FromSeconds(time.Value):null;
                Text.Visibility=Visibility.Collapsed;Video.Visibility=Visibility.Visible;VideoControls.Visibility=Visibility.Visible;Video.IsMuted=true;playing=resumeVideo=true;Video.Source=new Uri(hit.Path);Video.Play();ShowPlayback();Note.Text=UiText.Get(UiStrings.LocalPlayback)+(hit.Media?.StartSeconds is double start?" · "+UiText.Get(UiStrings.MediaEvidence)+$" {TimeSpan.FromSeconds(start):hh\\:mm\\:ss}"+(hit.Media.EndSeconds is double end?$"–{TimeSpan.FromSeconds(end):hh\\:mm\\:ss}":""):"")+(hit.Media?.StartSeconds is not null&&!hit.Preview.Contains(ScoutLocalization.Text(UiStrings.MediaCoverage,"es-MX"),StringComparison.Ordinal)&&!string.IsNullOrWhiteSpace(hit.Preview)?" · «"+hit.Preview.Trim()+"»":"")+UiText.Get(UiStrings.FormatsDependWindowsCodecs);return;
            }
            if(ext is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".tif" or ".tiff" or ".ico")
            {
                var decoded=await Task.Run(()=>BoundedPreviewImage.Load(hit.Path,1600,cancellation.Token),cancellation.Token);
                if(cancellation.IsCancellationRequested)return;
                Picture.Source=decoded.Bitmap;PictureSurface.Visibility=Visibility.Visible;Text.Visibility=Visibility.Collapsed;
                Note.Text=UiText.Get(UiStrings.PixelsCheckerboardShowsTransparency,decoded.SourceWidth,decoded.SourceHeight)+hit.Path;return;
            }
            if(ext is ".pdf" or ".docx" or ".odt")
            {Text.Text=await Task.Run(()=>store.DocumentBody(hit.Path),cancellation.Token);if(Text.Text.Length==0)Text.Text=UiText.Get(UiStrings.NoExtractedTextIndex);else if(Text.Text.Length>60000)Text.Text=Text.Text[..60000]+UiText.Get(UiStrings.PreviewLimited);}
            else if(ext is ".txt" or ".md" or ".py" or ".cs" or ".c" or ".h" or ".cpp" or ".ino" or ".json" or ".xml" or ".html" or ".css" or ".js" or ".ts" or ".tsx" or ".jsx" or ".log" or ".csv" or ".yaml" or ".yml" or ".ps1" or ".toml" or ".rs" or ".m" or ".sql")
                Text.Text=await Task.Run(()=>{using var file=new FileStream(hit.Path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);using var reader=new StreamReader(file);var chars=new char[60001];var count=reader.ReadBlock(chars,0,chars.Length);return new string(chars,0,Math.Min(count,60000))+(count>60000?UiText.Get(UiStrings.PreviewLimited):"");},cancellation.Token);
            else Text.Text=UiText.Get(UiStrings.FormatHasNoPreview);
            if(SearchQuery.IsCode(hit.Path)&&!string.IsNullOrWhiteSpace(hit.Preview))
            {
                var location=CodeEvidence.Locate(hit.Path,Text.Text,hit.Preview);
                if(location is not null)
                {
                    Note.Text=UiText.Get(UiStrings.CodeLines,location.StartLine,location.EndLine)+(location.Symbol is null?"":" · "+location.Symbol)+" · "+hit.Path;
                    int offset=Text.Text.IndexOf(hit.Preview,StringComparison.Ordinal);Text.Select(offset,hit.Preview.Length);Text.ScrollToLine(Math.Max(0,location.StartLine-3));return;
                }
            }
            if(!string.IsNullOrWhiteSpace(hit.Preview))Text.Text=UiText.Get(UiStrings.MatchResultExcerpt)+hit.Preview+"\n\n────────\n"+Text.Text;
        }
        catch(OperationCanceledException){}
        catch(Exception ex){if(!cancellation.IsCancellationRequested){PdfPanel.Visibility=Visibility.Collapsed;HtmlHost.Visibility=Visibility.Collapsed;Text.Visibility=Visibility.Visible;Note.Text=UiText.Get(UiStrings.PreviewUnavailableYouCan);Text.Text=UiText.Get(UiStrings.CouldNotDisplayPreview)+(string.IsNullOrWhiteSpace(ex.Message)?$"Error {ex.GetType().Name} (0x{ex.HResult:X8}).":ex.Message);}}
    }
    void Close_Click(object sender,RoutedEventArgs e)=>CloseRequested?.Invoke();
    void Maximize_Click(object sender,RoutedEventArgs e)=>MaximizeRequested?.Invoke();
    // The button names what it will do next, following the hosting window's real state:
    // its own click, a title-bar double click and Win+Up all change it the same way.
    Window? stateSource;
    void TrackWindowState(object sender,RoutedEventArgs e)
    {
        UntrackWindowState(sender,e);stateSource=Window.GetWindow(this);
        if(stateSource is null)return;
        stateSource.StateChanged+=WindowStateChanged;WindowStateChanged(stateSource,EventArgs.Empty);
    }
    void UntrackWindowState(object sender,RoutedEventArgs e){if(stateSource is not null)stateSource.StateChanged-=WindowStateChanged;stateSource=null;}
    void WindowStateChanged(object? sender,EventArgs e)=>MaximizeButton.SetResourceReference(ContentProperty,
        "Ui."+(stateSource?.WindowState==WindowState.Maximized?UiStrings.Restore:UiStrings.Maximize).Key);
    void Video_Opened(object sender,RoutedEventArgs e){if(Video.NaturalDuration.HasTimeSpan){Seek.Maximum=Video.NaturalDuration.TimeSpan.TotalSeconds;if(initialMediaPosition is {} position){Video.Position=position<Video.NaturalDuration.TimeSpan?position:TimeSpan.Zero;initialMediaPosition=null;}}Play.Content=UiText.Get(UiStrings.Pause);if(suspended){Video.Pause();return;}Video.Play();playing=true;resumeVideo=true;timer.Start();}
    void Video_Failed(object sender,ExceptionRoutedEventArgs e){Video.Stop();Note.Text=UiText.Get(UiStrings.WindowsCouldNotPlay)+e.ErrorException.Message;}
    void Video_Ended(object sender,RoutedEventArgs e){Video.Pause();Video.Position=TimeSpan.Zero;playing=false;ShowPlayback();}
    void Play_Click(object sender,RoutedEventArgs e){if(playing)Video.Pause();else Video.Play();playing=!playing;ShowPlayback();}
    void Mute_Click(object sender,RoutedEventArgs e){Video.IsMuted=!Video.IsMuted;ShowPlayback();}
    // Media buttons name what they will do next and follow the language like the rest of the view.
    void ShowPlayback()
    {
        Play.SetResourceReference(ContentProperty,"Ui."+(playing?UiStrings.Pause:UiStrings.Play).Key);
        Mute.SetResourceReference(ContentProperty,"Ui."+(Video.IsMuted?UiStrings.Unmute:UiStrings.Mute).Key);
    }
    void Seek_Changed(object sender,RoutedPropertyChangedEventArgs<double> e){if(!updating&&Video is not null&&Video.NaturalDuration.HasTimeSpan)Video.Position=TimeSpan.FromSeconds(e.NewValue);}
    public void Dispose(){DetachPdfInput();cancellation.Cancel();html?.Dispose();html=null;DisposePdf();timer.Stop();Video.Stop();Video.Close();Video.Source=null;Picture.Source=null;PictureSurface.Visibility=Visibility.Collapsed;}
}
