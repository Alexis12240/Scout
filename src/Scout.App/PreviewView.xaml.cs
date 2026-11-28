using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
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
    readonly CancellationTokenSource cancellation=new();
    bool playing,updating;
    TimeSpan? initialMediaPosition;

    readonly List<(Paragraph Paragraph,Run Run,int LineNumber)> matchAnchors=new();
    readonly List<(double Seconds,Button Pill)> mediaMomentButtons=new();
    Paragraph? primaryMatchParagraph;
    int currentMatchIndex;
    Brush? activeMatchBrush,inactiveMatchBrush;

    enum PreviewSurface{Text,Pdf,Html,Picture,Video}

    static readonly HashSet<string> PreviewTextExtensions=new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt",".md",".csv",".log",".json",".xml",".xaml",".yaml",".yml",
        ".toml",".ini",".cfg",".bat",".sh",".ps1",".c",".h",".cpp",".hpp",
        ".cs",".py",".m",".ino",".js",".ts",".tsx",".jsx",".css",".sql",
        ".rs",".go",".java",".kt",".swift",".rb",".php",".vue",".svelte",
        ".tex",".rst",".ipynb",".docx",".odt"
    };

    static readonly HashSet<string> SupportedRasterImages=new(StringComparer.OrdinalIgnoreCase)
    {
        ".webp",".png",".jpg",".jpeg",".bmp",".gif",".tif",".tiff",".ico"
    };

    public PreviewView(ScoutSettings? settings=null)
    {
        preferences=settings;
        InitializeComponent();
        InitializePdfInput();
        Loaded+=TrackWindowState;
        Unloaded+=UntrackWindowState;
        timer.Tick+=(_,_)=>
        {
            if(Video.NaturalDuration.HasTimeSpan)
            {
                updating=true;
                Seek.Value=Video.Position.TotalSeconds;
                Time.Text=$"{Video.Position:mm\\:ss} / {Video.NaturalDuration.TimeSpan:mm\\:ss}";
                HighlightNearestMediaMoment(Video.Position.TotalSeconds);
                updating=false;
            }
        };
    }

    void ShowSurface(PreviewSurface surface)
    {
        TextPanel.Visibility=surface==PreviewSurface.Text?Visibility.Visible:Visibility.Collapsed;
        Text.Visibility=surface==PreviewSurface.Text?Visibility.Visible:Visibility.Collapsed;
        if(surface!=PreviewSurface.Text)TextMatchBar.Visibility=Visibility.Collapsed;
        PdfPanel.Visibility=surface==PreviewSurface.Pdf?Visibility.Visible:Visibility.Collapsed;
        HtmlHost.Visibility=surface==PreviewSurface.Html?Visibility.Visible:Visibility.Collapsed;
        PictureSurface.Visibility=surface==PreviewSurface.Picture?Visibility.Visible:Visibility.Collapsed;
        Video.Visibility=surface==PreviewSurface.Video?Visibility.Visible:Visibility.Collapsed;
        VideoControls.Visibility=surface==PreviewSurface.Video?Visibility.Visible:Visibility.Collapsed;
        if(surface!=PreviewSurface.Video)MediaMoments.Visibility=Visibility.Collapsed;
    }

    internal async Task Load(Hit hit,IndexStore store,string query="")
    {
        Heading.Text=hit.Title;
        Note.Text=hit.Path;
        var ext=Path.GetExtension(hit.Path).ToLowerInvariant();
        try
        {
            if(hit.Kind==HitKinds.Folder)
            {
                if(!await Task.Run(()=>store.CanAccessDirectory(hit.Path),cancellation.Token))
                    throw new IOException(UiText.Get(UiStrings.FolderNoLongerAvailable));
                ShowSurface(PreviewSurface.Text);
                SetPlainText(UiText.Get(UiStrings.Folder)+hit.Path+UiText.Get(UiStrings.PressEnterResultsOpen));
                Note.Text=UiText.Get(UiStrings.LocalFolder);
                return;
            }
            if(!File.Exists(hit.Path))throw new IOException(UiText.Get(UiStrings.FileUnavailable));
            if(!await Task.Run(()=>store.CanAccessPath(hit.Path),cancellation.Token))
                throw new IOException(UiText.Get(UiStrings.FileNoLongerAvailableWithin));

            if(LocalHtmlDocument.Supports(hit.Path))
            {
                html=new HtmlPreview();
                html.CloseRequested+=()=>CloseRequested?.Invoke();
                HtmlHost.Children.Add(html);
                ShowSurface(PreviewSurface.Html);
                Note.Text=UiText.Get(UiStrings.HTMLDocumentBrowsingInside);
                await html.LoadAsync(hit.Path);
                if(suspended)html.Pause();
                return;
            }
            if(ext==".pdf"){await LoadPdf(hit,query);return;}
            if(MediaFormats.IsAudioVideo(hit.Path))
            {
                await LoadMediaPreview(hit,store);
                return;
            }
            if(HeifImage.IsHeif(hit.Path))
            {
                var decoded=await LoadHeifImageAsync(hit.Path,cancellation.Token);
                if(cancellation.IsCancellationRequested)return;
                Picture.Source=decoded.Bitmap;
                ShowSurface(PreviewSurface.Picture);
                Note.Text=UiText.Get(UiStrings.PixelsCheckerboardShowsTransparency,decoded.SourceWidth,decoded.SourceHeight)+hit.Path;
                return;
            }
            if(SupportedRasterImages.Contains(ext))
            {
                var decoded=await Task.Run(()=>BoundedPreviewImage.Load(hit.Path,1600,cancellation.Token),cancellation.Token);
                if(cancellation.IsCancellationRequested)return;
                Picture.Source=decoded.Bitmap;
                ShowSurface(PreviewSurface.Picture);
                Note.Text=UiText.Get(UiStrings.PixelsCheckerboardShowsTransparency,decoded.SourceWidth,decoded.SourceHeight)+hit.Path;
                return;
            }
            if(SearchQuery.IsCode(hit.Path)||PreviewTextExtensions.Contains(ext))
            {
                string content=await ReadPreviewContentAsync(hit.Path,ext,store,cancellation.Token);
                if(cancellation.IsCancellationRequested)return;
                ShowSurface(PreviewSurface.Text);
                if(string.IsNullOrWhiteSpace(content))
                {
                    SetPlainText(UiText.Get(UiStrings.PreviewEmptyDocument));
                    return;
                }
                RenderRichTextDocument(content,hit,query);
                return;
            }

            ShowSurface(PreviewSurface.Text);
            string fallback=UiText.Get(UiStrings.FormatHasNoPreview);
            if(!string.IsNullOrWhiteSpace(hit.Preview))
                fallback=UiText.Get(UiStrings.MatchResultExcerpt)+hit.Preview+"\n\n────────\n"+fallback;
            SetPlainText(fallback);
        }
        catch(OperationCanceledException){}
        catch(Exception ex)
        {
            if(!cancellation.IsCancellationRequested)
            {
                ShowSurface(PreviewSurface.Text);
                Note.Text=UiText.Get(UiStrings.PreviewUnavailableYouCan);
                SetPlainText(UiText.Get(UiStrings.CouldNotDisplayPreview)+(string.IsNullOrWhiteSpace(ex.Message)?$"Error {ex.GetType().Name} (0x{ex.HResult:X8}).":ex.Message));
            }
        }
    }

    async Task LoadMediaPreview(Hit hit,IndexStore store)
    {
        var mediaData=await Task.Run(()=>
        {
            var evidence=store.ContentEvidenceFor(hit.Path,hit.Preview);
            string? body=evidence.Media.Count>0?store.DocumentBody(hit.Path):null;
            return(evidence,body);
        },cancellation.Token);
        if(cancellation.IsCancellationRequested)return;

        var moments=BuildMediaMoments(hit,mediaData.evidence,mediaData.body);
        var primaryTime=hit.Media?.StartSeconds??moments.FirstOrDefault().Seconds as double?;
        if(moments.Count==0)primaryTime=hit.Media?.StartSeconds??mediaData.evidence.Media.FirstOrDefault(m=>m.StartSeconds.HasValue)?.StartSeconds;
        initialMediaPosition=primaryTime.HasValue?TimeSpan.FromSeconds(primaryTime.Value):null;

        PopulateMediaMoments(moments);
        ShowSurface(PreviewSurface.Video);
        Video.IsMuted=true;
        playing=resumeVideo=true;
        Video.Source=new Uri(hit.Path);
        Video.Play();
        ShowPlayback();
        Note.Text=UiText.Get(UiStrings.LocalPlayback)
            +(hit.Media?.StartSeconds is double start?" · "+UiText.Get(UiStrings.MediaEvidence)+$" {TimeSpan.FromSeconds(start):hh\\:mm\\:ss}"+(hit.Media.EndSeconds is double end?$"–{TimeSpan.FromSeconds(end):hh\\:mm\\:ss}":""):"")
            +(hit.Media?.StartSeconds is not null&&!hit.Preview.Contains(ScoutLocalization.Text(UiStrings.MediaCoverage,"es-MX"),StringComparison.Ordinal)&&!string.IsNullOrWhiteSpace(hit.Preview)?" · «"+hit.Preview.Trim()+"»":"")
            +UiText.Get(UiStrings.FormatsDependWindowsCodecs);
    }

    static List<(double Seconds,string? Snippet)> BuildMediaMoments(Hit hit,IndexedContentEvidence evidence,string? body)
    {
        var moments=new List<(double Seconds,string? Snippet)>();
        var seenSeconds=new HashSet<long>();
        void AddMoment(double seconds,string? rawSnippet)
        {
            long bucket=(long)Math.Round(Math.Max(0,seconds));
            if(!seenSeconds.Add(bucket))return;
            string? clean=CleanMediaSnippet(rawSnippet);
            moments.Add((Math.Max(0,seconds),clean));
        }

        if(hit.Media?.StartSeconds is double hitStart)
            AddMoment(hitStart,hit.Preview);

        foreach(var segment in evidence.Media)
        {
            if(segment.StartSeconds is not double start)continue;
            string? snippet=null;
            if(!string.IsNullOrEmpty(body)&&segment.StartUtf16>=0&&segment.LengthUtf16>0&&segment.StartUtf16+segment.LengthUtf16<=body.Length)
                snippet=body.Substring(segment.StartUtf16,segment.LengthUtf16);
            AddMoment(start,snippet);
            if(moments.Count>=8)break;
        }
        return moments;
    }

    static string? CleanMediaSnippet(string? raw)
    {
        if(string.IsNullOrWhiteSpace(raw))return null;
        var clean=raw.Replace("[","",StringComparison.Ordinal).Replace("]","",StringComparison.Ordinal).Trim();
        clean=Regex.Replace(clean,@"\s+"," ");
        if(clean.Contains(ScoutLocalization.Text(UiStrings.MediaCoverage,"es-MX"),StringComparison.Ordinal))return null;
        return clean.Length>28?clean[..27]+"…":clean;
    }

    void PopulateMediaMoments(List<(double Seconds,string? Snippet)> moments)
    {
        MediaMoments.Children.Clear();
        mediaMomentButtons.Clear();
        if(moments.Count==0)
        {
            MediaMoments.Visibility=Visibility.Collapsed;
            return;
        }

        var label=new TextBlock
        {
            Text=UiText.Get(UiStrings.PreviewMatchedMoments),
            FontSize=11,
            VerticalAlignment=VerticalAlignment.Center,
            Margin=new Thickness(0,0,8,4)
        };
        label.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        MediaMoments.Children.Add(label);

        foreach(var(seconds,snippet) in moments)
        {
            string clock=MediaChannels.Clock(seconds);
            string caption=string.IsNullOrWhiteSpace(snippet)?clock:$"{clock} · «{snippet}»";
            var pill=new Button
            {
                Content=caption,
                Padding=new Thickness(8,3,8,3),
                Margin=new Thickness(0,0,6,4),
                FontSize=11,
                Tag=seconds
            };
            pill.Click+=MediaMoment_Click;
            MediaMoments.Children.Add(pill);
            mediaMomentButtons.Add((seconds,pill));
        }
        MediaMoments.Visibility=Visibility.Visible;
        if(initialMediaPosition is { } pos)HighlightNearestMediaMoment(pos.TotalSeconds);
    }

    void MediaMoment_Click(object sender,RoutedEventArgs e)
    {
        if(sender is not Button{Tag:double seconds}||Video.Source is null)return;
        var target=TimeSpan.FromSeconds(seconds);
        if(Video.NaturalDuration.HasTimeSpan&&target>=Video.NaturalDuration.TimeSpan)
            target=Video.NaturalDuration.TimeSpan>TimeSpan.FromSeconds(1)?Video.NaturalDuration.TimeSpan-TimeSpan.FromSeconds(1):TimeSpan.Zero;
        Video.Position=target;
        if(!playing&&!suspended){Video.Play();playing=true;resumeVideo=true;ShowPlayback();timer.Start();}
        if(Video.NaturalDuration.HasTimeSpan)
        {
            updating=true;
            Seek.Value=target.TotalSeconds;
            Time.Text=$"{target:mm\\:ss} / {Video.NaturalDuration.TimeSpan:mm\\:ss}";
            updating=false;
        }
        HighlightNearestMediaMoment(target.TotalSeconds);
    }

    void HighlightNearestMediaMoment(double currentSeconds)
    {
        if(mediaMomentButtons.Count==0)return;
        int nearestIndex=-1;
        double bestDistance=double.MaxValue;
        for(int i=0;i<mediaMomentButtons.Count;i++)
        {
            double d=Math.Abs(mediaMomentButtons[i].Seconds-currentSeconds);
            if(d<bestDistance){bestDistance=d;nearestIndex=i;}
        }
        for(int i=0;i<mediaMomentButtons.Count;i++)
        {
            var pill=mediaMomentButtons[i].Pill;
            if(i==nearestIndex)
            {
                pill.SetResourceReference(Control.BackgroundProperty,"AccentSoft");
                pill.FontWeight=FontWeights.SemiBold;
            }
            else
            {
                pill.ClearValue(Control.BackgroundProperty);
                pill.FontWeight=FontWeights.Normal;
            }
        }
    }

    MediaArtifact ResolveFfmpegArtifact()
    {
        var opts=preferences??new ScoutSettings();
        if(opts.Media.Ffmpeg.IsConfigured)return opts.Media.Ffmpeg;
        var paths=NativeSemanticEngineAdapter.ResolveRuntimePaths(
            new SemanticEngineOptions(opts.SemanticBackend,opts.SemanticDevice,opts.SemanticNativeDevice,opts.SemanticNativeRuntimePath,opts.SemanticNativeModelPath,opts.SemanticMode),
            AppContext.BaseDirectory);
        return NativeMediaTools.Load(paths.ModelPath)?.Ffmpeg??new MediaArtifact();
    }

    async Task<PreviewImage> LoadHeifImageAsync(string path,CancellationToken token)
    {
        var ffmpeg=await Task.Run(ResolveFfmpegArtifact,token);
        string work=Path.Combine(Path.GetTempPath(),"Scout-heif-preview-"+Guid.NewGuid().ToString("N"));
        string png=Path.Combine(work,"image.png");
        Directory.CreateDirectory(work);
        try
        {
            await HeifImage.ToPngAsync(ffmpeg,path,png,1600,token);
            return await Task.Run(()=>BoundedPreviewImage.Load(png,1600,token),token);
        }
        finally
        {
            try{if(File.Exists(png))File.Delete(png);if(Directory.Exists(work))Directory.Delete(work);}
            catch(IOException){}
            catch(UnauthorizedAccessException){}
        }
    }

    static async Task<string> ReadPreviewContentAsync(string path,string ext,IndexStore store,CancellationToken token)
    {
        var extraction=await Task.Run(()=>ContentReader.ReadDetailed(path,token),token);
        if(!string.IsNullOrEmpty(extraction.Text))return extraction.Text;

        if(extraction.Coverage==ExtractionCoverage.Unsupported||(extraction.Coverage==ExtractionCoverage.Skipped&&ext is not(".docx" or ".odt" or ".ipynb")))
            return await Task.Run(()=>ReadBoundedTextFallback(path,token),token);

        if(ext is ".docx" or ".odt" or ".ipynb")
        {
            var indexed=await Task.Run(()=>store.DocumentBody(path),token);
            if(!string.IsNullOrEmpty(indexed))return indexed;
        }
        return extraction.Text;
    }

    static string ReadBoundedTextFallback(string path,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        using var reader=new StreamReader(file);
        var chars=new char[300_001];
        int count=reader.ReadBlock(chars,0,chars.Length);
        return new string(chars,0,Math.Min(count,300_000));
    }

    void SetPlainText(string message)
    {
        matchAnchors.Clear();
        primaryMatchParagraph=null;
        currentMatchIndex=0;
        TextMatchBar.Visibility=Visibility.Collapsed;
        var doc=new FlowDocument
        {
            PagePadding=new Thickness(4,2,4,2),
            FontFamily=Application.Current.TryFindResource("UiFont") as FontFamily??FontFamily,
            FontSize=13
        };
        doc.SetResourceReference(FlowDocument.ForegroundProperty,"Ink");
        doc.Blocks.Add(new Paragraph(new Run(message)){Margin=new Thickness(0)});
        Text.Document=doc;
    }

    sealed record TextMatchResult(int? PrimaryLine,int? EndLine,string? Symbol,List<string> Terms);

    static TextMatchResult LocateTextMatches(Hit hit,string content,string[] lines,string query)
    {
        int? primaryLine=hit.Code is {StartLine:>0} cl?Math.Clamp(cl.StartLine,1,lines.Length):null;
        int? endLine=hit.Code is {EndLine:>0} ce?Math.Clamp(ce.EndLine,1,lines.Length):null;
        string? symbol=hit.Code?.Symbol;

        bool isCode=SearchQuery.IsCode(hit.Path);
        if(isCode&&primaryLine is null&&!string.IsNullOrWhiteSpace(hit.Preview))
        {
            var located=CodeEvidence.Locate(hit.Path,content,hit.Preview);
            if(located is not null)
            {
                primaryLine=Math.Clamp(located.StartLine,1,lines.Length);
                endLine=Math.Clamp(located.EndLine,1,lines.Length);
                symbol??=located.Symbol;
            }
        }

        var rawTerms=new List<string>();
        if(!string.IsNullOrWhiteSpace(hit.Preview))
        {
            foreach(Match m in Regex.Matches(hit.Preview,@"\[([^\[\]\r\n]{1,64})\]"))
            {
                var value=m.Groups[1].Value.Trim();
                if(value.Length>=2)rawTerms.Add(value);
            }

            string cleaned=hit.Preview.Replace("[","",StringComparison.Ordinal).Replace("]","",StringComparison.Ordinal);
            var fragments=cleaned.Split(['…'],StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
            foreach(var fragment in fragments)
            {
                string trimmed=fragment.Trim('.',' ');
                if(trimmed.Length<4)continue;
                if(primaryLine is null)
                    primaryLine=FindFragmentLine(lines,trimmed);
                if(trimmed.Length<=80&&!trimmed.Contains('\n'))
                    rawTerms.Add(trimmed);
            }
        }

        var parsedQuery=string.IsNullOrWhiteSpace(query)?"":SearchQuery.Parse(query).Text;
        foreach(Match m in Regex.Matches(parsedQuery,@"[\p{L}\p{N}_]{3,}"))
            rawTerms.Add(m.Value);

        if(rawTerms.Count==0&&!string.IsNullOrWhiteSpace(hit.Preview))
        {
            string cleaned=hit.Preview.Replace("[","",StringComparison.Ordinal).Replace("]","",StringComparison.Ordinal);
            foreach(Match m in Regex.Matches(cleaned,@"[\p{L}\p{N}_]{3,}"))
            {
                rawTerms.Add(m.Value);
                if(rawTerms.Count>=8)break;
            }
        }

        var terms=rawTerms
            .Where(t=>t.Length>=2)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(t=>t.Length)
            .Take(16)
            .ToList();

        if(primaryLine is null&&terms.Count>0)
        {
            for(int i=0;i<lines.Length;i++)
            {
                if(ContainsAnyTerm(lines[i],terms))
                {
                    primaryLine=i+1;
                    break;
                }
            }
        }

        return new(primaryLine,endLine,symbol,terms);
    }

    static int? FindFragmentLine(string[] lines,string fragment)
    {
        var fragmentLines=fragment.Replace("\r\n","\n",StringComparison.Ordinal).Replace('\r','\n').Split('\n',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
        string needle=fragmentLines.FirstOrDefault(l=>l.Length>=4)??fragment;
        string collapsedNeedle=Regex.Replace(needle.Trim(),@"\s+"," ");
        for(int i=0;i<lines.Length;i++)
        {
            if(lines[i].Contains(needle,StringComparison.OrdinalIgnoreCase))return i+1;
            if(collapsedNeedle.Length>=6&&Regex.Replace(lines[i].Trim(),@"\s+"," ").Contains(collapsedNeedle,StringComparison.OrdinalIgnoreCase))
                return i+1;
        }
        return null;
    }

    static bool ContainsAnyTerm(string line,List<string> terms)
    {
        foreach(var term in terms)
            if(line.Contains(term,StringComparison.OrdinalIgnoreCase))return true;
        return false;
    }

    static List<(int Start,int Length)> FindTermSpans(string line,List<string> terms)
    {
        var spans=new List<(int Start,int Length)>();
        if(terms.Count==0||line.Length==0)return spans;

        int pos=0;
        while(pos<line.Length)
        {
            int bestStart=-1,bestLen=0;
            foreach(var term in terms)
            {
                int idx=line.IndexOf(term,pos,StringComparison.OrdinalIgnoreCase);
                if(idx>=0&&(bestStart<0||idx<bestStart||(idx==bestStart&&term.Length>bestLen)))
                {
                    bestStart=idx;
                    bestLen=term.Length;
                }
            }
            if(bestStart<0)break;
            spans.Add((bestStart,bestLen));
            pos=bestStart+bestLen;
        }
        return spans;
    }

    static (Brush Inactive,Brush Active,Brush LineWash) CreateHighlightBrushes()
    {
        if(ThemePalette.HighContrast)
            return(SystemColors.HighlightBrush,SystemColors.HighlightBrush,SystemColors.ControlBrush);

        var accent=ThemePalette.Brush("Accent").Color;
        var inactive=new SolidColorBrush(Color.FromArgb(0x45,accent.R,accent.G,accent.B));
        inactive.Freeze();
        var active=new SolidColorBrush(Color.FromArgb(0x88,accent.R,accent.G,accent.B));
        active.Freeze();
        var wash=new SolidColorBrush(Color.FromArgb(0x20,accent.R,accent.G,accent.B));
        wash.Freeze();
        return(inactive,active,wash);
    }

    void RenderRichTextDocument(string content,Hit hit,string query)
    {
        matchAnchors.Clear();
        primaryMatchParagraph=null;
        currentMatchIndex=0;

        string normalized=content.Replace("\r\n","\n",StringComparison.Ordinal).Replace('\r','\n');
        string[] lines=normalized.Split('\n');
        var matchInfo=LocateTextMatches(hit,normalized,lines,query);

        bool isCode=SearchQuery.IsCode(hit.Path);
        int totalLines=lines.Length;
        int windowStart=1,windowEnd=totalLines;
        const int maxLines=2000,maxRenderedChars=260_000,maxSingleLineChars=8000;

        if(totalLines>maxLines||normalized.Length>maxRenderedChars)
        {
            int anchor=matchInfo.PrimaryLine??1;
            windowStart=Math.Max(1,anchor-450);
            windowEnd=Math.Min(totalLines,windowStart+maxLines-1);
            int budget=0;
            for(int i=windowStart;i<=windowEnd;i++)
            {
                budget+=Math.Min(lines[i-1].Length,maxSingleLineChars)+1;
                if(budget>maxRenderedChars&&i>=anchor+50)
                {
                    windowEnd=i;
                    break;
                }
            }
        }

        (inactiveMatchBrush,activeMatchBrush,var lineWashBrush)=CreateHighlightBrushes();

        var doc=new FlowDocument
        {
            PagePadding=new Thickness(4,2,4,2),
            FontFamily=isCode?new FontFamily("Consolas"):Application.Current.TryFindResource("UiFont") as FontFamily??FontFamily,
            FontSize=isCode?12:13
        };
        doc.SetResourceReference(FlowDocument.ForegroundProperty,"Ink");

        if(windowStart>1)
        {
            var topNotice=new Paragraph(new Run($"… ({windowStart-1:N0} líneas anteriores omitidas)")){Margin=new Thickness(0,0,0,6),FontSize=11};
            topNotice.SetResourceReference(TextElement.ForegroundProperty,"Muted");
            doc.Blocks.Add(topNotice);
        }

        int lineNumWidth=windowEnd.ToString().Length;
        var lineFont=isCode?doc.FontFamily:new FontFamily("Consolas");

        for(int lineNumber=windowStart;lineNumber<=windowEnd;lineNumber++)
        {
            string lineText=lines[lineNumber-1];
            if(lineText.Length>maxSingleLineChars)
            {
                int focus=0;
                var firstMatch=FindTermSpans(lineText,matchInfo.Terms).FirstOrDefault();
                if(firstMatch.Length>0)focus=Math.Max(0,firstMatch.Start-1200);
                int sliceLen=Math.Min(maxSingleLineChars,lineText.Length-focus);
                lineText=(focus>0?"…":"")+lineText.Substring(focus,sliceLen)+(focus+sliceLen<lineText.Length?"…":"");
            }

            var paragraph=new Paragraph
            {
                Margin=new Thickness(0,0,0,isCode?1:4),
                LineHeight=isCode?18:20
            };

            if(isCode)
            {
                var gutter=new Run($" {lineNumber.ToString().PadLeft(lineNumWidth)}  "){FontFamily=lineFont};
                gutter.SetResourceReference(TextElement.ForegroundProperty,"Muted");
                paragraph.Inlines.Add(gutter);
            }

            var spans=FindTermSpans(lineText,matchInfo.Terms);
            bool isPrimaryLine=matchInfo.PrimaryLine==lineNumber||(matchInfo.PrimaryLine is null&&spans.Count>0&&primaryMatchParagraph is null);
            if(isPrimaryLine)
            {
                paragraph.Background=lineWashBrush;
                primaryMatchParagraph??=paragraph;
            }

            if(spans.Count==0)
            {
                paragraph.Inlines.Add(new Run(lineText));
            }
            else
            {
                int cursor=0;
                foreach(var(start,length) in spans)
                {
                    if(start>cursor)
                        paragraph.Inlines.Add(new Run(lineText.Substring(cursor,start-cursor)));
                    var highlight=new Run(lineText.Substring(start,length))
                    {
                        Background=inactiveMatchBrush,
                        FontWeight=FontWeights.Bold
                    };
                    if(ThemePalette.HighContrast)
                        highlight.Foreground=SystemColors.HighlightTextBrush;
                    paragraph.Inlines.Add(highlight);
                    matchAnchors.Add((paragraph,highlight,lineNumber));
                    cursor=start+length;
                }
                if(cursor<lineText.Length)
                    paragraph.Inlines.Add(new Run(lineText.Substring(cursor)));
            }

            doc.Blocks.Add(paragraph);
        }

        if(windowEnd<totalLines)
        {
            var bottomNotice=new Paragraph(new Run(UiText.Get(UiStrings.PreviewLimited).TrimStart('\r','\n'))){Margin=new Thickness(0,6,0,0),FontSize=11};
            bottomNotice.SetResourceReference(TextElement.ForegroundProperty,"Muted");
            doc.Blocks.Add(bottomNotice);
        }

        Text.Document=doc;

        int? primaryDisplayLine=matchAnchors.Count>0?matchAnchors[0].LineNumber:matchInfo.PrimaryLine;
        if(primaryDisplayLine is int displayLine)
        {
            TextMatchBar.Visibility=Visibility.Visible;
            TextLineLabel.Text=UiText.Get(UiStrings.PreviewCodeLine,displayLine);
            TextLinePill.Visibility=Visibility.Visible;
            if(matchAnchors.Count>0)
            {
                TextMatchLabel.Text=UiText.Get(UiStrings.PreviewMatchCount,matchAnchors.Count);
                TextMatchPill.Visibility=Visibility.Visible;
            }
            else
            {
                TextMatchPill.Visibility=Visibility.Collapsed;
            }
            Dispatcher.BeginInvoke(new Action(()=>JumpToTextMatch(0)),DispatcherPriority.Loaded);
        }
        else
        {
            TextMatchBar.Visibility=Visibility.Collapsed;
        }

        if(isCode&&matchInfo.PrimaryLine is int codeStart)
        {
            int codeEnd=matchInfo.EndLine??codeStart;
            Note.Text=UiText.Get(UiStrings.CodeLines,codeStart,codeEnd)+(matchInfo.Symbol is null?"":" · "+matchInfo.Symbol)+" · "+hit.Path;
        }
        else
        {
            Note.Text=hit.Path;
        }
    }

    void JumpToTextMatch(int index)
    {
        if(matchAnchors.Count>0)
        {
            if(currentMatchIndex>=0&&currentMatchIndex<matchAnchors.Count)
                matchAnchors[currentMatchIndex].Run.Background=inactiveMatchBrush;
            currentMatchIndex=((index%matchAnchors.Count)+matchAnchors.Count)%matchAnchors.Count;
            var target=matchAnchors[currentMatchIndex];
            target.Run.Background=activeMatchBrush;
            TextLineLabel.Text=UiText.Get(UiStrings.PreviewCodeLine,target.LineNumber);
            target.Paragraph.BringIntoView();
            return;
        }
        primaryMatchParagraph?.BringIntoView();
    }

    void TextJump_Click(object sender,RoutedEventArgs e)
    {
        if(matchAnchors.Count>0)JumpToTextMatch(currentMatchIndex+1);
        else primaryMatchParagraph?.BringIntoView();
    }

    void Close_Click(object sender,RoutedEventArgs e)=>CloseRequested?.Invoke();
    void Maximize_Click(object sender,RoutedEventArgs e)=>MaximizeRequested?.Invoke();

    // The button names what it will do next, following the hosting window's real state:
    // its own click, a title-bar double click and Win+Up all change it the same way.
    Window? stateSource;
    void TrackWindowState(object sender,RoutedEventArgs e)
    {
        UntrackWindowState(sender,e);
        stateSource=Window.GetWindow(this);
        if(stateSource is null)return;
        stateSource.StateChanged+=WindowStateChanged;
        WindowStateChanged(stateSource,EventArgs.Empty);
    }
    void UntrackWindowState(object sender,RoutedEventArgs e)
    {
        if(stateSource is not null)stateSource.StateChanged-=WindowStateChanged;
        stateSource=null;
    }
    void WindowStateChanged(object? sender,EventArgs e)=>MaximizeButton.SetResourceReference(ContentProperty,
        "Ui."+(stateSource?.WindowState==WindowState.Maximized?UiStrings.Restore:UiStrings.Maximize).Key);

    void Video_Opened(object sender,RoutedEventArgs e)
    {
        if(Video.NaturalDuration.HasTimeSpan)
        {
            Seek.Maximum=Video.NaturalDuration.TimeSpan.TotalSeconds;
            if(initialMediaPosition is { } position)
            {
                var target=position<Video.NaturalDuration.TimeSpan?position:TimeSpan.Zero;
                Video.Position=target;
                updating=true;
                Seek.Value=target.TotalSeconds;
                Time.Text=$"{target:mm\\:ss} / {Video.NaturalDuration.TimeSpan:mm\\:ss}";
                updating=false;
                HighlightNearestMediaMoment(target.TotalSeconds);
                initialMediaPosition=null;
            }
        }
        Play.Content=UiText.Get(UiStrings.Pause);
        if(suspended){Video.Pause();return;}
        Video.Play();
        playing=true;
        resumeVideo=true;
        timer.Start();
    }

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

    void Seek_Changed(object sender,RoutedPropertyChangedEventArgs<double> e)
    {
        if(!updating&&Video is not null&&Video.NaturalDuration.HasTimeSpan)
        {
            Video.Position=TimeSpan.FromSeconds(e.NewValue);
            HighlightNearestMediaMoment(e.NewValue);
        }
    }

    public void Dispose()
    {
        DetachPdfInput();
        cancellation.Cancel();
        html?.Dispose();
        html=null;
        DisposePdf();
        timer.Stop();
        Video.Stop();
        Video.Close();
        Video.Source=null;
        Picture.Source=null;
        PictureSurface.Visibility=Visibility.Collapsed;
        MediaMoments.Children.Clear();
        mediaMomentButtons.Clear();
        matchAnchors.Clear();
        primaryMatchParagraph=null;
    }
}
