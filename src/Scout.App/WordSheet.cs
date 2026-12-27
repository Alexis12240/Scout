using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Xml.Linq;
using static Scout.OfficeXml;

namespace Scout;

/// <param name="Font">Null when the document does not say it.</param>
internal sealed record WordRun(string Text, double Size, bool Bold, bool Italic, bool Underline, bool Strike, Ink Color, Ink? Marker, string? Font, int Raised);
/// <summary>A picture or a chart in the text. One that floats keeps to a side and lets the text go round it.</summary>
internal sealed record WordFigure(PicturePaint? Picture, SlideChart? Chart, double Width, double Height, string Side);

internal sealed record WordEdge(Ink Color, double Width);
/// <summary>Left, top, right and bottom.</summary>
internal sealed record WordEdges(WordEdge? Left, WordEdge? Top, WordEdge? Right, WordEdge? Bottom);

internal abstract record WordItem;
/// <param name="Parts">Each one is a <see cref="WordRun"/> or a <see cref="WordFigure"/>.</param>
/// <param name="Hanging">The room of the mark, at the left of the text.</param>
internal sealed record WordParagraph(IReadOnlyList<object> Parts, string Align, double Left, double Right, double First, double Before, double After, double LinePercent, double LineExact,
    WordRun? Mark, double Hanging, int Heading, Ink? Shade, WordEdges? Edges, double Size) : WordItem
{
    public string Text { get; } = string.Concat(Parts.OfType<WordRun>().Select(r => r.Text));
}
internal sealed record WordTableCell(IReadOnlyList<WordItem> Blocks, Ink? Fill, WordEdges Edges, double Left, double Top, double Right, double Bottom, int Columns, int Rows, string Anchor);
internal sealed record WordTable(IReadOnlyList<double> Columns, IReadOnlyList<IReadOnlyList<WordTableCell>> Rows, string Align, double Indent) : WordItem
{
    /// <summary>The least that each row measures, or 0 when it is as high as its text.</summary>
    public IReadOnlyList<double> Heights { get; init; } = [];
}
/// <summary>Where another page starts.</summary>
internal sealed record WordPage(int Number) : WordItem;

/// <summary>
/// A Word document as it looks: its paper, and each paragraph, table and picture with what it takes from its styles, its lists and its theme.
/// It knows nothing of the screen. What it does not understand is left out, never guessed.
/// </summary>
internal sealed class WordSheet
{
    public double Width { get; private init; }
    public (double Left, double Top, double Right, double Bottom) Margins { get; private init; }
    public IReadOnlyList<WordItem> Header { get; private init; } = [];
    public IReadOnlyList<WordItem> Blocks { get; private init; } = [];
    public IReadOnlyList<WordItem> Footer { get; private init; } = [];
    /// <summary>The pages it had when it was last saved, or 0 when it does not say.</summary>
    public int Pages { get; private init; }
    public bool Truncated { get; private init; }

    /// <summary>Some of its blocks, with the same paper.</summary>
    public WordSheet Part(int from, int count) => new()
    {
        Width = Width, Margins = Margins, Header = Header, Blocks = Blocks.Skip(from).Take(count).ToList(), Footer = Footer, Pages = Pages, Truncated = true
    };

    /// <summary>Null when the file does not say how it looks; its text can still be read.</summary>
    public static WordSheet? Read(Stream file, int maxBlocks, CancellationToken token)
    {
        using var zip = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
        return new Reader(new OfficePackage(zip), maxBlocks, token).Sheet();
    }

    sealed class Reader(OfficePackage package, int maxBlocks, CancellationToken token)
    {
        const string Main = "word/document.xml";
        readonly Dictionary<string, XElement> styles = new();
        readonly Dictionary<string, List<XElement>> chains = new();
        readonly Dictionary<string, (XElement Shape, string Id, Dictionary<int, XElement> Own)> lists = new();
        readonly Dictionary<string, int[]> counters = new();
        readonly HashSet<string> started = [];
        XElement? usualRun, usualParagraph;
        string? usualStyle, usualTable;
        OfficeLook look = new(null, "", null);
        double room;
        int blocks, pages = 1;
        bool truncated;

