using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Scout.Core;

namespace Scout;

/// <summary>
/// The pages of a Word document, one under the other as those of a PDF, and only those that are near what is seen.
/// Its text is chosen with the mouse and copied as it is read.
/// </summary>
internal sealed class WordBoard : FrameworkElement
{
    /// <summary>What there is between two pages, the same as in a PDF.</summary>
    const double Gap = 14, Largest = 1.25;
    static readonly Brush Wash = SlideArt.Solid(new Ink(0x66, 0x3B, 0x82, 0xF6)), InkOnAmber = SlideArt.Solid(new Ink(255, ThemePalette.OverAmber.R, ThemePalette.OverAmber.G, ThemePalette.OverAmber.B));
    static readonly Pen Around = MakePen();

    /// <summary>A page that is drawn: what it says, what is marked in it and what is chosen.</summary>
    sealed class Sheet : ContainerVisual
    {
        public DrawingVisual Marks { get; } = new();
        public DrawingVisual Chosen { get; } = new();
    }

    readonly WordPages paper;
    readonly OfficePictures pictures;
    readonly ScrollViewer view;
    readonly VisualCollection shown;
    readonly Dictionary<int, Sheet> sheets = [];
    /// <summary>The page where each paragraph starts.</summary>
    readonly int[] pageOf;
    readonly double[] tops, zooms;
    double width = double.NaN, height;
    IReadOnlyList<(int Piece, int Start, int Length)> matches = [];
    Dictionary<int, List<int>> matchesOf = [];
    int current = -1;
    (int First, int Last)? passage;
    /// <summary>What is in the middle of what is seen: its page and how far down it. Null at the start of the document.</summary>
    (int Page, double Down)? reading;
    (int Piece, int At)? anchor, head;

    internal static Action<string> Copied = text => SharedClipboard.SetText(text).Observe("copy");
    /// <summary>Another page is the one being read.</summary>
    internal event Action? PageChanged;

    public WordBoard(WordPages paper, OfficePictures pictures, ScrollViewer view)
    {
        this.paper = paper;
        this.pictures = pictures;
        this.view = view;
        shown = new(this);
        tops = new double[paper.Pages.Count + 1];
        zooms = new double[paper.Pages.Count];
        pageOf = new int[paper.Pieces.Count];
        Array.Fill(pageOf, -1);
        for (int p = 0; p < paper.Pages.Count; p++)
            foreach (var mark in paper.Pages[p].Marks)
                if (mark is PageText { Piece: >= 0 and var piece } && pageOf[piece] < 0) pageOf[piece] = p;
        // An empty paragraph is where the one before it is.
        for (int i = 0; i < pageOf.Length; i++) if (pageOf[i] < 0) pageOf[i] = i > 0 ? pageOf[i - 1] : 0;

        Focusable = true;
        FocusVisualStyle = null;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
        // Taking the keys must not move what is being read.
        RequestBringIntoView += (_, e) => e.Handled = e.TargetObject == this;
        view.ScrollChanged += (_, e) =>
        {
            // What moves only because the pages have another size is not a place that somebody went to.
            if (e.VerticalChange != 0 && e.ExtentHeightChange == 0) Remember();
            if (e.VerticalChange == 0 && e.ViewportHeightChange == 0 && e.ExtentHeightChange == 0) return;
            DrawNear();
            PageChanged?.Invoke();
        };
        var copy = new MenuItem { Header = UiText.Get(UiStrings.PdfCopySelection), InputGestureText = "Ctrl C" };
        copy.Click += (_, _) => Copy();
        var menu = new ContextMenu();
        menu.Items.Add(copy);
        menu.Opened += (_, _) => copy.IsEnabled = SelectedText.Length > 0;
        ContextMenu = menu;
    }

    public int Pages => paper.Pages.Count;
    internal WordPages Paper => paper;
    /// <summary>The page that is in the middle of what is seen.</summary>
    public int Page => Pages == 0 ? 0 : PageAt(view.VerticalOffset + view.ViewportHeight / 2);
    /// <summary>The pages that are drawn now.</summary>
    internal IEnumerable<int> Drawn => sheets.Keys;

