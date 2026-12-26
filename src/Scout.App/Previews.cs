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
    readonly DispatcherTimer previewSelectionTimer = new() { Interval = TimeSpan.FromMilliseconds(180) };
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
            || ext.Equals(".pptx", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".xlsx", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".m4v", StringComparison.OrdinalIgnoreCase)
            || PreviewableTextExtensions.Contains(ext)
            || (ShellPreviewHost.IsLegacyBinaryOfficeExtension(ext) && ShellPreviewHost.HasRegisteredHandler(ext));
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
        bool isFile = item.Hit.Kind == HitKinds.File, ready = item.Hit.Kind == HitKinds.App || await EnsureIndexReady();
        // Without the index it is not known which folders can be shown.
        if (!ready && !isFile) { ShowResultDetails(item); return; }
        if (isFile && (!ready || !await Task.Run(() => store.CanAccessPath(item.Hit.Path))))
        {
            Notify(UiText.Get(UiStrings.FileNoLongerAvailable));
            return;
        }
        string requested = PreviewSignature(item);
        if ((isFile && !LocalHtmlDocument.Supports(item.Hit.Path) && !await EnsureIndexReady()) || !IsVisible || Results.SelectedItem is not ResultItem current || PreviewSignature(current) != requested) return;
        await OpenPreview(item.Hit, PreviewSignature(item), isFile ? null : () => ExecuteItem(item).Observe("preview-open"));
    }

    /// <summary>Opens a file that Scout is allowed to read, whether or not it is in the results.</summary>
    /// <param name="open">What the open button does, when it is not opening the file itself.</param>
    async Task OpenPreview(Hit hit, string signature, Action? open = null)
    {
        previewCardCancellation?.Cancel();
        previewOpen = true;
        OpenPreviewPanel();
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
        previewPath = hit.Path;
        previewSignature = signature;
        var view = preview;
        view.CloseRequested += ClosePreview;
        if (open is not null) view.OpenRequested += open;
        view.MaximizeRequested += () => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        PreviewHost.Children.Clear();
        PreviewHost.Children.Add(view);
        view.Focus();
        await view.Load(hit, store, SearchQuery.Parse(QueryBox.Text).Text);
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
                if (previewOpen || webVisible || internalPageOpen || exiting) return;
                // Defer preview card construction only while typing or waiting on the initial lexical batch,
                // never while semantic search ("Consultando por significado...") is still refining results.
                if (searchTimer.IsEnabled || resultRefresh.AwaitingInitialDocuments)
                {
                    previewSelectionTimer.Start();
                    return;
                }
                await ShowSelectionCard();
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
        string ext = Path.GetExtension(item.Hit.Path).ToLowerInvariant();
        bool isPdf = ext == ".pdf";
        bool isWord = ext is ".docx" or ".odt";
        bool isPptx = ext == ".pptx";
        bool isXlsx = ext == ".xlsx";
        var syntaxLang = CodeSyntaxHighlighter.DetectLanguage(item.Hit.Path);
        bool isCode = SearchQuery.IsCode(item.Hit.Path) || syntaxLang != SyntaxLanguage.Plain;
        bool isVideo = IsVideoExtension(item.Hit.Path);

        int? knownPdfPage = isPdf ? item.Hit.Media?.Page ?? evidence?.Units.FirstOrDefault(u => u.Page.HasValue)?.Page : null;
        int? matchedSlide = isPptx ? PreviewView.ParseSlideNumberHint(item.Hit.Preview) ?? evidence?.Units.FirstOrDefault(u => u.Kind == "pptx_slide" && u.Page.HasValue)?.Page : null;
        string? matchedSheet = isXlsx ? PreviewView.ParseSheetNameHint(item.Hit.Preview) : null;
        int? matchedSheetRow = null;
        string? matchedWordSection = null;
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
        void RefreshPills(int? pdfPage, int? resolvedCodeLine, int? slideNum, string? sheetName, int? sheetRow, string? wordSection)
        {
            pillsPanel.Children.Clear();
            foreach (var (label, primary) in BuildMatchReasonPills(
                item, parsedQuery, isPdf, pdfPage, isVideo, matchedMediaSecond,
                isCode, resolvedCodeLine, isPptx, slideNum, isXlsx, sheetName, sheetRow, isWord, wordSection))
                pillsPanel.Children.Add(CreateReasonPill(label, primary));
            pillsPanel.Visibility = pillsPanel.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        RefreshPills(knownPdfPage, codeLine, matchedSlide, matchedSheet, matchedSheetRow, matchedWordSection);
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

        var excerptHost = new Border { Margin = new Thickness(0, 10, 0, 0) };
        excerptHost.Child = isCode && !string.IsNullOrWhiteSpace(item.Hit.Preview) && syntaxLang != SyntaxLanguage.Plain
            ? BuildInitialSyntaxExcerptCard(item.Hit, parsedQuery, syntaxLang)
            : BuildHighlightedExcerptBlock(item.Hit, parsedQuery);
        panel.Children.Add(excerptHost);

        bool canPreview = OpensInPreview(item.Hit);
        var buttons = new WrapPanel { Margin = new Thickness(0, 16, 0, 0) };
        var expand = new Button
        {
            Content = canPreview ? ButtonContent.WithKey(UiText.Get(UiStrings.MenuPreview), "↵") : UiText.Get(UiStrings.Information),
            Margin = new Thickness(0, 0, 8, 8)
        };
        if (canPreview)
        {
            expand.SetResourceReference(FrameworkElement.StyleProperty, "PrimaryButton");
            System.Windows.Automation.AutomationProperties.SetName(expand, UiText.Get(UiStrings.MenuPreview));
        }
        expand.Click += async (_, _) => await ShowPreview();
        buttons.Children.Add(expand);

        var open = new Button { Content = UiText.Get(UiStrings.ActionOpen), Margin = new Thickness(0, 0, 8, 8) };
        if (canPreview)
        {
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
            var location = new Button { Content = UiText.Get(UiStrings.ShowLocation), Margin = new Thickness(0, 0, 8, 8) };
            location.Click += (_, _) =>
            {
                try { Launcher.Reveal(item.Hit.Path); }
                catch (Exception ex) { Notify(ex.Message); }
            };
            buttons.Children.Add(location);
        }
        panel.Children.Add(buttons);
        PreviewHost.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });

        // Asynchronous structured / syntax-colored mini-card enrichment
        if (isCode && facts.Exists && facts.Length is > 0 and <= 512L * 1024)
        {
            try
            {
                var snippetInfo = await Task.Run(() => LocateCodeSnippetWindow(item.Hit, parsedQuery, syntaxLang, codeLine, token), token);
                if (token.IsCancellationRequested || !ReferenceEquals(Results.SelectedItem, item)) return;
                if (snippetInfo is not null)
                {
                    codeLine = snippetInfo.PrimaryLine;
                    RefreshPills(knownPdfPage, codeLine, matchedSlide, matchedSheet, matchedSheetRow, matchedWordSection);
                    excerptHost.Child = BuildCodeLinesCard(snippetInfo.Lines, snippetInfo.PrimaryLine, PreviewView.ExtractMatchTerms(item.Hit, parsedQuery));
                }
            }
            catch (OperationCanceledException) { return; }
            catch { /* Optional syntax snippet lookup must not block the card. */ }
        }
        else if (isWord && facts.Exists && facts.Length is > 0 and <= 32L * 1024 * 1024)
        {
            try
            {
                var wordData = await Task.Run(() => ExtractWordMiniSnippet(item.Hit, parsedQuery, token), token);
                if (token.IsCancellationRequested || !ReferenceEquals(Results.SelectedItem, item)) return;
                if (wordData is not null)
                {
                    matchedWordSection = wordData.SectionHeading;
                    RefreshPills(knownPdfPage, codeLine, matchedSlide, matchedSheet, matchedSheetRow, matchedWordSection);
                    if (wordData.MatchedBlock is not null)
                        excerptHost.Child = BuildWordMiniCard(wordData.MatchedBlock, wordData.SectionHeading, PreviewView.ExtractMatchTerms(item.Hit, parsedQuery));
                }
            }
            catch (OperationCanceledException) { return; }
            catch { /* Optional Word snippet must not block the card. */ }
        }
        else if (isPptx && facts.Exists && facts.Length is > 0 and <= 32L * 1024 * 1024)
        {
            try
            {
                var pptxData = await Task.Run(() => ExtractSlideMiniSnippet(item.Hit, parsedQuery, matchedSlide, token), token);
                if (token.IsCancellationRequested || !ReferenceEquals(Results.SelectedItem, item)) return;
                if (pptxData is not null)
                {
                    matchedSlide = pptxData.Slide.Number;
                    RefreshPills(knownPdfPage, codeLine, matchedSlide, matchedSheet, matchedSheetRow, matchedWordSection);
                    excerptHost.Child = BuildSlideMiniCard(pptxData.Slide, PreviewView.ExtractMatchTerms(item.Hit, parsedQuery));
                }
            }
            catch (OperationCanceledException) { return; }
            catch { /* Optional PowerPoint snippet must not block the card. */ }
        }
        else if (isXlsx && facts.Exists && facts.Length is > 0 and <= 32L * 1024 * 1024)
        {
            try
            {
                var xlsxData = await Task.Run(() => ExtractExcelMiniSnippet(item.Hit, parsedQuery, matchedSheet, token), token);
                if (token.IsCancellationRequested || !ReferenceEquals(Results.SelectedItem, item)) return;
                if (xlsxData is not null)
                {
                    matchedSheet = xlsxData.SheetName;
                    matchedSheetRow = xlsxData.RowNumber;
                    RefreshPills(knownPdfPage, codeLine, matchedSlide, matchedSheet, matchedSheetRow, matchedWordSection);
                    excerptHost.Child = BuildExcelMiniCard(xlsxData, PreviewView.ExtractMatchTerms(item.Hit, parsedQuery));
                }
            }
            catch (OperationCanceledException) { return; }
            catch { /* Optional Excel snippet must not block the card. */ }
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
                string fragment = MediaChannels.IsPdfCoveragePreview(item.Hit.Preview, item.Hit.Media?.Channel)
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
                RefreshPills(pdfEvidence.Page, codeLine, matchedSlide, matchedSheet, matchedSheetRow, matchedWordSection);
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

    sealed record MiniCodeLine(int LineNumber, string Text, IReadOnlyList<SyntaxSpan> Spans);
    sealed record MiniCodeWindow(int PrimaryLine, IReadOnlyList<MiniCodeLine> Lines);

    static MiniCodeWindow? LocateCodeSnippetWindow(Hit hit, string parsedQuery, SyntaxLanguage language, int? knownLine, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string body;
        using (var stream = new FileStream(hit.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var reader = new StreamReader(stream))
        {
            var buffer = new char[120_000];
            int read = reader.ReadBlock(buffer, 0, buffer.Length);
            body = new string(buffer, 0, read);
        }
        if (string.IsNullOrEmpty(body)) return null;

        string normalized = body.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        string[] lines = normalized.Split('\n');
        if (lines.Length == 0) return null;

        int? line = knownLine;
        if (line is null && SearchQuery.IsCode(hit.Path) && !string.IsNullOrWhiteSpace(hit.Preview))
        {
            line = CodeEvidence.Locate(hit.Path, normalized, hit.Preview)?.StartLine;
        }
        if (line is null && !string.IsNullOrWhiteSpace(hit.Preview))
        {
            string cleaned = hit.Preview.Replace("[", "", StringComparison.Ordinal).Replace("]", "", StringComparison.Ordinal);
            foreach (var fragment in cleaned.Split(['…'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string trimmed = fragment.Trim('.', ' ');
                if (trimmed.Length < 4) continue;
                line = PreviewView.FindFragmentLine(lines, trimmed);
                if (line.HasValue) break;
            }
        }
        var terms = PreviewView.ExtractMatchTerms(hit, parsedQuery);
        if (line is null && terms.Count > 0)
        {
            for (int i = 0; i < lines.Length; i++)
            {
                if (PreviewView.ContainsAnyTerm(lines[i], terms)) { line = i + 1; break; }
            }
        }
        if (line is null) return null;

        int anchor = Math.Clamp(line.Value, 1, lines.Length);
        int start = Math.Max(1, anchor - 1);
        int end = Math.Min(lines.Length, anchor + 3);
        var state = SyntaxLineState.Normal;
        var scratch = new List<SyntaxSpan>(16);
        if (language != SyntaxLanguage.Plain)
        {
            for (int pre = 1; pre < start; pre++)
                state = CodeSyntaxHighlighter.TokenizeLine(lines[pre - 1].AsSpan(), language, state, scratch);
        }
        var result = new List<MiniCodeLine>(end - start + 1);
        for (int n = start; n <= end; n++)
        {
            string raw = lines[n - 1];
            string display = raw.Length > 180 ? raw[..179] + "…" : raw;
            IReadOnlyList<SyntaxSpan> spans = language != SyntaxLanguage.Plain && raw.Length <= 4000
                ? CodeSyntaxHighlighter.TokenizeLine(display, language, ref state)
                : [];
            result.Add(new(n, display, spans));
        }
        return new(anchor, result);
    }

    static Border BuildInitialSyntaxExcerptCard(Hit hit, string parsedQuery, SyntaxLanguage language)
    {
        string cleaned = CleanPreviewExcerpt(ResultText.Preview(hit), 320);
        var terms = PreviewView.ExtractMatchTerms(hit, parsedQuery);
        var state = SyntaxLineState.Normal;
        var spans = CodeSyntaxHighlighter.TokenizeLine(cleaned, language, ref state);
        var (inactive, _, _) = PreviewView.CreateHighlightBrushes();

        var tb = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 11.5,
            LineHeight = 17
        }.UseTheme(TextBlock.ForegroundProperty, "Ink");
        PreviewView.AppendSyntaxHighlightedRuns(tb.Inlines, cleaned, spans, PreviewView.FindTermSpans(cleaned, terms), inactive, null);

        return new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 7, 10, 7),
            Child = tb
        }.UseTheme(Border.BackgroundProperty, "PreviewCanvasBrush")
         .UseTheme(Border.BorderBrushProperty, "BorderBrush");
    }

    static Border BuildCodeLinesCard(IReadOnlyList<MiniCodeLine> lines, int primaryLine, List<string> terms)
    {
        var (inactive, _, lineWash) = PreviewView.CreateHighlightBrushes();
        var stack = new StackPanel();
        var mono = new FontFamily("Consolas");
        int padWidth = lines.Max(l => l.LineNumber).ToString(CultureInfo.InvariantCulture).Length;

        foreach (var line in lines)
        {
            var tb = new TextBlock
            {
                TextWrapping = TextWrapping.NoWrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                FontFamily = mono,
                FontSize = 11.5,
                LineHeight = 17,
                Padding = new Thickness(4, 1, 4, 1)
            }.UseTheme(TextBlock.ForegroundProperty, "Ink");
            if (line.LineNumber == primaryLine) tb.Background = lineWash;

            var gutter = new Run(line.LineNumber.ToString(CultureInfo.InvariantCulture).PadLeft(padWidth) + " │ ") { FontFamily = mono };
            gutter.SetResourceReference(TextElement.ForegroundProperty, "Muted");
            tb.Inlines.Add(gutter);

            PreviewView.AppendSyntaxHighlightedRuns(tb.Inlines, line.Text, line.Spans, PreviewView.FindTermSpans(line.Text, terms), inactive, null);
            stack.Children.Add(tb);
        }

        return new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6, 5, 6, 5),
            ClipToBounds = true,
            Child = stack
        }.UseTheme(Border.BackgroundProperty, "PreviewCanvasBrush")
         .UseTheme(Border.BorderBrushProperty, "BorderBrush");
    }

    sealed record WordMiniData(string? SectionHeading, WordBlock? MatchedBlock);

    static WordMiniData? ExtractWordMiniSnippet(Hit hit, string parsedQuery, CancellationToken token)
    {
        var model = WordDocumentModel.Parse(hit.Path, maxBlocks: 250, maxChars: 60_000, token: token);
        if (model.Blocks.Count == 0) return null;

        string target = !string.IsNullOrWhiteSpace(hit.Preview) ? hit.Preview : parsedQuery;
        string? section = model.FindMatchingSection(target) ?? (!string.IsNullOrWhiteSpace(parsedQuery) ? model.FindMatchingSection(parsedQuery) : null);
        var terms = PreviewView.ExtractMatchTerms(hit, parsedQuery);

        WordBlock? matchedBlock = null;
        if (terms.Count > 0)
        {
            foreach (var block in model.Blocks)
            {
                if (PreviewView.ContainsAnyTerm(block.GetPlainText(), terms))
                {
                    matchedBlock = block;
                    break;
                }
            }
        }
        matchedBlock ??= model.Blocks.FirstOrDefault(b => b is not WordBlock.Heading) ?? model.Blocks[0];
        return new(section, matchedBlock);
    }

    static Border BuildWordMiniCard(WordBlock block, string? sectionHeading, List<string> terms)
    {
        var (inactive, _, _) = PreviewView.CreateHighlightBrushes();
        var stack = new StackPanel();
        if (!string.IsNullOrWhiteSpace(sectionHeading))
        {
            var sec = new TextBlock
            {
                Text = PreviewView.TruncateLabel(sectionHeading, 52),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 4),
                TextTrimming = TextTrimming.CharacterEllipsis
            }.UseTheme(TextBlock.ForegroundProperty, "Accent");
            stack.Children.Add(sec);
        }

        var tb = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            LineHeight = 18,
            MaxHeight = 94,
            TextTrimming = TextTrimming.CharacterEllipsis
        }.UseTheme(TextBlock.ForegroundProperty, "Ink");

        IReadOnlyList<RichRun> runs = block switch
        {
            WordBlock.Heading h => h.Runs,
            WordBlock.Paragraph p => p.Runs,
            WordBlock.ListItem l => new RichRun[] { new(l.Numbered ? "1. " : "• ", Bold: true) }.Concat(l.Runs).ToArray(),
            WordBlock.Table t => BuildTablePreviewRuns(t, terms),
            _ => []
        };
        PreviewView.AppendRichRuns(tb.Inlines, runs, terms, inactive, null, new FontFamily("Consolas"));
        stack.Children.Add(tb);

        return new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 7, 10, 7),
            Child = stack
        }.UseTheme(Border.BackgroundProperty, "RaisedBrush")
         .UseTheme(Border.BorderBrushProperty, "BorderBrush");
    }

    static IReadOnlyList<RichRun> BuildTablePreviewRuns(WordBlock.Table table, List<string> terms)
    {
        if (table.Rows.Count == 0) return [];
        var matchingRow = table.Rows.FirstOrDefault(r => r.Any(c => PreviewView.ContainsAnyTerm(WordDocumentModel.JoinRuns(c), terms)))
            ?? table.Rows[0];
        var result = new List<RichRun>();
        for (int i = 0; i < Math.Min(matchingRow.Count, 5); i++)
        {
            if (i > 0) result.Add(new("  |  "));
            result.AddRange(matchingRow[i]);
        }
        return result;
    }

    sealed record SlideMiniData(SlideModel Slide);

    static SlideMiniData? ExtractSlideMiniSnippet(Hit hit, string parsedQuery, int? knownSlide, CancellationToken token)
    {
        var model = PresentationModel.Parse(hit.Path, maxSlides: 80, maxChars: 60_000, token: token);
        if (model.Slides.Count == 0) return null;

        SlideModel? slide = knownSlide is int n ? model.Slides.FirstOrDefault(s => s.Number == n) : null;
        slide ??= model.FindMatchingSlide(!string.IsNullOrWhiteSpace(hit.Preview) ? hit.Preview : parsedQuery);
        if (slide is null && !string.IsNullOrWhiteSpace(parsedQuery))
            slide = model.FindMatchingSlide(parsedQuery);
        slide ??= model.Slides[0];
        return new(slide);
    }

    static Border BuildSlideMiniCard(SlideModel slide, List<string> terms)
    {
        var (inactive, _, _) = PreviewView.CreateHighlightBrushes();
        var uiFont = Application.Current.TryFindResource("UiFont") as FontFamily ?? new FontFamily("Segoe UI");
        var stack = new StackPanel();

        if (!string.IsNullOrWhiteSpace(slide.Title))
        {
            var title = BuildInlineHighlightedBlock(PreviewView.TruncateLabel(slide.Title, 80), terms, 12.5, FontWeights.SemiBold, uiFont, inactive);
            title.Margin = new Thickness(0, 0, 0, 4);
            stack.Children.Add(title);
        }

        string? bodyText = slide.Bullets.FirstOrDefault(b => PreviewView.ContainsAnyTerm(b, terms))
            ?? (PreviewView.ContainsAnyTerm(slide.Notes, terms) ? slide.Notes : null)
            ?? slide.Tables.SelectMany(r => r).FirstOrDefault(c => PreviewView.ContainsAnyTerm(c, terms))
            ?? slide.Bullets.FirstOrDefault()
            ?? (!string.IsNullOrWhiteSpace(slide.Notes) ? slide.Notes : null);

        if (!string.IsNullOrWhiteSpace(bodyText))
        {
            string line = (slide.Bullets.Contains(bodyText) ? "• " : "") + PreviewView.TruncateLabel(bodyText, 240);
            stack.Children.Add(BuildInlineHighlightedBlock(line, terms, 11.5, FontWeights.Normal, uiFont, inactive));
        }

        return new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 7, 10, 7),
            Child = stack
        }.UseTheme(Border.BackgroundProperty, "RaisedBrush")
         .UseTheme(Border.BorderBrushProperty, "BorderBrush");
    }

    sealed record ExcelMiniData(string SheetName, int RowNumber, IReadOnlyList<string> Headers, IReadOnlyList<string> RowCells);

    static ExcelMiniData? ExtractExcelMiniSnippet(Hit hit, string parsedQuery, string? knownSheet, CancellationToken token)
    {
        var model = WorkbookModel.Parse(hit.Path, maxSheets: 25, maxRowsPerSheet: 200, maxColsPerRow: 24, maxChars: 60_000, token: token);
        if (model.Sheets.Count == 0) return null;

        var match = model.FindMatchingRow(!string.IsNullOrWhiteSpace(hit.Preview) ? hit.Preview : parsedQuery)
            ?? (!string.IsNullOrWhiteSpace(parsedQuery) ? model.FindMatchingRow(parsedQuery) : null);
        if (match is { } found)
        {
            var headers = found.Sheet.Rows.Count > 0 ? found.Sheet.Rows[0] : [];
            return new(found.Sheet.Name, found.RowIndex, headers, found.Sheet.Rows[found.RowIndex - 1]);
        }

        var fallbackSheet = (knownSheet is not null
            ? model.Sheets.FirstOrDefault(s => string.Equals(s.Name, knownSheet, StringComparison.OrdinalIgnoreCase))
            : null) ?? model.Sheets[0];
        if (fallbackSheet.Rows.Count == 0) return new(fallbackSheet.Name, 1, [], []);
        return new(fallbackSheet.Name, 1, fallbackSheet.Rows[0], fallbackSheet.Rows[0]);
    }

    static Border BuildExcelMiniCard(ExcelMiniData data, List<string> terms)
    {
        var (inactive, _, _) = PreviewView.CreateHighlightBrushes();
        var uiFont = Application.Current.TryFindResource("UiFont") as FontFamily ?? new FontFamily("Segoe UI");
        var stack = new StackPanel();

        var header = new TextBlock
        {
            Text = UiText.Get(UiStrings.PillReasonSheetRow, data.SheetName, data.RowNumber),
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 5)
        }.UseTheme(TextBlock.ForegroundProperty, "Accent");
        stack.Children.Add(header);

        if (data.RowCells.Count > 0)
        {
            var cellsWrap = new WrapPanel();
            int shown = 0;
            for (int c = 0; c < data.RowCells.Count && shown < 6; c++)
            {
                string val = data.RowCells[c];
                if (string.IsNullOrWhiteSpace(val)) continue;
                shown++;
                string colHeader = data.RowNumber > 1 && c < data.Headers.Count && !string.IsNullOrWhiteSpace(data.Headers[c])
                    ? PreviewView.TruncateLabel(data.Headers[c], 18) + ": "
                    : "";
                var chip = new Border
                {
                    CornerRadius = new CornerRadius(4),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(6, 2, 6, 2),
                    Margin = new Thickness(0, 0, 5, 4),
                    Child = BuildInlineHighlightedBlock(colHeader + PreviewView.TruncateLabel(val, 42), terms, 11.5, FontWeights.Normal, uiFont, inactive)
                }.UseTheme(Border.BackgroundProperty, "SurfaceBrush")
                 .UseTheme(Border.BorderBrushProperty, "BorderBrush");
                cellsWrap.Children.Add(chip);
            }
            stack.Children.Add(cellsWrap);
        }

        return new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 7, 10, 7),
            Child = stack
        }.UseTheme(Border.BackgroundProperty, "RaisedBrush")
         .UseTheme(Border.BorderBrushProperty, "BorderBrush");
    }

    static TextBlock BuildInlineHighlightedBlock(string text, IReadOnlyList<string> terms, double fontSize, FontWeight weight, FontFamily font, Brush inactiveMatchBrush) =>
        PreviewView.BuildHighlightedTextBlock(text, terms, fontSize, weight, font, inactiveMatchBrush);

    static void ApplyPdfThumbnailWithHighlights(Border thumbFrame, Image image, PdfEvidencePage pdfEvidence)
    {
        thumbFrame.Child = null;
        image.MaxHeight = double.PositiveInfinity;
        image.Stretch = Stretch.Fill;
        image.StretchDirection = StretchDirection.Both;

        var accentColor = ThemePalette.OnGlass("Accent") is SolidColorBrush accentBrush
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
        string parsedQuery,
        bool isPdf,
        int? matchedPdfPage,
        bool isVideo,
        double? mediaSecond,
        bool isCode,
        int? codeLine,
        bool isPptx,
        int? slideNumber,
        bool isXlsx,
        string? sheetName,
        int? sheetRow,
        bool isWord,
        string? wordSection)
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
        if (isPptx && slideNumber is int slide && slide > 0)
        {
            pills.Add((UiText.Get(UiStrings.PillReasonSlide, slide), false));
        }
        if (isXlsx && !string.IsNullOrWhiteSpace(sheetName))
        {
            pills.Add((sheetRow is int row && row > 0
                ? UiText.Get(UiStrings.PillReasonSheetRow, sheetName, row)
                : UiText.Get(UiStrings.PillReasonSheet, sheetName), false));
        }
        if (isWord)
        {
            pills.Add((!string.IsNullOrWhiteSpace(wordSection)
                ? UiText.Get(UiStrings.PillReasonSection, PreviewView.TruncateLabel(wordSection, 32))
                : UiText.Get(UiStrings.PillReasonWordDoc), false));
        }
        if (isCode)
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
            LineHeight = 18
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
        string cleaned = Regex.Replace(text, @"\[(?:Página|Page|Diapositiva|Slide)\s+\d+\]|\[(?:Hoja|Sheet):\s*[^\[\]\r\n]+\]", " ", RegexOptions.IgnoreCase);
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
        var close = new Button { Content = ButtonContent.WithKey(UiText.Get(UiStrings.WindowBack), "Esc"), HorizontalAlignment = HorizontalAlignment.Right };
        close.SetResourceReference(FrameworkElement.StyleProperty, "QuietButton");
        System.Windows.Automation.AutomationProperties.SetName(close, UiText.Get(UiStrings.WindowBack));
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
        open.SetResourceReference(FrameworkElement.StyleProperty, "PrimaryButton");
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
        if (ShellThumbnailLoader.IsSupported(path))
            return await ShellThumbnailLoader.LoadAsync(path, ShellThumbnailLoader.DefaultThumbnailSize, token);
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
