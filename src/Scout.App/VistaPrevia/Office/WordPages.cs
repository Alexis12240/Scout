using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;

namespace Scout;

/// <summary>What the layout needs to know of a letter. Its measures are for a letter of size 1.</summary>
internal interface IPageFont
{
    double Ascent { get; }
    /// <summary>From one line to the next one.</summary>
    double Line { get; }
    /// <summary>Negative when the font does not have it.</summary>
    double Advance(int letter);
}

internal interface IPageFonts
{
    IPageFont Face(string? name, bool bold, bool italic);
    /// <summary>One that has a letter that the font of the document does not have.</summary>
    IPageFont Other(int letter, bool bold, bool italic);
}

internal abstract record PageMark(double X, double Y);
internal sealed record PageFill(double X, double Y, double Width, double Height, Ink Color) : PageMark(X, Y);
internal sealed record PageLine(double X, double Y, double ToX, double ToY, WordEdge Edge) : PageMark(X, Y);
internal sealed record PageShape(double X, double Y, WordFrame Frame) : PageMark(X, Y);
internal sealed record PageFigure(double X, double Y, WordFigure Figure) : PageMark(X, Y);
/// <param name="Y">Where the letters rest.</param>
/// <param name="Piece">The paragraph it is of, or -1 for what cannot be looked for nor copied: marks of lists and repeated headers.</param>
/// <param name="Start">Its first letter in that paragraph.</param>
/// <param name="Places">Where each letter starts, and the end of the last one.</param>
internal sealed record PageText(double X, double Y, string Text, double[] Places, double Size, IPageFont Font, WordRun Look, double Above, double Below, int Piece, int Start) : PageMark(X, Y);

internal sealed class PaperPage(double width, double height)
{
    public double Width => width;
    public double Height => height;
    /// <summary>From what is behind to what is in front.</summary>
    public List<PageMark> Marks { get; } = [];
}

/// <summary>
/// The pages of a <see cref="WordSheet"/>, with each line, each table and each picture where the document asks for it.
/// It knows nothing of the screen; who gives it the fonts draws it.
/// </summary>
internal sealed class WordPages
{
    public IReadOnlyList<PaperPage> Pages { get; private init; } = [];
    /// <summary>The paragraphs in the order in which they are read, with the title they are under and what separates them from the next one.</summary>
    public IReadOnlyList<(string Text, string? Heading, string After)> Pieces { get; private init; } = [];

    public static WordPages Lay(WordSheet sheet, IPageFonts fonts, CancellationToken token) => new Press(sheet, fonts, token).Print();

    /// <summary>Marks placed from the corner of what holds them.</summary>
    sealed class Stack
    {
        public List<PageMark> Marks { get; } = [];
        public double Height;
        /// <summary>The space after the last paragraph, which is part of the height.</summary>
        public double After;
        public void Put(IEnumerable<PageMark> marks, double x, double y) => Marks.AddRange(marks.Select(m => Moved(m, x, y)));
    }

    /// <summary>A line of a paragraph: its marks are placed from the corner of the paragraph.</summary>
    sealed record Row(double Top, double Height, List<PageMark> Marks, char End);
    readonly record struct Hole(double Left, double Top, double Right, double Bottom, bool Whole);

    static PageMark Moved(PageMark mark, double x, double y) => mark is PageLine line ? line with { X = line.X + x, Y = line.Y + y, ToX = line.ToX + x, ToY = line.ToY + y } : mark with { X = mark.X + x, Y = mark.Y + y };

    sealed class Press(WordSheet sheet, IPageFonts fonts, CancellationToken token)
    {
        readonly List<PaperPage> pages = [];
        readonly List<(string Text, string? Heading, string After)> pieces = [];
        readonly List<int> sectionOf = [];
        readonly Dictionary<(string?, bool, bool), IPageFont> faces = [];
        // Behind the text, the text itself, and in front of it: in that order in each page.
        readonly List<(List<PageMark> Behind, List<PageMark> Front)> layers = [];
        readonly List<Hole> holes = [];
        string? heading;
        // What is drawn again is not another text.
        bool echo;
        int pageNumber = 1, pageCount = 1;

        WordSection section = null!;
        int sectionIndex, column;
        double left, width, y, top, bottom, end, columnTop, lowest, even;
        PaperPage page = null!;
        bool fresh;

        public WordPages Print()
        {
            pageCount = Math.Max(1, sheet.Pages);
            section = sheet.Sections[0];
            // The header of the first page is what is read first.
            NewPage();
            Flow(sheet.Blocks);
            pageCount = pages.Count;
            for (int i = 0; i < pages.Count; i++) Aside(i, i == 0);
            for (int i = 0; i < pages.Count; i++)
            {
                pages[i].Marks.InsertRange(0, layers[i].Behind);
                pages[i].Marks.AddRange(layers[i].Front);
            }
            return new() { Pages = pages, Pieces = pieces };
        }

        // ---- Pages

        /// <summary>Where a column starts, from the margin, and its width.</summary>
        static (double Left, double Width) ColumnOf(WordSection paper, int column)
        {
            if (paper.Widths.Count == paper.Columns) return (paper.Widths.Take(column).Sum(w => w.Width + w.Gap), Math.Max(20, paper.Widths[column].Width));
            double width = Math.Max(20, (paper.Width - paper.Margins.Left - paper.Margins.Right - (paper.Columns - 1) * paper.Gap) / paper.Columns);
            return (column * (width + paper.Gap), width);
        }

        /// <summary>The columns of a part that does not reach the end of its page are as high as each other.</summary>
        void Even(IReadOnlyList<WordItem> blocks, int from)
        {
            even = 0;
            if (section.Columns < 2 || sectionIndex + 1 >= sheet.Sections.Count || !sheet.Sections[sectionIndex + 1].Continuous) return;
            var own = blocks.Skip(from).TakeWhile(b => b is not WordSectionEnd).ToList();
            if (own.Count > 200 || own.Any(b => b is WordPage { Seen: false } || b is WordParagraph p && p.Text.Contains('\v'))) return;
            double tall = Apart(() => Box(own, width, null).Height);
            if (tall / section.Columns < end - columnTop) even = tall / section.Columns + 8;
            Place();
        }

