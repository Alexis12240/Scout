using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;
using Scout.Core;

namespace Scout;

/// <summary>Draws a <see cref="WordSheet"/> as text that can be chosen and copied.</summary>
internal static class WordPaper
{
    /// <summary>The texts that can be found, in the order in which they are drawn.</summary>
    public static IEnumerable<string> Texts(WordSheet sheet) => Texts(sheet.Header).Concat(Texts(sheet.Blocks)).Concat(Texts(sheet.Footer));

    public static IEnumerable<string> Texts(IEnumerable<WordItem> blocks) => blocks.SelectMany(block => block switch
    {
        WordParagraph paragraph => [paragraph.Text],
        WordTable table => table.Rows.SelectMany(row => row.SelectMany(cell => Texts(cell.Blocks))),
        _ => Enumerable.Empty<string>()
    });

    /// <param name="found">Receives each match with its paragraph, the number of its block and the title it is under.</param>
    /// <param name="written">Receives each paragraph with its text, in the order in which they are read.</param>
    public static FlowDocument Draw(WordSheet sheet, OfficePictures pictures, IReadOnlyList<string> terms, Action<Paragraph, MatchMark, int, string?> found, Action<Paragraph, string, string?>? written = null)
    {
        var document = new FlowDocument
        {
            FontFamily = SlideArt.Face(null), FontSize = 14.7, LineStackingStrategy = LineStackingStrategy.MaxHeight, IsOptimalParagraphEnabled = false, IsHyphenationEnabled = false,
            Foreground = Brushes.Black, TextAlignment = TextAlignment.Left, FlowDirection = FlowDirection.LeftToRight
        };
        double room = sheet.Width - sheet.Margins.Left - sheet.Margins.Right;
        var pen = new Pen(pictures, terms, found, written);
        // The header and the footer are paler, as Word shows them while the text is written.
        if (sheet.Header.Count > 0) document.Blocks.Add(Aside(sheet.Header, new Thickness(0, 0, 0, 22)));
        pen.Write(document.Blocks, sheet.Blocks, room, null, 1);
        if (sheet.Footer.Count > 0) document.Blocks.Add(Aside(sheet.Footer, new Thickness(0, 22, 0, 0)));
        if (document.Blocks.Count == 0) document.Blocks.Add(new Paragraph());
        return document;

        Section Aside(IReadOnlyList<WordItem> blocks, Thickness margin)
        {
            var section = new Section { Margin = margin };
            pen.Write(section.Blocks, blocks, room, null, 0.6);
            return section;
        }
    }

    sealed class Pen(OfficePictures pictures, IReadOnlyList<string> terms, Action<Paragraph, MatchMark, int, string?> found, Action<Paragraph, string, string?>? written)
    {
        int place;
        string? heading;

        /// <param name="behind">The colour of the cell, which decides that of the letters that have none.</param>
        /// <returns>The space that the last paragraph asks for after it.</returns>
        public double Write(BlockCollection into, IReadOnlyList<WordItem> blocks, double room, Ink? behind, double strength)
        {
            double after = 0;
            for (int i = 0; i < blocks.Count; i++)
            {
                place++;
                switch (blocks[i])
                {
                    case WordParagraph paragraph:
                    {
                        var drawn = Paragraph(paragraph, room, behind, strength);
                        // In Word the two spaces add up; here they would be one.
                        drawn.Margin = drawn.Margin with { Top = after + paragraph.Before };
                        after = paragraph.After;
                        into.Add(drawn);
                        break;
                    }
                    case WordTable table:
                        into.Add(Table(table, room, after, strength));
                        after = 0;
                        break;
                    case WordPage page:
                        into.Add(PageEdge(page.Number, after));
                        after = 0;
                        break;
                }
            }
            return after;
        }