        public WordSheet? Sheet()
        {
            var body = package.Part(Main)?.Child("body");
            string? stylesPath = package.LinkOf(Main, "/styles");
            // Without its styles only the words are known.
            if (body is null || stylesPath is null || package.Part(stylesPath) is not { } sheet) return null;
            if (package.LinkOf(Main, "/theme") is { } theme) look = new(package.Part(theme), theme, null);
            usualRun = sheet.Child("docDefaults")?.Child("rPrDefault")?.Child("rPr");
            usualParagraph = sheet.Child("docDefaults")?.Child("pPrDefault")?.Child("pPr");
            foreach (var style in sheet.Elements().Where(e => e.Name.LocalName == "style"))
            {
                if (Value(style, "styleId") is not { } id) continue;
                styles[id] = style;
                if (Value(style, "default") is not ("1" or "true")) continue;
                if (Value(style, "type") == "paragraph") usualStyle = id;
                else if (Value(style, "type") == "table") usualTable = id;
            }
            if (package.LinkOf(Main, "/numbering") is { } numbering && package.Part(numbering) is { } numbers)
            {
                var shapes = numbers.Elements().Where(e => e.Name.LocalName == "abstractNum").GroupBy(e => Value(e, "abstractNumId") ?? "").ToDictionary(g => g.Key, g => g.First());
                foreach (var number in numbers.Elements().Where(e => e.Name.LocalName == "num"))
                    if (Value(number, "numId") is { } id && Value(number.Child("abstractNumId")) is { } shape && shapes.TryGetValue(shape, out var known))
                        lists[id] = (known, shape, number.Elements().Where(e => e.Name.LocalName == "lvlOverride").GroupBy(e => (int)Num(e, "ilvl", 0)).ToDictionary(g => g.Key, g => g.First()));
            }

            var section = body.Descendants().FirstOrDefault(e => e.Name.LocalName == "sectPr");
            double width = Twips(section?.Child("pgSz"), "w", 12240);
            var margin = section?.Child("pgMar");
            double Side(string name, double usual) => Math.Clamp(Math.Abs(Twips(margin, name, usual)), 0, width * 0.4);
            var margins = (Side("left", 1440), Side("top", 1440), Side("right", 1440), Side("bottom", 1440));
            if (width < 100) return null;
            room = Math.Max(60, width - margins.Item1 - margins.Item3);

            var found = Blocks(body, Main, null, 0);
            int saved = package.LinkOf("", "/extended-properties") is { } about ? (int)(double.TryParse(package.Part(about)?.Child("Pages")?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out double count) ? count : 0) : 0;
            List<WordItem> Edge(string kind)
            {
                bool first = section?.Child("titlePg") is { } own && On(own);
                var references = section?.Elements().Where(e => e.Name.LocalName == kind + "Reference").ToList() ?? [];
                var wanted = references.FirstOrDefault(e => Value(e, "type") == (first ? "first" : "default"));
                if (package.Link(Main, OfficePackage.Relation(wanted ?? new XElement("none"), "id")) is not { } path || package.Part(path) is not { } part) return [];
                var all = Blocks(part, path, null, 0);
                return all.Any(b => b is WordTable || b is WordParagraph { Parts.Count: > 0 }) ? all : [];
            }
            return new() { Width = width, Margins = margins, Blocks = found, Header = Edge("header"), Footer = Edge("footer"), Pages = Math.Max(saved, pages), Truncated = truncated };
        }

        // ---- Blocks

        List<WordItem> Blocks(XElement from, string path, List<XElement>? table, int depth)
        {
            var found = new List<WordItem>();
            Walk(from);
            return found;

            void Walk(XElement holder)
            {
                foreach (var item in holder.Elements())
                {
                    token.ThrowIfCancellationRequested();
                    if (blocks >= maxBlocks) { truncated = true; return; }
                    switch (item.Name.LocalName)
                    {
                        case "p": blocks++; Paragraph(item, path, table, found, depth); break;
                        case "tbl" when depth < 6: if (Table(item, path, depth) is { } drawn) found.Add(drawn); break;
                        case "sdt": if (item.Child("sdtContent") is { } content) Walk(content); break;
                        case "ins" or "moveTo" or "customXml" or "smartTag": Walk(item); break;
                        case "AlternateContent": if ((item.Child("Choice") ?? item.Child("Fallback")) is { } choice) Walk(choice); break;
                    }
                }
            }
        }