        (IReadOnlyList<WordItem> Header, IReadOnlyList<WordItem> Footer) AsidesOf(int index)
        {
            var own = sheet.Sections[sectionOf[index]];
            bool first = own.FirstApart && (index == 0 || sectionOf[index - 1] != sectionOf[index]);
            return first ? (own.FirstHeader, own.FirstFooter) : (own.Header, own.Footer);
        }

        void NewPage()
        {
            page = new(section.Width, section.Height);
            pages.Add(page);
            layers.Add(([], []));
            sectionOf.Add(sectionIndex);
            holes.Clear();
            var (header, footer) = AsidesOf(pages.Count - 1);
            double head = Tall(header), foot = Tall(footer);
            top = Math.Min(section.Height * 0.6, Math.Max(section.Margins.Top, head > 0 ? section.HeaderAt + head : 0));
            end = Math.Max(top + 40, section.Height - Math.Max(section.Margins.Bottom, foot > 0 ? section.FooterAt + foot : 0));
            column = 0;
            columnTop = y = lowest = top;
            even = 0;
            Place();
            fresh = true;
        }

        void Place()
        {
            (left, width) = ColumnOf(section, column);
            left += section.Margins.Left;
            bottom = even > 0 && column + 1 < section.Columns ? Math.Min(end, columnTop + even) : end;
        }

        void Next()
        {
            lowest = Math.Max(lowest, y);
            if (column + 1 < section.Columns) { column++; y = columnTop; Place(); fresh = true; }
            else NewPage();
        }

        readonly Dictionary<IReadOnlyList<WordItem>, double> talls = [];
        double Tall(IReadOnlyList<WordItem> blocks)
        {
            if (blocks.Count == 0) return 0;
            if (talls.TryGetValue(blocks, out double known)) return known;
            return talls[blocks] = Apart(() => Box(blocks, section.Width - section.Margins.Left - section.Margins.Right, null).Height);
        }

        /// <summary>Lays something out without adding to what is read.</summary>
        T Apart<T>(Func<T> lay)
        {
            var (was, title) = (echo, heading);
            echo = true;
            var made = lay();
            (echo, heading) = (was, title);
            return made;
        }

        void Aside(int index, bool read)
        {
            var own = sheet.Sections[sectionOf[index]];
            var (header, footer) = AsidesOf(index);
            pageNumber = index + 1;
            double room = own.Width - own.Margins.Left - own.Margins.Right;
            foreach (var (blocks, low) in new[] { (header, false), (footer, true) })
            {
                if (blocks.Count == 0) continue;
                var (was, title) = (echo, heading);
                echo = !read;
                heading = null;
                double at = low ? own.Height - own.FooterAt - Tall(blocks) : own.HeaderAt;
                var stack = Box(blocks, room, (own, at));
                // Under the text of the page: a drawing of the header never hides it.
                layers[index].Behind.AddRange(stack.Marks.Select(m => Moved(m, own.Margins.Left, at)));
                (echo, heading) = (was, title);
            }
        }

        // ---- The text of the pages

        void Flow(IReadOnlyList<WordItem> blocks)
        {
            double after = 0;
            Even(blocks, 0);
            for (int i = 0; i < blocks.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                switch (blocks[i])
                {
                    case WordSectionEnd when sectionIndex + 1 < sheet.Sections.Count:
                    {
                        var before = section;
                        section = sheet.Sections[++sectionIndex];
                        if (section.Continuous && section.Width == before.Width && section.Height == before.Height)
                        {
                            // The lowest of the columns that end here says where to go on.
                            y = Math.Max(lowest, y + (column > 0 ? 0 : after));
                            column = 0;
                            columnTop = lowest = y;
                            even = 0;
                            Place();
                            if (y >= end - 1) NewPage();
                        }
                        else if (fresh && page.Marks.Count == 0 && layers[^1] is { Behind.Count: 0, Front.Count: 0 })
                        {
                            pages.RemoveAt(pages.Count - 1); layers.RemoveAt(layers.Count - 1); sectionOf.RemoveAt(sectionOf.Count - 1);
                            NewPage();
                        }
                        else NewPage();
                        Even(blocks, i + 1);
                        after = 0;
                        break;
                    }
                    case WordPage asked:
                        // Where Word ended its page the last time is followed only when this one is about to end or has just begun.
                        double whole = bottom - top;
                        if (asked.Seen ? column == section.Columns - 1 && bottom - y < whole * 0.14 && !fresh : !(fresh && pages.Count == 1 && i == 0)) { NewPage(); after = 0; }
                        break;
                    case WordParagraph paragraph:
                        after = Put(paragraph, after, blocks, i);
                        break;
                    case WordTable table:
                        y += fresh ? 0 : after;
                        Put(table);
                        after = 0;
                        break;
                }
            }
        }

