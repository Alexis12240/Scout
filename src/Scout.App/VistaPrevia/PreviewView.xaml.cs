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
    bool suspended;
    HtmlPreview? html;
    /// <summary>What is seen is a window of its own, which covers anything that Scout draws over it.</summary>
    internal bool IsWindow => showingShellPreview || html is not null && !htmlCode || inside is { IsWindow: true };

    internal void PausePlayback()
    {
        suspended = true;
        inside?.PausePlayback();
        html?.Pause();
        pdfRenderTimer.Stop();
        pdfSizeTimer.Stop();
        LeaveFullScreen();
        Video.Suspend();
    }

    internal void ResumePlayback()
    {
        suspended = false;
        inside?.ResumePlayback();
        html?.Resume();
        if (pdfItems.Count > 0)
        {
            pdfSizeTimer.Start();
            SchedulePdfRender();
        }
        Video.Resume();
    }

    readonly ScoutSettings? preferences;
    readonly CancellationTokenSource cancellation = new();

    readonly List<(Paragraph Paragraph, MatchMark Mark, int LineNumber, string? Label)> matchAnchors = new();
    readonly List<(SyntaxKind Kind, Run Run)> syntaxRuns = new();
    readonly List<Paragraph> primaryWashParagraphs = new();
    Paragraph? primaryMatchParagraph;
    int currentMatchIndex;
    bool textBarIsWordDocument;
    Brush? activeMatchBrush, inactiveMatchBrush, lineWashBrush;

    // PowerPoint / Excel viewer state
    sealed class SlideCardEntry(string title, Func<List<MatchMark>, UIElement> buildVisual)
    {
        UIElement? visual;
        public string Title => title;
        /// <summary>The matches of this slide, in reading order. Empty until the slide is drawn.</summary>
        public List<MatchMark> Marks { get; } = new();
        public UIElement Visual => visual ??= buildVisual(Marks);
    }

    readonly List<SlideCardEntry> slideEntries = new();
    /// <summary>Every match of the presentation: its slide and which of the matches of that slide it is.</summary>
    readonly List<(int SlideIndex, int Ordinal)> slideMatches = new();
    int currentSlideMatchIndex = -1;
    int currentSlide;
    int slideCount;
    bool slideAskedFor;
    /// <summary>How the slides look, in the same order as those of the text. Null when the file does not say it.</summary>
    SlideDeck? slideDeck;
    OfficePictures? slidePictures;
    SlideSelection? slideSelection;

    WorkbookModel? activeWorkbook;
    List<string> activeExcelTerms = [];
    readonly List<Button> sheetTabButtons = new();
    readonly List<(int SheetIndex, int RowIndex, int ColumnIndex)> excelMatches = new();
    int currentExcelMatchIndex;
    int activeSheetIndex = -1;
    ListBox? activeSheetList;
    ScrollViewer? activeSheetScroller;
    double[] activeColumnWidths = [];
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

    enum PreviewSurface { Text, Paper, Office, Shell, Pdf, Html, Picture, Video, Folder, Application, Nothing }

    static string ToggleToMatchesLabel => UiText.Get(UiStrings.PreviewToggleToMatches);
    static string ToggleToVisualLabel => UiText.Get(UiStrings.PreviewToggleToVisual);
    static string ShellPreviewNotePrefix => UiText.Get(UiStrings.PreviewShellNotePrefix);
    static string LegacyBinaryFallbackMessage => UiText.Get(UiStrings.PreviewLegacyOfficeFallback);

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
        var map = ThemePalette.GlassIsDark ? DarkSyntaxBrushes : LightSyntaxBrushes;
        return map.TryGetValue(kind, out var brush) ? brush : null;
    }

    internal static bool IsItalicSyntax(SyntaxKind kind) => kind == SyntaxKind.Comment;

    public PreviewView(ScoutSettings? settings = null)
    {
        preferences = settings;
        InitializeComponent();
        // The pages take the 24 of the window; what is narrower beside them asks for less.
        Glass.ScrollEdge.SetSize(PdfSidebar, 16);
        Glass.ScrollEdge.SetSize(SheetTabsScroller, 16);
        InitializeParts();
        InitializeFind();
        InitializeSlides();
        InitializePdfInput();
        InitializeKeep();
        ShowMaximize(false);
        Loaded += TrackWindowState;
        Unloaded += UntrackWindowState;
        ThemePalette.Changed += OnThemeChanged;
        InitializeTools();
        InitializeVideo();
        // The corner between two scroll bars takes this color, which is white by default.
        Resources[SystemColors.ControlBrushKey] = Brushes.Transparent;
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
        for (int i = 0; i < matchAnchors.Count; i++) matchAnchors[i].Mark.Show(i == currentMatchIndex);
        wordBoard?.DrawMarks();
        DrawPaperTicks();
        foreach (var p in primaryWashParagraphs)
        {
            p.Background = lineWashBrush;
        }
    }

    void ShowSurface(PreviewSurface surface)
    {
        currentSurface = surface;
        loading.Stop();
        LoadingShape.Visibility = Visibility.Collapsed;
        PlaceMatchBorder();
        TextPanel.Visibility = surface == PreviewSurface.Text ? Visibility.Visible : Visibility.Collapsed;
        Text.Visibility = surface == PreviewSurface.Text ? Visibility.Visible : Visibility.Collapsed;
        ShowTools();
        PaperHost.Visibility = surface == PreviewSurface.Paper ? Visibility.Visible : Visibility.Collapsed;
        if (surface == PreviewSurface.Paper) WrapButton.Visibility = Visibility.Collapsed;
        TextTools.Visibility = TextLineLabel.Visibility = surface is PreviewSurface.Text or PreviewSurface.Paper ? Visibility.Visible : Visibility.Collapsed;
        // The code of a page is read as any other code, with the way back to the page beside it.
        HtmlTools.Visibility = html is not null && surface is PreviewSurface.Html or PreviewSurface.Text ? Visibility.Visible : Visibility.Collapsed;
        PictureTools.Visibility = surface == PreviewSurface.Picture ? Visibility.Visible : Visibility.Collapsed;
        Nothing.Visibility = surface == PreviewSurface.Nothing ? Visibility.Visible : Visibility.Collapsed;
        PdfTools.Visibility = surface == PreviewSurface.Pdf ? Visibility.Visible : Visibility.Collapsed;
        SlideNavPanel.Visibility = surface == PreviewSurface.Office && officeIsPowerPoint ? Visibility.Visible : Visibility.Collapsed;
        SheetTabsScroller.Visibility = surface == PreviewSurface.Office && !officeIsPowerPoint ? Visibility.Visible : Visibility.Collapsed;
        OfficePanel.Visibility = surface == PreviewSurface.Office ? Visibility.Visible : Visibility.Collapsed;
        ShellSurface.Visibility = surface == PreviewSurface.Shell ? Visibility.Visible : Visibility.Collapsed;
        if (surface != PreviewSurface.Shell) ShellMatchJumpPill.Visibility = Visibility.Collapsed;
        PdfPanel.Visibility = surface == PreviewSurface.Pdf ? Visibility.Visible : Visibility.Collapsed;
        HtmlHost.Visibility = surface == PreviewSurface.Html ? Visibility.Visible : Visibility.Collapsed;
        PictureScroller.Visibility = surface == PreviewSurface.Picture ? Visibility.Visible : Visibility.Collapsed;
        Video.Visibility = surface == PreviewSurface.Video ? Visibility.Visible : Visibility.Collapsed;
        FolderPanel.Visibility = surface == PreviewSurface.Folder ? Visibility.Visible : Visibility.Collapsed;
        AppPanel.Visibility = surface == PreviewSurface.Application ? Visibility.Visible : Visibility.Collapsed;
        PaintFact();
        PaintPlace();
    }

    /// <summary>A card is a fill, without a line around it. With high contrast the fill cannot be told apart, so the line comes back.</summary>
    /// <param name="fill">Color of its background; without one, white over whatever is behind.</param>
    static void DressCard(Border card, string? fill = null, double corner = 13)
    {
        bool contrast = ThemePalette.HighContrast;
        card.SetResourceReference(Border.BackgroundProperty, fill ?? (contrast ? "RaisedBrush" : "GlassControlFill"));
        card.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        card.BorderThickness = new Thickness(contrast ? 1 : 0);
        card.CornerRadius = new CornerRadius(corner);
    }

    void ResetTextCardFrame(bool documentSheet, bool codeSheet)
    {
        UsePaper(TextCardFrame, documentSheet);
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
            DressCard(TextCardFrame, "PreviewCanvasBrush");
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
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        await LoadShown(hit, store, query);
        PerformanceLog.Add("preview", currentSurface.ToString(), System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds,
            cancellation.IsCancellationRequested ? "left" : "shown", ("beside", Beside ? 1 : 0));
    }

    async Task LoadShown(Hit hit, IndexStore store, string query)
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
        CloseFind();
        OfficeModeToggleButton.Visibility = Visibility.Collapsed;
        ShellMatchJumpPill.Visibility = Visibility.Collapsed;

        Heading.Text = hit.Title;
        Heading.ToolTip = openPath = hit.Path;
        openIsThere = false;
        Note.Text = "";
        kindOfFile = sizeOfFile = whenOfFile = "";
        shownHit = hit;
        shownQuery = query;
        ShowFact("");
        loading.Start();
        // A document with macros, or a template, is drawn as the usual one.
        var ext = DocumentKinds.Usual(Path.GetExtension(hit.Path));
        try
        {
            if (hit.Kind == HitKinds.Folder)
            {
                await LoadFolderAsync(hit, store);
                return;
            }
            if (hit.Kind == HitKinds.App)
            {
                await LoadAppAsync(hit);
                return;
            }
            var token = cancellation.Token;
            bool there = await Task.Run(() => File.Exists(hit.Path), token);
            token.ThrowIfCancellationRequested();
            if (!there) throw new IOException(UiText.Get(UiStrings.FileUnavailable));
            openIsThere = true;
            if (!await Task.Run(() => store.CanAccessPath(hit.Path), token))
                throw new IOException(UiText.Get(UiStrings.FileNoLongerAvailableWithin));
            await ReadFileFactAsync(hit.Path);

            if (LocalHtmlDocument.Supports(hit.Path))
            {
                await LoadHtml(hit, query);
                return;
            }
            if (ext == ".pdf") { await LoadPdf(hit, store, query); return; }
            if (MediaFormats.IsAudioVideo(hit.Path))
            {
                await LoadMediaPreview(hit, store);
                return;
            }
            if (HeifImage.IsHeif(hit.Path))
            {
                await ShowPictureAsync(side => LoadHeifImageAsync(hit.Path, side, cancellation.Token));
                return;
            }
            if (SupportedRasterImages.Contains(ext))
            {
                await ShowPictureAsync(side => Task.Run(() => BoundedPreviewImage.Load(hit.Path, side, cancellation.Token), cancellation.Token));
                return;
            }
            if (ShellPreviewHost.IsSupportedExtension(ext))
            {
                // In every window: what Scout draws needs no other program, and its words can be marked and copied.
                if (await LoadDrawnOfficeAsync(hit, store, query, ext)) return;
                if (Window.GetWindow(this) is { } host && Glass.PerPixelAlpha.Owns(host))
                {
                    // Inside layered AllowsTransparency MainWindow, use Scout's rich WPF structured
                    // Office viewer (WordDocumentModel/PresentationModel/WorkbookModel) so there is
                    // zero Win32 COM airspace glitch or blank rectangle.
                    activeOfficeHit = hit;
                    activeOfficeStore = store;
                    activeOfficeQuery = query;
                    activeOfficeExt = ext;
                    await LoadStructuredOfficeFallbackAsync(hit, store, query, ext);
                }
                else
                {
                    await LoadOfficePreviewAsync(hit, store, query, ext);
                }
                return;
            }
            if (SearchQuery.IsCode(hit.Path) || PreviewTextExtensions.Contains(ext) || DocumentKinds.ShownAsText(hit.Path))
            {
                string content = await ReadPreviewContentAsync(hit.Path, ext, store, cancellation.Token);
                if (cancellation.IsCancellationRequested) return;
                ShowSurface(PreviewSurface.Text);
                if (string.IsNullOrWhiteSpace(content))
                {
                    SetPlainText(UiText.Get(UiStrings.PreviewEmptyDocument));
                    return;
                }
                await ShowTextDocumentAsync(content, hit, query);
                return;
            }

            ShowNothing(UiStrings.PreviewNone, UiText.Get(UiStrings.PreviewNoneHint), hit.Preview ?? "");
            await ShowFileSize(hit.Path);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!cancellation.IsCancellationRequested)
            {
                // Windows explains an image it cannot read in its own technical words.
                ShowNothing(UiStrings.PreviewFailed, ex is NotSupportedException or FileFormatException or System.Runtime.InteropServices.COMException ? UiText.Get(UiStrings.VideoCannotPlayWhy) : PlainError.Text(ex, UiText.Language));
            }
        }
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
    void ShowMaximize(bool maximized)
    {
        MaximizeButton.SetResourceReference(ContentProperty, maximized ? "FullscreenExitMaterialIcon" : "FullscreenMaterialIcon");
        string name = "Ui." + (maximized ? UiStrings.Restore : UiStrings.Maximize).Key;
        MaximizeButton.SetResourceReference(ToolTipProperty, name);
        MaximizeButton.SetResourceReference(System.Windows.Automation.AutomationProperties.NameProperty, name);
    }
    void WindowStateChanged(object? sender, EventArgs e)
    {
        bool maximized = stateSource?.WindowState == WindowState.Maximized;
        ShowMaximize(maximized && !beside);
        if (!maximized) LeaveFullScreen();
    }


    public void Dispose()
    {
        if (cancellation.IsCancellationRequested) return;
        ThemePalette.Changed -= OnThemeChanged;
        DetachPdfInput();
        CloseFind();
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
        Video.Close();
        Picture.Source = null;
        PictureScroller.Visibility = Visibility.Collapsed;
        picture = null;
        decodePicture = null;
        loading.Stop();
        slideThumbs.Clear();
        SlideThumbs.ItemsSource = null;
        matchAnchors.Clear();
        syntaxRuns.Clear();
        primaryWashParagraphs.Clear();
        primaryMatchParagraph = null;
        primaryMatchOffset = 0;
        SlidesScroller.ItemsSource = null;
        slideEntries.Clear();
        slideMatches.Clear();
        slideDeck = null;
        slidePictures = null;
        slideSelection = null;
        ClosePaper();
        CloseInside();
        workbookLook = null;
        sheetPictures = null;
        sheetBoard = null;
        SheetTabsPanel.Children.Clear();
        sheetTabButtons.Clear();
        SheetGridHost.Children.Clear();
        activeWorkbook = null;
        activeSheetList = null;
        activeSheetScroller = null;
        activeSheetRows = null;
        excelMatches.Clear();
    }
}
