using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Scout.Core;

namespace Scout;

/// <summary>What is painted over a match of a PDF page, in the units of the page on screen.</summary>
internal sealed record PdfHighlight(double X, double Y, double Width, double Height, Brush Fill, Brush Line);

/// <summary>A match of a PDF: its page, from 1, and a box for each line it crosses, in fractions of the page.</summary>
internal sealed class PdfMatch(int page, IReadOnlyList<EvidenceBox> boxes)
{
    internal int Page => page;
    internal IReadOnlyList<EvidenceBox> Boxes => boxes;
}

// The tools of the PDF reader and the search in all its pages.
public partial class PreviewView
{
    readonly List<PdfMatch> pdfMatches = new();
    readonly MatchTicks pdfTicks = new();
    PdfMatch? currentPdfMatch, pdfResult;
    /// <summary>The text of the pages already read, so another word is found without opening the file again.</summary>
    List<PdfSearchPage>? pdfText;
    bool pdfKeepsPlace;
    /// <summary>Where the result is could not be told: then it opens at the first of its words.</summary>
    bool pdfGoesToWords;
    int pdfTurn;

    // About 30 MB in memory. A longer document is read again for each word.
    const int MaxKeptLetters = 1_500_000;

    static readonly Brush MatchOnPaper = Frozen(0x59, ThemePalette.Amber.R, ThemePalette.Amber.G, ThemePalette.Amber.B), CurrentWhileLoading = Frozen(0x99, ThemePalette.Amber.R, ThemePalette.Amber.G, ThemePalette.Amber.B), CurrentLine = Frozen(0xFF, 0x9A, 0x67, 0x00);

