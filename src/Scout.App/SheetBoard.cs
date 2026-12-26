using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Scout.Core;

namespace Scout;

/// <summary>
/// The grid of a <see cref="SheetLook"/>, drawn by hand: only what is seen, with its letters and numbers fixed at the edges.
/// The cells are chosen with the mouse and copied with their columns, to be pasted in another sheet.
/// </summary>
internal sealed class SheetBoard : Panel, IScrollInfo
{
    const double Top = 24, Pad = 3, Step = 48;
    static readonly Brush Paper = Brushes.White, HeadPaper = Solid(0xF3, 0xF4, 0xF6), HeadChosen = Solid(0xDC, 0xE6, 0xF7), HeadInk = Solid(0x5B, 0x60, 0x6B), Wash = Solid(0x3B, 0x82, 0xF6, 0x30), Around = Solid(0x2F, 0x6F, 0xDE), DarkInk = Solid(0x14, 0x14, 0x1B), PaperEdge = Solid(0x9A, 0x67, 0x00);
    static readonly Pen GridPen = Line(Solid(0xE1, 0xE3, 0xE8), 1), HeadPen = Line(Solid(0xCF, 0xD3, 0xDA), 1), AroundPen = Line(Around, 2), MatchPen = Line(PaperEdge, 1);

    readonly SheetLook sheet;
    readonly IReadOnlyList<string> terms;
    readonly double[] xs, ys;
    readonly double side;
    readonly double fixedWidth, fixedHeight;
    readonly Dictionary<(int, int), (int Top, int Left, int Bottom, int Right)> joined = [];
    readonly Dictionary<(int, int), (FormattedText Text, List<(int Start, int Length)> Spans)> drawnTexts = [];
    readonly Canvas figures = new();
    readonly TranslateTransform moved = new();
    readonly Border window;
    Vector offset;
    Size view;
    (int Row, int Column)? current, anchor, head;

    internal static Action<string> Copied = text => Clipboard.SetDataObject(text, true);

    /// <param name="terms">What is looked for, which is marked in amber.</param>
    public SheetBoard(SheetLook sheet, OfficePictures pictures, IReadOnlyList<string> terms)
    {
        this.sheet = sheet;
        this.terms = terms;
        xs = Places(sheet.Columns);
        ys = Places(sheet.Rows);
        side = Math.Max(34, sheet.Rows.Length.ToString(CultureInfo.InvariantCulture).Length * 8 + 16);
        fixedWidth = xs[sheet.FixedColumns];
        fixedHeight = ys[sheet.FixedRows];
        foreach (var area in sheet.Joined)
            for (int r = area.Top; r <= area.Bottom; r++)
                for (int c = area.Left; c <= area.Right; c++) joined[(r, c)] = area;

        foreach (var figure in sheet.Figures)
        {
            FrameworkElement drawn;
            if (figure.Chart is { } chart)
            {
                var canvas = new Canvas { Width = figure.Width, Height = figure.Height, ClipToBounds = true, Background = Brushes.White };
                SlideArt.Chart(canvas, figure.Width, figure.Height, chart);
                drawn = new Border { BorderBrush = GridPen.Brush, BorderThickness = new Thickness(1), Child = canvas };
            }
            else drawn = new Rectangle { Width = figure.Width, Height = figure.Height, Fill = SlideArt.Brush(figure.Picture, pictures) };
            Canvas.SetLeft(drawn, figure.Left);
            Canvas.SetTop(drawn, figure.Top);
            figures.Children.Add(drawn);
        }
        figures.RenderTransform = moved;
        // The pictures move under the letters and the numbers, never over them.
        window = new Border { ClipToBounds = true, Child = figures, IsHitTestVisible = false };
        Children.Add(window);

        ClipToBounds = true;
        Focusable = true;
        FocusVisualStyle = null;
        Cursor = Cursors.Cross;
        AutomationProperties.SetName(this, sheet.Name);
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
        RequestBringIntoView += (_, e) => e.Handled = e.TargetObject == this;
        var copy = new MenuItem { Header = UiText.Get(UiStrings.PdfCopySelection), InputGestureText = "Ctrl C" };
        copy.Click += (_, _) => Copy();
        var menu = new ContextMenu();
        menu.Items.Add(copy);
        menu.Opened += (_, _) => copy.IsEnabled = SelectedText.Length > 0;
        ContextMenu = menu;
    }

