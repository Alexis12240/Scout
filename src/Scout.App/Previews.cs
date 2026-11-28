using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Scout.Core;
using Path = System.IO.Path;

namespace Scout;

public partial class MainWindow
{
    PreviewView? preview;
    string? previewPath;
    bool previewOpen;
    string? previewSignature;
    CancellationTokenSource? previewCardCancellation;
    // Retained as write-only compatibility shims for MainWindow.xaml.cs; the 24-entry LRU cache lives in PreviewThumbnails.cs.
    string? thumbnailPath { set { } }
    BitmapSource? thumbnailCache { set { } }
    readonly DispatcherTimer previewSelectionTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    bool previewTimerReady;
    string? selectionCardSignature;

    static readonly HashSet<string> PreviewableTextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".csv", ".log", ".json", ".xml", ".xaml", ".yaml", ".yml", ".toml", ".ini", ".cfg",
        ".c", ".h", ".cpp", ".hpp", ".cs", ".py", ".m", ".ps1", ".bat", ".js", ".ts", ".tsx", ".jsx",
        ".html", ".htm", ".css", ".sql", ".ino", ".tex", ".rst", ".rs", ".go", ".java", ".kt", ".swift",
        ".rb", ".php", ".vue", ".svelte", ".ipynb", ".sh"
    };

    internal static bool IsVideoExtension(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".mp4" or ".mkv" or ".mov" or ".avi" or ".webm" or ".wmv" or ".m4v";

    internal static bool IsPreviewableFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (LocalHtmlDocument.Supports(path) || MediaFormats.IsImage(path) || MediaFormats.IsAudioVideo(path) || SearchQuery.IsCode(path))
            return true;
        var ext = Path.GetExtension(path);
        return ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".ico", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".docx", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".odt", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".m4v", StringComparison.OrdinalIgnoreCase)
            || PreviewableTextExtensions.Contains(ext);
    }

    // No disk access here: this runs on every selection change on the UI thread.
    // A changed file reaches the card through its new index preview text.
    string SelectionCardSignature(ResultItem item) => PreviewSignature(item);
    sealed record CardFileFacts(bool Exists, long Length, DateTime LastWriteLocal, long Stamp, string Extension);

    static CardFileFacts ReadCardFacts(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (info.Exists) return new(true, info.Length, info.LastWriteTime, info.LastWriteTimeUtc.Ticks, info.Extension);
            return new(Directory.Exists(path), -1, default, -1, "");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return new(false, -1, default, -1, "");
        }
    }

    string PreviewSignature(ResultItem item) => item.Hit.Path + "\n" + QueryBox.Text + "\n" + item.Hit.Preview;

    async Task ShowPreview()
    {
        if (previewOpen) { ClosePreview(); return; }
        if (Results.SelectedItem is not ResultItem item || item.Hit.Kind is not (HitKinds.File or HitKinds.App or HitKinds.Folder))
        {
            Notify(UiText.Get(UiStrings.SelectApplicationFileView));
            return;
        }
        if (item.Hit.Kind != HitKinds.File) { ShowResultDetails(item); return; }
        if (!await EnsureIndexReady() || !await Task.Run(() => store.CanAccessPath(item.Hit.Path)))
        {
            Notify(UiText.Get(UiStrings.FileNoLongerAvailable));
            return;
        }
        string requested = PreviewSignature(item);
        if ((!LocalHtmlDocument.Supports(item.Hit.Path) && !await EnsureIndexReady()) || !IsVisible || Results.SelectedItem is not ResultItem current || PreviewSignature(current) != requested) return;
        previewCardCancellation?.Cancel();
        previewOpen = true;
        OpenPreviewPanel();
        var signature = PreviewSignature(item);
        if (preview is not null && previewSignature == signature)
        {
            PreviewHost.Children.Clear();
            PreviewHost.Children.Add(preview);
            preview.ResumePlayback();
            preview.Focus();
            return;
        }
        preview?.Dispose();
        preview = new PreviewView(settings);
        previewPath = item.Hit.Path;
        previewSignature = signature;
        var view = preview;
        view.CloseRequested += ClosePreview;
        view.MaximizeRequested += () => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        PreviewHost.Children.Clear();
        PreviewHost.Children.Add(view);
        view.Focus();
        await view.Load(item.Hit, store, SearchQuery.Parse(QueryBox.Text).Text);
    }

    void RefreshSelectionPreview()
    {
        if (previewOpen || webVisible || internalPageOpen) return;
        if (Results.SelectedItem is not ResultItem { Hit.Kind: HitKinds.File })
        {
            preview?.Dispose();
            preview = null;
            previewPath = previewSignature = null;
            HidePreviewCard();
            return;
        }
        if (Results.SelectedItem is ResultItem selected && PreviewHost.Visibility == Visibility.Visible && selectionCardSignature == SelectionCardSignature(selected)) return;
        if (!previewTimerReady)
        {
            previewTimerReady = true;
            previewSelectionTimer.Tick += async (_, _) =>
            {
                previewSelectionTimer.Stop();
                if (!previewOpen && !webVisible && !internalPageOpen && !exiting) await ShowSelectionCard();
            };
        }
        previewSelectionTimer.Stop();
        previewSelectionTimer.Start();
    }

    void OpenPreviewPanel()
    {
        PreviewColumn.Width = new GridLength(0);
        Grid.SetColumn(PreviewHost, 0);
        Grid.SetColumnSpan(PreviewHost, 2);
        PreviewHost.Visibility = Visibility.Visible;
        showSuggestions = true;
        UpdateLauncherLayout();
        LauncherPanel.Visibility = Visibility.Collapsed;
        ScoutMotion.Reveal(PreviewHost);
    }

    internal void PausePreviewUpdates() { previewSelectionTimer.Stop(); previewCardCancellation?.Cancel(); preview?.PausePlayback(); }

    internal void HidePreviewCard()
    {
        previewSelectionTimer.Stop();
        previewCardCancellation?.Cancel();
        selectionCardSignature = null;
        PreviewHost.Visibility = Visibility.Collapsed;
        PreviewColumn.Width = new GridLength(0);
    }

    async Task ShowSelectionCard()
    {
        previewCardCancellation?.Cancel();
        previewCardCancellation?.Dispose();
        var tokenSource = previewCardCancellation = new CancellationTokenSource();
        var token = tokenSource.Token;
        if (Results.SelectedItem is not ResultItem item || item.Hit.Kind != HitKinds.File || compact || webVisible || internalPageOpen)
        {
            HidePreviewCard();
            return;
        }
        string parsedQuery = SearchQuery.Parse(QueryBox.Text).Text;
        bool allowed;
        try { allowed = await EnsureIndexReady() && await Task.Run(() => store.CanAccessPath(item.Hit.Path), token); }
        catch (OperationCanceledException) { return; }
        catch { allowed = false; }
        if (token.IsCancellationRequested || !ReferenceEquals(Results.SelectedItem, item)) return;
        if (!allowed) { HidePreviewCard(); return; }

        IndexedContentEvidence? evidence = null;
        var facts = await Task.Run(() => ReadCardFacts(item.Hit.Path), CancellationToken.None);
        if (token.IsCancellationRequested || !ReferenceEquals(Results.SelectedItem, item)) return;
        try { evidence = await Task.Run(() => store.ContentEvidenceFor(item.Hit.Path, item.Hit.Preview), token); }
        catch (OperationCanceledException) { return; }
        catch { /* Missing metadata must not hide an otherwise eligible file. */ }
        if (token.IsCancellationRequested || !ReferenceEquals(Results.SelectedItem, item)) return;

        if (previewSignature != PreviewSignature(item))
        {
            preview?.Dispose();
            preview = null;
            previewPath = null;
            previewSignature = null;
        }
        previewCardBuilds++;
        selectionCardSignature = SelectionCardSignature(item);
        Grid.SetColumn(PreviewHost, 1);
        Grid.SetColumnSpan(PreviewHost, 1);
        PreviewColumn.Width = new GridLength(.82, GridUnitType.Star);
        PreviewHost.Children.Clear();
        PreviewHost.Visibility = Visibility.Visible;

        var panel = new StackPanel { Margin = new Thickness(16, 16, 12, 12) };
        bool isPdf = Path.GetExtension(item.Hit.Path).Equals(".pdf", StringComparison.OrdinalIgnoreCase);
        bool isVideo = IsVideoExtension(item.Hit.Path);
        int? knownPdfPage = isPdf ? item.Hit.Media?.Page ?? evidence?.Units.FirstOrDefault(u => u.Page.HasValue)?.Page : null;
        double? matchedMediaSecond = item.Hit.Media?.StartSeconds ?? evidence?.Media.FirstOrDefault(m => m.StartSeconds.HasValue)?.StartSeconds;
        double? videoThumbnailSecond = isVideo ? matchedMediaSecond ?? 1.0 : null;
        int? codeLine = item.Hit.Code?.StartLine;

        var image = new Image
        {
            MaxHeight = 204,
            Stretch = Stretch.Uniform,
            StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        image.SetBinding(Image.SourceProperty, new Binding(nameof(ResultItem.Icon)) { Source = item });

        var thumbFrame = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8),
            MaxHeight = 220,
            MinHeight = 84,
            ClipToBounds = true,
            Margin = new Thickness(0, 0, 0, 10),
            Child = image
        }.UseTheme(Border.BackgroundProperty, "PreviewCanvasBrush").UseTheme(Border.BorderBrushProperty, "BorderBrush");
        panel.Children.Add(thumbFrame);

        TextBlock? thumbCaption = null;
        if (isPdf)
        {
            int initialPage = knownPdfPage is int p && p > 0 ? p : 1;
            thumbCaption = new TextBlock
            {
                Text = initialPage > 1 ? UiText.Get(UiStrings.ThumbnailMatchedPage, initialPage) : UiText.Get(UiStrings.ThumbnailFirstPage),
                FontSize = 11,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, -4, 0, 10)
            }.UseTheme(TextBlock.ForegroundProperty, "Muted");
            panel.Children.Add(thumbCaption);
        }
        else if (isVideo && videoThumbnailSecond is double ts)
        {
            thumbCaption = new TextBlock
            {
                Text = UiText.Get(UiStrings.ThumbnailVideoFrame, MediaChannels.Clock(ts)),
                FontSize = 11,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, -4, 0, 10)
            }.UseTheme(TextBlock.ForegroundProperty, "Muted");
            panel.Children.Add(thumbCaption);
        }

        panel.Children.Add(new TextBlock { Text = item.Title, FontSize = 17, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock { Text = item.Hit.Path, TextWrapping = TextWrapping.Wrap, FontSize = 11.5, Margin = new Thickness(0, 6, 0, 0) }.UseTheme(TextBlock.ForegroundProperty, "Muted"));

        if (facts.Length >= 0)
        {
            string extLabel = facts.Extension.TrimStart('.').ToUpperInvariant();
            string metaText = string.IsNullOrEmpty(extLabel)
                ? $"{FormatPreviewSize(facts.Length)} · {facts.LastWriteLocal:g}"
                : $"{extLabel} · {FormatPreviewSize(facts.Length)} · {facts.LastWriteLocal:g}";
            panel.Children.Add(new TextBlock { Text = metaText, TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 4, 0, 0) }.UseTheme(TextBlock.ForegroundProperty, "Muted"));
        }

        var pillsPanel = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        void RefreshPills(int? pdfPage, int? resolvedCodeLine)
        {
            pillsPanel.Children.Clear();
            foreach (var (label, primary) in BuildMatchReasonPills(item, evidence, parsedQuery, isPdf, pdfPage, isVideo, matchedMediaSecond, resolvedCodeLine))
                pillsPanel.Children.Add(CreateReasonPill(label, primary));
            pillsPanel.Visibility = pillsPanel.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        RefreshPills(knownPdfPage, codeLine);
        panel.Children.Add(pillsPanel);

        if (evidence is not null && item.Hit.Media is null)
        {
            var coverage = evidence.State switch
            {
                "changed" => UiText.Get(UiStrings.FileChangedTextPending),
                "needs_refresh" => UiText.Get(UiStrings.PreviousTextExtractionPending),
                "legacy" => UiText.Get(UiStrings.LegacyTextCoverageWas),
                "evidence_invalid" => UiText.Get(UiStrings.MatchLocationUnavailable),
                "current" when evidence.Coverage == "Partial" => UiText.Get(UiStrings.ContentPartiallyAnalyzed),
                "current" when evidence.Coverage is "Skipped" or "Unsupported" => UiText.Get(UiStrings.ContentNotAnalyzedYet),
                "current" when evidence.Coverage == "Empty" => UiText.Get(UiStrings.NoTextFoundAnalyzed),
                _ => ""
            };
            if (!string.IsNullOrWhiteSpace(coverage))
                panel.Children.Add(new TextBlock { Text = coverage, TextWrapping = TextWrapping.Wrap, FontSize = 11, Margin = new Thickness(0, 6, 0, 0) }.UseTheme(TextBlock.ForegroundProperty, "Muted"));
        }

        panel.Children.Add(BuildHighlightedExcerptBlock(item.Hit, parsedQuery));

        bool canPreview = OpensInPreview(item.Hit);
        var buttons = new WrapPanel { Margin = new Thickness(0, 16, 0, 0) };
        var expand = new Button
        {
            Content = canPreview ? UiText.Get(UiStrings.PreviewEnterButton) : UiText.Get(UiStrings.Information),
            Margin = new Thickness(0, 0, 6, 6)
        };
        if (canPreview)
        {
            expand.SetResourceReference(FrameworkElement.StyleProperty, "PrimaryButton");
            expand.FontSize = 12;
            expand.Padding = new Thickness(12, 7, 12, 7);
        }
        expand.Click += async (_, _) => await ShowPreview();
        buttons.Children.Add(expand);

        var open = new Button { Content = UiText.Get(UiStrings.ActionOpen), Margin = new Thickness(0, 0, 6, 6) };
        if (canPreview)
        {
            open.SetResourceReference(FrameworkElement.StyleProperty, "SecondaryButton");
            open.FontSize = 12;
            open.Padding = new Thickness(12, 7, 12, 7);
            open.ToolTip = UiText.Get(UiStrings.OpenWithDefaultApp);
            open.Click += (_, _) =>
            {
                try
                {
                    BrandMascot.Launch();
                    Launcher.Open(item.Hit.Path);
                    Remember(item);
                    Hide();
                }
                catch (Exception ex) { Notify(ex.Message); }
            };
        }
        else
        {
            open.Click += async (_, _) => await ExecuteItem(item);
        }
        buttons.Children.Add(open);

        if (facts.Exists)
        {
            var location = new Button { Content = UiText.Get(UiStrings.ShowLocation), Margin = new Thickness(0, 0, 6, 6) };
            if (canPreview)
            {
                location.SetResourceReference(FrameworkElement.StyleProperty, "SecondaryButton");
                location.FontSize = 12;
                location.Padding = new Thickness(12, 7, 12, 7);
            }
            location.Click += (_, _) =>
            {
                try { Launcher.Reveal(item.Hit.Path); }
                catch (Exception ex) { Notify(ex.Message); }
            };
            buttons.Children.Add(location);
        }
        panel.Children.Add(buttons);
        PreviewHost.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });

        if (codeLine is null && SearchQuery.IsCode(item.Hit.Path) && facts.Exists && facts.Length is > 0 and <= 512L * 1024 && !string.IsNullOrWhiteSpace(item.Hit.Preview))
        {
            try
            {
                var locatedCode = await Task.Run(() =>
                {
                    using var stream = new FileStream(item.Hit.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var reader = new StreamReader(stream);
                    var buffer = new char[120_000];
                    int read = reader.ReadBlock(buffer, 0, buffer.Length);
                    return CodeEvidence.Locate(item.Hit.Path, new string(buffer, 0, read), item.Hit.Preview);
                }, token);
                if (token.IsCancellationRequested || !ReferenceEquals(Results.SelectedItem, item)) return;
                if (locatedCode is not null)
                {
                    codeLine = locatedCode.StartLine;
                    RefreshPills(knownPdfPage, codeLine);
                }
            }
            catch (OperationCanceledException) { return; }
            catch { /* Optional line number lookup must not block the card. */ }
        }

        PdfEvidencePage? pdfEvidence = null;
        if (isPdf && facts.Exists)
        {
            if (item.Hit.Media is { Page: int ocrPage, Region: MediaRegion region })
            {
                pdfEvidence = new(ocrPage, region.BitmapWidth, region.BitmapHeight, [new(region.X, region.Y, region.Width, region.Height)], UiText.Get(UiStrings.OCRPage) + ocrPage);
            }
            else if (!Regex.IsMatch(parsedQuery.Trim(), @"^\.[\p{L}\p{N}]{1,12}$"))
            {
                string fragment = item.Hit.Media?.Channel == "pdf_visual"
                    || item.Hit.Preview.StartsWith("Texto PDF · página ", StringComparison.Ordinal)
                    || item.Hit.Preview.StartsWith("Texto OCR de página · página ", StringComparison.Ordinal)
                    ? "" : item.Hit.Preview;
                if (!string.IsNullOrWhiteSpace(fragment) || (knownPdfPage.HasValue && !string.IsNullOrWhiteSpace(parsedQuery)))
                {
                    try
                    {
                        pdfEvidence = await Task.Run(() => PdfEvidence.Locate(item.Hit.Path, fragment, parsedQuery, token, knownPdfPage), token);
                    }
                    catch (OperationCanceledException) { return; }
                    catch { pdfEvidence = null; }
                    if (token.IsCancellationRequested || !ReferenceEquals(Results.SelectedItem, item)) return;
                }
            }
        }

        int targetPdfPage = isPdf ? (pdfEvidence is { Page: > 0 } ? pdfEvidence.Page : knownPdfPage is > 0 ? knownPdfPage.Value : 1) : 1;
        if (isPdf && thumbCaption is not null)
        {
            thumbCaption.Text = targetPdfPage > 1 ? UiText.Get(UiStrings.ThumbnailMatchedPage, targetPdfPage) : UiText.Get(UiStrings.ThumbnailFirstPage);
            if (pdfEvidence is { Page: > 0 } && pdfEvidence.Page != knownPdfPage)
                RefreshPills(pdfEvidence.Page, codeLine);
        }

        try
        {
            int pageIndex = isPdf ? Math.Max(0, targetPdfPage - 1) : 0;
            long stamp = facts.Stamp;
            if (!TryGetCachedThumbnail(item.Hit.Path, stamp, pageIndex, videoThumbnailSecond, out var bitmap) || bitmap is null)
                bitmap = await LoadThumbnail(item.Hit.Path, pageIndex, token, videoThumbnailSecond, stamp);
            if (token.IsCancellationRequested || !ReferenceEquals(Results.SelectedItem, item) || bitmap is null) return;

            BindingOperations.ClearBinding(image, Image.SourceProperty);
            image.Source = bitmap;
            if (isPdf && pdfEvidence is { Boxes.Count: > 0, Width: > 1, Height: > 1 })
                ApplyPdfThumbnailWithHighlights(thumbFrame, image, pdfEvidence);
        }
        catch (OperationCanceledException) { }
        catch { /* The result card remains useful if its thumbnail cannot load. */ }
    }

    static void ApplyPdfThumbnailWithHighlights(Border thumbFrame, Image image, PdfEvidencePage pdfEvidence)
    {
        thumbFrame.Child = null;
        image.MaxHeight = double.PositiveInfinity;
        image.Stretch = Stretch.Fill;
        image.StretchDirection = StretchDirection.Both;

        var accentColor = Application.Current?.TryFindResource("Accent") is SolidColorBrush accentBrush
            ? accentBrush.Color
            : Color.FromRgb(66, 156, 255);
        var fill = new SolidColorBrush(Color.FromArgb(88, accentColor.R, accentColor.G, accentColor.B));
        fill.Freeze();
        var stroke = new SolidColorBrush(Color.FromArgb(204, accentColor.R, accentColor.G, accentColor.B));
        stroke.Freeze();

        var overlay = new Canvas
        {
            Width = pdfEvidence.Width,
            Height = pdfEvidence.Height,
            IsHitTestVisible = false
        };
        double strokeWidth = Math.Max(1.0, pdfEvidence.Width / 240.0);
        double radius = Math.Max(1.5, pdfEvidence.Width / 250.0);
        foreach (var box in pdfEvidence.Boxes)
        {
            var rect = new Rectangle
            {
                Width = Math.Max(2.0, box.Width),
                Height = Math.Max(2.0, box.Height),
                Fill = fill,
                Stroke = stroke,
                StrokeThickness = strokeWidth,
                RadiusX = radius,
                RadiusY = radius
            };
            Canvas.SetLeft(rect, box.X);
            Canvas.SetTop(rect, box.Y);
            overlay.Children.Add(rect);
        }

        var pageSurface = new Grid { Width = pdfEvidence.Width, Height = pdfEvidence.Height };
        pageSurface.Children.Add(image);
        pageSurface.Children.Add(overlay);

        thumbFrame.Child = new Viewbox
        {
            Stretch = Stretch.Uniform,
            MaxHeight = 204,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = pageSurface
        };
    }

    static Border CreateReasonPill(string text, bool primary)
    {
        var label = new TextBlock
        {
            Text = text,
            FontSize = 11,
            FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal
        }.UseTheme(TextBlock.ForegroundProperty, primary ? "Accent" : "Ink");

        return new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 3, 8, 3),
            Margin = new Thickness(0, 0, 6, 6),
            Child = label
        }.UseTheme(Border.BackgroundProperty, primary ? "AccentSoft" : "RaisedBrush")
         .UseTheme(Border.BorderBrushProperty, primary ? "FocusBrush" : "BorderBrush");
    }

    static List<(string Label, bool Primary)> BuildMatchReasonPills(
        ResultItem item,
        IndexedContentEvidence? evidence,
        string parsedQuery,
        bool isPdf,
        int? matchedPdfPage,
        bool isVideo,
        double? mediaSecond,
        int? codeLine)
    {
        var pills = new List<(string Label, bool Primary)>(4);

        bool isSemantic = item.Group == ResultGroups.ByMeaning
            || item.Hit.Project.Contains("significado", StringComparison.OrdinalIgnoreCase);
        if (isSemantic)
        {
            pills.Add((UiText.Get(UiStrings.PillReasonSemantic), true));
        }
        else if (!string.IsNullOrWhiteSpace(item.Hit.Preview) && !FilenameMatchesAllTerms(item.Hit.Path, parsedQuery))
        {
            pills.Add((UiText.Get(UiStrings.PillReasonExactText), true));
        }
        else if (item.Hit.Kind == HitKinds.File)
        {
            pills.Add((UiText.Get(UiStrings.PillReasonName), true));
        }

        if (isPdf && matchedPdfPage is int page && page > 0)
        {
            pills.Add((UiText.Get(UiStrings.PillReasonPdfPage, page), false));
        }
        if (SearchQuery.IsCode(item.Hit.Path))
        {
            pills.Add((codeLine is int ln ? UiText.Get(UiStrings.PillReasonCodeLine, ln) : UiText.Get(UiStrings.PillReasonCode), false));
        }

        string? channel = item.Hit.Media?.Channel;
        if (channel is "ocr" or "image_ocr")
        {
            pills.Add((UiText.Get(UiStrings.PillReasonImageOcr), false));
        }
        else if (channel == "image_visual")
        {
            pills.Add((UiText.Get(UiStrings.PillReasonImageVisual), false));
        }

        if (mediaSecond is double sec && double.IsFinite(sec))
        {
            string clock = MediaChannels.Clock(sec);
            var moment = channel == "video_frame"
                ? UiText.Get(UiStrings.PillReasonVideoFrame, clock)
                : isVideo
                    ? UiText.Get(UiStrings.PillReasonVideoMoment, clock)
                    : UiText.Get(UiStrings.PillReasonAudioMoment, clock);
            pills.Add((moment, false));
        }

        return pills;
    }

    static bool FilenameMatchesAllTerms(string path, string parsedQuery)
    {
        var tokens = ExtractHighlightTokens(parsedQuery);
        if (tokens.Length == 0) return true;
        string name = Ranking.Normalize(Path.GetFileNameWithoutExtension(path));
        foreach (var token in tokens)
        {
            if (!name.Contains(Ranking.Normalize(token), StringComparison.Ordinal)) return false;
        }
        return true;
    }

    static string[] ExtractHighlightTokens(string parsedQuery)
    {
        if (string.IsNullOrWhiteSpace(parsedQuery)) return [];
        return Regex.Matches(parsedQuery, @"[\p{L}\p{N}]{2,}")
            .Select(m => m.Value)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(t => t.Length)
            .Take(12)
            .ToArray();
    }

    static TextBlock BuildHighlightedExcerptBlock(Hit hit, string parsedQuery)
    {
        var block = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            LineHeight = 18,
            Margin = new Thickness(0, 10, 0, 0)
        }.UseTheme(TextBlock.ForegroundProperty, "Ink");

        string raw = ResultText.Preview(hit);
        if (string.IsNullOrWhiteSpace(raw))
        {
            block.UseTheme(TextBlock.ForegroundProperty, "Muted");
            block.Inlines.Add(new Run(UiText.Get(UiStrings.ExpandReadFileContents)));
            return block;
        }

        string cleaned = CleanPreviewExcerpt(raw, 360);
        var tokens = ExtractHighlightTokens(parsedQuery);
        if (tokens.Length == 0)
        {
            block.Inlines.Add(new Run(cleaned));
            return block;
        }

        var compare = CultureInfo.InvariantCulture.CompareInfo;
        const CompareOptions options = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
        int cursor = 0;
        while (cursor < cleaned.Length)
        {
            int bestIndex = -1;
            int bestLength = 0;
            foreach (string token in tokens)
            {
                int found = compare.IndexOf(cleaned, token, cursor, options);
                if (found >= 0 && (bestIndex < 0 || found < bestIndex || (found == bestIndex && token.Length > bestLength)))
                {
                    bestIndex = found;
                    bestLength = token.Length;
                }
            }
            if (bestIndex < 0)
            {
                block.Inlines.Add(new Run(cleaned[cursor..]));
                break;
            }
            if (bestIndex > cursor)
                block.Inlines.Add(new Run(cleaned[cursor..bestIndex]));

            int length = Math.Min(bestLength, cleaned.Length - bestIndex);
            var highlighted = new Run(cleaned.Substring(bestIndex, length)) { FontWeight = FontWeights.SemiBold };
            highlighted.SetResourceReference(TextElement.ForegroundProperty, "Accent");
            highlighted.SetResourceReference(TextElement.BackgroundProperty, "AccentSoft");
            block.Inlines.Add(highlighted);
            cursor = bestIndex + length;
        }
        return block;
    }

    static string CleanPreviewExcerpt(string text, int maxChars)
    {
        string cleaned = Regex.Replace(text, @"\[(?:Página|Page)\s+\d+\]", " ", RegexOptions.IgnoreCase);
        cleaned = cleaned.Replace("[...]", "…", StringComparison.Ordinal).Replace("[…]", "…", StringComparison.Ordinal);
        cleaned = Regex.Replace(cleaned, @"\s+", " ").Trim();
        if (cleaned.Length <= maxChars) return cleaned;
        int cut = cleaned.LastIndexOf(' ', maxChars);
        if (cut < maxChars / 2) cut = maxChars;
        if (cut > 0 && cut < cleaned.Length && char.IsHighSurrogate(cleaned[cut - 1])) cut--;
        return cleaned[..cut].TrimEnd() + "…";
    }

    static string FormatPreviewSize(long bytes) =>
        bytes >= 1024L * 1024 * 1024 ? $"{bytes / (1024.0 * 1024 * 1024):0.#} GB"
        : bytes >= 1024 * 1024 ? $"{bytes / (1024.0 * 1024):0.#} MB"
        : bytes >= 1024 ? $"{bytes / 1024.0:0.#} KB"
        : $"{bytes} B";

    void ShowResultDetails(ResultItem item)
    {
        previewCardCancellation?.Cancel();
        preview?.Dispose();
        preview = null;
        previewPath = item.Hit.Path;
        previewSignature = PreviewSignature(item);
        previewOpen = true;
        PreviewHost.Children.Clear();
        OpenPreviewPanel();
        var panel = new StackPanel { Margin = new Thickness(24) };
        var close = new Button { Content = UiText.Get(UiStrings.BackEsc), HorizontalAlignment = HorizontalAlignment.Right };
        close.Click += (_, _) => ClosePreview();
        panel.Children.Add(close);
        var icon = new Image { Width = 72, Height = 72, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 18, 0, 16) };
        icon.SetBinding(Image.SourceProperty, new Binding(nameof(ResultItem.Icon)) { Source = item });
        panel.Children.Add(icon);
        panel.Children.Add(new TextBlock { Text = item.Title, FontSize = 22, TextWrapping = TextWrapping.Wrap });
        void Detail(UiString label, string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            panel.Children.Add(new TextBlock { Text = UiText.Get(label), FontSize = 11, Margin = new Thickness(0, 16, 0, 5) }.UseTheme(TextBlock.ForegroundProperty, "Muted"));
            panel.Children.Add(new TextBox { Text = value, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Background = Brushes.Transparent, Padding = new Thickness(0), BorderThickness = new Thickness(0) });
        }
        Detail(UiStrings.Type, item.Kind);
        Detail(UiStrings.Location, item.Hit.Path);
        if (item.Hit.Kind == HitKinds.App)
        {
            try
            {
                var metadata = ShortcutMetadata.Read(item.Hit.Path);
                if (!string.Equals(metadata.Target, item.Hit.Path, StringComparison.OrdinalIgnoreCase)) Detail(UiStrings.Target, metadata.Target);
            }
            catch { /* Optional detail: arbitrary .lnk files can fail shell-link parsing in many ways. */ }
        }
        Detail(UiStrings.Information, ResultText.Preview(item.Hit));
        var open = new Button { Content = UiText.Get(UiStrings.ActionOpen), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 20, 0, 0) };
        open.Click += async (_, _) => await ExecuteItem(item);
        panel.Children.Add(open);
        PreviewHost.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
    }

    void ClosePreview()
    {
        // Always release the expanded view: keeping it paused retained the PDF
        // document, decoded bitmaps and the media element after closing.
        previewSelectionTimer.Stop();
        previewCardCancellation?.Cancel();
        previewOpen = false;
        preview?.Dispose();
        preview = null;
        previewPath = previewSignature = null;
        PreviewHost.Children.Clear();
        PreviewHost.Visibility = Visibility.Collapsed;
        PreviewColumn.Width = new GridLength(0);
        Grid.SetColumn(PreviewHost, 1);
        Grid.SetColumnSpan(PreviewHost, 1);
        if (!webVisible) LauncherPanel.Visibility = Visibility.Visible;
        UpdateLauncherLayout();
        QueryBox.Focus();
        if (IsVisible && !webVisible && !internalPageOpen) RefreshSelectionPreview();
    }
}