        Paragraph Paragraph(WordParagraph source, double room, Ink? behind, double strength)
        {
            behind = source.Shade ?? behind;
            var paragraph = new Paragraph
            {
                FontSize = source.Size, Margin = new Thickness(Math.Min(source.Left, room * 0.8), 0, Math.Min(source.Right, room * 0.5), 0),
                TextAlignment = source.Align switch { "center" => TextAlignment.Center, "right" or "end" => TextAlignment.Right, "both" or "distribute" => TextAlignment.Justify, _ => TextAlignment.Left },
                TextIndent = source.First < 0 ? Math.Max(source.First, -source.Left) : source.First
            };
            if (source.Shade is { } shade) paragraph.Background = SlideArt.Solid(shade);
            if (source.Edges is { } edges && Edged(edges.Left, edges.Top, edges.Right, edges.Bottom) is var (widths, brush) && brush is not null)
            {
                paragraph.BorderThickness = widths;
                paragraph.BorderBrush = brush;
                paragraph.Padding = new Thickness(widths.Left > 0 ? 5 : 0, widths.Top > 0 ? 2 : 0, widths.Right > 0 ? 5 : 0, widths.Bottom > 0 ? 3 : 0);
            }

            var letters = source.Parts.OfType<WordRun>().FirstOrDefault(r => r.Size == source.Size) ?? source.Parts.OfType<WordRun>().FirstOrDefault();
            var face = SlideArt.Face(letters?.Font);
            paragraph.FontFamily = face;
            // A picture in the line makes it as high as it needs.
            if (!source.Parts.OfType<WordFigure>().Any())
            {
                if (source.LineExact != 0) paragraph.LineHeight = Math.Abs(source.LineExact);
                else if (Math.Abs(source.LinePercent - 1) > 0.01) paragraph.LineHeight = Math.Max(1, source.Size * face.LineSpacing * source.LinePercent);
                if (source.LineExact > 0 || source.LineExact == 0 && source.LinePercent < 0.99) paragraph.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
            }

            foreach (var figure in source.Parts.OfType<WordFigure>().Where(f => f.Side.Length > 0))
                paragraph.Inlines.Add(new Floater(new BlockUIContainer(Figure(figure)))
                {
                    Width = figure.Width, Padding = new Thickness(0), HorizontalAlignment = figure.Side == "right" ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                    Margin = figure.Side == "right" ? new Thickness(12, 4, 0, 6) : new Thickness(0, 4, 12, 6)
                });
            if (source.Mark is { } mark)
            {
                var own = SlideArt.Face(mark.Font);
                double wide = source.First < 0 ? -paragraph.TextIndent : 0;
                var label = new TextBlock { Text = mark.Text + (wide == 0 ? "  " : ""), FontFamily = own, FontSize = mark.Size, FontWeight = mark.Bold ? FontWeights.Bold : FontWeights.Normal, FontStyle = mark.Italic ? FontStyles.Italic : FontStyles.Normal, Foreground = SlideArt.Solid(Seen(mark.Color, behind, strength)), MinWidth = wide };
                // It rests on the line of the text, not on its lower edge.
                TextBlock.SetBaselineOffset(label, mark.Size * own.Baseline);
                paragraph.Inlines.Add(new InlineUIContainer(label));
            }

            var marks = new List<MatchMark>();
            OfficeText.Append(paragraph.Inlines, source.Parts.Where(p => p is WordRun || p is WordFigure { Side.Length: 0 }).Select(part => part is WordRun run
                ? (run.Text, (Func<string, Inline>)(text => Piece(run, text, behind, strength))) : ("", _ => new InlineUIContainer(Figure((WordFigure)part)))), terms, marks);
            if (paragraph.Inlines.Count == 0) paragraph.Inlines.Add(new Run(""));
            if (source.Heading > 0 && source.Text.Trim() is { Length: > 0 } title) heading = title;
            foreach (var match in marks) found(paragraph, match, place, heading);
            written?.Invoke(paragraph, source.Text, heading);
            return paragraph;
        }

        FrameworkElement Figure(WordFigure figure)
        {
            if (figure.Chart is { } chart)
            {
                var canvas = new Canvas { Width = figure.Width, Height = figure.Height, ClipToBounds = true };
                SlideArt.Chart(canvas, figure.Width, figure.Height, chart);
                return canvas;
            }
            return new Rectangle { Width = figure.Width, Height = figure.Height, Fill = SlideArt.Brush(figure.Picture, pictures) };
        }

