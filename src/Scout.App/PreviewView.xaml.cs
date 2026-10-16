using System;
using System.IO;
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
    internal void ResumePlayback(){suspended=false;html?.Resume();if(pdf is not null){pdfSizeTimer.Start();SchedulePdfRender();}if(Video.Source is not null){if(resumeVideo)Video.Play();timer.Start();}}
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(350)};
    readonly ScoutSettings? preferences;
    readonly CancellationTokenSource cancellation=new();bool playing,updating;
    public PreviewView(ScoutSettings? settings=null){preferences=settings;InitializeComponent();InitializePdfInput();timer.Tick+=(_,_)=>{if(Video.NaturalDuration.HasTimeSpan){updating=true;Seek.Value=Video.Position.TotalSeconds;Time.Text=$"{Video.Position:mm\\:ss} / {Video.NaturalDuration.TimeSpan:mm\\:ss}";updating=false;}};}
    internal async Task Load(Hit hit,IndexStore store,string query="")
    {
        Heading.Text=hit.Title;Note.Text=hit.Path;var ext=Path.GetExtension(hit.Path).ToLowerInvariant();
        try
        {
            if(!File.Exists(hit.Path))throw new IOException("El archivo no está disponible.");
            if(LocalHtmlDocument.Supports(hit.Path))
            {
                html=new HtmlPreview();html.CloseRequested+=()=>CloseRequested?.Invoke();HtmlHost.Children.Add(html);HtmlHost.Visibility=Visibility.Visible;Text.Visibility=Visibility.Collapsed;
                Note.Text="Documento HTML · navegación dentro de Scout";
                await html.LoadAsync(hit.Path);if(suspended)html.Pause();return;
            }
            if(ext==".pdf"){await LoadPdf(hit,query);return;}
            if(ext is ".mp4" or ".m4v" or ".wmv" or ".avi" or ".mov" or ".mkv" or ".webm" or ".mp3" or ".wav" or ".m4a")
            {Text.Visibility=Visibility.Collapsed;Video.Visibility=Visibility.Visible;VideoControls.Visibility=Visibility.Visible;Video.IsMuted=true;playing=resumeVideo=true;Video.Source=new Uri(hit.Path);Video.Play();Note.Text="Reproducción local · Los formatos admitidos dependen de los códecs de Windows.";return;}
            if(ext is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".tif" or ".tiff" or ".ico")
            {
                if(new FileInfo(hit.Path).Length>40*1024*1024)throw new IOException("La imagen supera el límite de vista previa de 40 MB.");
                var bitmap=await Task.Run(()=>{var image=new BitmapImage();image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;image.DecodePixelWidth=1600;image.UriSource=new Uri(hit.Path);image.EndInit();image.Freeze();return image;},cancellation.Token);
                if(cancellation.IsCancellationRequested)return;Picture.Source=bitmap;Picture.Visibility=Visibility.Visible;Text.Visibility=Visibility.Collapsed;return;
            }
            if(ext is ".pdf" or ".docx" or ".odt")
            {Text.Text=await Task.Run(()=>store.DocumentBody(hit.Path),cancellation.Token);if(Text.Text.Length==0)Text.Text="No hay texto extraído en el índice. Abre el documento con Enter desde los resultados.";else if(Text.Text.Length>60000)Text.Text=Text.Text[..60000]+"\n[Vista previa limitada]";}
            else if(ext is ".txt" or ".md" or ".py" or ".cs" or ".c" or ".h" or ".cpp" or ".ino" or ".json" or ".xml" or ".html" or ".css" or ".js" or ".ts" or ".tsx" or ".jsx" or ".log" or ".csv" or ".yaml" or ".yml" or ".ps1" or ".toml" or ".rs" or ".m" or ".sql")
                Text.Text=await Task.Run(()=>{using var file=new FileStream(hit.Path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);using var reader=new StreamReader(file);var chars=new char[60001];var count=reader.ReadBlock(chars,0,chars.Length);return new string(chars,0,Math.Min(count,60000))+(count>60000?"\n[Vista previa limitada]":"");},cancellation.Token);
            else Text.Text="Este formato no tiene vista previa. Puedes abrirlo con su aplicación habitual.";
            if(!string.IsNullOrWhiteSpace(hit.Preview))Text.Text="Coincidencia / fragmento del resultado:\n"+hit.Preview+"\n\n────────\n"+Text.Text;
        }
        catch(OperationCanceledException){}
        catch(Exception ex){if(!cancellation.IsCancellationRequested){PdfPanel.Visibility=Visibility.Collapsed;HtmlHost.Visibility=Visibility.Collapsed;Text.Visibility=Visibility.Visible;Text.Text="No se pudo mostrar la vista previa: "+ex.Message;}}
    }
    void Close_Click(object sender,RoutedEventArgs e)=>CloseRequested?.Invoke();
    void Maximize_Click(object sender,RoutedEventArgs e)=>MaximizeRequested?.Invoke();
    void Video_Opened(object sender,RoutedEventArgs e){if(Video.NaturalDuration.HasTimeSpan)Seek.Maximum=Video.NaturalDuration.TimeSpan.TotalSeconds;Play.Content="Pausar";if(suspended){Video.Pause();return;}Video.Play();playing=true;resumeVideo=true;timer.Start();}
    void Video_Failed(object sender,ExceptionRoutedEventArgs e){Video.Stop();Note.Text="Windows no pudo reproducir este formato: "+e.ErrorException.Message;}
    void Video_Ended(object sender,RoutedEventArgs e){Video.Pause();Video.Position=TimeSpan.Zero;playing=false;Play.Content="Reproducir";}
    void Play_Click(object sender,RoutedEventArgs e){if(playing)Video.Pause();else Video.Play();playing=!playing;Play.Content=playing?"Pausar":"Reproducir";}
    void Mute_Click(object sender,RoutedEventArgs e){Video.IsMuted=!Video.IsMuted;((Button)sender).Content=Video.IsMuted?"Activar sonido":"Silencio";}
    void Seek_Changed(object sender,RoutedPropertyChangedEventArgs<double> e){if(!updating&&Video is not null&&Video.NaturalDuration.HasTimeSpan)Video.Position=TimeSpan.FromSeconds(e.NewValue);}
    public void Dispose(){DetachPdfInput();cancellation.Cancel();html?.Dispose();html=null;DisposePdf();timer.Stop();Video.Stop();Video.Close();Video.Source=null;Picture.Source=null;}
}