    static Brush Frozen(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    void InitializePdfFind()
    {
        var reader = (Grid)PdfPages.Parent;
        Grid.SetColumn(pdfTicks, 1);
        reader.Children.Add(pdfTicks);
    }

    int CurrentPdfMatchIndex => currentPdfMatch is null ? -1 : pdfMatches.IndexOf(currentPdfMatch);

    /// <summary>The page of the result is marked first, and the others arrive while the document is already being read.</summary>
    async Task FindInPdfAsync(Hit hit, string query, string? typed, CancellationToken token)
    {
        // A label such as «Página visual» names the result: it is not text of the document.
        var source = MediaChannels.IsPdfCoveragePreview(hit.Preview, hit.Media?.Channel) ? hit with { Preview = "" } : hit;
        var words = typed is null ? DocumentTerms(source, query, _ => true) : typed.Length > 0 ? [typed] : [];
        PdfMatch? target = null;
        if (typed is null && evidence is { Boxes.Count: > 0, Width: > 0, Height: > 0 } place)
            target = new(place.Page, place.Boxes.Select(b => new EvidenceBox(b.X / place.Width, b.Y / place.Height, b.Width / place.Width, b.Height / place.Height)).ToArray());
        bool go = typed is not null || !pdfKeepsPlace;

        pdfMatches.Clear();
        currentPdfMatch = null;
        if (typed is null) pdfResult = null;
        matchesArePartial = words.Count > 0;
        foreach (var page in pdfItems) page.Found = 0;
        RefreshPdfHighlights();
        ShowCount();
        DrawPdfTicks();

        var found = new ConcurrentQueue<(int Page, List<PdfMatch> Matches)>();
        if (words.Count > 0)
        {
            string path = pdfPath;
            int first = target?.Page ?? pageIndex + 1;
            var kept = pdfText;
            var scan = Task.Run(() =>
            {
                var reading = kept is null ? new List<PdfSearchPage>() : null;
                long letters = 0;
                var pages = kept?.OrderBy(p => p.Number < first).ThenBy(p => p.Number) ?? PdfEvidence.SearchPages(path, first, token);
                foreach (var page in pages)
                {
                    token.ThrowIfCancellationRequested();
                    var matches = Glass.MatchFinder.Find(page.Text, words).Select(m => new PdfMatch(page.Number, page.Boxes(m.Start, m.Length))).Where(m => m.Boxes.Count > 0).ToList();
                    found.Enqueue((page.Number, matches));
                    letters += page.Text.Length;
                    if (letters > MaxKeptLetters) reading = null;
                    reading?.Add(page);
                }
                return reading;
            }, token);
            while (await Task.WhenAny(scan, Task.Delay(100, token)) != scan)
            {
                token.ThrowIfCancellationRequested();
                Take();
            }
            try { pdfText = await scan ?? pdfText; }
            catch (Exception error) when (error is not OperationCanceledException) { FailureLog.RecordTolerated(error, "pdf-find"); }
            token.ThrowIfCancellationRequested();
            Take();
        }
        if (target is not null && currentPdfMatch is null) { Insert([target]); Choose(target); }
        matchesArePartial = false;
        ShowCount();
        DrawPdfTicks();

        void Take()
        {
            bool any = false;
            while (found.TryDequeue(out var page))
            {
                any |= page.Matches.Count > 0;
                Insert(page.Matches);
                if (currentPdfMatch is not null) continue;
                if (target is null)
                {
                    // Without a place to go to, the first of the words is better than a first page that has none.
                    if ((typed is not null || pdfGoesToWords) && page.Matches.Count > 0) Choose(page.Matches[0]);
                }
                else if (page.Page == target.Page)
                {
                    double top = target.Boxes.Min(b => b.Y) - .005;
                    var here = page.Matches.FirstOrDefault(m => target.Boxes.Any(b => Touch(b, m.Boxes[0]))) ?? page.Matches.FirstOrDefault(m => m.Boxes[0].Y >= top) ?? page.Matches.LastOrDefault();
                    // A drawing or a recognized text has no letters to find: the place itself is the match.
                    if (here is null) Insert([here = target]);
                    Choose(here);
                }
            }
            if (!any) return;
            ShowCount();
            DrawPdfTicks();
        }

        void Insert(List<PdfMatch> matches)
        {
            if (matches.Count == 0) return;
            int number = matches[0].Page, at = pdfMatches.FindIndex(m => m.Page > number);
            pdfMatches.InsertRange(at < 0 ? pdfMatches.Count : at, matches);
            if (number < 1 || number > pdfItems.Count) return;
            pdfItems[number - 1].Found += matches.Count;
            ShowPdfMatches(pdfItems[number - 1]);
        }

        void Choose(PdfMatch match)
        {
            if (typed is null) pdfResult = match;
            if (go) JumpToPdfMatch(pdfMatches.IndexOf(match));
            else { currentPdfMatch = match; ShowPdfMatches(pdfItems[match.Page - 1]); }
        }
    }

    static bool Touch(EvidenceBox a, EvidenceBox b) => Math.Min(a.X + a.Width, b.X + b.Width) > Math.Max(a.X, b.X) && Math.Min(a.Y + a.Height, b.Y + b.Height) - Math.Max(a.Y, b.Y) > .3 * Math.Min(a.Height, b.Height);

    void JumpToPdfMatch(int index)
    {
        if (index < 0 || index >= pdfMatches.Count) return;
        var before = currentPdfMatch;
        var match = currentPdfMatch = pdfMatches[index];
        if (before is not null && before.Page != match.Page && before.Page <= pdfItems.Count) ShowPdfMatches(pdfItems[before.Page - 1]);
        if (match.Page > pdfItems.Count) return;
        var page = pdfItems[match.Page - 1];
        ShowPdfMatches(page);
        ShowCount();
        DrawPdfTicks();
        var middle = Middle(match, page.Turn);
        double half = (pdfViewer?.ViewportHeight ?? 0) / 2;
        JumpPdf(match.Page - 1, (middle.Y * page.ShownHeight - half) / Math.Max(1, page.ShownHeight + PdfNavigation.Gap));
        if (pdfViewer is { ScrollableWidth: > 0 } view) view.ScrollToHorizontalOffset(middle.X * page.ShownWidth - view.ViewportWidth / 2);
        Keep(() => JumpToPdfMatch(CurrentPdfMatchIndex));
    }

    /// <summary>Where a match is in its page as it is seen, turned or not, in fractions.</summary>
    static Point Middle(PdfMatch match, int turn)
    {
        var box = match.Boxes[0];
        double x = box.X + box.Width / 2, y = box.Y + box.Height / 2;
        return turn switch { 1 => new(1 - y, x), 2 => new(1 - x, 1 - y), 3 => new(y, 1 - x), _ => new(x, y) };
    }

    void RefreshPdfHighlights()
    {
        foreach (var page in pdfItems)
            if (page.Found > 0 || page.Highlights.Count > 0) ShowPdfMatches(page);
        DrawPdfTicks();
    }

    void ShowPdfMatches(PdfPageItem page)
    {
        if (page.Found == 0 && page.Highlights.Count == 0) return;
        var shown = new List<PdfHighlight>();
        foreach (var match in pdfMatches.Where(m => m.Page == page.Number))
            foreach (var box in match.Boxes)
            {
                bool current = ReferenceEquals(match, currentPdfMatch);
                // The boxes of a PDF are cut at the ink: a little air makes them read as a marker.
                double x = box.X * page.Width - 2, y = box.Y * page.Height - 1.5, width = box.Width * page.Width + 4, height = box.Height * page.Height + 3;
                shown.Add(new(x, y, width, height, current ? Marker(page, new Rect(x, y, width, height)) : MatchOnPaper, current ? CurrentLine : Brushes.Transparent));
            }
        page.Highlights = shown;
        page.Changed(nameof(PdfPageItem.Highlights));
    }

    /// <summary>The amber of the current match behind the letters. Laid over them, at 85 % it would hide them,
    /// so the piece of the page is painted again as if a marker had gone over it.</summary>
    static Brush Marker(PdfPageItem page, Rect place)
    {
        if (page.Image is not { } image || page.Width <= 0 || page.Height <= 0) return CurrentWhileLoading;
        double sx = image.PixelWidth / page.Width, sy = image.PixelHeight / page.Height;
        int left = (int)Math.Round(place.X * sx), top = (int)Math.Round(place.Y * sy), width = (int)Math.Round(place.Width * sx), height = (int)Math.Round(place.Height * sy);
        // At the edge of the paper there is nothing more to copy.
        if (left < 0 || top < 0 || width < 1 || height < 1 || left + width > image.PixelWidth || top + height > image.PixelHeight) return CurrentWhileLoading;
        var piece = new FormatConvertedBitmap(new CroppedBitmap(image, new Int32Rect(left, top, width, height)), PixelFormats.Bgr32, null, 0);
        int stride = width * 4;
        var pixels = new byte[stride * height];
        piece.CopyPixels(pixels, stride, 0);
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = (byte)(pixels[i] * (255 - .85 * (255 - 0x28)) / 255);
            pixels[i + 1] = (byte)(pixels[i + 1] * (255 - .85 * (255 - 0xB9)) / 255);
        }
        var marked = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, pixels, stride);
        marked.Freeze();
        var brush = new ImageBrush(marked) { Stretch = Stretch.Fill };
        brush.Freeze();
        return brush;
    }

    void DrawPdfTicks()
    {
        if (pageOffsets.Length == 0 || pageOffsets.Length != pdfItems.Count || pdfMatches.Count == 0) { pdfTicks.Clear(); return; }
        double height = Math.Max(1, pageOffsets[^1] + pdfItems[^1].ShownHeight);
        pdfTicks.Show(pdfMatches.Select(m => m.Page <= pageOffsets.Length
            ? (pageOffsets[m.Page - 1] + Middle(m, pdfTurn).Y * pdfItems[m.Page - 1].ShownHeight) / height
            : 1).ToArray(), CurrentPdfMatchIndex);
    }

    void ForgetPdfMatches()
    {
        pdfMatches.Clear();
        currentPdfMatch = pdfResult = null;
        pdfText = null;
        pdfGoesToWords = false;
        pdfTurn = 0;
        pdfTicks.Clear();
    }

    // ---- Tools

    int markedPdfPage = -1;

    void MarkCurrentPdfPage()
    {
        if (markedPdfPage == pageIndex && pageIndex < pdfItems.Count && pdfItems[pageIndex].IsCurrent) return;
        if (markedPdfPage >= 0 && markedPdfPage < pdfItems.Count) pdfItems[markedPdfPage].IsCurrent = false;
        markedPdfPage = pageIndex;
        if (pageIndex < 0 || pageIndex >= pdfItems.Count) return;
        pdfItems[pageIndex].IsCurrent = true;
        // The strip follows the reading, and only moves when the page would be left out of it.
        if (sidebar) PdfThumbnails.ScrollIntoView(pdfItems[pageIndex]);
    }

    /// <summary>The button to copy is born beside what was selected, and goes with it.</summary>
    void PlacePdfCopy()
    {
        PdfCopyButton.Visibility = Visibility.Collapsed;
        if (selectingPdf || selectionAnchor is not { } start || selectionHead is not { } end || start == end || pdfViewer is null) return;
        if (end.Page > pdfItems.Count || pdfItems[end.Page - 1].TextPage is not { } text || end.Glyph >= text.Glyphs.Count) return;
        if (PdfPages.ItemContainerGenerator.ContainerFromIndex(end.Page - 1) is not ListBoxItem container || SmoothScroll.Find<PdfSelectionLayer>(container) is not { ActualWidth: > 0 } layer) return;
        var glyph = text.Glyphs[end.Glyph];
        var place = layer.TransformToAncestor(PdfPages).TransformBounds(new Rect(glyph.X * layer.ActualWidth / text.Width, glyph.Y * layer.ActualHeight / text.Height,
            glyph.Width * layer.ActualWidth / text.Width, glyph.Height * layer.ActualHeight / text.Height));
        if (place.Bottom < 0 || place.Top > PdfPages.ActualHeight) return;
        PdfCopyButton.Visibility = Visibility.Visible;
        PdfCopyButton.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = PdfCopyButton.DesiredSize;
        double below = place.Bottom + 6;
        Canvas.SetLeft(PdfCopyButton, Math.Clamp(place.Right + 6, 0, Math.Max(0, PdfPages.ActualWidth - size.Width - 14)));
        Canvas.SetTop(PdfCopyButton, below + size.Height <= PdfPages.ActualHeight ? below : Math.Max(0, place.Top - size.Height - 6));
    }

    void Pdf_Key(object sender, KeyEventArgs e)
    {
        if (e.Handled || PdfPanel.Visibility != Visibility.Visible || pdfItems.Count == 0 || pdfViewer is null || e.OriginalSource is TextBoxBase) return;
        double page = Math.Max(40, pdfViewer.ViewportHeight - 60);
        switch (Keyboard.Modifiers, e.Key)
        {
            // On a button, the space presses it.
            case (ModifierKeys.None, Key.Space) when e.OriginalSource is not ButtonBase:
            case (ModifierKeys.None, Key.PageDown): Move(page); break;
            case (ModifierKeys.Shift, Key.Space) when e.OriginalSource is not ButtonBase:
            case (ModifierKeys.None, Key.PageUp): Move(-page); break;
            case (ModifierKeys.None, Key.Home): JumpPdf(0); break;
            case (ModifierKeys.None, Key.End): JumpPdf(pdfItems.Count - 1); break;
            case (ModifierKeys.Control, Key.OemPlus or Key.Add): SetPdfZoom(zoom + .25); break;
            case (ModifierKeys.Control, Key.OemMinus or Key.Subtract): SetPdfZoom(zoom - .25); break;
            case (ModifierKeys.Control, Key.D0 or Key.NumPad0): SetPdfZoom(1); break;
            default: return;
        }
        e.Handled = true;

        void Move(double by)
        {
            pdfJumpRevision++;
            pdfSmooth?.Stop();
            pdfViewer!.ScrollToVerticalOffset(pdfViewer.VerticalOffset + by);
        }
    }

    void Pdf_Size(object sender, RoutedEventArgs e)
    {
        if (pdfItems.Count == 0) return;
        // At 100 % the page fills the width of the reader.
        var page = pdfItems[Math.Clamp(pageIndex, 0, pdfItems.Count - 1)];
        double whole = zoom * Math.Max(40, PdfPages.ActualHeight - 8) / Math.Max(1, page.ShownHeight);
        OpenMenu(PdfZoomButton,
            (UiText.Get(UiStrings.FitWidth), Math.Abs(zoom - 1) < .005, true, () => SetPdfZoom(1)),
            (UiText.Get(UiStrings.PdfWholePage), Math.Abs(zoom - whole) < .005, true, () => { SetPdfZoom(whole); JumpPdf(page.Number - 1); }),
            ("150%", Math.Abs(zoom - 1.5) < .005, true, () => SetPdfZoom(1.5)),
            ("200%", Math.Abs(zoom - 2) < .005, true, () => SetPdfZoom(2)));
    }

    void Pdf_More(object sender, RoutedEventArgs e)
    {
        bool read = pageIndex >= 0 && pageIndex < pdfItems.Count, text = read && pdfItems[pageIndex].TextPage?.Glyphs.Count > 0;
        OpenMenu(PdfMoreButton,
            (UiText.Get(UiStrings.PdfOcrPage), false, PdfOcrButton.Visibility == Visibility.Visible && !pdfOcrBusy, () => Pdf_Ocr(this, new())),
            (UiText.Get(UiStrings.PdfCopyPage), false, text, () => { SelectPdfPage(); CopyPdfSelection().Observe("pdf-copy-page"); }),
            (UiText.Get(UiStrings.PdfRotate), false, read, TurnPdf),
            (UiText.Get(UiStrings.PdfBackToResult), false, pdfResult is not null || pdfMatchedPage is not null, () => Pdf_Match(this, new())));
    }

    void TurnPdf()
    {
        int page = pageIndex;
        pdfTurn = (pdfTurn + 1) % 4;
        LayoutPdf(false);
        PdfPages.UpdateLayout();
        JumpPdf(page);
        PlacePdfCopy();
    }

    static void OpenMenu(Button owner, params (string Text, bool Chosen, bool Enabled, Action Run)[] choices)
    {
        var menu = new ContextMenu { PlacementTarget = owner, Placement = PlacementMode.Bottom, MaxHeight = 420 };
        foreach (var (text, chosen, enabled, run) in choices)
        {
            var item = new MenuItem { Header = new TextBlock { Text = text }, IsChecked = chosen, IsEnabled = enabled };
            item.Click += (_, _) => run();
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }
}