    // ---- What is looked for

    /// <param name="found">Each match, in the order in which they are read.</param>
    /// <param name="around">The paragraphs of the result, when none of its words is in them.</param>
    public void Mark(IReadOnlyList<(int Piece, int Start, int Length)> found, int which, (int First, int Last)? around)
    {
        matches = found;
        matchesOf = Enumerable.Range(0, found.Count).GroupBy(i => found[i].Piece).ToDictionary(g => g.Key, g => g.ToList());
        passage = around;
        current = which;
        DrawMarks();
    }

    public void Choose(int match)
    {
        current = match;
        DrawMarks();
    }

    public void DrawMarks()
    {
        foreach (var (page, sheet) in sheets) DrawMarks(page, sheet);
    }

    /// <summary>How far down the document a match is, from 0 to 1.</summary>
    public double Depth(int match) => height <= 0 || Place(matches[match].Piece, matches[match].Start) is not { } place ? 0 : (place.Top + place.Height / 2) / height;

    /// <summary>Leaves a letter in the middle of what is seen.</summary>
    public void Bring(int piece, int start)
    {
        if (Place(piece, start) is not { } place) return;
        view.ScrollToVerticalOffset(Math.Max(0, place.Top + place.Height / 2 - view.ViewportHeight / 2));
        view.UpdateLayout();
        DrawNear();
    }

    /// <summary>Where a letter is, from the corner of the first page.</summary>
    internal Rect? Place(int piece, int at)
    {
        if (piece < 0 || piece >= pageOf.Length || double.IsNaN(width)) return null;
        PageText? nearest = null;
        int page = pageOf[piece];
        for (int p = page; p < Pages; p++)
        {
            bool any = false;
            foreach (var mark in paper.Pages[p].Marks)
            {
                if (mark is not PageText text || text.Piece != piece) continue;
                any = true;
                if (nearest is null || text.Start <= at && text.Start >= nearest.Start) (nearest, page) = (text, p);
            }
            if (!any || nearest is not null && nearest.Start + nearest.Text.Length > at) break;
        }
        if (nearest is null) return null;
        int letter = Math.Clamp(at - nearest.Start, 0, nearest.Text.Length - 1);
        double zoom = zooms[page];
        var (above, below) = Tall(nearest);
        return new(LeftOf(page) + (nearest.X + nearest.Places[letter]) * zoom, tops[page] + (nearest.Y - above) * zoom, Math.Max(0, nearest.Places[letter + 1] - nearest.Places[letter]) * zoom, (above + below) * zoom);
    }

    // ---- What is chosen

    ((int Piece, int At) From, (int Piece, int At) To)? Chosen => anchor is { } a && head is { } b && a != b ? a.CompareTo(b) <= 0 ? (a, b) : (b, a) : null;

    /// <summary>The chosen text in the order in which it is read, with a tab between the cells of a table.</summary>
    public string SelectedText
    {
        get
        {
            if (Chosen is not var (from, to)) return "";
            var text = new StringBuilder();
            for (int i = from.Piece; i <= to.Piece; i++)
            {
                var (written, _, after) = paper.Pieces[i];
                int start = i == from.Piece ? Math.Min(from.At, written.Length) : 0, end = i == to.Piece ? Math.Min(to.At, written.Length) : written.Length;
                text.Append(written, start, Math.Max(0, end - start));
                if (i < to.Piece) text.Append(after);
            }
            return text.ToString().Replace("\n", Environment.NewLine);
        }
    }

    public void SelectAll()
    {
        if (paper.Pieces.Count == 0) return;
        Select((0, 0), (paper.Pieces.Count - 1, paper.Pieces[^1].Text.Length));
    }

    internal void Select((int Piece, int At)? from, (int Piece, int At)? to)
    {
        anchor = from;
        head = to;
        foreach (var (page, sheet) in sheets) DrawChosen(page, sheet);
    }