        Table Table(WordTable source, double room, double before, double strength)
        {
            double total = source.Columns.Sum(), free = Math.Max(0, room - total);
            var table = new Table { CellSpacing = 0, Margin = new Thickness(source.Align switch { "center" => free / 2, "right" or "end" => free, _ => Math.Min(source.Indent, free) }, before, 0, 0) };
            foreach (double width in source.Columns) table.Columns.Add(new TableColumn { Width = new GridLength(Math.Max(1, width)) });
            var group = new TableRowGroup();
            // Two cells share the line between them; only one of them draws it.
            var closed = new bool[source.Columns.Count];
            var covered = new int[source.Columns.Count];
            var placed = new List<(TableCell Drawn, WordTableCell Cell, int Row, double Width)>();
            int line = -1;
            foreach (var cells in source.Rows)
            {
                line++;
                var row = new TableRow();
                int column = 0;
                bool side = false;
                foreach (var cell in cells)
                {
                    while (column < covered.Length && covered[column] > 0) { column++; side = true; }
                    if (column >= covered.Length) break;
                    var drawn = new TableCell { ColumnSpan = Math.Min(cell.Columns, covered.Length - column), RowSpan = cell.Rows };
                    double width = source.Columns.Skip(column).Take(drawn.ColumnSpan).Sum() - cell.Left - cell.Right;
                    double after = Write(drawn.Blocks, cell.Blocks, Math.Max(10, width), cell.Fill, strength);
                    if (drawn.Blocks.Count == 0) drawn.Blocks.Add(new Paragraph { Margin = new Thickness(0) });
                    drawn.Padding = new Thickness(cell.Left, cell.Top + 1, cell.Right, cell.Bottom + after + 1);
                    if (cell.Fill is { } fill) drawn.Background = SlideArt.Solid(fill);
                    var (widths, brush) = Edged(side ? null : cell.Edges.Left, closed[column] ? null : cell.Edges.Top, cell.Edges.Right, cell.Edges.Bottom);
                    drawn.BorderThickness = widths;
                    drawn.BorderBrush = brush;
                    side = cell.Edges.Right is not null;
                    for (int c = column; c < column + drawn.ColumnSpan; c++) { closed[c] = cell.Edges.Bottom is not null; covered[c] = cell.Rows; }
                    row.Cells.Add(drawn);
                    placed.Add((drawn, cell, line, width));
                    column += drawn.ColumnSpan;
                }
                for (int c = 0; c < covered.Length; c++) if (covered[c] > 0) covered[c]--;
                group.Rows.Add(row);
            }
            table.RowGroups.Add(group);
            Settle(source, placed);
            return table;
        }

        /// <summary>
        /// Gives each row the height that the document asks for and puts the text of a cell in the middle or at the bottom.
        /// A flowing document knows neither, so the room that is left is given to the margins of the cell.
        /// </summary>
        static void Settle(WordTable source, List<(TableCell Drawn, WordTableCell Cell, int Row, double Width)> placed)
        {
            if (placed.Count > 600 || !source.Heights.Any(h => h > 0) && !placed.Any(p => p.Cell.Anchor is "center" or "bottom")) return;
            var tall = placed.Select(p => Tall(p.Cell.Blocks, Math.Max(10, p.Width)) + p.Cell.Top + p.Cell.Bottom + 2 + p.Drawn.BorderThickness.Top + p.Drawn.BorderThickness.Bottom).ToList();
            var rows = source.Rows.Select((_, r) => Math.Max(source.Heights.ElementAtOrDefault(r), placed.Select((p, i) => p.Row == r && p.Cell.Rows == 1 ? tall[i] : 0).DefaultIfEmpty(0).Max())).ToList();
            for (int i = 0; i < placed.Count; i++)
            {
                var (drawn, cell, row, _) = placed[i];
                double free = rows.Skip(row).Take(cell.Rows).Sum() - tall[i];
                // One that cannot be measured leaves its row as it is.
                if (double.IsNaN(free) || free < 0.5) continue;
                double above = cell.Anchor switch { "center" => free / 2, "bottom" => free, _ => 0 };
                drawn.Padding = drawn.Padding with { Top = drawn.Padding.Top + above, Bottom = drawn.Padding.Bottom + free - above };
            }
        }

        static double Tall(IReadOnlyList<WordItem> blocks, double room) => blocks.Sum(block => block is WordParagraph p ? p.Before + p.After + Tall(p, room) : double.NaN);

        static double Tall(WordParagraph source, double room)
        {
            var figures = source.Parts.OfType<WordFigure>().ToList();
            if (figures.Any(f => f.Side.Length > 0)) return double.NaN;
            double figure = figures.Select(f => f.Height).DefaultIfEmpty(0).Max();
            if (figure > 0 && source.Text.Trim().Length == 0) return figure;
            var letters = source.Parts.OfType<WordRun>().FirstOrDefault();
            var face = SlideArt.Face(letters?.Font);
            var text = new FormattedText(source.Text.Length == 0 ? " " : source.Text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface(face, FontStyles.Normal, letters?.Bold == true ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal), Math.Max(1, source.Size), Brushes.Black, 1)
                { MaxTextWidth = Math.Max(10, room - source.Left - source.Right - (source.Mark is null || source.First < 0 ? 0 : source.Hanging)) };
            double line = source.LineExact != 0 ? Math.Abs(source.LineExact) : source.Size * face.LineSpacing * source.LinePercent;
            int lines = Math.Max(1, (int)Math.Round(text.Height / (source.Size * face.LineSpacing)));
            return figure + lines * (source.LineExact < 0 ? Math.Max(line, source.Size * face.LineSpacing) : line);
        }