        double Put(WordParagraph source, double after, IReadOnlyList<WordItem> blocks, int index)
        {
            WordParagraph? previous = index > 0 ? blocks[index - 1] as WordParagraph : null, next = index + 1 < blocks.Count ? blocks[index + 1] as WordParagraph : null;
            double gap = fresh && pages.Count > 1 ? 0 : Between(after, source.Before);
            if (source.KeepNext && !fresh && next is not null)
            {
                // A title goes with the first lines of what it announces.
                double need = gap;
                for (int i = index; i < blocks.Count && i < index + 8 && blocks[i] is WordParagraph one; i++)
                {
                    var some = Apart(() => Rows(one, width, null));
                    if (!one.KeepNext) { need += one.Before + some.Take(2).Sum(r => r.Height); break; }
                    need += (i > index ? one.Before : 0) + some.Sum(r => r.Height) + one.After;
                }
                if (y + need > bottom && need < (bottom - top) * 0.6) { Next(); gap = 0; }
            }
            double at = y + gap;
            Anchors(source, at);
            int piece = Read(source);
            var rows = Rows(source, width, holes.Count == 0 ? null : (from, tall) => Free(at + from, tall), piece);
            bool apart = Alike(previous, source), joined = Alike(source, next);
            int done = 0;
            while (done < rows.Count)
            {
                // The first line may start lower, under a picture that takes the whole width.
                double from = done == 0 ? 0 : rows[done].Top;
                int fit = done;
                while (fit < rows.Count && at + rows[fit].Top + rows[fit].Height - from <= bottom + 0.5) { fit++; if (rows[fit - 1].End is '\f' or '\v') break; }
                bool ends = fit > done && rows[fit - 1].End is '\f' or '\v';
                if (fit < rows.Count && !ends)
                {
                    if (source.KeepLines && done == 0 && !fresh) fit = 0;
                    else if (source.Widows && rows.Count > 1)
                    {
                        if (rows.Count - fit == 1 && fit - done > 1) fit--;
                        if (done == 0 && fit == 1 && !fresh) fit = 0;
                    }
                    if (fit == done && fresh) fit = done + 1;
                }
                if (fit > done)
                {
                    if (done == 0) Floats(source, at);
                    double tall = rows[fit - 1].Top + rows[fit - 1].Height - from;
                    Dress(source, page.Marks, left, at, width, tall, done == 0 && !apart, fit == rows.Count && !joined, fit == rows.Count && joined ? source.After : 0);
                    foreach (var row in rows.Skip(done).Take(fit - done)) page.Marks.AddRange(row.Marks.Select(m => Moved(m, left, at - from)));
                    y = at + tall;
                    fresh = false;
                    done = fit;
                    if (ends) { if (rows[fit - 1].End == '\f') NewPage(); else Next(); at = y; continue; }
                }
                if (done < rows.Count) { Next(); at = y; }
            }
            return source.After;
        }

        double Between(double after, double before) => sheet.AddsSpaces ? after + before : Math.Max(after, before);

        static bool Alike(WordParagraph? a, WordParagraph? b) => a?.Edges is not null && b?.Edges is not null && a.Edges == b.Edges && a.Left == b.Left && a.Right == b.Right;

        /// <summary>The colour and the lines around a paragraph.</summary>
        static void Dress(WordParagraph source, List<PageMark> into, double x, double y, double width, double tall, bool first, bool last, double below)
        {
            double from = x + source.Left + Math.Min(0, source.First), to = x + width - source.Right;
            var edges = source.Edges;
            double side = edges is not null ? 5 : 0;
            if (source.Shade is { } shade) into.Add(new PageFill(from - side, y, to - from + 2 * side, tall + below, shade));
            if (edges is null) return;
            if (edges.Left is { } l) into.Add(new PageLine(from - side, y, from - side, y + tall + below, l));
            if (edges.Right is { } r) into.Add(new PageLine(to + side, y, to + side, y + tall + below, r));
            if (first && edges.Top is { } t) into.Add(new PageLine(from - side, y - 1, to + side, y - 1, t));
            if (last && edges.Bottom is { } b) into.Add(new PageLine(from - side, y + tall + 1, to + side, y + tall + 1, b));
        }

        int Read(WordParagraph source, string after = "\n")
        {
            if (echo) return -1;
            if (source.Heading > 0 && source.Text.Trim() is { Length: > 0 } title) heading = title;
            pieces.Add((source.Text.Replace('\f', '\n').Replace('\v', '\n'), heading, after));
            return pieces.Count - 1;
        }

        // ---- What is placed on its own

        /// <summary>The room that the pictures leave at a height, from the column, or how far down there is some.</summary>
        (double Left, double Right, double Down) Free(double at, double tall)
        {
            double from = left, to = left + width, down = double.MaxValue;
            foreach (var hole in holes)
            {
                if (hole.Bottom <= at + 0.5 || hole.Top >= at + tall || hole.Right <= left || hole.Left >= left + width) continue;
                if (hole.Whole) to = from;
                else if ((hole.Left + hole.Right) / 2 > left + width / 2) to = Math.Min(to, hole.Left); else from = Math.Max(from, hole.Right);
                down = Math.Min(down, hole.Bottom);
            }
            return to - from >= Math.Min(80, width) || down == double.MaxValue ? (from - left, left + width - to, 0) : (0, 0, down - at + 0.5);
        }

        void Anchors(WordParagraph source, double at)
        {
            foreach (object part in source.Parts)
            {
                var (place, w, h) = part switch { WordFigure f => (f.Place, f.Width, f.Height), WordFrame f => (f.Place, f.Width, f.Height), _ => (null, 0.0, 0.0) };
                if (place is not { Wrap: not "none" }) continue;
                var (x, top1) = Where(place, w, h, section, left, width, at);
                double air = part is WordFigure ? 12 : 9;
                holes.Add(new(x - air, top1, x + w + air, top1 + h + 4, place.Wrap == "topAndBottom"));
            }
        }

        static (double X, double Y) Where(WordPlace place, double w, double h, WordSection paper, double left, double width, double at)
        {
            var (from, room) = place.FromX switch
            {
                "page" => (0, paper.Width), "margin" => (paper.Margins.Left, paper.Width - paper.Margins.Left - paper.Margins.Right), "leftMargin" or "insideMargin" => (0, paper.Margins.Left), "rightMargin" or "outsideMargin" => (paper.Width - paper.Margins.Right, paper.Margins.Right), _ => (left, width)
            };
            var (start, tall) = place.FromY switch
            {
                "page" => (0, paper.Height), "margin" => (paper.Margins.Top, paper.Height - paper.Margins.Top - paper.Margins.Bottom), "topMargin" => (0, paper.Margins.Top), "bottomMargin" => (paper.Height - paper.Margins.Bottom, paper.Margins.Bottom), _ => (at, 0)
            };
            double x = from + place.AlignX switch { "center" => (room - w) / 2, "right" or "outside" => room - w, "left" or "inside" => 0, _ => place.X };
            double y = start + place.AlignY switch { "center" => (tall - h) / 2, "bottom" or "outside" => tall - h, "top" or "inside" => 0, _ => place.Y };
            return (Math.Clamp(x, -w, paper.Width), Math.Clamp(y, -h, paper.Height));
        }