internal static class PreviewThumbnail
{
    internal static Task<BitmapSource?> Load(string path, CancellationToken token) =>
        Load(path, token, null);

    internal static async Task<BitmapSource?> Load(string path, CancellationToken token, MediaArtifact? ffmpeg)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        // PDFs and video frames are rendered out of process by MainWindow.LoadThumbnail.
        if (extension == ".pdf") return null;
        if (HeifImage.IsHeif(path))
        {
            if (ffmpeg is not { IsConfigured: true }) return null;
            string work = Path.Combine(Path.GetTempPath(), "Scout-heif-thumb-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            string png = Path.Combine(work, "thumb.png");
            try
            {
                var info = await Task.Run(() => new FileInfo(path), token);
                if (!info.Exists || info.Length > 40L * 1024 * 1024) return null;
                await HeifImage.ToPngAsync(ffmpeg, path, png, 360, token);
                byte[] bytes = await File.ReadAllBytesAsync(png, token);
                return await MainWindow.DecodePngBytesAsync(bytes, 360, token);
            }
            finally
            {
                try { File.Delete(png); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                try { Directory.Delete(work); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
        if (extension is not (".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".tif" or ".tiff" or ".ico" or ".webp")) return null;
        // The size check touches the disk too: keep it off the UI thread.
        return await Task.Run(() => new FileInfo(path).Length > 40L * 1024 * 1024 ? (BitmapSource?)null : BoundedPreviewImage.Load(path, 360, token).Bitmap, token);
    }
}