        List<XElement> Chain(string? id)
        {
            if (id is null) return [];
            if (chains.TryGetValue(id, out var known)) return known;
            var chain = new List<XElement>();
            for (string? at = id; at is not null && styles.TryGetValue(at, out var style) && !chain.Contains(style); at = Value(style.Child("basedOn"))) chain.Add(style);
            return chains[id] = chain;
        }

        string? lastStyle;

        void Paragraph(XElement p, string path, List<XElement>? table, List<WordItem> found, int depth)
        {
            var own = p.Child("pPr");
            string? styleId = Value(own?.Child("pStyle")) ?? usualStyle;
            var chain = Chain(styleId);
            var layers = new List<XElement>();
            if (own is not null) layers.Add(own);
            var styled = chain.Select(s => s.Child("pPr")).Where(s => s is not null).Select(s => s!).ToList();
            var number = own?.Child("numPr") ?? styled.Select(s => s.Child("numPr")).FirstOrDefault(n => n is not null);
            int level = Math.Clamp((int)Num(number?.Child("ilvl"), "val", 0), 0, 8);
            XElement? listLevel = null;
            string? listId = Value(number?.Child("numId"));
            if (own?.Child("numPr") is null && number is not null && listId is not null && lists.TryGetValue(listId, out var ofStyle))
                // A style of a list says its level where the list names the style.
                level = ofStyle.Shape.Elements().Where(e => e.Name.LocalName == "lvl" && Value(e.Child("pStyle")) == styleId).Select(e => (int)Num(e, "ilvl", level)).FirstOrDefault(level);
            if (listId is not null and not "0") listLevel = Level(listId, level);
            if (listLevel?.Child("pPr") is { } listed) layers.Add(listed);
            layers.AddRange(styled);
            if (table is not null) layers.AddRange(table.Select(t => t.Child("pPr")).Where(t => t is not null).Select(t => t!));
            if (usualParagraph is not null) layers.Add(usualParagraph);

            var letters = chain.Select(s => s.Child("rPr")).Where(s => s is not null).Select(s => s!).ToList();
            if (table is not null) letters.AddRange(table.Select(t => t.Child("rPr")).Where(t => t is not null).Select(t => t!));
            if (usualRun is not null) letters.Add(usualRun);

            string? Of(string name, string attribute) => layers.Select(l => Value(l.Child(name), attribute)).FirstOrDefault(v => v is not null);
            double Space(string name, string attribute) => double.TryParse(Of(name, attribute), NumberStyles.Float, CultureInfo.InvariantCulture, out double twips) ? twips / 15 : 0;
            bool Is(string name) => layers.Select(l => l.Child(name)).FirstOrDefault(e => e is not null) is { } e && On(e);

            var parts = new List<object>();
            var boxes = new List<XElement>();
            bool breaks = Is("pageBreakBefore") && found.Count > 0, breaksAfter = false;
            Inline(p, path, letters, parts, boxes, ref breaks, ref breaksAfter);
            var plain = Run("", null, letters);
            double size = parts.OfType<WordRun>().Select(r => r.Size).DefaultIfEmpty(Run("", own?.Child("rPr"), letters).Size).Max();

            double left = Side("left", "start"), right = Side("right", "end"), hanging = Space("ind", "hanging"), first = hanging > 0 ? -hanging : Space("ind", "firstLine");
            double Side(string a, string b) => Of("ind", a) is not null ? Space("ind", a) : Space("ind", b);
            WordRun? mark = null;
            if (listLevel is not null && listId is not null && (parts.Count > 0))
            {
                string text = Marked(listId, level, listLevel);
                if (text.Length > 0)
                {
                    var format = listLevel.Child("rPr");
                    mark = Run(text, format, own?.Child("rPr") is { } mine ? [mine, .. letters] : letters);
                    if (Value(format?.Child("rFonts"), "ascii") is { } symbols && text.Length == 1) mark = mark with { Text = Symbol(text[0], symbols, out bool plainFont), Font = plainFont ? plain.Font : mark.Font };
                }
            }

            string rule = Of("spacing", "lineRule") ?? "auto";
            double line = double.TryParse(Of("spacing", "line"), NumberStyles.Float, CultureInfo.InvariantCulture, out double given) ? given : 240;
            double before = Of("spacing", "beforeAutospacing") is "1" or "true" ? 18 : Space("spacing", "before"), after = Of("spacing", "afterAutospacing") is "1" or "true" ? 18 : Space("spacing", "after");
            bool together = Is("contextualSpacing");
            if (together && lastStyle == styleId && found.Count > 0) { before = 0; if (found[^1] is WordParagraph previous) found[^1] = previous with { After = 0 }; }
            lastStyle = styleId;

            int heading = layers.Select(l => l.Child("outlineLvl")).FirstOrDefault(o => o is not null) is { } outline ? (int)Num(outline, "val", 9) + 1 : 0;
            if (heading > 9) heading = 0;
            var border = layers.Select(l => l.Child("pBdr")).FirstOrDefault(b => b is not null);
            var edges = border is null ? null : new WordEdges(Edge(border.Child("left")), Edge(border.Child("top")), Edge(border.Child("right")), Edge(border.Child("bottom")));

            // A formula alone in its line goes in the middle.
            bool formula = p.Child("oMathPara") is not null && !p.Elements().Any(e => e.Name.LocalName == "r" && e.Child("t") is not null);
            if (breaks && depth == 0) found.Add(new WordPage(++pages));
            // An empty paragraph that only carries the end of a page or of a section takes no room of its own.
            if (parts.Count > 0 || !breaksAfter)
                found.Add(new WordParagraph(parts, formula ? "center" : Of("jc", "val") ?? "left", Math.Max(0, left), Math.Max(0, right), first, before, after, rule == "auto" ? Math.Clamp(line / 240, 0.5, 6) : 0, rule == "auto" ? 0 : (rule == "exact" ? 1 : -1) * line / 15,
                    mark, mark is null ? 0 : hanging > 0 ? hanging : 24, heading, Fill(layers.Select(l => l.Child("shd")).FirstOrDefault(s => s is not null)), edges, size));
            foreach (var box in boxes) found.AddRange(Blocks(box, path, null, depth + 1));
            if (breaksAfter && depth == 0) found.Add(new WordPage(++pages));
        }

