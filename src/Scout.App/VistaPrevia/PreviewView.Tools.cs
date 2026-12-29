using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Scout.Core;

namespace Scout;

/// <summary>The border of the match being read on white paper, where amber alone hardly stands out.</summary>
internal sealed class MatchBorder : FrameworkElement
{
    internal static readonly Brush Line = Frozen();
    static readonly Pen Edge = MakeEdge();
    Rect place = Rect.Empty;

    internal MatchBorder()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
    }

    static SolidColorBrush Frozen()
    {
        var brush = new SolidColorBrush(Color.FromRgb(0x9A, 0x67, 0x00));
        brush.Freeze();
        return brush;
    }

    static Pen MakeEdge()
    {
        var pen = new Pen(Line, 1);
        pen.Freeze();
        return pen;
    }

    internal void Show(Rect at)
    {
        if (place == at) return;
        place = at;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (!place.IsEmpty) dc.DrawRoundedRectangle(null, Edge, new Rect(place.X - 0.5, place.Y - 0.5, place.Width + 1, place.Height + 1), 2, 2);
    }
}

// What every kind of document shares: the header, the paper, the wait and what is shown when there is nothing to show.
public partial class PreviewView
{
    /// <summary>Colours of a printed page. Word and Excel are read on white, whatever the theme of Scout is.</summary>
    static readonly ResourceDictionary Paper = MakePaper();

    readonly DispatcherTimer loading = new() { Interval = TimeSpan.FromMilliseconds(150) };
    readonly MatchBorder matchBorder = new();
    readonly List<SlideThumb> slideThumbs = new();
    static bool wrapLines = true;
    Func<int, Task<PreviewImage>>? decodePicture;
    PreviewImage? picture;
    bool actualSize, wholePicture, choosingSlide;
    double longestLine;
    Point? dragFrom;
    string openPath = "";
    /// <summary>Whether what would be opened is a file that was there when it was shown.</summary>
    bool openIsThere;