        void Floats(WordParagraph source, double paragraph)
        {
            foreach (object part in source.Parts)
            {
                var (place, w, h) = part switch { WordFigure f => (f.Place, f.Width, f.Height), WordFrame f => (f.Place, f.Width, f.Height), _ => (null, 0.0, 0.0) };
                if (place is null) continue;
                var (x, at) = Where(place, w, h, section, left, width, paragraph);
                var stack = new Stack();
                Thing(part, stack.Marks, 0, 0);
                (place.Behind ? layers[^1].Behind : layers[^1].Front).AddRange(stack.Marks.Select(m => Moved(m, x, at)));
            }
        }

        /// <summary>A picture, or a box with what is in it.</summary>
        double Thing(object part, List<PageMark> into, double x, double y)
        {
            if (part is WordFigure figure) { into.Add(new PageFigure(x, y, figure)); return figure.Height; }
            if (part is not WordFrame frame) return 0;
            Stack? text = null;
            double tall = frame.Height;
            if (frame.Blocks.Count > 0)
            {
                text = Box(frame.Blocks, Math.Max(8, frame.Width - frame.Pad.Left - frame.Pad.Right), null);
                if (frame.Grows) tall = Math.Max(tall, text.Height + frame.Pad.Top + frame.Pad.Bottom);
            }
            if (frame.Fill is not null || frame.Line is not null) into.Add(new PageShape(x, y, frame with { Height = tall }));
            foreach (var (dx, dy, inner) in frame.Inside) Thing(inner, into, x + dx, y + dy);
            if (text is not null)
            {
                double free = tall - frame.Pad.Top - frame.Pad.Bottom - text.Height + text.After;
                double down = frame.Anchor switch { "ctr" => free / 2, "b" => free, _ => 0 };
                into.AddRange(text.Marks.Select(m => Moved(m, x + frame.Pad.Left, y + frame.Pad.Top + Math.Max(0, down))));
            }
            return tall;
        }

        // ---- A column without pages: a cell, a box, a header

        /// <param name="paper">For a header, the paper it is on and how far down it starts: its drawings may be placed from the page.</param>
        Stack Box(IReadOnlyList<WordItem> blocks, double room, (WordSection Own, double At)? paper, string last = "\n")
        {
            var stack = new Stack();
            var behind = new List<PageMark>();
            var gaps = new List<Hole>();
            double at = 0, after = 0;
            for (int i = 0; i < blocks.Count; i++)
            {
                switch (blocks[i])
                {
                    case WordParagraph source:
                    {
                        bool apart = Alike(i > 0 ? blocks[i - 1] as WordParagraph : null, source), joined = Alike(source, i + 1 < blocks.Count ? blocks[i + 1] as WordParagraph : null);
                        at += Between(after, source.Before);
                        double here = at;
                        foreach (object part in source.Parts)
                        {
                            var (place, w, h) = part switch { WordFigure f => (f.Place, f.Width, f.Height), WordFrame f => (f.Place, f.Width, f.Height), _ => (null, 0.0, 0.0) };
                            if (place is null) continue;
                            double x, down;
                            if (paper is var (own, start))
                            {
                                (x, down) = Where(place, w, h, own, own.Margins.Left, room, start + here);
                                (x, down) = (x - own.Margins.Left, down - start);
                            }
                            else (x, down) = (place.AlignX switch { "center" => (room - w) / 2, "right" => room - w, "left" => 0, _ => place.X }, here + (place.FromY is "paragraph" or "line" ? place.Y : 0));
                            Thing(part, place.Behind ? behind : stack.Marks, x, down);
                            if (place.Wrap != "none") gaps.Add(new(x - 9, down, x + w + 9, down + h + 4, place.Wrap == "topAndBottom"));
                        }
                        int piece = Read(source, i == blocks.Count - 1 ? last : "\n");
                        var rows = Rows(source, room, gaps.Count == 0 ? null : (from, tall) => Beside(gaps, room, here + from, tall), piece);
                        double height = rows.Count == 0 ? 0 : rows[^1].Top + rows[^1].Height;
                        Dress(source, stack.Marks, 0, at, room, height, !apart, !joined, joined ? source.After : 0);
                        foreach (var row in rows) stack.Put(row.Marks, 0, at);
                        at += height;
                        after = source.After;
                        break;
                    }
                    case WordTable table:
                        at += after;
                        after = 0;
                        var grid = Grid(table, room);
                        var lines = new List<PageMark>();
                        for (int r = 0; r < grid.Tops.Length - 1; r++) Slice(grid, r, stack.Marks, lines, grid.Left, at + grid.Tops[r], 0, grid.Tops[r + 1] - grid.Tops[r], true, true);
                        stack.Marks.AddRange(lines);
                        at += grid.Tops[^1];
                        break;
                }
            }
            // The space after the last one is part of a cell.
            stack.Height = at + after;
            stack.After = after;
            if (behind.Count > 0) stack.Marks.InsertRange(0, behind);
            return stack;
        }

        static (double, double, double) Beside(List<Hole> gaps, double room, double at, double tall)
        {
            double l = 0, r = room, down = double.MaxValue;
            foreach (var hole in gaps)
            {
                if (hole.Bottom <= at + 0.5 || hole.Top >= at + tall || hole.Right <= 0 || hole.Left >= room) continue;
                if (hole.Whole) r = l; else if ((hole.Left + hole.Right) / 2 > room / 2) r = Math.Min(r, hole.Left); else l = Math.Max(l, hole.Right);
                down = Math.Min(down, hole.Bottom);
            }
            return r - l >= Math.Min(60, room) || down == double.MaxValue ? (l, room - r, 0) : (0, 0, down - at + 0.5);
        }