        // ---- Text

        void Inline(XElement holder, string path, List<XElement> letters, List<object> parts, List<XElement> boxes, ref bool breaks, ref bool breaksAfter)
        {
            foreach (var item in holder.Elements())
                switch (item.Name.LocalName)
                {
                    case "r":
                    {
                        var format = item.Child("rPr");
                        if (format?.Child("vanish") is { } hidden && On(hidden)) break;
                        var text = new System.Text.StringBuilder();
                        void Flush() { if (text.Length > 0) parts.Add(Run(text.ToString(), format, letters)); text.Clear(); }
                        foreach (var piece in item.Elements())
                            switch (piece.Name.LocalName)
                            {
                                case "t": text.Append(piece.Value); break;
                                case "tab" or "ptab": text.Append('\t'); break;
                                case "cr": text.Append('\n'); break;
                                case "noBreakHyphen": text.Append('‑'); break;
                                case "sym": text.Append(Symbol((char)(int.TryParse(Value(piece, "char"), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int code) ? code : 0x2022), Value(piece, "font") ?? "", out _)); break;
                                case "br": if (Value(piece, "type") == "page") { if (parts.Count == 0 && text.Length == 0) breaks = true; else breaksAfter = true; } else if (Value(piece, "type") != "column") text.Append('\n'); break;
                                // Word left here where the page ended the last time.
                                case "lastRenderedPageBreak": if (parts.Count == 0 && text.Length == 0) breaks = true; else breaksAfter = true; break;
                                case "footnoteReference" or "endnoteReference": Flush(); if (Value(piece, "id") is { } note) parts.Add(Run(note, format, letters) with { Raised = 1 }); break;
                                case "drawing" or "pict" or "object" or "AlternateContent": Flush(); Figure(piece, path, parts, boxes); break;
                            }
                        Flush();
                        break;
                    }
                    case "hyperlink" or "ins" or "moveTo" or "smartTag" or "fldSimple" or "customXml" or "dir" or "bdo": Inline(item, path, letters, parts, boxes, ref breaks, ref breaksAfter); break;
                    case "sdt": if (item.Child("sdtContent") is { } content) Inline(content, path, letters, parts, boxes, ref breaks, ref breaksAfter); break;
                    case "oMath" or "oMathPara":
                    {
                        foreach (var piece in OfficeMath.Pieces(item)) parts.Add(Run(piece.Text, null, letters) with { Font = "Cambria Math", Italic = piece.Italic, Raised = piece.Raised });
                        break;
                    }
                }
        }