    static ResourceDictionary MakePaper()
    {
        var paper = new ResourceDictionary();
        foreach (var (key, color) in new[] { ("Ink", "#1C1D21"), ("Muted", "#5B616B"), ("RaisedBrush", "#FFFFFF"), ("SurfaceBrush", "#F4F5F7"), ("BorderBrush", "#D5D9E0"), ("AccentSoft", "#E9EDF3") })
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
            brush.Freeze();
            paper[key] = brush;
        }
        return paper;
    }

    internal static Brush? PaperBrush(string key) => ThemePalette.HighContrast ? ThemePalette.OnGlass(key) as Brush : Paper[key] as Brush;

    static void UsePaper(FrameworkElement sheet, bool paper)
    {
        bool has = sheet.Resources.MergedDictionaries.Contains(Paper);
        paper &= !ThemePalette.HighContrast;
        if (paper && !has) { sheet.Resources.MergedDictionaries.Add(Paper); Glass.Motion.Paper(sheet); }
        else if (!paper && has) sheet.Resources.MergedDictionaries.Remove(Paper);
    }

    void InitializeTools()
    {
        TextPanel.Children.Add(matchBorder);
        InitializePlaces();
        loading.Tick += (_, _) =>
        {
            loading.Stop();
            LoadingShape.Visibility = Visibility.Visible;
        };
        Unloaded += (_, _) => loading.Stop();
        PreviewKeyDown += Back_Key;
        OfficePanel.SizeChanged += (_, _) => PlaceSlideThumbs();
        PictureScroller.SizeChanged += (_, _) => ShowPictureSize();
        PictureScroller.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (!actualSize || e.GetPosition(PictureScroller) is var at && (at.X > PictureScroller.ViewportWidth || at.Y > PictureScroller.ViewportHeight)) return;
            dragFrom = at;
            PictureScroller.CaptureMouse();
        };
        PictureScroller.PreviewMouseMove += (_, e) =>
        {
            if (dragFrom is not { } from) return;
            var at = e.GetPosition(PictureScroller);
            PictureScroller.ScrollToHorizontalOffset(PictureScroller.HorizontalOffset + from.X - at.X);
            PictureScroller.ScrollToVerticalOffset(PictureScroller.VerticalOffset + from.Y - at.Y);
            dragFrom = at;
        };
        PictureScroller.PreviewMouseLeftButtonUp += (_, _) => PictureScroller.ReleaseMouseCapture();
        PictureScroller.LostMouseCapture += (_, _) => dragFrom = null;
    }

    /// <summary>Esc goes back one step each time: first to the small view, then to the list.</summary>
    void Back_Key(object sender, KeyEventArgs e)
    {
        if (!e.Handled && e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None && BackOneStep()) e.Handled = true;
    }

    /// <summary>From the whole screen to the panel. False when it was already there.</summary>
    internal bool BackOneStep()
    {
        if (Beside || stateSource is not { WindowState: WindowState.Maximized }) return false;
        // The window goes back little by little: the video that took the whole screen has already asked for it.
        bool asked = Video.FullScreen && maximizedForVideo;
        if (Video.FullScreen) LeaveFullScreen();
        if (!asked && stateSource is { WindowState: WindowState.Maximized }) MaximizeRequested?.Invoke();
        return true;
    }

    // ---- The header

    /// <summary>One short fact beside the name.</summary>
    void ShowFact(string fact)
    {
        factOfDocument = fact;
        PaintFact();
    }

    static string Counted(int count, UiString one, UiString many) => count == 1 ? UiText.Get(one) : UiText.Get(many, count);

    async Task ShowFileSize(string path)
    {
        long bytes = await Task.Run(() =>
        {
            try { return new FileInfo(path).Length; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return -1; }
        });
        if (bytes >= 0 && !cancellation.IsCancellationRequested) ShowFact(StorageUsage.FormatBytes(bytes));
    }

    // ---- Text and code

    void Wrap_Click(object sender, RoutedEventArgs e)
    {
        wrapLines = !wrapLines;
        ShowWrap();
        if (currentMatchIndex >= 0) Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => JumpToTextMatch(currentMatchIndex));
    }

    void ShowWrap()
    {
        bool wide = !wrapLines && !textBarIsWordDocument && WrapButton.Visibility == Visibility.Visible;
        if (wrapLines) WrapButton.SetResourceReference(BackgroundProperty, "SelectionBrush");
        else WrapButton.ClearValue(BackgroundProperty);
        Text.HorizontalScrollBarVisibility = wide ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        Text.Document.PageWidth = wide ? Math.Max(longestLine, Text.ViewportWidth) : double.NaN;
    }

    /// <summary>The border goes with the match being read, only on paper.</summary>
    void PlaceMatchBorder()
    {
        var place = Rect.Empty;
        if (currentSurface == PreviewSurface.Text && textBarIsWordDocument && !ThemePalette.HighContrast && currentMatchIndex >= 0 && currentMatchIndex < matchAnchors.Count)
        {
            var run = matchAnchors[currentMatchIndex].Mark.First;
            Rect from = run.ContentStart.GetCharacterRect(LogicalDirection.Forward), to = run.ContentEnd.GetCharacterRect(LogicalDirection.Backward);
            // A match cut by the end of a line has no single border.
            if (!from.IsEmpty && !to.IsEmpty && Math.Abs(from.Top - to.Top) < 2 && to.Left > from.Left)
                place = new Rect(Text.TranslatePoint(from.TopLeft, matchBorder), Text.TranslatePoint(to.BottomRight, matchBorder));
        }
        matchBorder.Show(place);
    }

    // ---- Pictures

    async Task ShowPictureAsync(Func<int, Task<PreviewImage>> decode)
    {
        decodePicture = decode;
        picture = await decode(1600);
        if (cancellation.IsCancellationRequested) return;
        actualSize = wholePicture = false;
        Picture.Source = picture.Bitmap;
        ShowFact($"{picture.SourceWidth} × {picture.SourceHeight}");
        ShowSurface(PreviewSurface.Picture);
        ShowPictureSize();
    }

    /// <summary>The picture once it is on screen, for the small one that grows into it.</summary>
    internal System.Windows.Media.Imaging.BitmapSource? WholePicture => currentSurface == PreviewSurface.Picture && PictureSurface.ActualWidth > 0 ? Picture.Source as System.Windows.Media.Imaging.BitmapSource : null;
    /// <summary>It turned out that there is no picture to show.</summary>
    internal bool WithoutPicture => currentSurface is PreviewSurface.Nothing or PreviewSurface.Shell or PreviewSurface.Video;

    void ShowPictureSize()
    {
        if (picture is null) return;
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX, width = picture.SourceWidth / scale, height = picture.SourceHeight / scale;
        double fit = Math.Min(1, Math.Min(PictureScroller.ActualWidth / width, PictureScroller.ActualHeight / height));
        if (fit <= 0) return;
        double shown = actualSize ? 1 : fit;
        PictureSurface.Width = width * shown;
        PictureSurface.Height = height * shown;
        PictureScroller.HorizontalScrollBarVisibility = PictureScroller.VerticalScrollBarVisibility = actualSize ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        PictureScroller.Cursor = actualSize && fit < 1 ? Cursors.SizeAll : null;
        ShowPart(pictureSize, UiStrings.PreviewFit, UiStrings.PreviewActualSize, actualSize);
    }

    readonly Glass.LiquidSegments htmlPart = new(), pictureSize = new();

    void InitializeParts()
    {
        PageSegments.Dress(PdfSidebar);
        HtmlPartHost.Child = htmlPart;
        PictureSizeHost.Child = pictureSize;
        htmlPart.SelectionChanged += (_, wanted) => { if (wanted == Second != htmlCode) ChooseHtmlPart(wanted == Second); };
        // From wherever its links led, back to the page that was opened.
        htmlPart.ChosenAgain += () => { if (!htmlCode) html?.GoHome(); };
        pictureSize.SelectionChanged += (_, wanted) => { if (wanted == Second != actualSize) ChoosePictureSize(wanted == Second); };
    }

    const string First = "first", Second = "second";

    /// <summary>Two ways of seeing the same file, with the one in use chosen.</summary>
    static void ShowPart(Glass.LiquidSegments row, UiString first, UiString second, bool useSecond)
    {
        row.SetItems([(First, UiText.Get(first)), (Second, UiText.Get(second))]);
        row.SelectedKey = useSecond ? Second : First;
    }

    async void ChoosePictureSize(bool actual)
    {
        if (!actual)
        {
            actualSize = false;
            ShowPictureSize();
            return;
        }
        if (picture is null || decodePicture is null) return;
        actualSize = true;
        ShowPictureSize();
        PictureScroller.UpdateLayout();
        PictureScroller.ScrollToHorizontalOffset(PictureScroller.ScrollableWidth / 2);
        PictureScroller.ScrollToVerticalOffset(PictureScroller.ScrollableHeight / 2);
        // The small copy is enough until each point of the picture has to be seen.
        if (wholePicture || Math.Max(picture.SourceWidth, picture.SourceHeight) <= 1600) return;
        wholePicture = true;
        try
        {
            var whole = await decodePicture(8192);
            if (!cancellation.IsCancellationRequested) Picture.Source = whole.Bitmap;
        }
        catch (Exception error) when (error is IOException or NotSupportedException or OutOfMemoryException or OperationCanceledException or UnauthorizedAccessException) { wholePicture = false; }
    }

    // ---- Slides

    sealed class SlideThumb(int number, string title, int found, double height, Func<Task<ImageSource?>>? draw) : INotifyPropertyChanged
    {
        bool current, asked;
        ImageSource? picture;
        public event PropertyChangedEventHandler? PropertyChanged;
        public int Number => number;
        public string Title => title;
        public int Found => found;
        public bool HasFound => found > 0;
        public double Height => height;
        public bool HasPicture => picture is not null;
        /// <summary>Drawn the first time that it is seen.</summary>
        public ImageSource? Picture
        {
            get
            {
                if (draw is not null && !asked) { asked = true; Fetch(draw).Observe("slide-thumb"); }
                return picture;
            }
        }

        async Task Fetch(Func<Task<ImageSource?>> draw)
        {
            picture = await draw();
            PropertyChanged?.Invoke(this, new(nameof(Picture)));
            PropertyChanged?.Invoke(this, new(nameof(HasPicture)));
        }
        public bool IsCurrent
        {
            get => current;
            set
            {
                if (current == value) return;
                current = value;
                PropertyChanged?.Invoke(this, new(nameof(IsCurrent)));
            }
        }
    }

    void ShowSlideThumbs(PresentationModel model)
    {
        slideThumbs.Clear();
        for (int i = 0; i < model.Slides.Count; i++)
        {
            var drawn = slideDeck is null ? null : slideDeck.Slides[i];
            slideThumbs.Add(new(i + 1, model.Slides[i].Title ?? "", slideMatches.Count(m => m.SlideIndex == i), slideDeck is null ? 70 : Math.Clamp(120 * slideDeck.Height / slideDeck.Width, 40, 160) + 4,
                drawn is null || slideDeck is not { } deck || slidePictures is not { } pictures ? null : () => SlideArt.ThumbAsync(deck, drawn, pictures, 120, cancellation.Token)));
        }
        SlideThumbs.ItemsSource = null;
        SlideThumbs.ItemsSource = slideThumbs;
        PlaceSlideThumbs();
    }

    /// <summary>In a narrow preview the slide takes all the room.</summary>
    void PlaceSlideThumbs() => SlideThumbs.Visibility =
        officeIsPowerPoint && slideCount > 1 && OfficePanel.ActualWidth >= 560 ? Visibility.Visible : Visibility.Collapsed;

    void MarkCurrentSlide(int index)
    {
        if (slideThumbs.Count == 0) return;
        for (int i = 0; i < slideThumbs.Count; i++) slideThumbs[i].IsCurrent = i == index;
        choosingSlide = true;
        SlideThumbs.SelectedIndex = index;
        choosingSlide = false;
        if (index >= 0 && index < slideThumbs.Count) SlideThumbs.ScrollIntoView(slideThumbs[index]);
    }

    void SlideThumb_Chosen(object sender, SelectionChangedEventArgs e)
    {
        if (!choosingSlide && SlideThumbs.SelectedIndex is >= 0 and var index) JumpToSlideIndex(index);
    }

    // ---- Nothing to show

    /// <summary>Says what happened and offers the way out.</summary>
    void ShowNothing(UiString title, string detail, string excerpt = "")
    {
        CloseFind();
        NothingTitle.SetResourceReference(TextBlock.TextProperty, "Ui." + title.Key);
        NothingDetail.Text = detail;
        NothingExcerpt.Text = excerpt;
        NothingExcerpt.Visibility = excerpt.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowWaysOut();
        ShowSurface(PreviewSurface.Nothing);
    }

    void NothingOpen_Click(object sender, RoutedEventArgs e) => Outside(OpenPath);
    void NothingOpenWith_Click(object sender, RoutedEventArgs e) => Outside(path => OffWindow.Run(() => Launcher.OpenWith(path)));

    async void Outside(Func<string, Task> open)
    {
        try { await open(openPath); }
        catch (Exception error) when (error is IOException or Win32Exception or InvalidOperationException or UnauthorizedAccessException) { Note.Text = error.Message; }
    }
}