    static double[] Places(double[] sizes)
    {
        var places = new double[sizes.Length + 1];
        for (int i = 0; i < sizes.Length; i++) places[i + 1] = places[i] + sizes[i];
        return places;
    }

    // ---- What is chosen

    (int Top, int Left, int Bottom, int Right)? Chosen
    {
        get
        {
            if (anchor is not { } a || head is not { } b) return null;
            var area = (Top: Math.Min(a.Row, b.Row), Left: Math.Min(a.Column, b.Column), Bottom: Math.Max(a.Row, b.Row), Right: Math.Max(a.Column, b.Column));
            // Joined cells are chosen whole, and what they add may touch others.
            for (bool grew = true; grew;)
            {
                grew = false;
                foreach (var one in sheet.Joined)
                {
                    if (one.Top > area.Bottom || one.Bottom < area.Top || one.Left > area.Right || one.Right < area.Left) continue;
                    var wider = (Top: Math.Min(area.Top, one.Top), Left: Math.Min(area.Left, one.Left), Bottom: Math.Max(area.Bottom, one.Bottom), Right: Math.Max(area.Right, one.Right));
                    if (wider != area) { area = wider; grew = true; }
                }
            }
            return area;
        }
    }

    /// <summary>The chosen cells as they are read, with a tab between columns.</summary>
    public string SelectedText
    {
        get
        {
            if (Chosen is not { } area) return "";
            var text = new StringBuilder();
            bool any = false;
            for (int r = area.Top; r <= area.Bottom; r++)
            {
                if (sheet.Rows[r] <= 0) continue;
                if (any) text.Append(Environment.NewLine);
                any = true;
                bool first = true;
                for (int c = area.Left; c <= area.Right; c++)
                {
                    if (sheet.Columns[c] <= 0) continue;
                    if (!first) text.Append('\t');
                    first = false;
                    string cell = sheet.Cells.GetValueOrDefault((r, c))?.Text ?? "";
                    // A cell with several lines stays in one cell when it is pasted, as Excel writes it.
                    text.Append(area.Top == area.Bottom && area.Left == area.Right || cell.IndexOfAny(['\n', '\t']) < 0 ? cell : "\"" + cell.Replace("\"", "\"\"") + "\"");
                }
            }
            return text.ToString();
        }
    }

    public void Choose(int row, int column, int lastRow, int lastColumn)
    {
        anchor = (row, column);
        head = (lastRow, lastColumn);
        InvalidateVisual();
    }