        WordRun Run(string text, XElement? format, IReadOnlyList<XElement> letters)
        {
            var all = new List<XElement>();
            if (format is not null) all.Add(format);
            if (Value(format?.Child("rStyle")) is { } style) all.AddRange(Chain(style).Select(s => s.Child("rPr")).Where(s => s is not null).Select(s => s!));
            all.AddRange(letters);
            XElement? Get(string name) => all.Select(l => l.Child(name)).FirstOrDefault(e => e is not null);
            bool Is(string name) => Get(name) is { } e && On(e);
            var fonts = all.Select(l => l.Child("rFonts")).Where(f => f is not null).Select(f => Value(f, "asciiTheme") is { } themed ? look.Font(themed.StartsWith("major", StringComparison.Ordinal) ? "+mj-lt" : "+mn-lt") : Value(f, "ascii") ?? Value(f, "hAnsi")).FirstOrDefault(f => !string.IsNullOrEmpty(f));
            double size = Num(Get("sz"), "val", 20) / 2 * 96 / 72;
            Ink ink = new(255, 0, 0, 0);
            if (Get("color") is { } color && Value(color) is { } hex && hex != "auto" && Rgb(hex) is { } own) ink = own;
            else if (Fill(Get("shd")) is { } behind && 0.299 * behind.R + 0.587 * behind.G + 0.114 * behind.B < 110) ink = new(255, 255, 255, 255);
            Ink? marker = Value(Get("highlight")) switch
            {
                "yellow" => Rgb("FFFF00"), "green" => Rgb("00FF00"), "cyan" => Rgb("00FFFF"), "magenta" => Rgb("FF00FF"), "blue" => Rgb("0000FF"), "red" => Rgb("FF0000"), "darkBlue" => Rgb("000080"), "darkCyan" => Rgb("008080"), "darkGreen" => Rgb("008000"),
                "darkMagenta" => Rgb("800080"), "darkRed" => Rgb("800000"), "darkYellow" => Rgb("808000"), "darkGray" => Rgb("808080"), "lightGray" => Rgb("C0C0C0"), "black" => Rgb("000000"), _ => Fill(Get("shd"))
            };
            string raised = Value(Get("vertAlign")) ?? "";
            return new(Is("caps") ? text.ToUpper(CultureInfo.CurrentCulture) : text, Math.Clamp(size, 1, 400), Is("b"), Is("i"), Get("u") is { } u && Value(u) is not ("none" or null), Is("strike") || Is("dstrike"), ink, marker, fonts, raised == "superscript" ? 1 : raised == "subscript" ? -1 : 0);
        }