        // ---- Tables

        sealed record Cell(WordTableCell Source, int Column, int Row, double X, double Width, Stack Text);
        sealed class Sheet(double left, double[] places, double[] tops, List<Cell> cells, WordTable source)
        {
            public double Left => left;
            public double[] Places => places;
            public double[] Tops => tops;
            public List<Cell> Cells => cells;
            public WordTable Source => source;
        }

        Sheet Grid(WordTable source, double room)
        {
            var places = new double[source.Columns.Count + 1];
            for (int c = 0; c < source.Columns.Count; c++) places[c + 1] = places[c] + source.Columns[c];
            double total = places[^1], free = room - total;
            double pad = source.Rows.SelectMany(r => r).Select(c => c.Left).FirstOrDefault();
            double left = source.Place is var (from, align, x) ? align switch { "center" => free / 2, "right" => free, null => from == "page" ? x - section.Margins.Left : x, _ => 0 }
                : source.Align switch { "center" => free / 2, "right" or "end" => free, _ => source.Indent - (sheet.TablesOut ? pad : 0) };
            var cells = new List<Cell>();
            var covered = new int[source.Columns.Count];
            var heights = new double[source.Rows.Count];
            for (int r = 0; r < source.Rows.Count; r++)
            {
                token.ThrowIfCancellationRequested();
                int column = 0;
                var row = source.Rows[r];
                for (int i = 0; i < row.Count; i++)
                {
                    var cell = row[i];
                    while (column < covered.Length && covered[column] > 0) column++;
                    if (column >= covered.Length) break;
                    int span = Math.Min(cell.Columns, covered.Length - column);
                    double wide = places[column + span] - places[column];
                    var text = Box(cell.Blocks, Math.Max(6, wide - cell.Left - cell.Right), null, i == row.Count - 1 ? "\n" : "\t");
                    cells.Add(new(cell, column, r, places[column], wide, text));
                    if (cell.Rows == 1) heights[r] = Math.Max(heights[r], text.Height + cell.Top + cell.Bottom);
                    for (int c = column; c < column + span; c++) covered[c] = cell.Rows;
                    column += span;
                }
                for (int c = 0; c < covered.Length; c++) if (covered[c] > 0) covered[c]--;
                double said = source.Heights.ElementAtOrDefault(r);
                if (said > 0) heights[r] = source.Exact.ElementAtOrDefault(r) ? said : Math.Max(heights[r], said);
                if (heights[r] <= 0) heights[r] = 14;
                else if (said <= 0 || heights[r] > said) heights[r] += row.Select(c => c.Edges.Top?.Width ?? 0).DefaultIfEmpty(0).Max();
            }
            // A joined cell that needs more room takes it from its last row.
            foreach (var cell in cells.Where(c => c.Source.Rows > 1))
            {
                int end = Math.Min(heights.Length, cell.Row + cell.Source.Rows);
                double has = heights[cell.Row..end].Sum(), needs = cell.Text.Height + cell.Source.Top + cell.Source.Bottom;
                if (needs > has) heights[end - 1] += needs - has;
            }
            var tops = new double[heights.Length + 1];
            for (int r = 0; r < heights.Length; r++) tops[r + 1] = tops[r] + heights[r];
            return new(left, places, tops, cells, source);
        }

        void Put(WordTable source)
        {
            var grid = Grid(source, width);
            int rows = grid.Tops.Length - 1;
            double heads = grid.Tops[source.Heads];
            // The lines go last, over the colours of the cells at both sides.
            var lines = new List<PageMark>();
            for (int r = 0; r < rows; r++)
            {
                double tall = grid.Tops[r + 1] - grid.Tops[r], done = 0;
                while (true)
                {
                    double rest = tall - done, room = bottom - y;
                    if (rest <= room + 0.5)
                    {
                        Slice(grid, r, page.Marks, lines, left + grid.Left, y, done, rest, done == 0, true);
                        y += rest;
                        fresh = false;
                        break;
                    }
                    // A row that is as high as a good part of the page goes on in the next one; a small one goes there whole.
                    bool whole = source.Whole.ElementAtOrDefault(r);
                    double cut = whole && !fresh || room < 30 ? 0 : Cut(grid, r, done, room);
                    if (fresh && cut <= 0) cut = room;
                    if (cut > 0)
                    {
                        Slice(grid, r, page.Marks, lines, left + grid.Left, y, done, cut, done == 0, false);
                        done += cut;
                        if (tall - done < 0.5) { y += cut; fresh = false; break; }
                    }
                    page.Marks.AddRange(lines);
                    lines.Clear();
                    Next();
                    if (source.Heads > 0 && r >= source.Heads && heads < (bottom - top) * 0.4)
                    {
                        for (int h = 0; h < source.Heads; h++) Slice(grid, h, page.Marks, lines, left + grid.Left, y + grid.Tops[h], 0, grid.Tops[h + 1] - grid.Tops[h], true, true, true);
                        y += heads;
                    }
                }
            }
            page.Marks.AddRange(lines);
        }

        /// <summary>The highest place at which no line of the row is cut, or 0 when nothing fits.</summary>
        static double Cut(Sheet grid, int row, double done, double room)
        {
            double limit = done + room, best = limit;
            bool any = false;
            foreach (var cell in grid.Cells.Where(c => c.Row <= row && c.Row + c.Source.Rows > row))
            {
                double shift = grid.Tops[cell.Row] - grid.Tops[row] + Down(grid, cell);
                foreach (var mark in cell.Text.Marks)
                {
                    var (from, to) = Span(mark);
                    from += shift; to += shift;
                    if (from >= done && to <= limit) any = true;
                    if (from < limit && to > limit && from > done + 1) best = Math.Min(best, from);
                }
            }
            return any && best > done + 4 ? best - done : 0;
        }

