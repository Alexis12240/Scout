using System;
using System.Collections.Generic;
using System.Globalization;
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

public partial class PreviewView : UserControl, IDisposable
{
    internal event Action? CloseRequested;
    internal event Action? MaximizeRequested;
    bool resumeVideo, suspended;
    HtmlPreview? html;
    internal bool IsHtml => html is not null;

    internal void PausePlayback()
    {
        suspended = true;
        html?.Pause();
        pdfRenderTimer.Stop();
        pdfSizeTimer.Stop();
        if (Video.Source is not null)
        {
            resumeVideo = playing;
            Video.Pause();
            timer.Stop();
        }
    }

    internal void ResumePlayback()
    {
        suspended = false;
        html?.Resume();
        if (pdfItems.Count > 0)
        {
            pdfSizeTimer.Start();
            SchedulePdfRender();
        }
        if (Video.Source is not null)
        {
            if (resumeVideo) Video.Play();
            timer.Start();
        }
    }

    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    readonly ScoutSettings? preferences;
    readonly CancellationTokenSource cancellation = new();
    bool playing, updating;
    TimeSpan? initialMediaPosition;

    readonly List<(Paragraph Paragraph, Run Run, int LineNumber, string? Label)> matchAnchors = new();
    readonly List<(SyntaxKind Kind, Run Run)> syntaxRuns = new();
    readonly List<Paragraph> primaryWashParagraphs = new();
    readonly List<(double Seconds, Button Pill)> mediaMomentButtons = new();
    Paragraph? primaryMatchParagraph;
    int currentMatchIndex;
    bool textBarIsWordDocument;
    Brush? activeMatchBrush, inactiveMatchBrush, lineWashBrush;

    // PowerPoint / Excel viewer state
    readonly List<Border> slideCards = new();
    readonly List<(int SlideIndex, int SlideNumber)> slideMatches = new();
    int currentSlideMatchIndex;
    bool updatingSlideSelector;

    WorkbookModel? activeWorkbook;
    List<string> activeExcelTerms = [];
    readonly List<Button> sheetTabButtons = new();
    readonly List<(int SheetIndex, int RowIndex, SheetRowItem RowItem)> excelMatches = new();
    int currentExcelMatchIndex;
    int activeSheetIndex = -1;
    ListBox? activeSheetList;
    List<SheetRowItem>? activeSheetRows;
    bool officeIsPowerPoint;

    // Native Windows Shell Office preview state
    ShellPreviewHost? shellPreview;
    Hit? activeOfficeHit;
    IndexStore? activeOfficeStore;
    string activeOfficeQuery = "";
    string activeOfficeExt = "";
    bool shellPreviewAvailable;
    bool showingShellPreview;
    bool structuredOfficeLoaded;
    bool switchingOfficeMode;
    string? shellMatchPillText;
    PreviewSurface currentSurface = PreviewSurface.Text;
    PreviewSurface structuredOfficeSurface = PreviewSurface.Text;
    string structuredOfficeNote = "";

    enum PreviewSurface { Text, Office, Shell, Pdf, Html, Picture, Video }

    static bool IsEnglishUi => UiText.Language.StartsWith("en", StringComparison.OrdinalIgnoreCase);
    static string ToggleToMatchesLabel => IsEnglishUi ? "View matches" : "Ver coincidencias";
    static string ToggleToVisualLabel => IsEnglishUi ? "Visual view" : "Vista visual";
    static string ShellPreviewNotePrefix => IsEnglishUi ? "Explorer preview · " : "Vista previa del Explorador · ";
    static string LegacyBinaryFallbackMessage => IsEnglishUi
        ? "This legacy Office document could not be rendered natively."
        : "No se pudo mostrar la vista previa nativa de este documento de Office.";