        void Figure(XElement piece, string path, List<object> parts, List<XElement> boxes)
        {
            if (piece.Name.LocalName == "AlternateContent") piece = piece.Child("Choice") ?? piece.Child("Fallback") ?? piece;
            var place = piece.Descendants().FirstOrDefault(e => e.Name.LocalName is "inline" or "anchor");
            if (place is null)
            {
                // The way of drawing that came before, still written by some programs.
                var image = piece.Descendants().FirstOrDefault(e => e.Name.LocalName == "imagedata");
                if (image is not null && package.Link(path, OfficePackage.Relation(image, "id")) is { } old && package.Has(old))
                {
                    var style = (image.Parent?.Attribute("style")?.Value ?? "").Split(';').Select(s => s.Split(':', 2)).Where(s => s.Length == 2).GroupBy(s => s[0].Trim()).ToDictionary(g => g.Key, g => g.First()[1].Trim());
                    double Length(string name) => style.TryGetValue(name, out var text) && text.EndsWith("pt", StringComparison.Ordinal) && double.TryParse(text[..^2], NumberStyles.Float, CultureInfo.InvariantCulture, out double points) ? points * 96 / 72 : 0;
                    if (Length("width") > 1 && Length("height") > 1) parts.Add(Fitted(new(new PicturePaint(old, (0, 0, 0, 0), 1), null, Length("width"), Length("height"), "")));
                }
                boxes.AddRange(piece.Descendants().Where(e => e.Name.LocalName == "txbxContent"));
                return;
            }
            double width = Number(place.Child("extent"), "cx", 0) / 9525, height = Number(place.Child("extent"), "cy", 0) / 9525;
            string side = "";
            if (place.Name.LocalName == "anchor" && (place.Child("wrapSquare") ?? place.Child("wrapTight") ?? place.Child("wrapThrough")) is not null && width < room * 0.75)
            {
                var across = place.Child("positionH");
                double from = double.TryParse(across?.Child("posOffset")?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double offset) ? offset / 9525 : 0;
                side = across?.Child("align")?.Value switch { "right" or "outside" => "right", "left" or "inside" => "left", "center" => "", _ => from + width / 2 > room / 2 ? "right" : "left" };
            }
            if (width < 1 || height < 1) return;
            var data = place.Child("graphic")?.Child("graphicData");
            if (data?.Child("chart") is { } chart && package.Link(path, OfficePackage.Relation(chart, "id")) is { } chartPath && package.Part(chartPath) is { } drawn && SlideDeck.Reader.Chart(drawn, look) is { } known)
                parts.Add(Fitted(new(null, known, width, height, side)));
            else foreach (var fill in data?.Descendants().Where(e => e.Name.LocalName == "blipFill").Take(12) ?? [])
            {
                if (fill.Child("blip") is not { } blip || package.Link(path, OfficePackage.Relation(blip, "embed")) is not { } image || !package.Has(image)) continue;
                var cut = fill.Child("srcRect");
                double Cut(string name) => Math.Clamp(Number(cut, name, 0) / 100000, 0, 0.99);
                // In a group each picture has its own size; alone, that of its place.
                var own = fill.Parent?.Child("spPr")?.Child("xfrm")?.Child("ext");
                bool alone = data!.Child("pic") is not null;
                parts.Add(Fitted(new(new PicturePaint(image, (Cut("l"), Cut("t"), Cut("r"), Cut("b")), 1), null, alone ? width : Math.Min(width, Number(own, "cx", width * 9525) / 9525), alone ? height : Math.Min(height, Number(own, "cy", height * 9525) / 9525), side)));
            }
            boxes.AddRange(place.Descendants().Where(e => e.Name.LocalName == "txbxContent"));
        }

        WordFigure Fitted(WordFigure figure)
        {
            double scale = Math.Min(1, room / figure.Width);
            return figure with { Width = figure.Width * scale, Height = Math.Max(1, figure.Height * scale) };
        }

        // ---- Lists

        XElement? Level(string id, int level)
        {
            if (!lists.TryGetValue(id, out var list)) return null;
            if (list.Own.GetValueOrDefault(level)?.Child("lvl") is { } own) return own;
            return list.Shape.Elements().FirstOrDefault(e => e.Name.LocalName == "lvl" && (int)Num(e, "ilvl", 0) == level);
        }

        string Marked(string id, int level, XElement shape)
        {
            var list = lists[id];
            if (!counters.TryGetValue(list.Id, out var counts)) counters[list.Id] = counts = new int[9];
            if (started.Add(id) && list.Own.Count > 0)
                foreach (var (at, own) in list.Own) if (own.Child("startOverride") is not null && at is >= 0 and < 9) counts[at] = 0;
            int Start(int at) => (int)Num(list.Own.GetValueOrDefault(at)?.Child("startOverride") ?? Level(id, at)?.Child("start"), "val", 1);
            counts[level] = counts[level] == 0 ? Start(level) : counts[level] + 1;
            for (int i = level + 1; i < 9; i++) counts[i] = 0;
            string format = Value(shape.Child("numFmt")) ?? "decimal", text = Value(shape.Child("lvlText")) ?? "";
            if (format == "none") return "";
            if (format == "bullet") return text;
            for (int i = 0; i <= level; i++)
            {
                string kind = i == level ? format : shape.Child("isLgl") is not null ? "decimal" : Value(Level(id, i)?.Child("numFmt")) ?? "decimal";
                text = text.Replace("%" + (i + 1), OfficeMarks.Number(kind, counts[i] == 0 ? Start(i) : counts[i]), StringComparison.Ordinal);
            }
            return text;
        }

        static string Symbol(char mark, string font, out bool plain)
        {
            var (text, own) = OfficeMarks.Symbol(mark, font);
            plain = own is null;
            return text;
        }

        // ---- Tables