        static (double From, double To) Span(PageMark mark) => mark switch
        {
            PageText text => (text.Y - text.Above, text.Y + text.Below),
            PageFigure figure => (figure.Y, figure.Y + figure.Figure.Height),
            PageShape shape => (shape.Y, shape.Y + shape.Frame.Height),
            PageLine line => (Math.Min(line.Y, line.ToY), Math.Min(line.Y, line.ToY)),
            _ => (mark.Y, mark.Y)
        };

        static double Down(Sheet grid, Cell cell)
        {
            double tall = grid.Tops[Math.Min(grid.Tops.Length - 1, cell.Row + cell.Source.Rows)] - grid.Tops[cell.Row], free = tall - cell.Text.Height - cell.Source.Top - cell.Source.Bottom;
            return cell.Source.Top + (free <= 0 ? 0 : cell.Source.Anchor switch { "center" => free / 2, "bottom" => free, _ => 0 });
        }

        /// <summary>A row, or the part of it that is in this page.</summary>
        void Slice(Sheet grid, int row, List<PageMark> into, List<PageMark> lines, double x, double y, double from, double tall, bool first, bool last, bool again = false)
        {
            foreach (var cell in grid.Cells)
            {
                if (cell.Row > row || cell.Row + cell.Source.Rows <= row) continue;
                double at = x + cell.X;
                if (cell.Source.Fill is { } fill) into.Add(new PageFill(at, y, cell.Width, tall, fill));
                double shift = grid.Tops[cell.Row] - grid.Tops[row] + Down(grid, cell);
                foreach (var mark in cell.Text.Marks)
                {
                    var (top1, low) = Span(mark);
                    double middle = shift + (mark is PageText ? (top1 + low) / 2 : top1);
                    // A joined cell is written once, from its first row on.
                    bool here = cell.Source.Rows > 1 ? first && row == cell.Row || !first && middle >= from : middle >= from - 0.01;
                    if (cell.Source.Rows > 1 && row != cell.Row || !here || !last && middle >= from + tall) continue;
                    var moved = Moved(mark, at + cell.Source.Left, y + shift - from);
                    into.Add(again && moved is PageText text ? text with { Piece = -1 } : moved);
                }
            }
            foreach (var cell in grid.Cells)
            {
                if (cell.Row > row || cell.Row + cell.Source.Rows <= row) continue;
                double l = x + cell.X, r = l + cell.Width;
                if (cell.Source.Edges.Left is { } a) lines.Add(new PageLine(l, y, l, y + tall, a));
                if (cell.Source.Edges.Right is { } b) lines.Add(new PageLine(r, y, r, y + tall, b));
                if (cell.Row == row && first && cell.Source.Edges.Top is { } c) lines.Add(new PageLine(l, y, r, y, c));
                else if (!first && cell.Source.Edges.Top is { } torn) lines.Add(new PageLine(l, y, r, y, torn));
                if (cell.Row + cell.Source.Rows - 1 == row && last && cell.Source.Edges.Bottom is { } d) lines.Add(new PageLine(l, y + tall, r, y + tall, d));
                else if (!last && cell.Source.Edges.Bottom is { } cutLine) lines.Add(new PageLine(l, y + tall, r, y + tall, cutLine));
            }
        }

        // ---- Lines

        /// <param name="At">Its place in the text of the paragraph, or -1 when it is not of the text.</param>
        struct Letter { public char Char; public double Wide; public int Look; public IPageFont Font; public int At; public object? Part; }

        IPageFont Face(WordRun run)
        {
            var key = (run.Font, run.Bold, run.Italic);
            return faces.TryGetValue(key, out var known) ? known : faces[key] = fonts.Face(run.Font, run.Bold, run.Italic);
        }

        static double SizeOf(WordRun run) => run.Raised != 0 ? run.Size * 0.66 : run.Size;