    void Copy()
    {
        // Another program may have the clipboard open; what was chosen stays, to try again.
        if (SelectedText is { Length: > 0 } text) Copied(text);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        e.Handled = true;
        if (Nearest(e.GetPosition(this)) is not var (at, distance)) return;
        if (distance > 24) { Select(null, null); return; }
        if (e.ClickCount == 2) Select((at.Piece, Edge(at, -1)), (at.Piece, Edge(at, 1)));
        else if (e.ClickCount >= 3) Select((at.Piece, 0), (at.Piece, paper.Pieces[at.Piece].Text.Length));
        else
        {
            Select(Keyboard.Modifiers == ModifierKeys.Shift && anchor is not null ? anchor : at, at);
            CaptureMouse();
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (Nearest(e.GetPosition(this)) is not var (at, distance)) return;
        Cursor = distance <= 0 || IsMouseCaptured ? Cursors.IBeam : null;
        if (!IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed) return;
        Select(anchor, at);
        // Past the edge, the document goes on.
        double y = e.GetPosition(view).Y;
        if (y < 0) view.ScrollToVerticalOffset(view.VerticalOffset + y / 2);
        else if (y > view.ActualHeight) view.ScrollToVerticalOffset(view.VerticalOffset + (y - view.ActualHeight) / 2);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (IsMouseCaptured) ReleaseMouseCapture();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || Keyboard.Modifiers != ModifierKeys.Control) return;
        if (e.Key == Key.C && Chosen is not null) { Copy(); e.Handled = true; }
        else if (e.Key == Key.A) { SelectAll(); e.Handled = true; }
    }

    /// <summary>The letter that is nearest to a point, and how far it is from it.</summary>
    internal ((int Piece, int At) Letter, double Distance)? Nearest(Point point)
    {
        if (Pages == 0 || double.IsNaN(width)) return null;
        int page = PageAt(point.Y);
        double zoom = zooms[page], x = (point.X - LeftOf(page)) / zoom, y = (point.Y - tops[page]) / zoom, least = double.MaxValue;
        PageText? best = null;
        foreach (var mark in paper.Pages[page].Marks)
        {
            if (mark is not PageText { Piece: >= 0 } text) continue;
            double across = Math.Max(0, Math.Max(text.X - x, x - text.X - text.Places[^1])), down = Math.Max(0, Math.Max(text.Y - text.Above - y, y - text.Y - text.Below)), far = Math.Sqrt(across * across + down * down);
            if (far >= least) continue;
            (least, best) = (far, text);
        }
        if (best is null) return null;
        int at = 0;
        while (at < best.Text.Length && x - best.X > (best.Places[at] + best.Places[at + 1]) / 2) at++;
        if (at > 0 && at < best.Text.Length && char.IsLowSurrogate(best.Text[at])) at++;
        return ((best.Piece, best.Start + at), least);
    }

    // To where the word ends on one side: the letters and numbers that are together.
    int Edge((int Piece, int At) from, int way)
    {
        string text = paper.Pieces[from.Piece].Text;
        int at = Math.Min(from.At, text.Length);
        if (way > 0) while (at < text.Length && char.IsLetterOrDigit(text[at])) at++;
        else while (at > 0 && char.IsLetterOrDigit(text[at - 1])) at--;
        return at;
    }

    // ---- Where the pages are

    protected override int VisualChildrenCount => shown.Count;
    protected override Visual GetVisualChild(int index) => shown[index];
    protected override HitTestResult HitTestCore(PointHitTestParameters at) => new PointHitTestResult(this, at.HitPoint);

    double LeftOf(int page) => Math.Max(0, (width - paper.Pages[page].Width * zooms[page]) / 2);

    int PageAt(double y)
    {
        int at = Array.BinarySearch(tops, 0, Pages, y);
        return Math.Clamp(at < 0 ? ~at - 1 : at, 0, Pages - 1);
    }