        WordTable? Table(XElement source, string path, int depth)
        {
            var own = source.Child("tblPr");
            var chain = Chain(Value(own?.Child("tblStyle")) ?? usualTable);
            var usual = own?.Child("tblLook");
            int flags = int.TryParse(Value(usual), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int bits) ? bits : 0x04A0;
            bool Look(string name, int bit) => Value(usual, name) is { } said ? said is "1" or "true" : (flags & bit) != 0;
            bool head = Look("firstRow", 0x20), foot = Look("lastRow", 0x40), side = Look("firstColumn", 0x80), end = Look("lastColumn", 0x100), rowsBanded = !Look("noHBand", 0x200), columnsBanded = !Look("noVBand", 0x400);

            var columns = (source.Child("tblGrid")?.Elements() ?? []).Where(e => e.Name.LocalName == "gridCol").Take(63).Select(c => Twips(c, "w", 0)).ToList();
            var rows = new List<XElement>();
            void Collect(XElement holder)
            {
                foreach (var e in holder.Elements())
                    if (e.Name.LocalName == "tr" && !(e.Child("trPr")?.Child("del") is not null)) rows.Add(e);
                    else if (e.Name.LocalName == "sdt" && e.Child("sdtContent") is { } content) Collect(content);
                    else if (e.Name.LocalName is "ins" or "customXml") Collect(e);
            }
            Collect(source);
            if (rows.Count > 400) { rows.RemoveRange(400, rows.Count - 400); truncated = true; }
            var cells = rows.Select(r => r.Elements().SelectMany(e => e.Name.LocalName == "sdt" ? e.Child("sdtContent")?.Elements() ?? [] : [e]).Where(e => e.Name.LocalName == "tc").ToList()).ToList();
            int Span(XElement cell) => Math.Clamp((int)Num(cell.Child("tcPr")?.Child("gridSpan"), "val", 1), 1, 63);
            int Skipped(int r) => Math.Clamp((int)Num(rows[r].Child("trPr")?.Child("gridBefore"), "val", 0), 0, 62);
            int widest = cells.Select((r, i) => Skipped(i) + r.Sum(Span)).DefaultIfEmpty(0).Max();
            if (widest == 0 || widest > 63) return null;
            while (columns.Count < widest) columns.Add(0);
            if (columns.Any(c => c <= 1)) { double given = columns.Where(c => c > 1).Sum(), share = Math.Max(24, (room - given) / columns.Count(c => c <= 1)); columns = columns.Select(c => c <= 1 ? share : c).ToList(); }
            double total = columns.Sum();
            // A table wider than the paper is drawn as wide as the paper.
            if (total > room * 1.02 || Value(own?.Child("tblW"), "type") == "pct" && Num(own?.Child("tblW"), "w", 0) >= 4900) columns = columns.Select(c => c * room / total).ToList();

            var properties = chain.Select(s => s.Child("tblPr")).Prepend(own).Where(p => p is not null).Select(p => p!).ToList();
            double Pad(XElement? cell, string name, string other, double most)
            {
                var given = (cell?.Child("tcMar")?.Child(name) ?? cell?.Child("tcMar")?.Child(other)) ?? properties.Select(p => p.Child("tblCellMar")?.Child(name) ?? p.Child("tblCellMar")?.Child(other)).FirstOrDefault(m => m is not null);
                return given is null ? most : Twips(given, "w", 0);
            }
            var starts = cells.Select((r, i) => { int at = Skipped(i); return r.Select(c => { int here = at; at += Span(c); return here; }).ToList(); }).ToList();
            var drawn = new List<IReadOnlyList<WordTableCell>>();
            for (int r = 0; r < rows.Count; r++)
            {
                var row = new List<WordTableCell>();
                if (Skipped(r) > 0) row.Add(new([], null, new(null, null, null, null), 0, 0, 0, 0, Skipped(r), 1, "top"));
                for (int c = 0; c < cells[r].Count; c++)
                {
                    var cell = cells[r][c].Child("tcPr");
                    var merged = cell?.Child("vMerge");
                    if (merged is not null && Value(merged) != "restart" && r > 0) continue;
                    int tall = 1, column = starts[r][c], span = Span(cells[r][c]);
                    if (merged is not null)
                        for (int below = r + 1; below < rows.Count; below++, tall++)
                        {
                            int same = starts[below].IndexOf(column);
                            if (same < 0 || cells[below][same].Child("tcPr")?.Child("vMerge") is not { } joined || Value(joined) == "restart") break;
                        }

                    // From the most particular to the most general, as they win.
                    var kinds = new List<string>();
                    if (head && r == 0) kinds.Add("firstRow");
                    if (foot && r == rows.Count - 1) kinds.Add("lastRow");
                    if (side && column == 0) kinds.Add("firstCol");
                    if (end && column + span == widest) kinds.Add("lastCol");
                    if (columnsBanded) kinds.Add((column - (side ? 1 : 0)) % 2 == 0 ? "band1Vert" : "band2Vert");
                    if (rowsBanded && !(head && r == 0)) kinds.Add((r - (head ? 1 : 0)) % 2 == 0 ? "band1Horz" : "band2Horz");
                    var special = kinds.SelectMany(k => chain.SelectMany(s => s.Elements().Where(e => e.Name.LocalName == "tblStylePr" && Value(e, "type") == k))).ToList();
                    var layers = special.Concat(chain).ToList();

                    WordEdge? Border(string name, string other, bool outside, string inside)
                    {
                        XElement? From(XElement? all, bool whole) => all is null ? null : whole || outside ? all.Child(name) ?? all.Child(other) : all.Child(inside);
                        var found = From(cell?.Child("tcBorders"), true) ?? From(own?.Child("tblBorders"), false);
                        foreach (var piece in special)
                            found ??= From(piece.Child("tcPr")?.Child("tcBorders"), true) ?? From(piece.Child("tblPr")?.Child("tblBorders"), false);
                        foreach (var style in chain) found ??= From(style.Child("tblPr")?.Child("tblBorders"), false) ?? From(style.Child("tcPr")?.Child("tcBorders"), false);
                        return Edge(found);
                    }
                    var edges = new WordEdges(Border("left", "start", column == 0, "insideV"), Border("top", "top", r == 0, "insideH"), Border("right", "end", column + span >= widest, "insideV"), Border("bottom", "bottom", r + tall >= rows.Count, "insideH"));
                    var fill = cell?.Child("shd") is { } painted ? Fill(painted) : layers.Select(l => Fill(l.Child("tcPr")?.Child("shd"))).FirstOrDefault(f => f is not null);
                    string? styleBefore = lastStyle;
                    lastStyle = null;
                    var inside = Blocks(cells[r][c], path, layers, depth + 1);
                    lastStyle = styleBefore;
                    row.Add(new(inside, fill, edges, Pad(cell, "left", "start", 7.2), Pad(cell, "top", "top", 0), Pad(cell, "right", "end", 7.2), Pad(cell, "bottom", "bottom", 0), Math.Min(span, widest - column), tall, Value(cell?.Child("vAlign")) ?? "top"));
                }
                drawn.Add(row);
            }
            return new(columns, drawn, properties.Select(p => Value(p.Child("jc"))).FirstOrDefault(j => j is not null) ?? "left", Math.Max(0, Twips(own?.Child("tblInd"), "w", 0)))
            {
                Heights = rows.Select(r => Math.Clamp(Twips(r.Child("trPr")?.Child("trHeight"), "val", 0), 0, 1200)).ToList()
            };
        }

        // ---- Colours and numbers

        WordEdge? Edge(XElement? border) => border is null || Value(border) is null or "nil" or "none" ? null : new(Rgb(Value(border, "color")) ?? new Ink(255, 0, 0, 0), Math.Clamp(Num(border, "sz", 4) / 8 * 96 / 72, 0.6, 8));

        static Ink? Fill(XElement? shade)
        {
            if (shade is null) return null;
            // A pattern of one colour is that colour, whatever is behind it.
            return Value(shade) == "solid" && Rgb(Value(shade, "color")) is { } solid ? solid : Rgb(Value(shade, "fill"));
        }

        static Ink? Rgb(string? text) => text is { Length: 6 } && int.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb) ? new Ink(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb) : null;
        static string? Value(XElement? e, string name = "val") => e?.Attributes().FirstOrDefault(a => a.Name.LocalName == name)?.Value;
        static bool On(XElement e) => Value(e) is not ("0" or "false" or "off");
        static double Num(XElement? e, string name, double usual) => double.TryParse(Value(e, name), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value) ? value : usual;
        static double Twips(XElement? e, string name, double usual) => Num(e, name, usual) / 15;
    }
}