    static readonly HashSet<string> PreviewTextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".csv", ".log", ".json", ".xml", ".xaml", ".yaml", ".yml",
        ".toml", ".ini", ".cfg", ".bat", ".sh", ".ps1", ".c", ".h", ".cpp", ".hpp",
        ".cs", ".py", ".m", ".ino", ".js", ".ts", ".tsx", ".jsx", ".css", ".sql",
        ".rs", ".go", ".java", ".kt", ".swift", ".rb", ".php", ".vue", ".svelte",
        ".tex", ".rst", ".ipynb", ".docx", ".odt", ".pptx", ".xlsx"
    };

    static readonly HashSet<string> SupportedRasterImages = new(StringComparer.OrdinalIgnoreCase)
    {
        ".webp", ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff", ".ico"
    };

    static readonly Dictionary<SyntaxKind, Brush> DarkSyntaxBrushes = CreateBrushMap(
        keyword: "#79B8FF",
        typeName: "#4EC9B0",
        str: "#E69F73",
        comment: "#8B949E",
        number: "#B5CEA8",
        preprocessor: "#C586C0",
        attribute: "#DCDCAA");

    static readonly Dictionary<SyntaxKind, Brush> LightSyntaxBrushes = CreateBrushMap(
        keyword: "#0052CC",
        typeName: "#00756A",
        str: "#A3370E",
        comment: "#57606A",
        number: "#116329",
        preprocessor: "#7C3AED",
        attribute: "#7A5300");

    static Dictionary<SyntaxKind, Brush> CreateBrushMap(
        string keyword, string typeName, string str, string comment, string number, string preprocessor, string attribute)
    {
        static Brush Freeze(string hex)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }
        return new()
        {
            [SyntaxKind.Keyword] = Freeze(keyword),
            [SyntaxKind.TypeName] = Freeze(typeName),
            [SyntaxKind.String] = Freeze(str),
            [SyntaxKind.Comment] = Freeze(comment),
            [SyntaxKind.Number] = Freeze(number),
            [SyntaxKind.Preprocessor] = Freeze(preprocessor),
            [SyntaxKind.Attribute] = Freeze(attribute)
        };
    }

    internal static Brush? SyntaxBrushFor(SyntaxKind kind)
    {
        if (kind == SyntaxKind.Plain) return null;
        if (ThemePalette.HighContrast)
            return kind == SyntaxKind.Comment ? SystemColors.GrayTextBrush : SystemColors.WindowTextBrush;
        var map = ThemePalette.IsDark ? DarkSyntaxBrushes : LightSyntaxBrushes;
        return map.TryGetValue(kind, out var brush) ? brush : null;
    }

    internal static bool IsItalicSyntax(SyntaxKind kind) => kind == SyntaxKind.Comment;

    public PreviewView(ScoutSettings? settings = null)
    {
        preferences = settings;
        InitializeComponent();
        InitializePdfInput();
        Loaded += TrackWindowState;
        Unloaded += UntrackWindowState;
        ThemePalette.Changed += OnThemeChanged;
        timer.Tick += (_, _) =>
        {
            if (Video.NaturalDuration.HasTimeSpan)
            {
                updating = true;
                Seek.Value = Video.Position.TotalSeconds;
                Time.Text = $"{Video.Position:mm\\:ss} / {Video.NaturalDuration.TimeSpan:mm\\:ss}";
                HighlightNearestMediaMoment(Video.Position.TotalSeconds);
                updating = false;
            }
        };
    }

    void OnThemeChanged()
    {
        if (cancellation.IsCancellationRequested) return;
        (inactiveMatchBrush, activeMatchBrush, lineWashBrush) = CreateHighlightBrushes();
        foreach (var (kind, run) in syntaxRuns)
        {
            var brush = SyntaxBrushFor(kind);
            if (brush is not null) run.Foreground = brush;
            else run.SetResourceReference(TextElement.ForegroundProperty, "Ink");
        }
        for (int i = 0; i < matchAnchors.Count; i++)
        {
            var anchor = matchAnchors[i];
            anchor.Run.Background = i == currentMatchIndex ? activeMatchBrush : inactiveMatchBrush;
            if (ThemePalette.HighContrast) anchor.Run.Foreground = SystemColors.HighlightTextBrush;
        }
        foreach (var p in primaryWashParagraphs)
        {
            p.Background = lineWashBrush;
        }
    }

    void ShowSurface(PreviewSurface surface)
    {
        currentSurface = surface;
        TextPanel.Visibility = surface == PreviewSurface.Text ? Visibility.Visible : Visibility.Collapsed;
        Text.Visibility = surface == PreviewSurface.Text ? Visibility.Visible : Visibility.Collapsed;
        if (surface != PreviewSurface.Text) TextMatchBar.Visibility = Visibility.Collapsed;
        OfficePanel.Visibility = surface == PreviewSurface.Office ? Visibility.Visible : Visibility.Collapsed;
        ShellSurface.Visibility = surface == PreviewSurface.Shell ? Visibility.Visible : Visibility.Collapsed;
        if (surface != PreviewSurface.Shell) ShellMatchJumpPill.Visibility = Visibility.Collapsed;
        PdfPanel.Visibility = surface == PreviewSurface.Pdf ? Visibility.Visible : Visibility.Collapsed;
        HtmlHost.Visibility = surface == PreviewSurface.Html ? Visibility.Visible : Visibility.Collapsed;
        PictureSurface.Visibility = surface == PreviewSurface.Picture ? Visibility.Visible : Visibility.Collapsed;
        Video.Visibility = surface == PreviewSurface.Video ? Visibility.Visible : Visibility.Collapsed;
        VideoControls.Visibility = surface == PreviewSurface.Video ? Visibility.Visible : Visibility.Collapsed;
        if (surface != PreviewSurface.Video) MediaMoments.Visibility = Visibility.Collapsed;
    }

    void ResetTextCardFrame(bool documentSheet, bool codeSheet)
    {
        if (documentSheet)
        {
            TextCardFrame.SetResourceReference(Border.BackgroundProperty, "RaisedBrush");
            TextCardFrame.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            TextCardFrame.BorderThickness = new Thickness(1);
            TextCardFrame.CornerRadius = new CornerRadius(10);
            TextCardFrame.Padding = new Thickness(10, 6, 10, 6);
        }
        else if (codeSheet)
        {
            TextCardFrame.SetResourceReference(Border.BackgroundProperty, "PreviewCanvasBrush");
            TextCardFrame.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            TextCardFrame.BorderThickness = new Thickness(1);
            TextCardFrame.CornerRadius = new CornerRadius(8);
            TextCardFrame.Padding = new Thickness(8, 6, 8, 6);
        }
        else
        {
            TextCardFrame.Background = Brushes.Transparent;
            TextCardFrame.BorderBrush = Brushes.Transparent;
            TextCardFrame.BorderThickness = new Thickness(0);
            TextCardFrame.CornerRadius = new CornerRadius(0);
            TextCardFrame.Padding = new Thickness(0);
        }
    }

    internal async Task Load(Hit hit, IndexStore store, string query = "")
    {
        DisposeShellPreview();
        activeOfficeHit = null;
        activeOfficeStore = null;
        activeOfficeQuery = "";
        activeOfficeExt = "";
        shellPreviewAvailable = false;
        showingShellPreview = false;
        structuredOfficeLoaded = false;
        switchingOfficeMode = false;
        shellMatchPillText = null;
        OfficeModeToggleButton.Visibility = Visibility.Collapsed;
        ShellMatchJumpPill.Visibility = Visibility.Collapsed;

        Heading.Text = hit.Title;
        Note.Text = hit.Path;
        var ext = Path.GetExtension(hit.Path).ToLowerInvariant();
        try
        {
            if (hit.Kind == HitKinds.Folder)
            {
                if (!await Task.Run(() => store.CanAccessDirectory(hit.Path), cancellation.Token))
                    throw new IOException(UiText.Get(UiStrings.FolderNoLongerAvailable));
                ShowSurface(PreviewSurface.Text);
                SetPlainText(UiText.Get(UiStrings.Folder) + hit.Path + UiText.Get(UiStrings.PressEnterResultsOpen));
                Note.Text = UiText.Get(UiStrings.LocalFolder);
                return;
            }
            if (!File.Exists(hit.Path)) throw new IOException(UiText.Get(UiStrings.FileUnavailable));
            if (!await Task.Run(() => store.CanAccessPath(hit.Path), cancellation.Token))
                throw new IOException(UiText.Get(UiStrings.FileNoLongerAvailableWithin));

            if (LocalHtmlDocument.Supports(hit.Path))
            {
                html = new HtmlPreview();
                html.CloseRequested += () => CloseRequested?.Invoke();
                HtmlHost.Children.Add(html);
                ShowSurface(PreviewSurface.Html);
                Note.Text = UiText.Get(UiStrings.HTMLDocumentBrowsingInside);
                await html.LoadAsync(hit.Path);
                if (suspended) html.Pause();
                return;
            }
            if (ext == ".pdf") { await LoadPdf(hit, query); return; }
            if (MediaFormats.IsAudioVideo(hit.Path))
            {
                await LoadMediaPreview(hit, store);
                return;
            }
            if (HeifImage.IsHeif(hit.Path))
            {
                var decoded = await LoadHeifImageAsync(hit.Path, cancellation.Token);
                if (cancellation.IsCancellationRequested) return;
                Picture.Source = decoded.Bitmap;
                ShowSurface(PreviewSurface.Picture);
                Note.Text = UiText.Get(UiStrings.PixelsCheckerboardShowsTransparency, decoded.SourceWidth, decoded.SourceHeight) + hit.Path;
                return;
            }
            if (SupportedRasterImages.Contains(ext))
            {
                var decoded = await Task.Run(() => BoundedPreviewImage.Load(hit.Path, 1600, cancellation.Token), cancellation.Token);
                if (cancellation.IsCancellationRequested) return;
                Picture.Source = decoded.Bitmap;
                ShowSurface(PreviewSurface.Picture);
                Note.Text = UiText.Get(UiStrings.PixelsCheckerboardShowsTransparency, decoded.SourceWidth, decoded.SourceHeight) + hit.Path;
                return;
            }
            if (ShellPreviewHost.IsSupportedExtension(ext))
            {
                await LoadOfficePreviewAsync(hit, store, query, ext);
                return;
            }
            if (SearchQuery.IsCode(hit.Path) || PreviewTextExtensions.Contains(ext))
            {
                string content = await ReadPreviewContentAsync(hit.Path, ext, store, cancellation.Token);
                if (cancellation.IsCancellationRequested) return;
                ShowSurface(PreviewSurface.Text);
                if (string.IsNullOrWhiteSpace(content))
                {
                    SetPlainText(UiText.Get(UiStrings.PreviewEmptyDocument));
                    return;
                }
                RenderRichTextDocument(content, hit, query);
                return;
            }

            ShowSurface(PreviewSurface.Text);
            string fallback = UiText.Get(UiStrings.FormatHasNoPreview);
            if (!string.IsNullOrWhiteSpace(hit.Preview))
                fallback = UiText.Get(UiStrings.MatchResultExcerpt) + hit.Preview + "\n\n────────\n" + fallback;
            SetPlainText(fallback);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!cancellation.IsCancellationRequested)
            {
                ShowSurface(PreviewSurface.Text);
                Note.Text = UiText.Get(UiStrings.PreviewUnavailableYouCan);
                SetPlainText(UiText.Get(UiStrings.CouldNotDisplayPreview) + (string.IsNullOrWhiteSpace(ex.Message) ? $"Error {ex.GetType().Name} (0x{ex.HResult:X8})." : ex.Message));
            }
        }
    }

    bool structuredTextHasMatchBar;

    async Task LoadOfficePreviewAsync(Hit hit, IndexStore store, string query, string ext)
    {
        activeOfficeHit = hit;
        activeOfficeStore = store;
        activeOfficeQuery = query;
        activeOfficeExt = ext;

        if (ShellPreviewHost.TryResolveHandlerClsid(hit.Path, out Guid clsid))
        {
            IntPtr marshaled = await ShellPreviewHost.TryActivateMarshaledAsync(clsid, cancellation.Token);
            if (cancellation.IsCancellationRequested)
            {
                if (marshaled != IntPtr.Zero)
                    ShellPreviewHost.ReleaseMarshaledStreamOnBackground(marshaled);
                return;
            }

            if (marshaled != IntPtr.Zero)
            {
                var host = new ShellPreviewHost();
                host.EscapeRequested += () => CloseRequested?.Invoke();
                shellPreview = host;
                ShellHost.Children.Clear();
                ShellHost.Children.Add(host);
                ShowSurface(PreviewSurface.Shell);
                ShellHost.UpdateLayout();

                if (host.AttachAndPreview(marshaled, hit.Path))
                {
                    shellPreviewAvailable = true;
                    showingShellPreview = true;
                    Note.Text = ShellPreviewNotePrefix + hit.Path;
                    await UpdateShellHeaderControlsAsync(hit, store, query, ext);
                    return;
                }

                DisposeShellPreview();
            }
        }

        await LoadStructuredOfficeFallbackAsync(hit, store, query, ext);
    }

    async Task UpdateShellHeaderControlsAsync(Hit hit, IndexStore store, string query, string ext)
    {
        bool canShowMatches = !ShellPreviewHost.IsLegacyBinaryOfficeExtension(ext);
        if (!canShowMatches)
        {
            if (!string.IsNullOrWhiteSpace(hit.Preview))
            {
                canShowMatches = true;
            }
            else
            {
                string? indexed = await Task.Run(() =>
                {
                    try { return store.DocumentBody(hit.Path); }
                    catch { return null; }
                }, cancellation.Token);
                if (cancellation.IsCancellationRequested) return;
                canShowMatches = !string.IsNullOrEmpty(indexed);
            }
        }

        if (!canShowMatches || !showingShellPreview)
        {
            OfficeModeToggleButton.Visibility = Visibility.Collapsed;
            ShellMatchJumpPill.Visibility = Visibility.Collapsed;
            return;
        }

        OfficeModeToggleButton.Content = ToggleToMatchesLabel;
        OfficeModeToggleButton.Visibility = Visibility.Visible;

        shellMatchPillText = BuildShellMatchPillText(hit, query, ext);
        if (!string.IsNullOrWhiteSpace(shellMatchPillText))
        {
            ShellMatchJumpPill.Content = shellMatchPillText;
            ShellMatchJumpPill.Visibility = Visibility.Visible;
        }
        else
        {
            ShellMatchJumpPill.Visibility = Visibility.Collapsed;
        }
    }

    static string? BuildShellMatchPillText(Hit hit, string query, string ext)
    {
        if (string.IsNullOrWhiteSpace(query) && string.IsNullOrWhiteSpace(hit.Preview))
            return null;

        if (ext == ".pptx" && ParseSlideNumberHint(hit.Preview) is int slideNum)
            return IsEnglishUi ? $"Slide {slideNum} · Jump to match" : $"Diapositiva {slideNum} · Ir a coincidencia";

        if (ext == ".xlsx" && ParseSheetNameHint(hit.Preview) is string sheetName)
        {
            string shortSheet = TruncateLabel(sheetName, 24);
            return IsEnglishUi ? $"Sheet {shortSheet} · Jump to match" : $"Hoja {shortSheet} · Ir a coincidencia";
        }

        return !string.IsNullOrWhiteSpace(query)
            ? (IsEnglishUi ? "Jump to matches" : "Ir a coincidencias")
            : (IsEnglishUi ? "View matched excerpt" : "Ver fragmento");
    }

    async Task LoadStructuredOfficeFallbackAsync(Hit hit, IndexStore store, string query, string ext)
    {
        if (ext is ".docx" or ".odt")
        {
            await LoadWordDocumentPreviewAsync(hit, store, query);
        }
        else if (ext == ".pptx")
        {
            await LoadPowerPointPreviewAsync(hit, store, query);
        }
        else if (ext == ".xlsx")
        {
            await LoadExcelPreviewAsync(hit, store, query);
        }
        else
        {
            string? indexed = await Task.Run(() =>
            {
                try { return store.DocumentBody(hit.Path); }
                catch { return null; }
            }, cancellation.Token);
            if (cancellation.IsCancellationRequested) return;

            ShowSurface(PreviewSurface.Text);
            if (!string.IsNullOrWhiteSpace(indexed))
            {
                RenderRichTextDocument(indexed, hit, query);
            }
            else if (!string.IsNullOrWhiteSpace(hit.Preview))
            {
                SetPlainText(UiText.Get(UiStrings.MatchResultExcerpt) + hit.Preview + "\n\n────────\n" + LegacyBinaryFallbackMessage);
            }
            else
            {
                SetPlainText(LegacyBinaryFallbackMessage);
            }
        }

        if (!cancellation.IsCancellationRequested)
        {
            structuredOfficeSurface = currentSurface;
            structuredOfficeNote = Note.Text;
            structuredTextHasMatchBar = currentSurface == PreviewSurface.Text && TextMatchBar.Visibility == Visibility.Visible;
            structuredOfficeLoaded = true;
        }
    }

    async void OfficeModeToggle_Click(object sender, RoutedEventArgs e)
    {
        if (!shellPreviewAvailable || switchingOfficeMode || activeOfficeHit is null || activeOfficeStore is null)
            return;

        if (showingShellPreview)
            await SwitchToStructuredOfficeViewAsync(jumpToMatch: false);
        else
            SwitchToShellOfficeView();
    }

    async void ShellMatchJump_Click(object sender, RoutedEventArgs e)
    {
        if (!shellPreviewAvailable || switchingOfficeMode || activeOfficeHit is null || activeOfficeStore is null)
            return;

        await SwitchToStructuredOfficeViewAsync(jumpToMatch: true);
    }

    async Task SwitchToStructuredOfficeViewAsync(bool jumpToMatch)
    {
        if (activeOfficeHit is null || activeOfficeStore is null) return;
        switchingOfficeMode = true;
        OfficeModeToggleButton.IsEnabled = false;
        ShellMatchJumpPill.IsEnabled = false;
        try
        {
            if (!structuredOfficeLoaded)
            {
                await LoadStructuredOfficeFallbackAsync(activeOfficeHit, activeOfficeStore, activeOfficeQuery, activeOfficeExt);
                if (cancellation.IsCancellationRequested) return;
            }
            else
            {
                ShowSurface(structuredOfficeSurface);
                if (structuredOfficeSurface == PreviewSurface.Text)
                    TextMatchBar.Visibility = structuredTextHasMatchBar ? Visibility.Visible : Visibility.Collapsed;
                Note.Text = structuredOfficeNote;

                if (jumpToMatch)
                {
                    if (structuredOfficeSurface == PreviewSurface.Text)
                    {
                        JumpToTextMatch(0);
                    }
                    else if (structuredOfficeSurface == PreviewSurface.Office)
                    {
                        if (officeIsPowerPoint && slideMatches.Count > 0)
                            JumpToSlideIndex(slideMatches[currentSlideMatchIndex].SlideIndex);
                        else if (!officeIsPowerPoint && excelMatches.Count > 0)
                        {
                            var match = excelMatches[currentExcelMatchIndex];
                            if (activeSheetIndex != match.SheetIndex)
                                SelectExcelSheet(match.SheetIndex, match.RowIndex);
                            else if (activeSheetList is not null && activeSheetRows is not null && match.RowIndex < activeSheetRows.Count)
                            {
                                var item = activeSheetRows[match.RowIndex];
                                activeSheetList.ScrollIntoView(item);
                                activeSheetList.SelectedItem = item;
                            }
                        }
                    }
                }
            }

            showingShellPreview = false;
            OfficeModeToggleButton.Content = ToggleToVisualLabel;
            ShellMatchJumpPill.Visibility = Visibility.Collapsed;
        }
        finally
        {
            OfficeModeToggleButton.IsEnabled = true;
            ShellMatchJumpPill.IsEnabled = true;
            switchingOfficeMode = false;
        }
    }

    void SwitchToShellOfficeView()
    {
        if (activeOfficeHit is null || shellPreview is null) return;
        ShowSurface(PreviewSurface.Shell);
        shellPreview.RefreshBounds();
        showingShellPreview = true;
        OfficeModeToggleButton.Content = ToggleToMatchesLabel;
        ShellMatchJumpPill.Visibility = !string.IsNullOrWhiteSpace(shellMatchPillText) ? Visibility.Visible : Visibility.Collapsed;
        Note.Text = ShellPreviewNotePrefix + activeOfficeHit.Path;
    }

    void DisposeShellPreview()
    {
        var host = shellPreview;
        shellPreview = null;
        if (host is not null)
        {
            try { host.Dispose(); }
            catch { }
        }
        ShellHost.Children.Clear();
        ShellSurface.Visibility = Visibility.Collapsed;
    }

    async Task LoadWordDocumentPreviewAsync(Hit hit, IndexStore store, string query)
    {
        WordDocumentModel? model = null;
        try
        {
            model = await Task.Run(() => WordDocumentModel.Parse(hit.Path, token: cancellation.Token), cancellation.Token);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            model = null;
        }
        if (cancellation.IsCancellationRequested) return;

        if (model is null || model.Blocks.Count == 0)
        {
            string ext = Path.GetExtension(hit.Path).ToLowerInvariant();
            string content = await ReadPreviewContentAsync(hit.Path, ext, store, cancellation.Token);
            if (cancellation.IsCancellationRequested) return;
            ShowSurface(PreviewSurface.Text);
            if (string.IsNullOrWhiteSpace(content))
            {
                SetPlainText(UiText.Get(UiStrings.PreviewEmptyDocument));
                return;
            }
            RenderRichTextDocument(content, hit, query);
            return;
        }

        ShowSurface(PreviewSurface.Text);
        ResetTextCardFrame(documentSheet: true, codeSheet: false);
        textBarIsWordDocument = true;
        matchAnchors.Clear();
        syntaxRuns.Clear();
        primaryWashParagraphs.Clear();
        primaryMatchParagraph = null;
        currentMatchIndex = 0;

        (inactiveMatchBrush, activeMatchBrush, lineWashBrush) = CreateHighlightBrushes();
        var terms = ExtractMatchTerms(hit, query);
        string? matchedSection = model.FindMatchingSection(!string.IsNullOrWhiteSpace(hit.Preview) ? hit.Preview : query);
        if (matchedSection is null && !string.IsNullOrWhiteSpace(query))
            matchedSection = model.FindMatchingSection(query);

        var uiFont = Application.Current.TryFindResource("UiFont") as FontFamily ?? FontFamily;
        var monoFont = new FontFamily("Consolas");
        var doc = new FlowDocument
        {
            PagePadding = new Thickness(24, 18, 24, 24),
            FontFamily = uiFont,
            FontSize = 13.5,
            LineStackingStrategy = LineStackingStrategy.MaxHeight
        };
        doc.SetResourceReference(FlowDocument.ForegroundProperty, "Ink");

        var listCounters = new Dictionary<int, int>();
        int headingCount = 0;
        int blockIndex = 0;
        string? runningHeading = null;

        foreach (var block in model.Blocks)
        {
            blockIndex++;
            switch (block)
            {
                case WordBlock.Heading h:
                {
                    listCounters.Clear();
                    headingCount++;
                    string headingText = WordDocumentModel.JoinRuns(h.Runs).Trim();
                    if (!string.IsNullOrWhiteSpace(headingText)) runningHeading = headingText;
                    double fontSize = h.Level switch { 1 => 21, 2 => 17.5, 3 => 15, _ => 13.5 };
                    var p = new Paragraph
                    {
                        Margin = new Thickness(0, headingCount == 1 ? 2 : 16, 0, 6),
                        FontSize = fontSize,
                        FontWeight = FontWeights.SemiBold,
                        LineHeight = fontSize + 7
                    };
                    if (h.Level <= 2)
                    {
                        p.Padding = new Thickness(0, 0, 0, 4);
                        p.BorderThickness = new Thickness(0, 0, 0, 1);
                        p.SetResourceReference(Block.BorderBrushProperty, "BorderBrush");
                    }
                    var localRuns = new List<Run>();
                    AppendRichRuns(p.Inlines, h.Runs, terms, inactiveMatchBrush, localRuns, monoFont);
                    foreach (var r in localRuns)
                        matchAnchors.Add((p, r, blockIndex, runningHeading));
                    if (localRuns.Count > 0 && primaryMatchParagraph is null)
                    {
                        primaryMatchParagraph = p;
                        p.Background = lineWashBrush;
                        primaryWashParagraphs.Add(p);
                    }
                    else if (matchedSection is not null && string.Equals(headingText, matchedSection, StringComparison.OrdinalIgnoreCase) && primaryMatchParagraph is null)
                    {
                        primaryMatchParagraph = p;
                    }
                    doc.Blocks.Add(p);
                    break;
                }
                case WordBlock.Paragraph para:
                {
                    listCounters.Clear();
                    var p = new Paragraph
                    {
                        Margin = new Thickness(0, 0, 0, 9),
                        LineHeight = 22
                    };
                    var localRuns = new List<Run>();
                    AppendRichRuns(p.Inlines, para.Runs, terms, inactiveMatchBrush, localRuns, monoFont);
                    foreach (var r in localRuns)
                        matchAnchors.Add((p, r, blockIndex, runningHeading));
                    if (localRuns.Count > 0 && primaryMatchParagraph is null)
                    {
                        primaryMatchParagraph = p;
                        p.Background = lineWashBrush;
                        primaryWashParagraphs.Add(p);
                    }
                    doc.Blocks.Add(p);
                    break;
                }
                case WordBlock.ListItem li:
                {
                    int level = Math.Clamp(li.Level, 0, 6);
                    foreach (int key in listCounters.Keys.Where(k => k > level).ToArray())
                        listCounters.Remove(key);
                    string marker;
                    if (li.Numbered)
                    {
                        int next = listCounters.GetValueOrDefault(level) + 1;
                        listCounters[level] = next;
                        marker = $"{next}. ";
                    }
                    else
                    {
                        marker = level % 2 == 0 ? "•  " : "◦  ";
                    }
                    var p = new Paragraph
                    {
                        Margin = new Thickness(16 + level * 18, 0, 0, 5),
                        TextIndent = -14,
                        LineHeight = 21
                    };
                    var markerRun = new Run(marker) { FontWeight = FontWeights.SemiBold };
                    markerRun.SetResourceReference(TextElement.ForegroundProperty, "Muted");
                    p.Inlines.Add(markerRun);

                    var localRuns = new List<Run>();
                    AppendRichRuns(p.Inlines, li.Runs, terms, inactiveMatchBrush, localRuns, monoFont);
                    foreach (var r in localRuns)
                        matchAnchors.Add((p, r, blockIndex, runningHeading));
                    if (localRuns.Count > 0 && primaryMatchParagraph is null)
                    {
                        primaryMatchParagraph = p;
                        p.Background = lineWashBrush;
                        primaryWashParagraphs.Add(p);
                    }
                    doc.Blocks.Add(p);
                    break;
                }
                case WordBlock.Table tbl when tbl.Rows.Count > 0:
                {
                    listCounters.Clear();
                    int maxCols = tbl.Rows.Max(r => r.Count);
                    if (maxCols <= 0) break;
                    var table = new Table
                    {
                        CellSpacing = 0,
                        Margin = new Thickness(0, 8, 0, 12),
                        BorderThickness = new Thickness(1)
                    };
                    table.SetResourceReference(Table.BorderBrushProperty, "BorderBrush");
                    for (int c = 0; c < maxCols; c++)
                        table.Columns.Add(new TableColumn());

                    var group = new TableRowGroup();
                    for (int rIdx = 0; rIdx < tbl.Rows.Count; rIdx++)
                    {
                        var sourceRow = tbl.Rows[rIdx];
                        var row = new TableRow();
                        if (rIdx == 0)
                            row.SetResourceReference(TableRow.BackgroundProperty, "AccentSoft");
                        else if (rIdx % 2 == 1)
                            row.SetResourceReference(TableRow.BackgroundProperty, "SurfaceBrush");

                        for (int cIdx = 0; cIdx < maxCols; cIdx++)
                        {
                            var cellParagraph = new Paragraph
                            {
                                Margin = new Thickness(0),
                                FontSize = 12.5,
                                LineHeight = 18,
                                FontWeight = rIdx == 0 ? FontWeights.SemiBold : FontWeights.Normal
                            };
                            if (cIdx < sourceRow.Count)
                            {
                                var localRuns = new List<Run>();
                                AppendRichRuns(cellParagraph.Inlines, sourceRow[cIdx], terms, inactiveMatchBrush, localRuns, monoFont);
                                foreach (var run in localRuns)
                                    matchAnchors.Add((cellParagraph, run, blockIndex, runningHeading));
                                if (localRuns.Count > 0 && primaryMatchParagraph is null)
                                    primaryMatchParagraph = cellParagraph;
                            }
                            var cell = new TableCell(cellParagraph)
                            {
                                Padding = new Thickness(8, 5, 8, 5),
                                BorderThickness = new Thickness(0, 0, cIdx + 1 < maxCols ? 1 : 0, rIdx + 1 < tbl.Rows.Count ? 1 : 0)
                            };
                            cell.SetResourceReference(TableCell.BorderBrushProperty, "BorderBrush");
                            row.Cells.Add(cell);
                        }
                        group.Rows.Add(row);
                    }
                    table.RowGroups.Add(group);
                    doc.Blocks.Add(table);
                    break;
                }
            }
        }

        if (model.Truncated)
        {
            var bottomNotice = new Paragraph(new Run(UiText.Get(UiStrings.PreviewLimited).TrimStart('\r', '\n'))) { Margin = new Thickness(0, 10, 0, 0), FontSize = 11 };
            bottomNotice.SetResourceReference(TextElement.ForegroundProperty, "Muted");
            doc.Blocks.Add(bottomNotice);
        }

        Text.Document = doc;

        if (matchAnchors.Count > 0 || matchedSection is not null)
        {
            TextMatchBar.Visibility = Visibility.Visible;
            if (!string.IsNullOrWhiteSpace(matchedSection))
            {
                TextLineLabel.Text = UiText.Get(UiStrings.PillReasonSection, TruncateLabel(matchedSection, 48));
                TextLinePill.Visibility = Visibility.Visible;
            }
            else if (headingCount > 0)
            {
                TextLineLabel.Text = UiText.Get(UiStrings.PreviewWordHeadingCount, headingCount);
                TextLinePill.Visibility = Visibility.Visible;
            }
            else
            {
                TextLinePill.Visibility = Visibility.Collapsed;
            }

            if (matchAnchors.Count > 0)
            {
                TextMatchLabel.Text = UiText.Get(UiStrings.PreviewMatchCount, matchAnchors.Count);
                TextMatchPill.Visibility = Visibility.Visible;
                TextJumpButton.Visibility = Visibility.Visible;
                _ = Dispatcher.BeginInvoke(new Action(() => JumpToTextMatch(0)), DispatcherPriority.Loaded);
            }
            else
            {
                TextMatchPill.Visibility = Visibility.Collapsed;
                TextJumpButton.Visibility = primaryMatchParagraph is not null ? Visibility.Visible : Visibility.Collapsed;
                if (primaryMatchParagraph is not null)
                    _ = Dispatcher.BeginInvoke(new Action(() => primaryMatchParagraph.BringIntoView()), DispatcherPriority.Loaded);
            }
        }
        else
        {
            TextMatchBar.Visibility = Visibility.Collapsed;
        }

        Note.Text = (!string.IsNullOrWhiteSpace(matchedSection)
            ? UiText.Get(UiStrings.PillReasonSection, TruncateLabel(matchedSection, 56)) + " · "
            : "") + hit.Path;
    }

    async Task LoadPowerPointPreviewAsync(Hit hit, IndexStore store, string query)
    {
        PresentationModel? model = null;
        try
        {
            model = await Task.Run(() => PresentationModel.Parse(hit.Path, token: cancellation.Token), cancellation.Token);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            model = null;
        }
        if (cancellation.IsCancellationRequested) return;

        if (model is null || model.Slides.Count == 0)
        {
            ShowSurface(PreviewSurface.Text);
            SetPlainText(UiText.Get(UiStrings.PreviewEmptyDocument));
            return;
        }

        ShowSurface(PreviewSurface.Office);
        officeIsPowerPoint = true;
        SheetTabsScroller.Visibility = Visibility.Collapsed;
        SheetGridHost.Visibility = Visibility.Collapsed;
        SlidesScroller.Visibility = Visibility.Visible;
        SlideNavPanel.Visibility = Visibility.Visible;

        SlidesHost.Children.Clear();
        slideCards.Clear();
        slideMatches.Clear();
        currentSlideMatchIndex = 0;

        var terms = ExtractMatchTerms(hit, query);
        int? preferredSlide = ParseSlideNumberHint(hit.Preview);
        if (preferredSlide is null)
        {
            var evidence = await Task.Run(() =>
            {
                try { return store.ContentEvidenceFor(hit.Path, hit.Preview); }
                catch { return null; }
            }, cancellation.Token);
            if (cancellation.IsCancellationRequested) return;
            preferredSlide = evidence?.Units.FirstOrDefault(u => u.Kind == "pptx_slide" && u.Page.HasValue)?.Page;
        }
        var matchedByModel = model.FindMatchingSlide(!string.IsNullOrWhiteSpace(hit.Preview) ? hit.Preview : query)
            ?? (!string.IsNullOrWhiteSpace(query) ? model.FindMatchingSlide(query) : null);
        preferredSlide ??= matchedByModel?.Number;

        OfficeSummaryLabel.Text = UiText.Get(UiStrings.PreviewSlideCount, model.Slides.Count);

        var selectorItems = new List<string>(model.Slides.Count);
        var uiFont = Application.Current.TryFindResource("UiFont") as FontFamily ?? FontFamily;

        for (int idx = 0; idx < model.Slides.Count; idx++)
        {
            var slide = model.Slides[idx];
            bool slideHasTermMatch = SlideContainsTerms(slide, terms) || preferredSlide == slide.Number;
            if (slideHasTermMatch) slideMatches.Add((idx, slide.Number));

            string navTitle = string.IsNullOrWhiteSpace(slide.Title)
                ? UiText.Get(UiStrings.PreviewSlideHeader, slide.Number)
                : $"{slide.Number}. {TruncateLabel(slide.Title, 38)}";
            selectorItems.Add(navTitle);

            var card = new Border
            {
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(slideHasTermMatch ? 1.5 : 1),
                Padding = new Thickness(20, 16, 20, 16),
                Margin = new Thickness(0, 0, 0, 14)
            };
            card.SetResourceReference(Border.BackgroundProperty, "RaisedBrush");
            card.SetResourceReference(Border.BorderBrushProperty, slideHasTermMatch ? "FocusBrush" : "BorderBrush");

            var body = new StackPanel();
            card.Child = body;

            // Slide header bar: Slide N pill + Title
            var headerRow = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 10) };
            var badge = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 3, 8, 3),
                Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            badge.SetResourceReference(Border.BackgroundProperty, slideHasTermMatch ? "AccentSoft" : "SurfaceBrush");
            var badgeText = new TextBlock
            {
                Text = UiText.Get(UiStrings.PreviewSlideHeader, slide.Number),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold
            };
            badgeText.SetResourceReference(TextBlock.ForegroundProperty, slideHasTermMatch ? "Accent" : "Muted");
            badge.Child = badgeText;
            DockPanel.SetDock(badge, Dock.Left);
            headerRow.Children.Add(badge);

            if (!string.IsNullOrWhiteSpace(slide.Title))
            {
                var titleBlock = BuildHighlightedTextBlock(slide.Title, terms, 17, FontWeights.SemiBold, uiFont);
                titleBlock.VerticalAlignment = VerticalAlignment.Center;
                headerRow.Children.Add(titleBlock);
            }
            body.Children.Add(headerRow);

            // Bullets
            foreach (string bullet in slide.Bullets)
            {
                var row = new Grid { Margin = new Thickness(4, 0, 0, 6) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var dot = new TextBlock { Text = "•", FontSize = 14, FontWeight = FontWeights.Bold };
                dot.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
                row.Children.Add(dot);
                var textBlock = BuildHighlightedTextBlock(bullet, terms, 13.5, FontWeights.Normal, uiFont);
                textBlock.LineHeight = 20;
                Grid.SetColumn(textBlock, 1);
                row.Children.Add(textBlock);
                body.Children.Add(row);
            }

            // Tables inside slide
            if (slide.Tables.Count > 0)
            {
                body.Children.Add(BuildSlideTableElement(slide.Tables, terms, uiFont));
            }

            // Speaker notes
            if (!string.IsNullOrWhiteSpace(slide.Notes))
            {
                var notesBox = new Border
                {
                    Margin = new Thickness(0, 10, 0, 0),
                    Padding = new Thickness(12, 8, 12, 8),
                    CornerRadius = new CornerRadius(6),
                    BorderThickness = new Thickness(1)
                };
                notesBox.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
                notesBox.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
                var notesStack = new StackPanel();
                var notesLabel = new TextBlock
                {
                    Text = UiText.Get(UiStrings.PreviewSlideSpeakerNotes),
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(0, 0, 0, 4)
                };
                notesLabel.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                notesStack.Children.Add(notesLabel);
                var notesText = BuildHighlightedTextBlock(slide.Notes, terms, 12.5, FontWeights.Normal, uiFont);
                notesText.LineHeight = 19;
                notesStack.Children.Add(notesText);
                notesBox.Child = notesStack;
                body.Children.Add(notesBox);
            }

            SlidesHost.Children.Add(card);
            slideCards.Add(card);
        }

        if (model.Truncated)
        {
            var notice = new TextBlock
            {
                Text = UiText.Get(UiStrings.PreviewLimited).TrimStart('\r', '\n'),
                FontSize = 11,
                Margin = new Thickness(4, 2, 4, 8)
            };
            notice.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            SlidesHost.Children.Add(notice);
        }

        updatingSlideSelector = true;
        SlideSelector.ItemsSource = selectorItems;
        SlideSelector.SelectedIndex = 0;
        updatingSlideSelector = false;
        UpdateSlideNavButtons();

        if (slideMatches.Count > 0)
        {
            int initialMatch = preferredSlide is int ps
                ? Math.Max(0, slideMatches.FindIndex(m => m.SlideNumber == ps))
                : 0;
            OfficeMatchPill.Visibility = Visibility.Visible;
            OfficeMatchLabel.Text = UiText.Get(UiStrings.PillReasonSlide, slideMatches[initialMatch].SlideNumber)
                + (slideMatches.Count > 1 ? $" ({slideMatches.Count})" : "");
            OfficeJumpButton.Visibility = Visibility.Visible;
            currentSlideMatchIndex = initialMatch;
            int targetIdx = slideMatches[initialMatch].SlideIndex;
            _ = Dispatcher.BeginInvoke(new Action(() => JumpToSlideIndex(targetIdx)), DispatcherPriority.Loaded);
        }
        else
        {
            OfficeMatchPill.Visibility = Visibility.Collapsed;
            OfficeJumpButton.Visibility = Visibility.Collapsed;
        }

        Note.Text = (slideMatches.Count > 0
            ? UiText.Get(UiStrings.PillReasonSlide, slideMatches[currentSlideMatchIndex].SlideNumber) + " · "
            : "") + hit.Path;
    }

    static bool SlideContainsTerms(SlideModel slide, List<string> terms)
    {
        if (terms.Count == 0) return false;
        if (ContainsAnyTerm(slide.Title, terms) || ContainsAnyTerm(slide.Notes, terms)) return true;
        foreach (var b in slide.Bullets) if (ContainsAnyTerm(b, terms)) return true;
        foreach (var row in slide.Tables) foreach (var cell in row) if (ContainsAnyTerm(cell, terms)) return true;
        return false;
    }

    FrameworkElement BuildSlideTableElement(IReadOnlyList<IReadOnlyList<string>> rows, List<string> terms, FontFamily uiFont)
    {
        int maxCols = Math.Max(1, rows.Max(r => r.Count));
        var outer = new Border
        {
            Margin = new Thickness(0, 8, 0, 4),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            ClipToBounds = true
        };
        outer.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        var grid = new Grid();
        for (int c = 0; c < maxCols; c++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int r = 0; r < rows.Count; r++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        for (int r = 0; r < rows.Count; r++)
        {
            var sourceRow = rows[r];
            for (int c = 0; c < maxCols; c++)
            {
                string val = c < sourceRow.Count ? sourceRow[c] : "";
                var cellBorder = new Border
                {
                    Padding = new Thickness(8, 5, 8, 5),
                    BorderThickness = new Thickness(0, 0, c + 1 < maxCols ? 1 : 0, r + 1 < rows.Count ? 1 : 0)
                };
                cellBorder.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
                if (r == 0) cellBorder.SetResourceReference(Border.BackgroundProperty, "AccentSoft");
                else if (r % 2 == 1) cellBorder.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");

                var tb = BuildHighlightedTextBlock(val, terms, 12.5, r == 0 ? FontWeights.SemiBold : FontWeights.Normal, uiFont);
                cellBorder.Child = tb;
                Grid.SetRow(cellBorder, r);
                Grid.SetColumn(cellBorder, c);
                grid.Children.Add(cellBorder);
            }
        }
        outer.Child = grid;
        return outer;
    }

    void JumpToSlideIndex(int index)
    {
        if (index < 0 || index >= slideCards.Count) return;
        updatingSlideSelector = true;
        SlideSelector.SelectedIndex = index;
        updatingSlideSelector = false;
        UpdateSlideNavButtons();
        slideCards[index].BringIntoView();
    }

    void UpdateSlideNavButtons()
    {
        int idx = SlideSelector.SelectedIndex;
        PrevSlideButton.IsEnabled = idx > 0;
        NextSlideButton.IsEnabled = idx >= 0 && idx + 1 < slideCards.Count;
    }

    void PrevSlide_Click(object sender, RoutedEventArgs e)
    {
        if (SlideSelector.SelectedIndex > 0)
            JumpToSlideIndex(SlideSelector.SelectedIndex - 1);
    }

    void NextSlide_Click(object sender, RoutedEventArgs e)
    {
        if (SlideSelector.SelectedIndex + 1 < slideCards.Count)
            JumpToSlideIndex(SlideSelector.SelectedIndex + 1);
    }

    void SlideSelector_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (updatingSlideSelector) return;
        int idx = SlideSelector.SelectedIndex;
        if (idx >= 0 && idx < slideCards.Count)
        {
            UpdateSlideNavButtons();
            slideCards[idx].BringIntoView();
        }
    }

    async Task LoadExcelPreviewAsync(Hit hit, IndexStore store, string query)
    {
        WorkbookModel? model = null;
        try
        {
            model = await Task.Run(() => WorkbookModel.Parse(hit.Path, token: cancellation.Token), cancellation.Token);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            model = null;
        }
        if (cancellation.IsCancellationRequested) return;

        if (model is null || model.Sheets.Count == 0)
        {
            ShowSurface(PreviewSurface.Text);
            SetPlainText(UiText.Get(UiStrings.PreviewEmptyDocument));
            return;
        }

        ShowSurface(PreviewSurface.Office);
        officeIsPowerPoint = false;
        SlideNavPanel.Visibility = Visibility.Collapsed;
        SlidesScroller.Visibility = Visibility.Collapsed;
        SheetTabsScroller.Visibility = Visibility.Visible;
        SheetGridHost.Visibility = Visibility.Visible;

        activeWorkbook = model;
        activeExcelTerms = ExtractMatchTerms(hit, query);
        excelMatches.Clear();
        currentExcelMatchIndex = 0;
        sheetTabButtons.Clear();
        SheetTabsPanel.Children.Clear();
        activeSheetIndex = -1;

        for (int s = 0; s < model.Sheets.Count; s++)
        {
            var sheet = model.Sheets[s];
            int sheetIndex = s;
            for (int r = 0; r < sheet.Rows.Count; r++)
            {
                var row = sheet.Rows[r];
                if (activeExcelTerms.Count > 0 && row.Any(cell => ContainsAnyTerm(cell, activeExcelTerms)))
                {
                    excelMatches.Add((sheetIndex, r, new SheetRowItem(r + 1, row, true)));
                }
            }
        }

        string? preferredSheet = ParseSheetNameHint(hit.Preview);
        int initialSheetIndex = 0;
        int? initialRowIndex = null;
        if (excelMatches.Count > 0)
        {
            int idx = preferredSheet is not null
                ? excelMatches.FindIndex(m => string.Equals(model.Sheets[m.SheetIndex].Name, preferredSheet, StringComparison.OrdinalIgnoreCase))
                : -1;
            if (idx < 0) idx = 0;
            currentExcelMatchIndex = idx;
            initialSheetIndex = excelMatches[idx].SheetIndex;
            initialRowIndex = excelMatches[idx].RowIndex;
        }
        else if (preferredSheet is not null)
        {
            int idx = model.Sheets.ToList().FindIndex(s => string.Equals(s.Name, preferredSheet, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) initialSheetIndex = idx;
        }

        OfficeSummaryLabel.Text = UiText.Get(UiStrings.PreviewSheetCount, model.Sheets.Count);

        for (int s = 0; s < model.Sheets.Count; s++)
        {
            int sheetIdx = s;
            bool sheetHasMatch = excelMatches.Any(m => m.SheetIndex == sheetIdx);
            var tabBtn = new Button
            {
                Content = model.Sheets[s].Name + (sheetHasMatch ? " •" : ""),
                Padding = new Thickness(12, 6, 12, 6),
                Margin = new Thickness(0, 0, 6, 0),
                FontSize = 12
            };
            tabBtn.Click += (_, _) => SelectExcelSheet(sheetIdx);
            sheetTabButtons.Add(tabBtn);
            SheetTabsPanel.Children.Add(tabBtn);
        }

        if (excelMatches.Count > 0)
        {
            var first = excelMatches[currentExcelMatchIndex];
            OfficeMatchPill.Visibility = Visibility.Visible;
            OfficeMatchLabel.Text = UiText.Get(UiStrings.PillReasonSheetRow, model.Sheets[first.SheetIndex].Name, first.RowIndex + 1)
                + (excelMatches.Count > 1 ? $" ({excelMatches.Count})" : "");
            OfficeJumpButton.Visibility = Visibility.Visible;
        }
        else if (preferredSheet is not null)
        {
            OfficeMatchPill.Visibility = Visibility.Visible;
            OfficeMatchLabel.Text = UiText.Get(UiStrings.PillReasonSheet, preferredSheet);
            OfficeJumpButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            OfficeMatchPill.Visibility = Visibility.Collapsed;
            OfficeJumpButton.Visibility = Visibility.Collapsed;
        }

        SelectExcelSheet(initialSheetIndex, initialRowIndex);
        Note.Text = (excelMatches.Count > 0
            ? UiText.Get(UiStrings.PillReasonSheetRow, model.Sheets[initialSheetIndex].Name, (initialRowIndex ?? 0) + 1) + " · "
            : "") + hit.Path;
    }

    void SelectExcelSheet(int sheetIndex, int? scrollToRow = null)
    {
        if (activeWorkbook is null || sheetIndex < 0 || sheetIndex >= activeWorkbook.Sheets.Count) return;
        activeSheetIndex = sheetIndex;

        for (int i = 0; i < sheetTabButtons.Count; i++)
        {
            var btn = sheetTabButtons[i];
            if (i == sheetIndex)
            {
                btn.SetResourceReference(Control.BackgroundProperty, "AccentSoft");
                btn.SetResourceReference(Control.BorderBrushProperty, "FocusBrush");
                btn.FontWeight = FontWeights.SemiBold;
            }
            else
            {
                btn.SetResourceReference(Control.BackgroundProperty, "RaisedBrush");
                btn.SetResourceReference(Control.BorderBrushProperty, "BorderBrush");
                btn.FontWeight = FontWeights.Normal;
            }
        }

        SheetGridHost.Children.Clear();
        activeSheetList = null;
        activeSheetRows = null;

        var sheet = activeWorkbook.Sheets[sheetIndex];
        if (sheet.Rows.Count == 0)
        {
            var empty = new TextBlock
            {
                Text = UiText.Get(UiStrings.PreviewSheetEmpty),
                Margin = new Thickness(12),
                FontSize = 13
            };
            empty.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            SheetGridHost.Children.Add(empty);
            return;
        }

        int colCount = Math.Max(1, sheet.Rows.Max(r => r.Count));
        var colWidths = new double[colCount];
        Array.Fill(colWidths, 88d);
        for (int r = 0; r < Math.Min(sheet.Rows.Count, 80); r++)
        {
            var row = sheet.Rows[r];
            for (int c = 0; c < Math.Min(row.Count, colCount); c++)
            {
                double est = Math.Clamp(row[c].Length * 7.6 + 22, 82, 240);
                if (est > colWidths[c]) colWidths[c] = est;
            }
        }

        const double rowHeaderWidth = 52;
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Column letters header
        var headerRow = new StackPanel { Orientation = Orientation.Horizontal };
        var cornerCell = new Border
        {
            Width = rowHeaderWidth,
            Padding = new Thickness(6, 6, 6, 6),
            BorderThickness = new Thickness(0, 0, 1, 1)
        };
        cornerCell.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        cornerCell.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        cornerCell.Child = new TextBlock
        {
            Text = "#",
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center
        }.UseTheme(TextBlock.ForegroundProperty, "Muted");
        headerRow.Children.Add(cornerCell);

        for (int c = 0; c < colCount; c++)
        {
            var colCell = new Border
            {
                Width = colWidths[c],
                Padding = new Thickness(8, 6, 8, 6),
                BorderThickness = new Thickness(0, 0, 1, 1)
            };
            colCell.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
            colCell.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            colCell.Child = new TextBlock
            {
                Text = ColumnLetter(c),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center
            }.UseTheme(TextBlock.ForegroundProperty, "Muted");
            headerRow.Children.Add(colCell);
        }
        Grid.SetRow(headerRow, 0);
        grid.Children.Add(headerRow);

        var rowItems = new List<SheetRowItem>(sheet.Rows.Count);
        for (int r = 0; r < sheet.Rows.Count; r++)
        {
            var row = sheet.Rows[r];
            bool isMatch = activeExcelTerms.Count > 0 && row.Any(cell => ContainsAnyTerm(cell, activeExcelTerms));
            rowItems.Add(new SheetRowItem(r + 1, row, isMatch));
        }

        var list = new ListBox
        {
            ItemsSource = rowItems,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Left
        };
        list.SetResourceReference(Control.ForegroundProperty, "Ink");
        ScrollViewer.SetCanContentScroll(list, true);
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Auto);
        VirtualizingPanel.SetIsVirtualizing(list, true);
        VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
        VirtualizingPanel.SetScrollUnit(list, ScrollUnit.Pixel);

        var rowContainerStyle = new Style(typeof(ListBoxItem));
        rowContainerStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        rowContainerStyle.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0)));
        var cpFactory = new FrameworkElementFactory(typeof(ContentPresenter));
        rowContainerStyle.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate(typeof(ListBoxItem)) { VisualTree = cpFactory }));
        list.ItemContainerStyle = rowContainerStyle;

        var rowHostFactory = new FrameworkElementFactory(typeof(Border));
        rowHostFactory.SetValue(Border.BorderThicknessProperty, new Thickness(0, 0, 0, 1));
        rowHostFactory.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        rowHostFactory.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding(nameof(SheetRowItem.RowBackgroundKey))
        {
            Converter = SheetBrushLookupConverter.Instance
        });

        var rowStackFactory = new FrameworkElementFactory(typeof(StackPanel));
        rowStackFactory.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);

        var numBorderFactory = new FrameworkElementFactory(typeof(Border));
        numBorderFactory.SetValue(FrameworkElement.WidthProperty, rowHeaderWidth);
        numBorderFactory.SetValue(Border.PaddingProperty, new Thickness(6, 5, 6, 5));
        numBorderFactory.SetValue(Border.BorderThicknessProperty, new Thickness(0, 0, 1, 0));
        numBorderFactory.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        numBorderFactory.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        var numTextFactory = new FrameworkElementFactory(typeof(TextBlock));
        numTextFactory.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(SheetRowItem.Number)));
        numTextFactory.SetValue(TextBlock.FontSizeProperty, 11.0);
        numTextFactory.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        numTextFactory.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        numBorderFactory.AppendChild(numTextFactory);
        rowStackFactory.AppendChild(numBorderFactory);

        var capturedTerms = activeExcelTerms.ToArray();
        for (int c = 0; c < colCount; c++)
        {
            int colIdx = c;
            var cellBorderFactory = new FrameworkElementFactory(typeof(Border));
            cellBorderFactory.SetValue(FrameworkElement.WidthProperty, colWidths[colIdx]);
            cellBorderFactory.SetValue(Border.PaddingProperty, new Thickness(8, 5, 8, 5));
            cellBorderFactory.SetValue(Border.BorderThicknessProperty, new Thickness(0, 0, 1, 0));
            cellBorderFactory.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");

            var cellTextFactory = new FrameworkElementFactory(typeof(TextBlock));
            cellTextFactory.SetValue(TextBlock.FontSizeProperty, 12.0);
            cellTextFactory.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            cellTextFactory.SetValue(HighlightRunBehavior.TermsProperty, capturedTerms);
            cellTextFactory.SetBinding(HighlightRunBehavior.SourceTextProperty, new System.Windows.Data.Binding($"Cells[{colIdx}]") { FallbackValue = "" });
            cellTextFactory.SetBinding(FrameworkElement.ToolTipProperty, new System.Windows.Data.Binding($"Cells[{colIdx}]") { FallbackValue = null });
            cellTextFactory.SetBinding(TextBlock.FontWeightProperty, new System.Windows.Data.Binding(nameof(SheetRowItem.RowFontWeight)));
            cellBorderFactory.AppendChild(cellTextFactory);
            rowStackFactory.AppendChild(cellBorderFactory);
        }

        rowHostFactory.AppendChild(rowStackFactory);
        list.ItemTemplate = new DataTemplate { VisualTree = rowHostFactory };

        Grid.SetRow(list, 1);
        grid.Children.Add(list);

        var horizontalScroller = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = grid
        };
        var sheetFrame = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Child = horizontalScroller
        };
        sheetFrame.SetResourceReference(Border.BackgroundProperty, "RaisedBrush");
        sheetFrame.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        SheetGridHost.Children.Add(sheetFrame);

        activeSheetList = list;
        activeSheetRows = rowItems;

        if (scrollToRow is int targetRow && targetRow >= 0 && targetRow < rowItems.Count)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                list.ScrollIntoView(rowItems[targetRow]);
                list.SelectedItem = rowItems[targetRow];
            }), DispatcherPriority.Loaded);
        }
    }

    void OfficeJump_Click(object sender, RoutedEventArgs e)
    {
        if (officeIsPowerPoint)
        {
            if (slideMatches.Count == 0) return;
            currentSlideMatchIndex = (currentSlideMatchIndex + 1) % slideMatches.Count;
            var target = slideMatches[currentSlideMatchIndex];
            OfficeMatchLabel.Text = UiText.Get(UiStrings.PillReasonSlide, target.SlideNumber)
                + (slideMatches.Count > 1 ? $" ({currentSlideMatchIndex + 1}/{slideMatches.Count})" : "");
            JumpToSlideIndex(target.SlideIndex);
            return;
        }

        if (activeWorkbook is null || excelMatches.Count == 0) return;
        currentExcelMatchIndex = (currentExcelMatchIndex + 1) % excelMatches.Count;
        var match = excelMatches[currentExcelMatchIndex];
        string sheetName = activeWorkbook.Sheets[match.SheetIndex].Name;
        OfficeMatchLabel.Text = UiText.Get(UiStrings.PillReasonSheetRow, sheetName, match.RowIndex + 1)
            + (excelMatches.Count > 1 ? $" ({currentExcelMatchIndex + 1}/{excelMatches.Count})" : "");
        if (activeSheetIndex != match.SheetIndex)
        {
            SelectExcelSheet(match.SheetIndex, match.RowIndex);
        }
        else if (activeSheetList is not null && activeSheetRows is not null && match.RowIndex < activeSheetRows.Count)
        {
            var item = activeSheetRows[match.RowIndex];
            activeSheetList.ScrollIntoView(item);
            activeSheetList.SelectedItem = item;
        }
    }

    static string ColumnLetter(int zeroBasedIndex)
    {
        var sb = new StringBuilder(3);
        int n = zeroBasedIndex;
        while (n >= 0)
        {
            sb.Insert(0, (char)('A' + (n % 26)));
            n = (n / 26) - 1;
        }
        return sb.ToString();
    }

    internal static TextBlock BuildHighlightedTextBlock(string text, IReadOnlyList<string> terms, double fontSize, FontWeight weight, FontFamily font, Brush? inactiveMatchBrush = null)
    {
        var tb = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = fontSize,
            FontWeight = weight,
            FontFamily = font,
            LineHeight = fontSize + 5
        }.UseTheme(TextBlock.ForegroundProperty, "Ink");
        var brush = inactiveMatchBrush ?? CreateHighlightBrushes().Inactive;
        AppendSyntaxHighlightedRuns(tb.Inlines, text, [], FindTermSpans(text, terms), brush, null);
        return tb;
    }

    internal static int? ParseSlideNumberHint(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var m = Regex.Match(text, @"\[(?:Diapositiva|Slide)\s+(\d+)\]", RegexOptions.IgnoreCase);
        return m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n > 0 ? n : null;
    }

    internal static string? ParseSheetNameHint(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var m = Regex.Match(text, @"\[(?:Hoja|Sheet):\s*([^\[\]\r\n]{1,64})\]", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value.Trim() : null;
    }

    internal static string TruncateLabel(string value, int maxLength)
    {
        string trimmed = Regex.Replace(value.Trim(), @"\s+", " ");
        if (trimmed.Length <= maxLength) return trimmed;
        return trimmed[..Math.Max(1, maxLength - 1)].TrimEnd() + "…";
    }

    internal sealed record SheetRowItem(int Number, IReadOnlyList<string> Cells, bool IsMatch)
    {
        public string RowBackgroundKey => IsMatch ? "AccentSoft" : Number == 1 ? "SurfaceBrush" : Number % 2 == 0 ? "RaisedBrush" : "SurfaceBrush";
        public FontWeight RowFontWeight => Number == 1 ? FontWeights.SemiBold : FontWeights.Normal;
    }

    sealed class SheetBrushLookupConverter : System.Windows.Data.IValueConverter
    {
        internal static readonly SheetBrushLookupConverter Instance = new();
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
            value is string key ? Application.Current?.TryFindResource(key) ?? Brushes.Transparent : Brushes.Transparent;
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => System.Windows.Data.Binding.DoNothing;
    }

    static class HighlightRunBehavior
    {
        public static readonly DependencyProperty SourceTextProperty = DependencyProperty.RegisterAttached(
            "SourceText", typeof(string), typeof(HighlightRunBehavior), new PropertyMetadata("", OnChanged));

        public static readonly DependencyProperty TermsProperty = DependencyProperty.RegisterAttached(
            "Terms", typeof(string[]), typeof(HighlightRunBehavior), new PropertyMetadata(Array.Empty<string>(), OnChanged));

        public static void SetSourceText(DependencyObject obj, string value) => obj.SetValue(SourceTextProperty, value);
        public static string GetSourceText(DependencyObject obj) => (string)obj.GetValue(SourceTextProperty);
        public static void SetTerms(DependencyObject obj, string[] value) => obj.SetValue(TermsProperty, value);
        public static string[] GetTerms(DependencyObject obj) => (string[])obj.GetValue(TermsProperty);

        static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not TextBlock tb) return;
            string text = GetSourceText(tb) ?? "";
            string[] terms = GetTerms(tb) ?? [];
            tb.Inlines.Clear();
            if (text.Length == 0) return;
            if (terms.Length == 0)
            {
                tb.Inlines.Add(new Run(text));
                return;
            }
            var (inactive, _, _) = CreateHighlightBrushes();
            var spans = FindTermSpans(text, terms);
            if (spans.Count == 0)
            {
                tb.Inlines.Add(new Run(text));
                return;
            }
            int cursor = 0;
            foreach (var (start, length) in spans)
            {
                if (start > cursor) tb.Inlines.Add(new Run(text.Substring(cursor, start - cursor)));
                var run = new Run(text.Substring(start, length)) { Background = inactive, FontWeight = FontWeights.Bold };
                if (ThemePalette.HighContrast) run.Foreground = SystemColors.HighlightTextBrush;
                tb.Inlines.Add(run);
                cursor = start + length;
            }
            if (cursor < text.Length) tb.Inlines.Add(new Run(text.Substring(cursor)));
        }
    }

    async Task LoadMediaPreview(Hit hit, IndexStore store)
    {
        var mediaData = await Task.Run(() =>
        {
            var evidence = store.ContentEvidenceFor(hit.Path, hit.Preview);
            string? body = evidence.Media.Count > 0 ? store.DocumentBody(hit.Path) : null;
            return (evidence, body);
        }, cancellation.Token);
        if (cancellation.IsCancellationRequested) return;

        var moments = BuildMediaMoments(hit, mediaData.evidence, mediaData.body);
        var primaryTime = hit.Media?.StartSeconds ?? moments.FirstOrDefault().Seconds as double?;
        if (moments.Count == 0) primaryTime = hit.Media?.StartSeconds ?? mediaData.evidence.Media.FirstOrDefault(m => m.StartSeconds.HasValue)?.StartSeconds;
        initialMediaPosition = primaryTime.HasValue ? TimeSpan.FromSeconds(primaryTime.Value) : null;

        PopulateMediaMoments(moments);
        ShowSurface(PreviewSurface.Video);
        Video.IsMuted = true;
        playing = resumeVideo = true;
        Video.Source = new Uri(hit.Path);
        Video.Play();
        ShowPlayback();
        Note.Text = UiText.Get(UiStrings.LocalPlayback)
            + (hit.Media?.StartSeconds is double start ? " · " + UiText.Get(UiStrings.MediaEvidence) + $" {TimeSpan.FromSeconds(start):hh\\:mm\\:ss}" + (hit.Media.EndSeconds is double end ? $"–{TimeSpan.FromSeconds(end):hh\\:mm\\:ss}" : "") : "")
            + (hit.Media?.StartSeconds is not null && !hit.Preview.Contains(ScoutLocalization.Text(UiStrings.MediaCoverage, "es-MX"), StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(hit.Preview) ? " · «" + hit.Preview.Trim() + "»" : "")
            + UiText.Get(UiStrings.FormatsDependWindowsCodecs);
    }

    static List<(double Seconds, string? Snippet)> BuildMediaMoments(Hit hit, IndexedContentEvidence evidence, string? body)
    {
        var moments = new List<(double Seconds, string? Snippet)>();
        var seenSeconds = new HashSet<long>();
        void AddMoment(double seconds, string? rawSnippet)
        {
            long bucket = (long)Math.Round(Math.Max(0, seconds));
            if (!seenSeconds.Add(bucket)) return;
            string? clean = CleanMediaSnippet(rawSnippet);
            moments.Add((Math.Max(0, seconds), clean));
        }

        if (hit.Media?.StartSeconds is double hitStart)
            AddMoment(hitStart, hit.Preview);

        foreach (var segment in evidence.Media)
        {
            if (segment.StartSeconds is not double start) continue;
            string? snippet = null;
            if (!string.IsNullOrEmpty(body) && segment.StartUtf16 >= 0 && segment.LengthUtf16 > 0 && segment.StartUtf16 + segment.LengthUtf16 <= body.Length)
                snippet = body.Substring(segment.StartUtf16, segment.LengthUtf16);
            AddMoment(start, snippet);
            if (moments.Count >= 8) break;
        }
        return moments;
    }

    static string? CleanMediaSnippet(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var clean = raw.Replace("[", "", StringComparison.Ordinal).Replace("]", "", StringComparison.Ordinal).Trim();
        clean = Regex.Replace(clean, @"\s+", " ");
        if (clean.Contains(ScoutLocalization.Text(UiStrings.MediaCoverage, "es-MX"), StringComparison.Ordinal)) return null;
        return clean.Length > 28 ? clean[..27] + "…" : clean;
    }

    void PopulateMediaMoments(List<(double Seconds, string? Snippet)> moments)
    {
        MediaMoments.Children.Clear();
        mediaMomentButtons.Clear();
        if (moments.Count == 0)
        {
            MediaMoments.Visibility = Visibility.Collapsed;
            return;
        }

        var label = new TextBlock
        {
            Text = UiText.Get(UiStrings.PreviewMatchedMoments),
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 4)
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        MediaMoments.Children.Add(label);

        foreach (var (seconds, snippet) in moments)
        {
            string clock = MediaChannels.Clock(seconds);
            string caption = string.IsNullOrWhiteSpace(snippet) ? clock : $"{clock} · «{snippet}»";
            var pill = new Button
            {
                Content = caption,
                Padding = new Thickness(8, 3, 8, 3),
                Margin = new Thickness(0, 0, 6, 4),
                FontSize = 11,
                Tag = seconds
            };
            pill.Click += MediaMoment_Click;
            MediaMoments.Children.Add(pill);
            mediaMomentButtons.Add((seconds, pill));
        }
        MediaMoments.Visibility = Visibility.Visible;
        if (initialMediaPosition is { } pos) HighlightNearestMediaMoment(pos.TotalSeconds);
    }

    void MediaMoment_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: double seconds } || Video.Source is null) return;
        var target = TimeSpan.FromSeconds(seconds);
        if (Video.NaturalDuration.HasTimeSpan && target >= Video.NaturalDuration.TimeSpan)
            target = Video.NaturalDuration.TimeSpan > TimeSpan.FromSeconds(1) ? Video.NaturalDuration.TimeSpan - TimeSpan.FromSeconds(1) : TimeSpan.Zero;
        Video.Position = target;
        if (!playing && !suspended) { Video.Play(); playing = true; resumeVideo = true; ShowPlayback(); timer.Start(); }
        if (Video.NaturalDuration.HasTimeSpan)
        {
            updating = true;
            Seek.Value = target.TotalSeconds;
            Time.Text = $"{target:mm\\:ss} / {Video.NaturalDuration.TimeSpan:mm\\:ss}";
            updating = false;
        }
        HighlightNearestMediaMoment(target.TotalSeconds);
    }

    void HighlightNearestMediaMoment(double currentSeconds)
    {
        if (mediaMomentButtons.Count == 0) return;
        int nearestIndex = -1;
        double bestDistance = double.MaxValue;
        for (int i = 0; i < mediaMomentButtons.Count; i++)
        {
            double d = Math.Abs(mediaMomentButtons[i].Seconds - currentSeconds);
            if (d < bestDistance) { bestDistance = d; nearestIndex = i; }
        }
        for (int i = 0; i < mediaMomentButtons.Count; i++)
        {
            var pill = mediaMomentButtons[i].Pill;
            if (i == nearestIndex)
            {
                pill.SetResourceReference(Control.BackgroundProperty, "AccentSoft");
                pill.FontWeight = FontWeights.SemiBold;
            }
            else
            {
                pill.ClearValue(Control.BackgroundProperty);
                pill.FontWeight = FontWeights.Normal;
            }
        }
    }

    MediaArtifact ResolveFfmpegArtifact()
    {
        var opts = preferences ?? new ScoutSettings();
        if (opts.Media.Ffmpeg.IsConfigured) return opts.Media.Ffmpeg;
        var paths = NativeSemanticEngineAdapter.ResolveRuntimePaths(
            new SemanticEngineOptions(opts.SemanticBackend, opts.SemanticDevice, opts.SemanticNativeDevice, opts.SemanticNativeRuntimePath, opts.SemanticNativeModelPath, opts.SemanticMode),
            AppContext.BaseDirectory);
        return NativeMediaTools.Load(paths.ModelPath, paths.RuntimePath)?.Ffmpeg ?? new MediaArtifact();
    }

    async Task<PreviewImage> LoadHeifImageAsync(string path, CancellationToken token)
    {
        var ffmpeg = await Task.Run(ResolveFfmpegArtifact, token);
        string work = Path.Combine(Path.GetTempPath(), "Scout-heif-preview-" + Guid.NewGuid().ToString("N"));
        string png = Path.Combine(work, "image.png");
        Directory.CreateDirectory(work);
        try
        {
            await HeifImage.ToPngAsync(ffmpeg, path, png, 1600, token);
            return await Task.Run(() => BoundedPreviewImage.Load(png, 1600, token), token);
        }
        finally
        {
            try { if (File.Exists(png)) File.Delete(png); if (Directory.Exists(work)) Directory.Delete(work); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    static async Task<string> ReadPreviewContentAsync(string path, string ext, IndexStore store, CancellationToken token)
    {
        var extraction = await Task.Run(() => ContentReader.ReadDetailed(path, token), token);
        if (!string.IsNullOrEmpty(extraction.Text)) return extraction.Text;

        if (extraction.Coverage == ExtractionCoverage.Unsupported || (extraction.Coverage == ExtractionCoverage.Skipped && ext is not (".docx" or ".odt" or ".ipynb")))
            return await Task.Run(() => ReadBoundedTextFallback(path, token), token);

        if (ext is ".docx" or ".odt" or ".ipynb")
        {
            var indexed = await Task.Run(() => store.DocumentBody(path), token);
            if (!string.IsNullOrEmpty(indexed)) return indexed;
        }
        return extraction.Text;
    }

    static string ReadBoundedTextFallback(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(file);
        var chars = new char[300_001];
        int count = reader.ReadBlock(chars, 0, chars.Length);
        return new string(chars, 0, Math.Min(count, 300_000));
    }

    void SetPlainText(string message)
    {
        ResetTextCardFrame(documentSheet: false, codeSheet: false);
        matchAnchors.Clear();
        syntaxRuns.Clear();
        primaryWashParagraphs.Clear();
        primaryMatchParagraph = null;
        currentMatchIndex = 0;
        TextMatchBar.Visibility = Visibility.Collapsed;
        var doc = new FlowDocument
        {
            PagePadding = new Thickness(4, 2, 4, 2),
            FontFamily = Application.Current.TryFindResource("UiFont") as FontFamily ?? FontFamily,
            FontSize = 13
        };
        doc.SetResourceReference(FlowDocument.ForegroundProperty, "Ink");
        doc.Blocks.Add(new Paragraph(new Run(message)) { Margin = new Thickness(0) });
        Text.Document = doc;
    }

    sealed record TextMatchResult(int? PrimaryLine, int? EndLine, string? Symbol, List<string> Terms);

    internal static List<string> ExtractMatchTerms(Hit hit, string query)
    {
        var rawTerms = new List<string>();
        if (!string.IsNullOrWhiteSpace(hit.Preview))
        {
            foreach (Match m in Regex.Matches(hit.Preview, @"\[([^\[\]\r\n]{1,64})\]"))
            {
                var value = m.Groups[1].Value.Trim();
                if (value.Length >= 2) rawTerms.Add(value);
            }

            string cleaned = hit.Preview.Replace("[", "", StringComparison.Ordinal).Replace("]", "", StringComparison.Ordinal);
            var fragments = cleaned.Split(['…'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var fragment in fragments)
            {
                string trimmed = fragment.Trim('.', ' ');
                if (trimmed.Length is >= 4 and <= 80 && !trimmed.Contains('\n'))
                    rawTerms.Add(trimmed);
            }
        }

        var parsedQuery = string.IsNullOrWhiteSpace(query) ? "" : SearchQuery.Parse(query).Text;
        foreach (Match m in Regex.Matches(parsedQuery, @"[\p{L}\p{N}_]{3,}"))
            rawTerms.Add(m.Value);

        if (rawTerms.Count == 0 && !string.IsNullOrWhiteSpace(hit.Preview))
        {
            string cleaned = hit.Preview.Replace("[", "", StringComparison.Ordinal).Replace("]", "", StringComparison.Ordinal);
            foreach (Match m in Regex.Matches(cleaned, @"[\p{L}\p{N}_]{3,}"))
            {
                rawTerms.Add(m.Value);
                if (rawTerms.Count >= 8) break;
            }
        }

        return rawTerms
            .Where(t => t.Length >= 2)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(t => t.Length)
            .Take(16)
            .ToList();
    }

    static TextMatchResult LocateTextMatches(Hit hit, string content, string[] lines, string query)
    {
        int? primaryLine = hit.Code is { StartLine: > 0 } cl ? Math.Clamp(cl.StartLine, 1, lines.Length) : null;
        int? endLine = hit.Code is { EndLine: > 0 } ce ? Math.Clamp(ce.EndLine, 1, lines.Length) : null;
        string? symbol = hit.Code?.Symbol;

        bool isCode = SearchQuery.IsCode(hit.Path);
        if (isCode && primaryLine is null && !string.IsNullOrWhiteSpace(hit.Preview))
        {
            var located = CodeEvidence.Locate(hit.Path, content, hit.Preview);
            if (located is not null)
            {
                primaryLine = Math.Clamp(located.StartLine, 1, lines.Length);
                endLine = Math.Clamp(located.EndLine, 1, lines.Length);
                symbol ??= located.Symbol;
            }
        }

        var terms = ExtractMatchTerms(hit, query);
        if (primaryLine is null && !string.IsNullOrWhiteSpace(hit.Preview))
        {
            string cleaned = hit.Preview.Replace("[", "", StringComparison.Ordinal).Replace("]", "", StringComparison.Ordinal);
            foreach (var fragment in cleaned.Split(['…'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string trimmed = fragment.Trim('.', ' ');
                if (trimmed.Length < 4) continue;
                primaryLine = FindFragmentLine(lines, trimmed);
                if (primaryLine.HasValue) break;
            }
        }

        if (primaryLine is null && terms.Count > 0)
        {
            for (int i = 0; i < lines.Length; i++)
            {
                if (ContainsAnyTerm(lines[i], terms))
                {
                    primaryLine = i + 1;
                    break;
                }
            }
        }

        return new(primaryLine, endLine, symbol, terms);
    }

    internal static int? FindFragmentLine(string[] lines, string fragment)
    {
        var fragmentLines = fragment.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string needle = fragmentLines.FirstOrDefault(l => l.Length >= 4) ?? fragment;
        string collapsedNeedle = Regex.Replace(needle.Trim(), @"\s+", " ");
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].Contains(needle, StringComparison.OrdinalIgnoreCase)) return i + 1;
            if (collapsedNeedle.Length >= 6 && Regex.Replace(lines[i].Trim(), @"\s+", " ").Contains(collapsedNeedle, StringComparison.OrdinalIgnoreCase))
                return i + 1;
        }
        return null;
    }

    internal static bool ContainsAnyTerm(string line, IReadOnlyList<string> terms)
    {
        foreach (var term in terms)
            if (line.Contains(term, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    internal static List<(int Start, int Length)> FindTermSpans(string line, IReadOnlyList<string> terms)
    {
        var spans = new List<(int Start, int Length)>();
        if (terms.Count == 0 || line.Length == 0) return spans;

        int pos = 0;
        while (pos < line.Length)
        {
            int bestStart = -1, bestLen = 0;
            foreach (var term in terms)
            {
                if (string.IsNullOrEmpty(term)) continue;
                int idx = line.IndexOf(term, pos, StringComparison.OrdinalIgnoreCase);
                if (idx >= 0 && (bestStart < 0 || idx < bestStart || (idx == bestStart && term.Length > bestLen)))
                {
                    bestStart = idx;
                    bestLen = term.Length;
                }
            }
            if (bestStart < 0) break;
            spans.Add((bestStart, bestLen));
            pos = bestStart + bestLen;
        }
        return spans;
    }

    internal static (Brush Inactive, Brush Active, Brush LineWash) CreateHighlightBrushes()
    {
        if (ThemePalette.HighContrast)
            return (SystemColors.HighlightBrush, SystemColors.HighlightBrush, SystemColors.ControlBrush);

        var accent = ThemePalette.Brush("Accent").Color;
        var inactive = new SolidColorBrush(Color.FromArgb(0x45, accent.R, accent.G, accent.B));
        inactive.Freeze();
        var active = new SolidColorBrush(Color.FromArgb(0x88, accent.R, accent.G, accent.B));
        active.Freeze();
        var wash = new SolidColorBrush(Color.FromArgb(0x20, accent.R, accent.G, accent.B));
        wash.Freeze();
        return (inactive, active, wash);
    }

    internal static void AppendRichRuns(
        InlineCollection inlines,
        IReadOnlyList<RichRun> runs,
        IReadOnlyList<string> terms,
        Brush inactiveMatchBrush,
        List<Run>? matchRuns,
        FontFamily? codeFont = null)
    {
        foreach (var rich in runs)
        {
            if (string.IsNullOrEmpty(rich.Text)) continue;
            var matchSpans = FindTermSpans(rich.Text, terms);
            void EmitSegment(string text, bool isMatch)
            {
                var run = new Run(text);
                if (rich.Bold) run.FontWeight = FontWeights.Bold;
                if (rich.Italic) run.FontStyle = FontStyles.Italic;
                if (rich.Underline) run.TextDecorations = TextDecorations.Underline;
                if (rich.Code)
                {
                    if (codeFont is not null) run.FontFamily = codeFont;
                    if (!isMatch) run.SetResourceReference(TextElement.BackgroundProperty, "PreviewCanvasBrush");
                }
                if (isMatch)
                {
                    run.Background = inactiveMatchBrush;
                    run.FontWeight = FontWeights.Bold;
                    if (ThemePalette.HighContrast) run.Foreground = SystemColors.HighlightTextBrush;
                    matchRuns?.Add(run);
                }
                inlines.Add(run);
            }

            if (matchSpans.Count == 0)
            {
                EmitSegment(rich.Text, false);
            }
            else
            {
                int cursor = 0;
                foreach (var (start, length) in matchSpans)
                {
                    if (start > cursor) EmitSegment(rich.Text.Substring(cursor, start - cursor), false);
                    EmitSegment(rich.Text.Substring(start, length), true);
                    cursor = start + length;
                }
                if (cursor < rich.Text.Length) EmitSegment(rich.Text.Substring(cursor), false);
            }
        }
    }

    internal static void AppendSyntaxHighlightedRuns(
        InlineCollection inlines,
        string lineText,
        IReadOnlyList<SyntaxSpan> syntaxSpans,
        IReadOnlyList<(int Start, int Length)> matchSpans,
        Brush inactiveMatchBrush,
        List<Run>? matchRuns,
        List<(SyntaxKind Kind, Run Run)>? trackedSyntaxRuns = null)
    {
        if (lineText.Length == 0) return;

        void EmitSegment(int start, int length, SyntaxKind kind, bool isMatch)
        {
            if (length <= 0) return;
            var run = new Run(lineText.Substring(start, length));
            var syntaxBrush = SyntaxBrushFor(kind);
            if (syntaxBrush is not null) run.Foreground = syntaxBrush;
            if (IsItalicSyntax(kind)) run.FontStyle = FontStyles.Italic;
            if (kind is SyntaxKind.Keyword or SyntaxKind.Attribute) run.FontWeight = FontWeights.Medium;

            if (isMatch)
            {
                run.Background = inactiveMatchBrush;
                run.FontWeight = FontWeights.Bold;
                if (ThemePalette.HighContrast) run.Foreground = SystemColors.HighlightTextBrush;
                matchRuns?.Add(run);
            }
            else if (syntaxBrush is not null)
            {
                trackedSyntaxRuns?.Add((kind, run));
            }
            inlines.Add(run);
        }

        if (syntaxSpans.Count == 0)
        {
            if (matchSpans.Count == 0)
            {
                inlines.Add(new Run(lineText));
                return;
            }
            int cursor = 0;
            foreach (var (mStart, mLen) in matchSpans)
            {
                if (mStart > cursor) EmitSegment(cursor, mStart - cursor, SyntaxKind.Plain, false);
                EmitSegment(mStart, mLen, SyntaxKind.Plain, true);
                cursor = mStart + mLen;
            }
            if (cursor < lineText.Length) EmitSegment(cursor, lineText.Length - cursor, SyntaxKind.Plain, false);
            return;
        }

        int mIdx = 0;
        foreach (var syn in syntaxSpans)
        {
            int sPos = syn.Start;
            int sEnd = Math.Min(lineText.Length, syn.Start + syn.Length);
            if (sPos >= sEnd) continue;

            while (mIdx < matchSpans.Count && matchSpans[mIdx].Start + matchSpans[mIdx].Length <= sPos) mIdx++;

            int cur = sPos;
            int scan = mIdx;
            while (cur < sEnd && scan < matchSpans.Count)
            {
                var (mStart, mLen) = matchSpans[scan];
                int mEnd = mStart + mLen;
                if (mStart >= sEnd) break;
                if (mStart > cur)
                    EmitSegment(cur, mStart - cur, syn.Kind, false);
                int hitStart = Math.Max(cur, mStart);
                int hitEnd = Math.Min(sEnd, mEnd);
                if (hitEnd > hitStart)
                    EmitSegment(hitStart, hitEnd - hitStart, syn.Kind, true);
                cur = hitEnd;
                if (mEnd <= sEnd) scan++;
                else break;
            }
            if (cur < sEnd)
                EmitSegment(cur, sEnd - cur, syn.Kind, false);
        }
    }

    void RenderRichTextDocument(string content, Hit hit, string query)
    {
        textBarIsWordDocument = false;
        matchAnchors.Clear();
        syntaxRuns.Clear();
        primaryWashParagraphs.Clear();
        primaryMatchParagraph = null;
        currentMatchIndex = 0;

        string normalized = content.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        string[] lines = normalized.Split('\n');
        var matchInfo = LocateTextMatches(hit, normalized, lines, query);

        var language = CodeSyntaxHighlighter.DetectLanguage(hit.Path);
        bool isCode = SearchQuery.IsCode(hit.Path) || language != SyntaxLanguage.Plain;
        bool useSyntax = language != SyntaxLanguage.Plain;
        ResetTextCardFrame(documentSheet: false, codeSheet: isCode);

        int totalLines = lines.Length;
        int windowStart = 1, windowEnd = totalLines;
        const int maxLines = 2000, maxRenderedChars = 260_000, maxSingleLineChars = 8000;

        if (totalLines > maxLines || normalized.Length > maxRenderedChars)
        {
            int anchor = matchInfo.PrimaryLine ?? 1;
            windowStart = Math.Max(1, anchor - 450);
            windowEnd = Math.Min(totalLines, windowStart + maxLines - 1);
            int budget = 0;
            for (int i = windowStart; i <= windowEnd; i++)
            {
                budget += Math.Min(lines[i - 1].Length, maxSingleLineChars) + 1;
                if (budget > maxRenderedChars && i >= anchor + 50)
                {
                    windowEnd = i;
                    break;
                }
            }
        }

        (inactiveMatchBrush, activeMatchBrush, lineWashBrush) = CreateHighlightBrushes();

        var doc = new FlowDocument
        {
            PagePadding = new Thickness(isCode ? 6 : 4, 4, isCode ? 8 : 4, 4),
            FontFamily = isCode ? new FontFamily("Consolas") : Application.Current.TryFindResource("UiFont") as FontFamily ?? FontFamily,
            FontSize = isCode ? 12 : 13
        };
        doc.SetResourceReference(FlowDocument.ForegroundProperty, "Ink");

        if (windowStart > 1)
        {
            var topNotice = new Paragraph(new Run($"… ({windowStart - 1:N0} líneas anteriores omitidas)")) { Margin = new Thickness(0, 0, 0, 6), FontSize = 11 };
            topNotice.SetResourceReference(TextElement.ForegroundProperty, "Muted");
            doc.Blocks.Add(topNotice);
        }

        int lineNumWidth = windowEnd.ToString(CultureInfo.InvariantCulture).Length;
        var lineFont = isCode ? doc.FontFamily : new FontFamily("Consolas");

        // Advance lexer state cleanly from line 1 to windowStart-1 so multi-line comments/strings
        // crossing into the visible window render with exact syntax state.
        var lexerState = SyntaxLineState.Normal;
        var scratchSyntax = new List<SyntaxSpan>(16);
        if (useSyntax)
        {
            for (int pre = 1; pre < windowStart; pre++)
                lexerState = CodeSyntaxHighlighter.TokenizeLine(lines[pre - 1].AsSpan(), language, lexerState, scratchSyntax);
        }

        for (int lineNumber = windowStart; lineNumber <= windowEnd; lineNumber++)
        {
            string rawLine = lines[lineNumber - 1];
            if (useSyntax)
                lexerState = CodeSyntaxHighlighter.TokenizeLine(rawLine.AsSpan(), language, lexerState, scratchSyntax);

            string lineText = rawLine;
            bool slicedLongLine = false;
            if (lineText.Length > maxSingleLineChars)
            {
                slicedLongLine = true;
                int focus = 0;
                var firstMatch = FindTermSpans(lineText, matchInfo.Terms).FirstOrDefault();
                if (firstMatch.Length > 0) focus = Math.Max(0, firstMatch.Start - 1200);
                int sliceLen = Math.Min(maxSingleLineChars, lineText.Length - focus);
                lineText = (focus > 0 ? "…" : "") + lineText.Substring(focus, sliceLen) + (focus + sliceLen < lineText.Length ? "…" : "");
            }

            var paragraph = new Paragraph
            {
                Margin = new Thickness(0, 0, 0, isCode ? 1 : 4),
                LineHeight = isCode ? 18 : 20
            };

            if (isCode)
            {
                var gutter = new Run($" {lineNumber.ToString(CultureInfo.InvariantCulture).PadLeft(lineNumWidth)} │ ") { FontFamily = lineFont };
                gutter.SetResourceReference(TextElement.ForegroundProperty, "Muted");
                paragraph.Inlines.Add(gutter);
            }

            var spans = FindTermSpans(lineText, matchInfo.Terms);
            bool isPrimaryLine = matchInfo.PrimaryLine == lineNumber || (matchInfo.PrimaryLine is null && spans.Count > 0 && primaryMatchParagraph is null);
            if (isPrimaryLine)
            {
                paragraph.Background = lineWashBrush;
                primaryMatchParagraph ??= paragraph;
                primaryWashParagraphs.Add(paragraph);
            }

            var localMatchRuns = new List<Run>();
            if (useSyntax && !slicedLongLine)
            {
                AppendSyntaxHighlightedRuns(paragraph.Inlines, lineText, scratchSyntax, spans, inactiveMatchBrush, localMatchRuns, syntaxRuns);
            }
            else
            {
                AppendSyntaxHighlightedRuns(paragraph.Inlines, lineText, [], spans, inactiveMatchBrush, localMatchRuns);
            }
            foreach (var run in localMatchRuns)
                matchAnchors.Add((paragraph, run, lineNumber, null));

            doc.Blocks.Add(paragraph);
        }

        if (windowEnd < totalLines)
        {
            var bottomNotice = new Paragraph(new Run(UiText.Get(UiStrings.PreviewLimited).TrimStart('\r', '\n'))) { Margin = new Thickness(0, 6, 0, 0), FontSize = 11 };
            bottomNotice.SetResourceReference(TextElement.ForegroundProperty, "Muted");
            doc.Blocks.Add(bottomNotice);
        }

        Text.Document = doc;

        int? primaryDisplayLine = matchAnchors.Count > 0 ? matchAnchors[0].LineNumber : matchInfo.PrimaryLine;
        if (primaryDisplayLine is int displayLine)
        {
            TextMatchBar.Visibility = Visibility.Visible;
            TextLineLabel.Text = UiText.Get(UiStrings.PreviewCodeLine, displayLine);
            TextLinePill.Visibility = Visibility.Visible;
            TextJumpButton.Visibility = Visibility.Visible;
            if (matchAnchors.Count > 0)
            {
                TextMatchLabel.Text = UiText.Get(UiStrings.PreviewMatchCount, matchAnchors.Count);
                TextMatchPill.Visibility = Visibility.Visible;
            }
            else
            {
                TextMatchPill.Visibility = Visibility.Collapsed;
            }
            Dispatcher.BeginInvoke(new Action(() => JumpToTextMatch(0)), DispatcherPriority.Loaded);
        }
        else
        {
            TextMatchBar.Visibility = Visibility.Collapsed;
        }

        if (isCode && matchInfo.PrimaryLine is int codeStart)
        {
            int codeEnd = matchInfo.EndLine ?? codeStart;
            Note.Text = UiText.Get(UiStrings.CodeLines, codeStart, codeEnd) + (matchInfo.Symbol is null ? "" : " · " + matchInfo.Symbol) + " · " + hit.Path;
        }
        else
        {
            Note.Text = hit.Path;
        }
    }

    void JumpToTextMatch(int index)
    {
        if (matchAnchors.Count > 0)
        {
            if (currentMatchIndex >= 0 && currentMatchIndex < matchAnchors.Count)
                matchAnchors[currentMatchIndex].Run.Background = inactiveMatchBrush;
            currentMatchIndex = ((index % matchAnchors.Count) + matchAnchors.Count) % matchAnchors.Count;
            var target = matchAnchors[currentMatchIndex];
            target.Run.Background = activeMatchBrush;
            if (!string.IsNullOrWhiteSpace(target.Label))
                TextLineLabel.Text = UiText.Get(UiStrings.PillReasonSection, TruncateLabel(target.Label, 48));
            else if (!textBarIsWordDocument && target.LineNumber > 0)
                TextLineLabel.Text = UiText.Get(UiStrings.PreviewCodeLine, target.LineNumber);
            target.Paragraph.BringIntoView();
            return;
        }
        primaryMatchParagraph?.BringIntoView();
    }

    void TextJump_Click(object sender, RoutedEventArgs e)
    {
        if (matchAnchors.Count > 0) JumpToTextMatch(currentMatchIndex + 1);
        else primaryMatchParagraph?.BringIntoView();
    }

    void Close_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();
    void Maximize_Click(object sender, RoutedEventArgs e) => MaximizeRequested?.Invoke();

    // The button names what it will do next, following the hosting window's real state:
    // its own click, a title-bar double click and Win+Up all change it the same way.
    Window? stateSource;
    void TrackWindowState(object sender, RoutedEventArgs e)
    {
        UntrackWindowState(sender, e);
        stateSource = Window.GetWindow(this);
        if (stateSource is null) return;
        stateSource.StateChanged += WindowStateChanged;
        WindowStateChanged(stateSource, EventArgs.Empty);
    }
    void UntrackWindowState(object sender, RoutedEventArgs e)
    {
        if (stateSource is not null) stateSource.StateChanged -= WindowStateChanged;
        stateSource = null;
    }
    void WindowStateChanged(object? sender, EventArgs e) => MaximizeButton.SetResourceReference(ContentProperty,
        "Ui." + (stateSource?.WindowState == WindowState.Maximized ? UiStrings.Restore : UiStrings.Maximize).Key);

    void Video_Opened(object sender, RoutedEventArgs e)
    {
        if (Video.NaturalDuration.HasTimeSpan)
        {
            Seek.Maximum = Video.NaturalDuration.TimeSpan.TotalSeconds;
            if (initialMediaPosition is { } position)
            {
                var target = position < Video.NaturalDuration.TimeSpan ? position : TimeSpan.Zero;
                Video.Position = target;
                updating = true;
                Seek.Value = target.TotalSeconds;
                Time.Text = $"{target:mm\\:ss} / {Video.NaturalDuration.TimeSpan:mm\\:ss}";
                updating = false;
                HighlightNearestMediaMoment(target.TotalSeconds);
                initialMediaPosition = null;
            }
        }
        Play.Content = UiText.Get(UiStrings.Pause);
        if (suspended) { Video.Pause(); return; }
        Video.Play();
        playing = true;
        resumeVideo = true;
        timer.Start();
    }

    void Video_Failed(object sender, ExceptionRoutedEventArgs e) { Video.Stop(); Note.Text = UiText.Get(UiStrings.WindowsCouldNotPlay) + e.ErrorException.Message; }
    void Video_Ended(object sender, RoutedEventArgs e) { Video.Pause(); Video.Position = TimeSpan.Zero; playing = false; ShowPlayback(); }
    void Play_Click(object sender, RoutedEventArgs e) { if (playing) Video.Pause(); else Video.Play(); playing = !playing; ShowPlayback(); }
    void Mute_Click(object sender, RoutedEventArgs e) { Video.IsMuted = !Video.IsMuted; ShowPlayback(); }

    // Media buttons name what they will do next and follow the language like the rest of the view.
    void ShowPlayback()
    {
        Play.SetResourceReference(ContentProperty, "Ui." + (playing ? UiStrings.Pause : UiStrings.Play).Key);
        Mute.SetResourceReference(ContentProperty, "Ui." + (Video.IsMuted ? UiStrings.Unmute : UiStrings.Mute).Key);
    }

    void Seek_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!updating && Video is not null && Video.NaturalDuration.HasTimeSpan)
        {
            Video.Position = TimeSpan.FromSeconds(e.NewValue);
            HighlightNearestMediaMoment(e.NewValue);
        }
    }

    public void Dispose()
    {
        ThemePalette.Changed -= OnThemeChanged;
        DetachPdfInput();
        cancellation.Cancel();
        DisposeShellPreview();
        activeOfficeHit = null;
        activeOfficeStore = null;
        activeOfficeQuery = "";
        activeOfficeExt = "";
        shellPreviewAvailable = false;
        showingShellPreview = false;
        structuredOfficeLoaded = false;
        html?.Dispose();
        html = null;
        DisposePdf();
        timer.Stop();
        Video.Stop();
        Video.Close();
        Video.Source = null;
        Picture.Source = null;
        PictureSurface.Visibility = Visibility.Collapsed;
        MediaMoments.Children.Clear();
        mediaMomentButtons.Clear();
        matchAnchors.Clear();
        syntaxRuns.Clear();
        primaryWashParagraphs.Clear();
        primaryMatchParagraph = null;
        SlidesHost.Children.Clear();
        slideCards.Clear();
        slideMatches.Clear();
        SheetTabsPanel.Children.Clear();
        sheetTabButtons.Clear();
        SheetGridHost.Children.Clear();
        activeWorkbook = null;
        activeSheetList = null;
        activeSheetRows = null;
        excelMatches.Clear();
    }
}