        static (Thickness, Brush?) Edged(WordEdge? left, WordEdge? top, WordEdge? right, WordEdge? bottom) =>
            (new Thickness(left?.Width ?? 0, top?.Width ?? 0, right?.Width ?? 0, bottom?.Width ?? 0), (bottom ?? top ?? left ?? right) is { } any ? SlideArt.Solid(any.Color) : null);

        static BlockUIContainer PageEdge(int number, double before)
        {
            var line = new DockPanel { Margin = new Thickness(0, 14, 0, 14), IsHitTestVisible = false };
            var label = new TextBlock { Text = UiText.Get(UiStrings.PreviewPageStarts, number), FontFamily = SlideArt.Face(null), FontSize = 11, Foreground = SlideArt.Solid(new Ink(255, 0x6B, 0x70, 0x7B)), Margin = new Thickness(10, 0, 0, 0) };
            DockPanel.SetDock(label, Dock.Right);
            line.Children.Add(label);
            line.Children.Add(new Line { X2 = 1, Stretch = Stretch.Fill, Stroke = SlideArt.Solid(new Ink(255, 0xC4, 0xC8, 0xD0)), StrokeThickness = 1, StrokeDashArray = [4, 4], VerticalAlignment = VerticalAlignment.Center });
            return new(line) { Margin = new Thickness(0, before, 0, 0) };
        }

        static Run Piece(WordRun source, string text, Ink? behind, double strength)
        {
            var run = new Run(text) { FontFamily = SlideArt.Face(source.Font), FontSize = source.Raised != 0 ? source.Size * 0.66 : source.Size, Foreground = SlideArt.Solid(Seen(source.Color, source.Marker ?? behind, strength)) };
            if (source.Bold) run.FontWeight = FontWeights.Bold;
            if (source.Italic) run.FontStyle = FontStyles.Italic;
            if (source.Raised != 0) run.BaselineAlignment = source.Raised > 0 ? BaselineAlignment.Superscript : BaselineAlignment.Subscript;
            if (source.Marker is { } marker) run.Background = SlideArt.Solid(marker);
            if (OfficeText.Lines(source.Underline, source.Strike) is { } lines) run.TextDecorations = lines;
            return run;
        }

        // Black letters on a dark cell are white, as Word does when nobody chose their colour.
        static Ink Seen(Ink ink, Ink? behind, double strength)
        {
            if (ink is { R: 0, G: 0, B: 0 } && behind is { } dark && 0.299 * dark.R + 0.587 * dark.G + 0.114 * dark.B < 110) ink = new(255, 255, 255, 255);
            return ink with { A = (byte)(ink.A * strength) };
        }
    }
}

internal static class OfficeText
{
    /// <summary>Writes the pieces of a paragraph with its matches in amber, also when a word is in more than one piece.</summary>
    /// <param name="pieces">Each text and how a part of it is made. An empty one is made once: it is not text.</param>
    public static void Append(InlineCollection into, IEnumerable<(string Text, Func<string, Inline> Make)> pieces, IReadOnlyList<string> terms, List<MatchMark> marks)
    {
        var all = pieces.ToList();
        var spans = PreviewView.FindTermSpans(string.Concat(all.Select(p => p.Text)), terms);
        var amber = PreviewView.CreateHighlightBrushes().Inactive;
        int start = 0, next = 0;
        MatchMark? open = null;
        foreach (var (text, make) in all)
        {
            if (text.Length == 0) { into.Add(make("")); continue; }
            int end = start + text.Length, at = start;
            while (at < end)
            {
                while (next < spans.Count && spans[next].Start + spans[next].Length <= at) { next++; open = null; }
                bool inside = next < spans.Count && spans[next].Start <= at;
                int until = Math.Min(end, next >= spans.Count ? end : inside ? spans[next].Start + spans[next].Length : spans[next].Start);
                var piece = make(text[(at - start)..(until - start)]);
                if (inside && piece is Run run)
                {
                    if (open is null) marks.Add(open = new MatchMark(run)); else open.Add(run, SyntaxKind.Plain);
                    run.Background = amber;
                    if (ThemePalette.HighContrast) run.Foreground = SystemColors.HighlightTextBrush;
                }
                into.Add(piece);
                at = until;
            }
            start = end;
        }
    }

    public static TextDecorationCollection? Lines(bool under, bool through)
    {
        if (!under && !through) return null;
        var lines = new TextDecorationCollection();
        if (under) lines.Add(TextDecorations.Underline);
        if (through) lines.Add(TextDecorations.Strikethrough);
        return lines;
    }
}