        void Spell(string text, WordRun run, int look, int at, List<Letter> into)
        {
            var face = Face(run);
            double size = SizeOf(run);
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                bool pair = char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]);
                int code = pair ? char.ConvertToUtf32(c, text[i + 1]) : c;
                var font = face;
                double wide = 0;
                if (c >= ' ')
                {
                    wide = face.Advance(code == '\u00A0' ? ' ' : code == '\u2011' ? '-' : code);
                    if (wide < 0) { font = fonts.Other(code, run.Bold, run.Italic); wide = Math.Max(0, font.Advance(code)); }
                    wide = wide * size + run.Spacing;
                }
                into.Add(new() { Char = c, Wide = wide, Look = look, Font = font, At = at < 0 ? -1 : at + i });
                if (pair) { i++; into.Add(new() { Char = text[i], Wide = 0, Look = look, Font = font, At = at < 0 ? -1 : at + i }); }
            }
        }

        static bool Together(char c) => c is >= '\u2E80' and <= '\u9FFF' or >= '\uAC00' and <= '\uD7AF' or >= '\uFF00' and <= '\uFFEF';

        /// <param name="free">What is taken at each side of a line at a height, and how far down there is room when there is none.</param>
        List<Row> Rows(WordParagraph source, double room, Func<double, double, (double Left, double Right, double Down)>? free, int piece = -1)
        {
            var runs = new List<WordRun>();
            var letters = new List<Letter>();
            bool hangs = source.First < 0;
            if (source.Mark is { } mark)
            {
                runs.Add(mark);
                Spell(mark.Text, mark, 0, -1, letters);
                if (source.Suffix != "nothing") Spell(source.Suffix == "space" ? " " : "\t", mark with { Underline = false }, 0, -1, letters);
            }
            int at = 0;
            foreach (object part in source.Parts)
            {
                if (part is WordRun run)
                {
                    runs.Add(run);
                    string text = run.Field is null ? run.Text : (run.Field == "PAGE" ? pageNumber : pageCount).ToString(CultureInfo.InvariantCulture);
                    // A number that is not the one that was written has no place in the text, so it is only seen.
                    Spell(text, run, runs.Count - 1, text == run.Text ? at : -1, letters);
                    at += run.Text.Length;
                }
                else if (part is WordFigure { Place: null } or WordFrame { Place: null }) letters.Add(new() { Char = '\uFFFC', Wide = part is WordFigure f ? f.Width : ((WordFrame)part).Width, Look = -1, Font = null!, At = -1, Part = part });
            }

            var usual = source.Parts.OfType<WordRun>().FirstOrDefault(r => r.Size == source.Size) ?? source.Parts.OfType<WordRun>().FirstOrDefault() ?? source.Mark;
            var usualFace = usual is null ? fonts.Face(null, false, false) : Face(usual);
            var rows = new List<Row>();
            double y = 0;
            int next = 0;
            bool begun = false;
            while (next < letters.Count || !begun)
            {
                double start = Math.Max(source.Left + (begun ? 0 : source.First), begun ? 0 : -60), end = room - source.Right;
                if (end - start < 12) (start, end) = (Math.Min(start, Math.Max(0, room - 40)), room);
                double lostLeft = 0;
                if (free is not null)
                {
                    double guess = source.Size * 1.2;
                    for (int turn = 0; turn < 30; turn++)
                    {
                        var (l, r, down) = free(y, guess);
                        if (down > 0) { y += down; continue; }
                        lostLeft = l;
                        start = Math.Max(start, l + (begun ? source.Left : Math.Max(0, source.Left + source.First)) * (l > 0 ? 1 : 0));
                        end = Math.Min(end, room - Math.Max(r, 0));
                        break;
                    }
                }
                var row = Line(source, runs, letters, ref next, start, Math.Max(start + 8, end), lostLeft, y, hangs && !begun, usualFace, piece);
                begun = true;
                rows.Add(row);
                y += row.Height;
                if (rows.Count > 20000) break;
            }
            return rows;
        }

        Row Line(WordParagraph source, List<WordRun> runs, List<Letter> letters, ref int next, double start, double end, double lostLeft, double top, bool hangs, IPageFont usualFace, int piece)
        {
            int first = next, i = next, cut = -1;
            double x = start, cutX = start;
            var places = new List<double>();
            var leaders = new List<(double From, double To, string Kind, int Look)>();
            char ending = '\0';
            bool forced = false;
            for (; i < letters.Count; i++)
            {
                var letter = letters[i];
                if (letter.Char is '\n' or '\f' or '\v' && letter.Part is null) { ending = letter.Char; places.Add(x); i++; forced = true; break; }
                double wide = letter.Wide;
                if (letter.Char == '\t' && letter.Part is null)
                {
                    var (to, kind) = Stop(source, x - lostLeft, hangs, letters, i, end - lostLeft);
                    to += lostLeft;
                    if (to > end + 0.5 && kind != "none!" && i > first && to > end + 200) { cut = i; cutX = x; break; }
                    if (to < 0 || to <= x && kind == "wrap") { if (i > first) { cut = i; cutX = x; break; } to = x; }
                    if (kind is "dot" or "hyphen" or "underscore" or "heavy" or "middleDot") leaders.Add((x, to, kind, letter.Look));
                    places.Add(x);
                    letters[i] = letter with { Wide = to - x };
                    x = to;
                    cut = i + 1; cutX = x;
                    continue;
                }
                bool space = letter.Char is ' ' && letter.Part is null;
                if (letter.Part is not null && wide > end - start) { letters[i] = letter with { Part = Smaller(letter.Part, end - start) }; wide = end - start; letters[i] = letters[i] with { Wide = wide }; }
                if (!space && x + wide > end + 0.05 && i > first)
                {
                    if (cut <= first) { cut = i; cutX = x; }
                    break;
                }
                // Between two ideograms the line can end; between two pictures too.
                if (i > first && (Together(letter.Char) || letter.Part is not null)) { cut = i; cutX = x; }
                places.Add(x);
                x += wide;
                if (space || letter.Char is '-' or '\u2013' or '\u2014' or '\u200B' && i > first && letters[i - 1].Char is not ' ' || Together(letter.Char) || letter.Part is not null) { cut = i + 1; cutX = x; }
            }
            int stop = i;
            if (!forced && i < letters.Count && cut > first) { stop = cut; x = cutX; }
            next = stop;
            bool last = forced || stop >= letters.Count;

            int seen = ending == '\0' ? stop : stop - 1;
            while (seen > first && letters[seen - 1] is { Char: ' ', Part: null }) seen--;
            double reached = seen > first ? places[seen - 1 - first] + letters[seen - 1].Wide : start;
            // What is left goes where the paragraph asks for.
            double left = end - reached, move = 0, more = 0;
            int stretchFrom = seen;
            if (source.Align is "center" && left > 0) move = left / 2;
            else if (source.Align is "right" or "end" && left > 0) move = left;
            else if (source.Align is "both" or "distribute" && left > 0 && !last)
            {
                int gaps = 0;
                stretchFrom = first;
                for (int k = seen - 1; k >= first; k--) if (letters[k].Char == '\t' && letters[k].Part is null) { stretchFrom = k + 1; break; }
                while (stretchFrom < seen && letters[stretchFrom].Char == ' ') stretchFrom++;
                for (int k = stretchFrom; k < seen; k++) if (letters[k].Char == ' ') gaps++;
                if (gaps > 0) more = left / gaps;
            }

            double above = 0, below = 0;
            void Tall(IPageFont font, double size, int raised, double real)
            {
                double up = font.Ascent * size, down = (font.Line - font.Ascent) * size;
                if (raised > 0) up += real * 0.33; else if (raised < 0) down += real * 0.14;
                above = Math.Max(above, up);
                below = Math.Max(below, down);
            }
            for (int k = first; k < stop; k++)
            {
                if (letters[k].Part is { } thing) { above = Math.Max(above, thing is WordFigure f ? f.Height : ((WordFrame)thing).Height); continue; }
                if (k > first && letters[k - 1].Look == letters[k].Look && ReferenceEquals(letters[k - 1].Font, letters[k].Font)) continue;
                var run = runs[letters[k].Look];
                Tall(letters[k].Font, SizeOf(run), run.Raised, run.Size);
            }
            bool pictures = false;
            for (int k = first; k < stop && !pictures; k++) pictures = letters[k].Part is not null;
            if (above + below <= 0 || pictures && stop - first > 1 && below <= 0) Tall(usualFace, source.Size, 0, source.Size);
            double height = above + below, baseline = above;
            if (source.LineExact > 0) { baseline = source.LineExact * 0.8; height = source.LineExact; }
            else if (source.LineExact < 0) { if (-source.LineExact > height) { baseline += -source.LineExact - height; height = -source.LineExact; } }
            else if (Math.Abs(source.LinePercent - 1) > 0.001 && !pictures)
            {
                double tall = height * source.LinePercent;
                // A line that is closer than its letters loses it above, as Word does.
                if (tall < height) baseline -= height - tall;
                height = tall;
            }

            var marks = new List<PageMark>();
            double extra = 0;
            var pen = new List<double>();
            for (int k = first; k < seen;)
            {
                var letter = letters[k];
                double at = places[k - first] + move + extra;
                if (letter.Part is { } thing)
                {
                    double tall = thing is WordFigure f ? f.Height : ((WordFrame)thing).Height;
                    Thing(thing, marks, at, top + baseline - tall);
                    k++;
                    continue;
                }
                if (letter.Char == '\t')
                {
                    if (runs[letter.Look] is { Underline: true } or { Strike: true } or { Marker: not null }) marks.Add(new PageText(at, top + baseline, " ", [0, letter.Wide], SizeOf(runs[letter.Look]), letter.Font, runs[letter.Look], above, below, letter.At < 0 ? -1 : piece, letter.At));
                    else if (letter.At >= 0) marks.Add(new PageText(at, top + baseline, "\t", [0, letter.Wide], SizeOf(runs[letter.Look]), letter.Font, runs[letter.Look], above, below, piece, letter.At));
                    k++;
                    continue;
                }
                int to = k;
                pen.Clear();
                var text = new StringBuilder();
                while (to < seen && letters[to] is { Part: null } one && one.Char != '\t' && one.Look == letter.Look && ReferenceEquals(one.Font, letter.Font) && (one.At < 0) == (letter.At < 0))
                {
                    pen.Add(places[to - first] + move + extra - at);
                    text.Append(one.Char);
                    if (one.Char == ' ' && to >= stretchFrom) extra += more;
                    to++;
                }
                pen.Add(places[to - 1 - first] + letters[to - 1].Wide + move + extra - at);
                var look = runs[letter.Look];
                double rest = top + baseline - (look.Raised > 0 ? look.Size * 0.33 : look.Raised < 0 ? -look.Size * 0.14 : 0);
                marks.Add(new PageText(at, rest, text.ToString(), pen.ToArray(), SizeOf(look), letter.Font, look, above, below, letter.At < 0 ? -1 : piece, letter.At));
                k = to;
            }
            foreach (var (a, b, kind, look) in leaders)
            {
                var run = runs[look] with { Underline = false };
                var face = Face(run);
                string dot = kind switch { "hyphen" => "-", "underscore" or "heavy" => "_", "middleDot" => "·", _ => "." };
                double wide = Math.Max(1, face.Advance(dot[0]) * run.Size), step = kind is "underscore" or "heavy" ? wide : wide * 1.02;
                int count = (int)Math.Clamp((b - a - 2) / step, 0, 600);
                if (count > 0) marks.Add(new PageText(b - 1 - count * step + move, top + baseline, new string(dot[0], count), Enumerable.Range(0, count + 1).Select(n => n * step).ToArray(), run.Size, face, run, above, below, -1, -1));
            }
            return new(top, Math.Max(1, height), marks, ending);
        }

        static object Smaller(object part, double width) => part is WordFigure f ? f with { Width = width, Height = f.Height * width / f.Width } : ((WordFrame)part) with { Width = width };

        /// <summary>Where a tab goes: what is after it may have to end there, or be around it.</summary>
        (double To, string Leader) Stop(WordParagraph source, double x, bool hangs, List<Letter> letters, int at, double end)
        {
            WordTab? tab = source.Tabs.FirstOrDefault(t => t.At > x + 0.5 && t.Align != "bar");
            // The text of a list, or of a paragraph whose first line is out, starts where its other lines do.
            if (hangs && source.Left > x + 0.5 && (tab is null || tab.At > source.Left)) return (source.Left, "none");
            if (tab is null)
            {
                double step = sheet.TabStep, to = (Math.Floor((x + 0.5) / step) + 1) * step;
                return to > end + 0.5 ? (x, "wrap") : (to, "none");
            }
            if (tab.Align == "left") return (tab.At, tab.Leader);
            double wide = 0, whole = -1;
            for (int i = at + 1; i < letters.Count && !(letters[i].Part is null && letters[i].Char is '\t' or '\n' or '\f' or '\v'); i++)
            {
                if (whole < 0 && letters[i].Char is '.' or ',') whole = wide;
                wide += letters[i].Wide;
            }
            double back = tab.Align switch { "center" => wide / 2, "decimal" => whole < 0 ? wide : whole, _ => wide };
            // Past the edge there is no room for it, so it ends at the edge.
            double from = Math.Min(tab.At - back, tab.Align == "center" ? tab.At : Math.Max(end, tab.At) - back);
            return (Math.Max(x, from), tab.Leader);
        }
    }
}