    void Copy()
    {
        // Another program may have the clipboard open; what was chosen stays, to try again.
        try { if (SelectedText is { Length: > 0 } text) Copied(text); }
        catch (ExternalException) { }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        if (At(e.GetPosition(this)) is { } cell)
        {
            if (Keyboard.Modifiers != ModifierKeys.Shift || anchor is null) anchor = cell;
            head = cell;
            CaptureMouse();
            InvalidateVisual();
        }
        e.Handled = true;
    }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        if (At(e.GetPosition(this)) is { } cell && !(Chosen is { } area && cell.Row >= area.Top && cell.Row <= area.Bottom && cell.Column >= area.Left && cell.Column <= area.Right)) Choose(cell.Row, cell.Column, cell.Row, cell.Column);
        base.OnMouseRightButtonDown(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed) return;
        var point = e.GetPosition(this);
        // Past the edge the sheet moves on.
        if (point.Y > view.Height) SetVerticalOffset(offset.Y + 24); else if (point.Y < Top + fixedHeight && offset.Y > 0 && point.Y < Top) SetVerticalOffset(offset.Y - 24);
        if (point.X > view.Width) SetHorizontalOffset(offset.X + 24); else if (point.X < side && offset.X > 0) SetHorizontalOffset(offset.X - 24);
        point = new(Math.Clamp(point.X, side, Math.Max(side, view.Width - 1)), Math.Clamp(point.Y, Top, Math.Max(Top, view.Height - 1)));
        if (At(point) is { } cell && cell != head) { head = cell; InvalidateVisual(); }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (IsMouseCaptured) ReleaseMouseCapture();
        base.OnMouseLeftButtonUp(e);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        if (e.Key == Key.C && anchor is not null) { Copy(); e.Handled = true; }
        else if (e.Key == Key.A && sheet.Cells.Count > 0) { Choose(0, 0, Math.Min(sheet.Rows.Length - 1, sheet.Cells.Keys.Max(k => k.Row)), Math.Min(sheet.Columns.Length - 1, sheet.Cells.Keys.Max(k => k.Column))); e.Handled = true; }
    }

    (int Row, int Column)? At(Point point)
    {
        if (point.X < side || point.Y < Top) return null;
        double x = point.X - side, y = point.Y - Top;
        if (x >= fixedWidth) x += offset.X;
        if (y >= fixedHeight) y += offset.Y;
        int column = Index(xs, x), row = Index(ys, y);
        return row < sheet.Rows.Length && column < sheet.Columns.Length ? joined.TryGetValue((row, column), out var area) ? (area.Top, area.Left) : (row, column) : null;
    }

    // The last one that starts at or before a place and is not hidden.
    static int Index(double[] places, double at)
    {
        int low = 0, high = places.Length - 1;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (places[middle + 1] <= at) low = middle + 1; else high = middle;
        }
        return low;
    }

    // ---- What is looked for

    /// <summary>Marks the match being read and brings it to the view.</summary>
    public void Show(int row, int column)
    {
        if (current is { } before) drawnTexts.Remove(before);
        current = (row, column);
        drawnTexts.Remove((row, column));
        InvalidateVisual();
        UpdateLayout();
        if (view.Height <= 0 || row >= sheet.Rows.Length || column >= sheet.Columns.Length) return;
        if (row >= sheet.FixedRows) SetVerticalOffset(ys[row] - fixedHeight + sheet.Rows[row] / 2 - (view.Height - Top - fixedHeight) / 2);
        double room = view.Width - side - fixedWidth, left = xs[column] - fixedWidth - offset.X;
        if (column >= sheet.FixedColumns && (left < 0 || left + sheet.Columns[column] > room)) SetHorizontalOffset(xs[column] - fixedWidth + sheet.Columns[column] / 2 - room / 2);
    }

    /// <summary>Where a row is in the whole sheet, from 0 to 1.</summary>
    public double PlaceOf(int row) => ys[^1] > 0 && row < ys.Length ? ys[row] / ys[^1] : 0;
    /// <summary>For the checks: the cells that are drawn now with a match, and the one that is read.</summary>
    internal (int Matches, (int, int)? Current) Lit => (drawnTexts.Values.Count(t => t.Spans.Count > 0), current);

    // ---- Layout

    protected override Size MeasureOverride(Size available)
    {
        window.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return new(double.IsInfinity(available.Width) ? side + xs[^1] : available.Width, double.IsInfinity(available.Height) ? Top + ys[^1] : available.Height);
    }

    protected override Size ArrangeOverride(Size size)
    {
        if (view != size)
        {
            view = size;
            offset = Within(offset);
            ScrollOwner?.InvalidateScrollInfo();
        }
        double left = side + fixedWidth, top = Top + fixedHeight;
        window.Arrange(new Rect(left, top, Math.Max(0, size.Width - left), Math.Max(0, size.Height - top)));
        Move();
        InvalidateVisual();
        return size;
    }

    void Move() => (moved.X, moved.Y) = (-fixedWidth - offset.X, -fixedHeight - offset.Y);

    // ---- Drawing

    protected override void OnRender(DrawingContext pen)
    {
        if (view.Width <= 0 || view.Height <= 0) return;
        if (drawnTexts.Count > 6000) drawnTexts.Clear();
        double left = side + fixedWidth, top = Top + fixedHeight;
        pen.DrawRectangle(Paper, null, new Rect(view));
        Region(pen, new Rect(left, top, Math.Max(0, view.Width - left), Math.Max(0, view.Height - top)), side - offset.X, Top - offset.Y, sheet.FixedRows, sheet.Rows.Length, sheet.FixedColumns, sheet.Columns.Length);
        if (fixedHeight > 0) Region(pen, new Rect(left, Top, Math.Max(0, view.Width - left), fixedHeight), side - offset.X, Top, 0, sheet.FixedRows, sheet.FixedColumns, sheet.Columns.Length);
        if (fixedWidth > 0) Region(pen, new Rect(side, top, fixedWidth, Math.Max(0, view.Height - top)), side, Top - offset.Y, sheet.FixedRows, sheet.Rows.Length, 0, sheet.FixedColumns);
        if (fixedWidth > 0 && fixedHeight > 0) Region(pen, new Rect(side, Top, fixedWidth, fixedHeight), side, Top, 0, sheet.FixedRows, 0, sheet.FixedColumns);
        if (fixedHeight > 0) pen.DrawLine(HeadPen, new(0, Snap(top)), new(view.Width, Snap(top)));
        if (fixedWidth > 0) pen.DrawLine(HeadPen, new(Snap(left), 0), new(Snap(left), view.Height));
        Heads(pen);
    }

    static double Snap(double at) => Math.Round(at) - 0.5;

    void Region(DrawingContext pen, Rect clip, double x0, double y0, int fromRow, int toRow, int fromColumn, int toColumn)
    {
        if (clip.Width <= 0 || clip.Height <= 0) return;
        int r1 = Math.Max(fromRow, Index(ys, clip.Top - y0)), r2 = Math.Min(toRow - 1, Index(ys, clip.Bottom - y0)), c1 = Math.Max(fromColumn, Index(xs, clip.Left - x0)), c2 = Math.Min(toColumn - 1, Index(xs, clip.Right - x0));
        pen.PushClip(new RectangleGeometry(clip));
        Rect Place(int top, int left, int bottom, int right) => new(new Point(x0 + xs[left], y0 + ys[top]), new Point(x0 + xs[Math.Min(right + 1, xs.Length - 1)], y0 + ys[Math.Min(bottom + 1, ys.Length - 1)]));

        if (sheet.Lines)
        {
            double end = Math.Min(clip.Right, x0 + xs[toColumn]), low = Math.Min(clip.Bottom, y0 + ys[toRow]);
            for (int c = c1; c <= c2; c++) if (sheet.Columns[c] > 0) pen.DrawLine(GridPen, new(Snap(x0 + xs[c + 1]), clip.Top), new(Snap(x0 + xs[c + 1]), low));
            for (int r = r1; r <= r2; r++) if (sheet.Rows[r] > 0) pen.DrawLine(GridPen, new(clip.Left, Snap(y0 + ys[r + 1])), new(end, Snap(y0 + ys[r + 1])));
        }

        // Each joined group is seen once, even when its first cell is out of the view.
        var shown = new List<(int Row, int Column, Rect Place, SheetCell Cell)>();
        var groups = new HashSet<(int, int)>();
        for (int r = r1; r <= r2; r++)
        {
            if (sheet.Rows[r] <= 0) continue;
            for (int c = c1; c <= c2; c++)
            {
                if (joined.TryGetValue((r, c), out var area))
                {
                    if (!groups.Add((area.Top, area.Left))) continue;
                    var whole = Place(area.Top, area.Left, area.Bottom, area.Right);
                    pen.DrawRectangle(Paper, null, new Rect(whole.X, whole.Y, Math.Max(0, whole.Width - 1), Math.Max(0, whole.Height - 1)));
                    if (sheet.Cells.TryGetValue((area.Top, area.Left), out var first)) shown.Add((area.Top, area.Left, whole, first));
                }
                else if (sheet.Columns[c] > 0 && sheet.Cells.TryGetValue((r, c), out var cell)) shown.Add((r, c, Place(r, c, r, c), cell));
            }
            // A long text comes from cells that are out of the view, at either side.
            for (int c = c1 - 1; c >= fromColumn; c--) if (Long(r, c) is { } cell) { shown.Add((r, c, Place(r, c, r, c), cell)); break; } else if (sheet.Cells.TryGetValue((r, c), out var other) && other.Text.Length > 0) break;
            for (int c = c2 + 1; c < Math.Min(toColumn, c2 + 12); c++) if (Long(r, c) is { } cell) { shown.Add((r, c, Place(r, c, r, c), cell)); break; } else if (sheet.Cells.TryGetValue((r, c), out var other) && other.Text.Length > 0) break;
        }
        SheetCell? Long(int r, int c) => sheet.Columns[c] > 0 && !joined.ContainsKey((r, c)) && sheet.Cells.TryGetValue((r, c), out var cell) && cell is { Text.Length: > 0, Raw: null, Look.Wrap: false } ? cell : null;

        foreach (var (_, _, place, cell) in shown)
        {
            // The colour covers the lines of the grid, as in Excel.
            if (cell.Look.Fill is { } fill) pen.DrawRectangle(SlideArt.Solid(fill), null, new Rect(Math.Round(place.X) - 1, Math.Round(place.Y) - 1, Math.Round(place.Right) - Math.Round(place.X) + 1, Math.Round(place.Bottom) - Math.Round(place.Y) + 1));
            if (cell.Bar > 0) pen.DrawRectangle(SlideArt.Solid(cell.BarColor), null, new Rect(place.X + 1, place.Y + 1, Math.Max(1, (place.Width - 3) * cell.Bar), Math.Max(1, place.Height - 3)));
            if (cell.Spark is { } spark) SheetMarks.Spark(pen, place, spark);
            if (cell.Icon is { } icon) SheetMarks.Icon(pen, place, icon);
        }
        for (int r = r1; r <= r2; r++)
            for (int c = c1; c <= c2; c++)
            {
                if (sheet.Columns[c] <= 0 || sheet.Rows[r] <= 0 || !sheet.Cells.TryGetValue((r, c), out var cell)) continue;
                var place = Place(r, c, r, c);
                var look = cell.Look;
                double l = Snap(place.Left), t = Snap(place.Top), right = Snap(place.Right), b = Snap(place.Bottom);
                bool inside = joined.TryGetValue((r, c), out var area);
                if (look.Left is { } a && !(inside && c > area.Left)) pen.DrawLine(Of(a), new(l, t), new(l, b));
                if (look.Top is { } u && !(inside && r > area.Top)) pen.DrawLine(Of(u), new(l, t), new(right, t));
                if (look.Right is { } d && !(inside && c < area.Right)) pen.DrawLine(Of(d), new(right, t), new(right, b));
                if (look.Bottom is { } w && !(inside && r < area.Bottom)) pen.DrawLine(Of(w), new(l, b), new(right, b));
            }
        foreach (var (r, c, place, cell) in shown) if (cell.Text.Length > 0 && cell.Icon is not { Alone: true }) Write(pen, r, c, place, cell);

        if (Chosen is { } chosen)
        {
            var area = Place(chosen.Top, chosen.Left, chosen.Bottom, chosen.Right);
            pen.DrawRectangle(Wash, null, area);
            pen.DrawRectangle(null, AroundPen, new Rect(area.X, area.Y, Math.Max(0, area.Width - 1), Math.Max(0, area.Height - 1)));
        }
        pen.Pop();
    }

    void Write(DrawingContext pen, int row, int column, Rect place, SheetCell cell)
    {
        var look = cell.Look;
        bool number = cell.Raw is not null, strong = current == (row, column);
        string across = look.Across.Length > 0 ? look.Across : number ? "right" : "left";
        double indent = look.Indent * 9 + (cell.Icon is not null && across == "left" ? 17 : 0), room = Math.Max(1, place.Width - 2 * Pad - indent);
        if (!drawnTexts.TryGetValue((row, column), out var known)) drawnTexts[(row, column)] = known = Prepare(cell, strong, room);
        var (text, spans) = known;
        bool wraps = look.Wrap || across == "justify";
        double width = wraps ? room : text.WidthIncludingTrailingWhitespace, height = text.Height;

        if (look.Angle != 0)
        {
            pen.PushClip(new RectangleGeometry(place));
            pen.PushTransform(new RotateTransform(look.Angle, place.X + place.Width / 2, place.Y + place.Height / 2));
            pen.DrawText(text, new Point(place.X + (place.Width - width) / 2, place.Y + (place.Height - height) / 2));
            pen.Pop();
            pen.Pop();
            return;
        }

        // A number that does not fit is never cut: it would be read as another one.
        if (number && !wraps && width > place.Width - 2)
        {
            var marks = Prepare(cell with { Text = new string('#', Math.Max(1, (int)(room / (look.Size * 0.55)))) }, false, room).Text;
            pen.DrawText(marks, new Point(place.X + Pad, Down(marks.Height)));
            return;
        }

        var clip = place;
        if (!number && !wraps && width > room && across != "fill" && !joined.ContainsKey((row, column)))
        {
            // The text goes on over the empty cells beside it.
            double extra = width - room;
            if (across is "left" or "center") for (int c = column + 1; c < sheet.Columns.Length && clip.Right < place.Right + extra && Free(row, c); c++) clip.Width += sheet.Columns[c];
            if (across is "right" or "center") for (int c = column - 1; c >= 0 && clip.Left > place.Left - extra && Free(row, c); c--) { clip.X -= sheet.Columns[c]; clip.Width += sheet.Columns[c]; }
        }
        double x = across switch { "center" or "centerContinuous" or "distributed" => place.X + (place.Width - width) / 2, "right" => place.Right - Pad - indent - width - 1, _ => place.X + Pad + indent };
        var at = new Point(x, Down(height));
        pen.PushClip(new RectangleGeometry(new Rect(clip.X, clip.Y, Math.Max(0, clip.Width - 1), Math.Max(0, clip.Height - 1))));
        var (inactive, active, _) = PreviewView.CreateHighlightBrushes();
        foreach (var (start, length) in spans)
            if (text.BuildHighlightGeometry(at, start, length) is { } behind) pen.DrawGeometry(strong ? active : inactive, strong ? MatchPen : null, behind);
        pen.DrawText(text, at);
        pen.Pop();

        double Down(double tall) => look.Down switch { "top" => place.Y + 1, "center" or "distributed" or "justify" => place.Y + (place.Height - tall) / 2, _ => Math.Max(wraps ? place.Y : double.MinValue, place.Bottom - tall - 1) };
        bool Free(int r, int c) => !joined.ContainsKey((r, c)) && (!sheet.Cells.TryGetValue((r, c), out var beside) || beside.Text.Length == 0);
    }

    (FormattedText Text, List<(int Start, int Length)> Spans) Prepare(SheetCell cell, bool strong, double room)
    {
        var look = cell.Look;
        bool wraps = look.Wrap || look.Across == "justify";
        // An endless cell is read when it is copied; what does not fit is not worth drawing.
        string text = cell.Text.Length > 4000 ? cell.Text[..4000] : cell.Text;
        if (!wraps) text = text.Replace('\n', ' ');
        var made = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(SlideArt.Face(look.Font), look.Italic ? FontStyles.Italic : FontStyles.Normal, look.Bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal), look.Size, SlideArt.Solid(look.Color), VisualTreeHelper.GetDpi(this).PixelsPerDip);
        if (wraps)
        {
            made.MaxTextWidth = room;
            made.TextAlignment = look.Across switch { "center" or "distributed" => TextAlignment.Center, "right" => TextAlignment.Right, "justify" => TextAlignment.Justify, _ => cell.Raw is not null && look.Across.Length == 0 ? TextAlignment.Right : TextAlignment.Left };
        }
        if (OfficeText.Lines(look.Underline, look.Strike) is { } lines) made.SetTextDecorations(lines);
        var spans = terms.Count == 0 ? [] : PreviewView.FindTermSpans(text, terms);
        // Found by the number that is kept, though the cell writes it in another way.
        if (spans.Count == 0 && text.Length > 0 && cell.Raw is { } raw && terms.Count > 0 && PreviewView.FindTermSpans(raw, terms).Count > 0) spans = [(0, text.Length)];
        if (strong) foreach (var (start, length) in spans) made.SetForegroundBrush(DarkInk, start, length);
        return (made, spans);
    }

    void Heads(DrawingContext pen)
    {
        var chosen = Chosen;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var face = new Typeface("Segoe UI");
        pen.DrawRectangle(HeadPaper, null, new Rect(0, 0, view.Width, Top));
        pen.DrawRectangle(HeadPaper, null, new Rect(0, 0, side, view.Height));

        void Columns(int from, int to, double shift, double least)
        {
            pen.PushClip(new RectangleGeometry(new Rect(least, 0, Math.Max(0, view.Width - least), Top)));
            for (int c = Math.Max(from, Index(xs, least - side + shift)); c < to; c++)
            {
                double x = side + xs[c] - shift, width = sheet.Columns[c];
                if (x > view.Width) break;
                if (width <= 0) continue;
                if (chosen is { } area && c >= area.Left && c <= area.Right) pen.DrawRectangle(HeadChosen, null, new Rect(x, 0, width, Top));
                var name = new FormattedText(PreviewView.ColumnLetter(c), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, 11.5, HeadInk, dpi);
                if (name.Width < width) pen.DrawText(name, new Point(x + (width - name.Width) / 2, (Top - name.Height) / 2));
                pen.DrawLine(HeadPen, new(Snap(x + width), 0), new(Snap(x + width), Top));
            }
            pen.Pop();
        }
        void Rows(int from, int to, double shift, double least)
        {
            pen.PushClip(new RectangleGeometry(new Rect(0, least, side, Math.Max(0, view.Height - least))));
            for (int r = Math.Max(from, Index(ys, least - Top + shift)); r < to; r++)
            {
                double y = Top + ys[r] - shift, height = sheet.Rows[r];
                if (y > view.Height) break;
                if (height <= 0) continue;
                if (chosen is { } area && r >= area.Top && r <= area.Bottom) pen.DrawRectangle(HeadChosen, null, new Rect(0, y, side, height));
                var name = new FormattedText((r + 1).ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, 11.5, HeadInk, dpi);
                if (name.Height < height + 4) pen.DrawText(name, new Point((side - name.Width) / 2, y + (height - name.Height) / 2));
                pen.DrawLine(HeadPen, new(0, Snap(y + height)), new(side, Snap(y + height)));
            }
            pen.Pop();
        }
        Columns(sheet.FixedColumns, sheet.Columns.Length, offset.X, side + fixedWidth);
        if (fixedWidth > 0) Columns(0, sheet.FixedColumns, 0, side);
        Rows(sheet.FixedRows, sheet.Rows.Length, offset.Y, Top + fixedHeight);
        if (fixedHeight > 0) Rows(0, sheet.FixedRows, 0, Top);
        pen.DrawRectangle(HeadPaper, null, new Rect(0, 0, side, Top));
        pen.DrawLine(HeadPen, new(0, Snap(Top)), new(view.Width, Snap(Top)));
        pen.DrawLine(HeadPen, new(Snap(side), 0), new(Snap(side), view.Height));
    }

    static Pen Of(CellEdge edge)
    {
        var pen = new Pen(SlideArt.Solid(edge.Color), edge.Width);
        if (edge.Dashed) pen.DashStyle = new DashStyle([3, 2], 0);
        pen.Freeze();
        return pen;
    }

    static Brush Solid(byte r, byte g, byte b, byte a = 255) => SlideArt.Solid(new Ink(a, r, g, b));
    static Pen Line(Brush brush, double width)
    {
        var pen = new Pen(brush, width);
        pen.Freeze();
        return pen;
    }

    // ---- Scrolling

    public bool CanHorizontallyScroll { get; set; }
    public bool CanVerticallyScroll { get; set; }
    public double ExtentWidth => side + xs[^1];
    public double ExtentHeight => Top + ys[^1];
    public double ViewportWidth => view.Width;
    public double ViewportHeight => view.Height;
    public double HorizontalOffset => offset.X;
    public double VerticalOffset => offset.Y;
    public ScrollViewer? ScrollOwner { get; set; }

    Vector Within(Vector wanted) => new(Math.Clamp(wanted.X, 0, Math.Max(0, ExtentWidth - view.Width)), Math.Clamp(wanted.Y, 0, Math.Max(0, ExtentHeight - view.Height)));

    void Go(Vector wanted)
    {
        wanted = Within(wanted);
        if (wanted == offset) return;
        offset = wanted;
        Move();
        InvalidateVisual();
        ScrollOwner?.InvalidateScrollInfo();
    }

    public void SetHorizontalOffset(double to) => Go(new(double.IsFinite(to) ? to : to > 0 ? ExtentWidth : 0, offset.Y));
    public void SetVerticalOffset(double to) => Go(new(offset.X, double.IsFinite(to) ? to : to > 0 ? ExtentHeight : 0));
    public void LineUp() => SetVerticalOffset(offset.Y - 20);
    public void LineDown() => SetVerticalOffset(offset.Y + 20);
    public void LineLeft() => SetHorizontalOffset(offset.X - 20);
    public void LineRight() => SetHorizontalOffset(offset.X + 20);
    public void PageUp() => SetVerticalOffset(offset.Y - Math.Max(Step, view.Height - Top - fixedHeight - 20));
    public void PageDown() => SetVerticalOffset(offset.Y + Math.Max(Step, view.Height - Top - fixedHeight - 20));
    public void PageLeft() => SetHorizontalOffset(offset.X - Math.Max(Step, view.Width - side - fixedWidth - 40));
    public void PageRight() => SetHorizontalOffset(offset.X + Math.Max(Step, view.Width - side - fixedWidth - 40));
    public void MouseWheelUp() { if (Keyboard.Modifiers == ModifierKeys.Shift) MouseWheelLeft(); else SetVerticalOffset(offset.Y - Step); }
    public void MouseWheelDown() { if (Keyboard.Modifiers == ModifierKeys.Shift) MouseWheelRight(); else SetVerticalOffset(offset.Y + Step); }
    public void MouseWheelLeft() => SetHorizontalOffset(offset.X - Step);
    public void MouseWheelRight() => SetHorizontalOffset(offset.X + Step);
    public Rect MakeVisible(Visual visual, Rect rectangle) => rectangle;
}