    /// <summary>Each page takes the width there is, whole: when it is little the page is seen smaller, never cut.</summary>
    protected override Size MeasureOverride(Size available)
    {
        double room = double.IsInfinity(available.Width) ? 816 : available.Width;
        if (room == width || room <= 0) return new(room, height);
        width = room;
        for (int i = 0; i < Pages; i++)
        {
            zooms[i] = Math.Min(Largest, room / paper.Pages[i].Width);
            tops[i + 1] = tops[i] + paper.Pages[i].Height * zooms[i] + Gap;
        }
        height = Math.Max(0, tops[Pages] - Gap);
        // What was in the middle stays in it. The list asks twice, with its scroll bar and without it, so the place is not read here.
        if (reading is var (page, down)) view.ScrollToVerticalOffset(Math.Max(0, tops[page] + down * zooms[page] - view.ViewportHeight / 2));
        return new(room, height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        foreach (var (page, sheet) in sheets) Put(page, sheet);
        DrawNear();
        return final;
    }

    void Remember()
    {
        double at = view.VerticalOffset + view.ViewportHeight / 2;
        int page = PageAt(at);
        reading = Pages == 0 || view.VerticalOffset <= 0 ? null : (page, (at - tops[page]) / zooms[page]);
    }

    void Put(int page, Sheet sheet) => sheet.Transform = new MatrixTransform(zooms[page], 0, 0, zooms[page], LeftOf(page), tops[page]);

    /// <summary>Draws the pages that are near what is seen, and lets go of those that are far.</summary>
    void DrawNear()
    {
        if (Pages == 0 || double.IsNaN(width)) return;
        double seen = Math.Max(200, view.ViewportHeight), from = view.VerticalOffset, to = from + seen;
        int first = PageAt(from - seen / 2), last = PageAt(to + seen / 2), keepFrom = PageAt(from - 3 * seen), keepTo = PageAt(to + 3 * seen);
        foreach (int page in sheets.Keys.Where(p => p < keepFrom || p > keepTo).ToList())
        {
            shown.Remove(sheets[page]);
            sheets.Remove(page);
        }
        for (int page = first; page <= last; page++)
        {
            if (sheets.ContainsKey(page)) continue;
            var sheet = new Sheet();
            DrawPage(paper.Pages[page], sheet);
            sheet.Children.Add(sheet.Marks);
            sheet.Children.Add(sheet.Chosen);
            sheets[page] = sheet;
            DrawMarks(page, sheet);
            DrawChosen(page, sheet);
            Put(page, sheet);
            shown.Add(sheet);
        }
    }

    // ---- How they are drawn

    void DrawPage(PaperPage page, Sheet into)
    {
        var whole = new Rect(0, 0, page.Width, page.Height);
        into.Clip = new RectangleGeometry(whole);
        var drawing = new DrawingVisual();
        var dc = drawing.RenderOpen();
        dc.DrawRectangle(Brushes.White, null, whole);
        var fills = new List<PageFill>();
        var brushes = new Dictionary<Ink, Brush>();
        Brush Of(Ink ink) => brushes.TryGetValue(ink, out var known) ? known : brushes[ink] = SlideArt.Solid(ink);
        foreach (var mark in page.Marks)
            switch (mark)
            {
                case PageFill fill:
                    fills.Add(fill);
                    Sharp(dc, [fill.X, fill.X + fill.Width], [fill.Y, fill.Y + fill.Height], () => dc.DrawRectangle(Of(fill.Color), null, new Rect(fill.X, fill.Y, Math.Max(0, fill.Width), Math.Max(0, fill.Height))));
                    break;
                case PageLine line:
                {
                    // Drawn as a thin box, so that it is as sharp at any size.
                    double thick = Math.Max(0.75, line.Edge.Width), left = Math.Min(line.X, line.ToX), top = Math.Min(line.Y, line.ToY), wide = Math.Abs(line.ToX - line.X), tall = Math.Abs(line.ToY - line.Y);
                    var box = wide >= tall ? new Rect(left - thick / 2, top - thick / 2, wide + thick, thick) : new Rect(left - thick / 2, top - thick / 2, thick, tall + thick);
                    Sharp(dc, [box.Left], [box.Top], () => dc.DrawRectangle(Of(line.Edge.Color), null, box));
                    break;
                }
                case PageShape shape:
                    dc.PushTransform(new TranslateTransform(shape.X, shape.Y));
                    SlideArt.Outline(dc, shape.Frame);
                    dc.Pop();
                    break;
                case PageFigure { Figure.Chart: { } chart } figure:
                {
                    // What comes after it goes over it, so it has a layer of its own.
                    dc.Close();
                    into.Children.Add(drawing);
                    var canvas = new Canvas { Width = figure.Figure.Width, Height = figure.Figure.Height, ClipToBounds = true };
                    SlideArt.Chart(canvas, canvas.Width, canvas.Height, chart);
                    var size = new Size(canvas.Width, canvas.Height);
                    canvas.Measure(size);
                    canvas.Arrange(new Rect(new Point(figure.X, figure.Y), size));
                    into.Children.Add(canvas);
                    drawing = new DrawingVisual();
                    dc = drawing.RenderOpen();
                    break;
                }
                case PageFigure figure:
                    if (SlideArt.Brush(figure.Figure.Picture, pictures) is { } picture) dc.DrawRectangle(picture, null, new Rect(figure.X, figure.Y, figure.Figure.Width, figure.Figure.Height));
                    break;
                case PageText text:
                    if (text.Look.Marker is { } marker) dc.DrawRectangle(Of(marker), null, Box(text, 0, text.Text.Length));
                    var ink = text.Look.Color;
                    // Black letters on a dark cell are white, as Word does when nobody chose their colour.
                    if (ink is { R: 0, G: 0, B: 0 } && text.Look.Marker is null && fills.FindLast(f => text.X >= f.X - 1 && text.X < f.X + f.Width && text.Y > f.Y && text.Y <= f.Y + f.Height + 1) is { Color: var under } && Dark(under)) ink = new(255, 255, 255, 255);
                    Write(dc, text, 0, text.Text.Length, Of(ink));
                    break;
            }
        dc.Close();
        into.Children.Add(drawing);
    }

    static bool Pale(Ink ink) => 0.299 * ink.R + 0.587 * ink.G + 0.114 * ink.B > 170;
    static bool Dark(Ink ink) => 0.299 * ink.R + 0.587 * ink.G + 0.114 * ink.B < 110;

    static void Sharp(DrawingContext dc, double[] xs, double[] ys, Action draw)
    {
        var guides = new GuidelineSet(xs, ys);
        guides.Freeze();
        dc.PushGuidelineSet(guides);
        draw();
        dc.Pop();
    }

    static (double Above, double Below) Tall(PageText text)
    {
        double above = text.Font.Ascent * text.Size;
        return (above, Math.Max(0, text.Font.Line * text.Size - above));
    }

    /// <summary>The place of some of its letters, as high as they are.</summary>
    static Rect Box(PageText text, int from, int to)
    {
        var (above, below) = Tall(text);
        return new(text.X + text.Places[from], text.Y - above, Math.Max(0, text.Places[to] - text.Places[from]), above + below);
    }

    static void Write(DrawingContext dc, PageText text, int from, int to, Brush ink)
    {
        if (text.Font is not PageFont font) return;
        var glyphs = new List<ushort>(to - from);
        var steps = new List<double>(to - from);
        double x = text.X + text.Places[from];
        for (int i = from; i < to; i++)
        {
            int letter = text.Text[i], size = 1;
            if (char.IsHighSurrogate(text.Text[i]) && i + 1 < to && char.IsLowSurrogate(text.Text[i + 1])) { letter = char.ConvertToUtf32(text.Text[i], text.Text[i + 1]); size = 2; }
            // A tab, or a letter that no font has, leaves only its room.
            if (letter >= ' ' && font.Glyph(letter) is { } glyph)
            {
                glyphs.Add(glyph);
                steps.Add(text.Places[i + size] - text.Places[i]);
            }
            else { Flush(); x = text.X + text.Places[i + size]; }
            i += size - 1;
        }
        Flush();

        double thick = Math.Max(0.6, text.Size / 16), end = text.Places[to] - text.Places[from], start = text.X + text.Places[from];
        if (text.Look.Underline) dc.DrawRectangle(ink, null, new Rect(start, text.Y + text.Size * 0.1, end, thick));
        if (text.Look.Strike) dc.DrawRectangle(ink, null, new Rect(start, text.Y - text.Size * 0.28, end, thick));

        void Flush()
        {
            if (glyphs.Count == 0) return;
            dc.DrawGlyphRun(ink, new GlyphRun(font.Glyphs, 0, false, text.Size, 1, [.. glyphs], new Point(x, text.Y), [.. steps], null, null, null, null, null, null));
            x += steps.Sum();
            glyphs.Clear();
            steps.Clear();
        }
    }

    void DrawMarks(int page, Sheet sheet)
    {
        using var dc = sheet.Marks.RenderOpen();
        if (matches.Count == 0 && passage is null) return;
        var (inactive, active, _) = PreviewView.CreateHighlightBrushes();
        bool contrast = ThemePalette.HighContrast;
        var border = new List<Rect>();
        foreach (var mark in paper.Pages[page].Marks)
        {
            if (mark is not PageText { Piece: >= 0 } text) continue;
            if (passage is var (first, last) && text.Piece >= first && text.Piece <= last)
            {
                dc.DrawRectangle(inactive, null, Box(text, 0, text.Text.Length));
                if (contrast) Write(dc, text, 0, text.Text.Length, SystemColors.HighlightTextBrush);
            }
            if (!matchesOf.TryGetValue(text.Piece, out var own)) continue;
            foreach (int i in own)
            {
                var (_, start, length) = matches[i];
                int from = Math.Max(0, start - text.Start), to = Math.Min(text.Text.Length, start + length - text.Start);
                if (to <= from) continue;
                var box = Box(text, from, to);
                bool now = i == current;
                dc.DrawRectangle(now ? active : inactive, null, box);
                // The amber goes over the page, so the letters are written again over it.
                Write(dc, text, from, to, contrast ? SystemColors.HighlightTextBrush : now || Pale(text.Look.Color) ? InkOnAmber : SlideArt.Solid(text.Look.Color));
                if (!now) continue;
                // A match may be in letters of two kinds; those of the same line are inside one border.
                if (border.Count > 0 && Math.Abs(border[^1].Right - box.Left) < 1 && border[^1].Top < box.Bottom && border[^1].Bottom > box.Top) border[^1] = Rect.Union(border[^1], box);
                else border.Add(box);
            }
        }
        foreach (var box in border) dc.DrawRoundedRectangle(null, Around, Rect.Inflate(box, 0.5, 0.5), 2, 2);
    }

    void DrawChosen(int page, Sheet sheet)
    {
        using var dc = sheet.Chosen.RenderOpen();
        if (Chosen is not var (from, to)) return;
        foreach (var mark in paper.Pages[page].Marks)
        {
            if (mark is not PageText { Piece: >= 0 } text || text.Piece < from.Piece || text.Piece > to.Piece) continue;
            int first = text.Piece == from.Piece ? Math.Clamp(from.At - text.Start, 0, text.Text.Length) : 0, last = text.Piece == to.Piece ? Math.Clamp(to.At - text.Start, 0, text.Text.Length) : text.Text.Length;
            if (last > first) dc.DrawRectangle(Wash, null, new Rect(text.X + text.Places[first], text.Y - text.Above, text.Places[last] - text.Places[first], text.Above + text.Below));
        }
    }

    static Pen MakePen()
    {
        var pen = new Pen(MatchBorder.Line, 1);
        pen.Freeze();
        return pen;
    }

    // ---- For who reads it aloud

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    sealed class Peer(WordBoard board) : FrameworkElementAutomationPeer(board), IValueProvider
    {
        const int Most = 20_000;
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Document;
        protected override string GetClassNameCore() => nameof(WordBoard);
        public override object GetPattern(PatternInterface pattern) => pattern == PatternInterface.Value ? this : base.GetPattern(pattern);
        public bool IsReadOnly => true;
        public void SetValue(string value) => throw new InvalidOperationException();
        public string Value
        {
            get
            {
                var text = new StringBuilder();
                foreach (var (written, _, after) in board.paper.Pieces)
                {
                    text.Append(written).Append(after);
                    if (text.Length > Most) break;
                }
                return text.ToString();
            }
        }
    }
}
