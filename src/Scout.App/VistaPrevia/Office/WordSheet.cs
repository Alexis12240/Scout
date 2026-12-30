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
internal sealed record WordRun(string Text, double Size, bool Bold, bool Italic, bool Underline, bool Strike, Ink Color, Ink? Marker, string? Font, int Raised)
{
    /// <summary>What is added between letters.</summary>
    public double Spacing { get; init; }
    /// <summary>PAGE or NUMPAGES when the text is a number that depends on the page.</summary>
    public string? Field { get; init; }
}
/// <summary>A picture or a chart in the text. One that floats keeps to a side and lets the text go round it.</summary>
internal sealed record WordFigure(PicturePaint? Picture, SlideChart? Chart, double Width, double Height, string Side)
{
    /// <summary>Null when it is one more letter of its line.</summary>
    public WordPlace? Place { get; init; }
}
/// <summary>Where something that is not in the line goes: from what it is measured, to which side it goes, or how far it is.</summary>
/// <param name="Wrap">square, topAndBottom, or none when the text pays no attention to it.</param>
internal sealed record WordPlace(string FromX, string? AlignX, double X, string FromY, string? AlignY, double Y, string Wrap, bool Behind);
/// <summary>A box with its own text, or only a shape. What is in a group keeps its place inside it.</summary>
internal sealed record WordFrame(double Width, double Height, WordPlace? Place, IReadOnlyList<WordItem> Blocks, Ink? Fill, WordEdge? Line, string Shape, bool Flip, WordEdges4 Pad, string Anchor, bool Grows)
{
    public IReadOnlyList<(double X, double Y, object Part)> Inside { get; init; } = [];
}
internal readonly record struct WordEdges4(double Left, double Top, double Right, double Bottom);
/// <param name="Align">left, center, right, decimal or bar.</param>
internal sealed record WordTab(double At, string Align, string Leader);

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
    public IReadOnlyList<WordTab> Tabs { get; init; } = [];
    /// <summary>What goes after the mark: tab, space or nothing.</summary>
    public string Suffix { get; init; } = "tab";
    public bool KeepNext { get; init; }
    public bool KeepLines { get; init; }
    public bool Widows { get; init; } = true;
}
internal sealed record WordTableCell(IReadOnlyList<WordItem> Blocks, Ink? Fill, WordEdges Edges, double Left, double Top, double Right, double Bottom, int Columns, int Rows, string Anchor);
internal sealed record WordTable(IReadOnlyList<double> Columns, IReadOnlyList<IReadOnlyList<WordTableCell>> Rows, string Align, double Indent) : WordItem
{
    /// <summary>The least that each row measures, or 0 when it is as high as its text.</summary>
    public IReadOnlyList<double> Heights { get; init; } = [];
    /// <summary>The rows that measure what they say, whatever is in them.</summary>
    public IReadOnlyList<bool> Exact { get; init; } = [];
    public IReadOnlyList<bool> Whole { get; init; } = [];
    /// <summary>The first rows, which are drawn again in each page.</summary>
    public int Heads { get; init; }
    /// <summary>For a table that is placed on its own: from what its left side is measured, to which side it goes, or how far it is.</summary>
    public (string From, string? Align, double X)? Place { get; init; }
}
/// <summary>Where another page starts.</summary>
/// <param name="Seen">Only where Word ended the page the last time: nobody asked for it.</param>
internal sealed record WordPage(int Number, bool Seen = false) : WordItem;
/// <summary>The end of a section: what follows has the paper of the next one.</summary>
internal sealed record WordSectionEnd : WordItem;

/// <summary>A part of the document with its own paper, header and footer.</summary>
internal sealed record WordSection(double Width, double Height, WordEdges4 Margins, double HeaderAt, double FooterAt, bool Continuous, int Columns, double Gap, bool FirstApart,
    IReadOnlyList<WordItem> Header, IReadOnlyList<WordItem> Footer, IReadOnlyList<WordItem> FirstHeader, IReadOnlyList<WordItem> FirstFooter)
{
    /// <summary>Of each column, when they are not all the same.</summary>
    public IReadOnlyList<(double Width, double Gap)> Widths { get; init; } = [];
}

/// <summary>
/// A Word document as it looks: its paper, and each paragraph, table and picture with what it takes from its styles, its lists and its theme.
/// It knows nothing of the screen. What it does not understand is left out, never guessed.
/// </summary>
internal sealed class WordSheet
{
    public double Width { get; private init; }
    public (double Left, double Top, double Right, double Bottom) Margins { get; private init; }
    public IReadOnlyList<WordSection> Sections { get; private init; } = [];
    /// <summary>The distance between the tabs that nobody placed.</summary>
    public double TabStep { get; private init; } = 48;
    /// <summary>In the older documents it is the text of a table, and not its border, that is in line with the rest.</summary>
    public bool TablesOut { get; private init; }
    /// <summary>Whether the space after a paragraph and the one before the next add up. As a rule only the larger one counts.</summary>
    public bool AddsSpaces { get; private init; }
    public IReadOnlyList<WordItem> Header { get; private init; } = [];
    public IReadOnlyList<WordItem> Blocks { get; private init; } = [];
    public IReadOnlyList<WordItem> Footer { get; private init; } = [];
    /// <summary>The pages it had when it was last saved, or 0 when it does not say.</summary>
    public int Pages { get; private init; }
    public bool Truncated { get; private init; }

    /// <summary>Null when the file does not say how it looks; its text can still be read.</summary>
    public static WordSheet? Read(Stream file, int maxBlocks, CancellationToken token)
    {
        using var zip = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
        return new Reader(new OfficePackage(zip), maxBlocks, token).Sheet();
    }

    sealed class Reader(OfficePackage package, int maxBlocks, CancellationToken token)
    {
        // Word on the web gives it other names.
        readonly string Main = package.LinkOf("", "/officeDocument") ?? "word/document.xml";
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

            var settings = package.LinkOf(Main, "/settings") is { } settingsPath ? package.Part(settingsPath) : null;
            var ends = body.Elements().SelectMany(e => e.Name.LocalName == "sectPr" ? [e] : e.Descendants().Where(d => d.Name.LocalName == "sectPr" && d.Parent?.Name.LocalName == "pPr")).ToList();
            var section = ends.FirstOrDefault();
            var margins = Margins(section, out double width, out double tall);
            if (width < 100 || tall < 100) return null;
            room = Math.Max(60, width - margins.Left - margins.Right);

            var found = Blocks(body, Main, null, 0);
            int saved = package.LinkOf("", "/extended-properties") is { } about ? (int)(double.TryParse(package.Part(about)?.Child("Pages")?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out double count) ? count : 0) : 0;
            var sections = new List<WordSection>();
            foreach (var end in ends.DefaultIfEmpty(new XElement("sectPr")))
            {
                // A section without a header of its own goes on with the one before.
                var before = sections.LastOrDefault();
                var own = Margins(end, out double wide, out double high);
                room = Math.Max(60, wide - own.Left - own.Right);
                var columns = end.Child("cols");
                sections.Add(new(wide, high, own, Twips(end.Child("pgMar"), "header", 720), Twips(end.Child("pgMar"), "footer", 720), sections.Count > 0 && Value(end.Child("type")) == "continuous",
                    Math.Clamp((int)Num(columns, "num", 1), 1, 6), Math.Clamp(Twips(columns, "space", 720), 0, wide / 4), end.Child("titlePg") is { } apart && On(apart),
                    Aside(end, "header", "default") ?? before?.Header ?? [], Aside(end, "footer", "default") ?? before?.Footer ?? [], Aside(end, "header", "first") ?? before?.FirstHeader ?? [], Aside(end, "footer", "first") ?? before?.FirstFooter ?? [])
                {
                    Widths = columns is not null && Value(columns, "equalWidth") is "0" or "false" ? columns!.Elements().Where(e => e.Name.LocalName == "col").Select(e => (Twips(e, "w", 0), Twips(e, "space", 0))).ToList() : []
                });
            }
            List<WordItem>? Aside(XElement end, string kind, string type)
            {
                var wanted = end.Elements().FirstOrDefault(e => e.Name.LocalName == kind + "Reference" && (Value(e, "type") ?? "default") == type);
                if (wanted is null || package.Link(Main, OfficePackage.Relation(wanted, "id")) is not { } path || package.Part(path) is not { } part) return null;
                lastStyle = null;
                return Blocks(part, path, null, 0);
            }
            var one = sections[0];
            string? mode = settings?.Child("compat")?.Elements().Where(e => e.Name.LocalName == "compatSetting" && Value(e, "name") == "compatibilityMode").Select(e => Value(e)).FirstOrDefault();
            return new()
            {
                Width = width, Margins = (margins.Left, margins.Top, margins.Right, margins.Bottom), Blocks = found, Sections = sections, Header = one.FirstApart ? one.FirstHeader : one.Header, Footer = one.FirstApart ? one.FirstFooter : one.Footer,
                Pages = Math.Max(saved, pages), Truncated = truncated, TabStep = Math.Clamp(Twips(settings?.Child("defaultTabStop"), "val", 720), 6, 400), AddsSpaces = settings?.Child("compat")?.Child("doNotUseHTMLParagraphAutoSpacing") is { } adds && On(adds), TablesOut = settings is not null && !(int.TryParse(mode, out int year) && year >= 15)
            };
        }

        static WordEdges4 Margins(XElement? section, out double width, out double height)
        {
            double wide = Math.Clamp(Twips(section?.Child("pgSz"), "w", 12240), 0, 4000), high = Math.Clamp(Twips(section?.Child("pgSz"), "h", 15840), 0, 6000);
            (width, height) = (wide, high);
            var margin = section?.Child("pgMar");
            double Side(string name, double whole) => Math.Clamp(Math.Abs(Twips(margin, name, 1440)), 0, whole * 0.4);
            return new(Side("left", wide), Side("top", high), Side("right", wide), Side("bottom", high));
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
            field = null;
            pageBreak = seenBreak = seenLater = false;
            bool before1 = Is("pageBreakBefore") && found.Count > 0;
            Inline(p, path, letters, parts, depth);
            // An end of page with nothing after it is the end of the paragraph itself.
            bool asked = pageBreak || parts is [.., WordRun { Text: [.., '\f'] }], after1 = asked || seenLater, breaks = before1 || seenBreak;
            if (parts is [.., WordRun { Text: [.., '\f'] } final])
            {
                parts.RemoveAt(parts.Count - 1);
                if (final.Text.Length > 1) parts.Add(final with { Text = final.Text[..^1] });
            }
            var plain = Run("", null, letters);
            double size = parts.OfType<WordRun>().Select(r => r.Size).DefaultIfEmpty(Run("", own?.Child("rPr"), letters).Size).Max();

            double left = Side("left", "start"), right = Side("right", "end"), hanging = Space("ind", "hanging"), first = hanging > 0 ? -hanging : Space("ind", "firstLine");
            double Side(string a, string b) => Of("ind", a) is not null ? Space("ind", a) : Space("ind", b);
            WordRun? mark = null;
            if (listLevel is not null && listId is not null && (parts.Count > 0 || !asked))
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
            if (breaks && depth == 0) found.Add(new WordPage(++pages, !before1));
            // An empty paragraph that only carries the end of a page or of a section takes no room of its own.
            if (parts.Count > 0 || !asked && (own?.Child("sectPr") is null || depth > 0))
                found.Add(new WordParagraph(parts, formula ? "center" : Of("jc", "val") ?? "left", Math.Max(0, left), Math.Max(0, right), first, before, after, rule == "auto" ? Math.Clamp(line / 240, 0.5, 6) : 0, rule == "auto" ? 0 : (rule == "exact" ? 1 : -1) * line / 15,
                    mark, mark is null ? 0 : hanging > 0 ? hanging : 24, heading, Fill(layers.Select(l => l.Child("shd")).FirstOrDefault(s => s is not null)), edges, size)
                {
                    Tabs = Stops(layers), Suffix = Value(listLevel?.Child("suff")) ?? "tab", KeepNext = Is("keepNext"), KeepLines = Is("keepLines"), Widows = !layers.Any(l => l.Child("widowControl") is not null) || Is("widowControl")
                });
            if (after1 && depth == 0) found.Add(new WordPage(++pages, !asked));
            if (own?.Child("sectPr") is not null && depth == 0) found.Add(new WordSectionEnd());
        }

        /// <summary>From the paragraph to its styles; one that says clear takes away that of the style.</summary>
        static IReadOnlyList<WordTab> Stops(List<XElement> layers)
        {
            Dictionary<int, WordTab>? stops = null;
            foreach (var layer in Enumerable.Reverse(layers))
                foreach (var tab in layer.Child("tabs")?.Elements() ?? [])
                {
                    double at = Twips(tab, "pos", 0);
                    stops ??= [];
                    if (Value(tab) == "clear") stops.Remove((int)Math.Round(at));
                    else stops[(int)Math.Round(at)] = new(at, Value(tab) switch { "center" => "center", "right" or "end" => "right", "decimal" => "decimal", "bar" => "bar", _ => "left" }, Value(tab, "leader") ?? "none");
                }
            return stops is null ? [] : stops.Values.OrderBy(t => t.At).ToList();
        }

        // ---- Text

        // The field that is open: what it asks for, and whether its result has started.
        (string Asks, bool Result)? field;
        bool pageBreak, seenBreak, seenLater;

        static string? Numbers(string asks) => asks.TrimStart().Split(' ', 2)[0].ToUpperInvariant() switch { "PAGE" => "PAGE", "NUMPAGES" or "SECTIONPAGES" => "NUMPAGES", _ => null };

        void Inline(XElement holder, string path, List<XElement> letters, List<object> parts, int depth, string? number = null)
        {
            foreach (var item in holder.Elements())
                switch (item.Name.LocalName)
                {
                    case "r":
                    {
                        var format = item.Child("rPr");
                        if (format?.Child("vanish") is { } hidden && On(hidden)) break;
                        var text = new System.Text.StringBuilder();
                        void Flush() { if (text.Length > 0) parts.Add(Run(text.ToString(), format, letters) with { Field = number ?? (field is { Result: true } open ? Numbers(open.Asks) : null) }); text.Clear(); }
                        bool Blank() => text.Length == 0 && !parts.Any(p => p is WordRun or WordFigure { Place: null } or WordFrame { Place: null });
                        foreach (var piece in item.Elements())
                            switch (piece.Name.LocalName)
                            {
                                case "t": text.Append(piece.Value); break;
                                case "tab" or "ptab": text.Append('\t'); break;
                                case "cr": text.Append('\n'); break;
                                case "noBreakHyphen": text.Append('‑'); break;
                                case "sym": text.Append(Symbol((char)(int.TryParse(Value(piece, "char"), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int code) ? code : 0x2022), Value(piece, "font") ?? "", out _)); break;
                                case "br" when Value(piece, "type") == "page": if (depth == 0) text.Append('\f'); break;
                                case "br": text.Append(Value(piece, "type") == "column" && depth == 0 ? '\v' : '\n'); break;
                                // Word left here where the page ended the last time.
                                case "lastRenderedPageBreak": if (Blank()) seenBreak = true; else seenLater = true; break;
                                case "fldChar": Flush(); field = Value(piece, "fldCharType") switch { "begin" => ("", false), "separate" => (field?.Asks ?? "", true), _ => null }; break;
                                case "instrText": if (field is { Result: false } asking) field = (asking.Asks + piece.Value, false); break;
                                case "footnoteReference" or "endnoteReference": Flush(); if (Value(piece, "id") is { } note) parts.Add(Run(note, format, letters) with { Raised = 1 }); break;
                                case "drawing" or "pict" or "object" or "AlternateContent": Flush(); Figure(piece, path, parts, depth); break;
                            }
                        Flush();
                        break;
                    }
                    case "hyperlink" or "ins" or "moveTo" or "smartTag" or "customXml" or "dir" or "bdo": Inline(item, path, letters, parts, depth, number); break;
                    case "fldSimple": Inline(item, path, letters, parts, depth, Numbers(Value(item, "instr") ?? "")); break;
                    case "sdt": if (item.Child("sdtContent") is { } content) Inline(content, path, letters, parts, depth, number); break;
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
            return new(Is("caps") ? text.ToUpper(CultureInfo.CurrentCulture) : text, Math.Clamp(size, 1, 400), Is("b"), Is("i"), Get("u") is { } u && Value(u) is not ("none" or null), Is("strike") || Is("dstrike"), ink, marker, fonts, raised == "superscript" ? 1 : raised == "subscript" ? -1 : 0) { Spacing = Math.Clamp(Twips(Get("spacing"), "val", 0), -20, 100) };
        }

        void Figure(XElement piece, string path, List<object> parts, int depth)
        {
            if (piece.Name.LocalName == "AlternateContent") piece = piece.Child("Choice") ?? piece.Child("Fallback") ?? piece;
            var place = piece.Descendants().FirstOrDefault(e => e.Name.LocalName is "inline" or "anchor");
            if (place is null)
            {
                // The way of drawing that came before, still written by some programs.
                foreach (var old in piece.Elements().Where(e => e.Name.LocalName is "shape" or "rect" or "roundrect" or "oval" or "line" or "group").Take(40)) if (Older(old, path, depth, true) is { } drawn) parts.Add(drawn);
                return;
            }
            double width = Number(place.Child("extent"), "cx", 0) / 9525, height = Number(place.Child("extent"), "cy", 0) / 9525;
            string side = "";
            WordPlace? at = null;
            if (place.Name.LocalName == "anchor")
            {
                XElement? across = place.Child("positionH"), down = place.Child("positionV");
                double Offset(XElement? from) => double.TryParse(from?.Child("posOffset")?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double offset) ? offset / 9525 : 0;
                bool round = (place.Child("wrapSquare") ?? place.Child("wrapTight") ?? place.Child("wrapThrough")) is not null;
                at = new(Value(across, "relativeFrom") ?? "column", across?.Child("align")?.Value, Offset(across), Value(down, "relativeFrom") ?? "paragraph", down?.Child("align")?.Value, Offset(down),
                    round ? "square" : place.Child("wrapTopAndBottom") is not null ? "topAndBottom" : "none", Value(place, "behindDoc") is "1" or "true");
                if (round && width < room * 0.75) side = at.AlignX switch { "right" or "outside" => "right", "left" or "inside" => "left", "center" => "", _ => at.X + width / 2 > room / 2 ? "right" : "left" };
            }
            var data = place.Child("graphic")?.Child("graphicData");
            if (width < 1 && height < 1 || data is null) return;
            if (data.Child("chart") is { } chart)
            {
                if (package.Link(path, OfficePackage.Relation(chart, "id")) is { } chartPath && package.Part(chartPath) is { } drawn && SlideDeck.Reader.Chart(drawn, look) is { } known) parts.Add(Fitted(new(null, known, width, height, side) { Place = at }));
            }
            else if ((data.Child("wgp") ?? data.Child("wpc")) is { } group)
            {
                if (Group(group, path, width, height, depth) is { } together) parts.Add(together with { Place = at });
            }
            else if (data.Child("wsp") is { } shape) { if (Shape(shape, path, width, height, depth) is { } box) parts.Add(box with { Place = at }); }
            else if (data.Descendants().FirstOrDefault(e => e.Name.LocalName == "blipFill") is { } fill && Picture(fill, path) is { } picture) parts.Add(Fitted(new(picture, null, width, height, side) { Place = at }));
        }

        PicturePaint? Picture(XElement fill, string path)
        {
            if (fill.Child("blip") is not { } blip || package.Link(path, OfficePackage.Relation(blip, "embed")) is not { } image || !package.Has(image)) return null;
            var cut = fill.Child("srcRect");
            double Cut(string name) => Math.Clamp(Number(cut, name, 0) / 100000, 0, 0.99);
            return new(image, (Cut("l"), Cut("t"), Cut("r"), Cut("b")), 1);
        }

        /// <summary>The shapes and the pictures of a group, in the units of the page.</summary>
        WordFrame? Group(XElement group, string path, double width, double height, int depth)
        {
            var inside = new List<(double, double, object)>();
            var own = (group.Child("grpSpPr") ?? group.Child("bg"))?.Child("xfrm");
            Add(group, own, 0, 0, width, height, 0);
            return inside.Count == 0 ? null : new(width, height, null, [], null, null, "none", false, default, "t", false) { Inside = inside };

            void Add(XElement holder, XElement? frame, double x, double y, double wide, double tall, int level)
            {
                double fromX = Number(frame?.Child("chOff"), "x", 0) / 9525, fromY = Number(frame?.Child("chOff"), "y", 0) / 9525, unitsX = Number(frame?.Child("chExt"), "cx", 0) / 9525, unitsY = Number(frame?.Child("chExt"), "cy", 0) / 9525;
                double sx = unitsX > 0 ? wide / unitsX : 1, sy = unitsY > 0 ? tall / unitsY : 1;
                foreach (var each in holder.Elements())
                {
                    if (inside.Count >= 300 || level > 6) return;
                    var item = each.Name.LocalName == "AlternateContent" ? (each.Child("Choice") ?? each.Child("Fallback"))?.Elements().FirstOrDefault() ?? each : each;
                    var properties = item.Child("spPr") ?? item.Child("grpSpPr");
                    if (properties?.Child("xfrm") is not { } box) continue;
                    double left = x + (Number(box.Child("off"), "x", 0) / 9525 - fromX) * sx, top = y + (Number(box.Child("off"), "y", 0) / 9525 - fromY) * sy, w = Number(box.Child("ext"), "cx", 0) / 9525 * sx, h = Number(box.Child("ext"), "cy", 0) / 9525 * sy;
                    if (item.Name.LocalName == "grpSp") Add(item, box, left, top, w, h, level + 1);
                    else if (item.Child("blipFill") is { } fill) { if (Picture(fill, path) is { } picture && w >= 1 && h >= 1) inside.Add((left, top, new WordFigure(picture, null, w, h, ""))); }
                    else if (Shape(item, path, w, h, depth) is { } shape) inside.Add((left, top, shape));
                }
            }
        }

        WordFrame? Shape(XElement shape, string path, double width, double height, int depth)
        {
            var own = shape.Child("spPr");
            var style = shape.Child("style");
            Ink? Paint(XElement? holder, string reference)
            {
                if (holder?.Child("noFill") is not null) return null;
                var solid = holder?.Child("solidFill") ?? holder?.Child("gradFill")?.Child("gsLst")?.Child("gs");
                if (solid is not null) return look.Color(solid);
                return style?.Child(reference) is { } styled && Number(styled, "idx", 0) > 0 ? look.Color(styled) : null;
            }
            var fill = own?.Child("blipFill") is null ? Paint(own, "fillRef") : null;
            var line = own?.Child("ln");
            var edge = Paint(line, "lnRef") is { A: > 0 } ink ? new WordEdge(ink, Math.Clamp(Number(line, "w", 9525) / 9525, 0.6, 20)) : null;
            string kind = own?.Child("prstGeom")?.Attribute("prst")?.Value ?? (own?.Child("custGeom") is null ? "rect" : "none");
            var body = shape.Child("bodyPr");
            double Inset(string name, double usual) => Number(body, name, usual) / 9525;
            var blocks = shape.Child("txbx")?.Child("txbxContent") is { } text && depth < 6 ? Apart(text, path, depth) : [];
            if (blocks.Count == 0 && fill is null && edge is null) return null;
            return new(width, height, null, blocks, fill, edge, kind, own?.Child("xfrm") is { } box && (Value(box, "flipV") is "1" or "true") != (Value(box, "flipH") is "1" or "true"),
                new(Inset("lIns", 91440), Inset("tIns", 45720), Inset("rIns", 91440), Inset("bIns", 45720)), body?.Attribute("anchor")?.Value ?? "t", body?.Child("spAutoFit") is not null);
        }

        List<WordItem> Apart(XElement text, string path, int depth)
        {
            // What is in a box does not change the paragraph that holds it.
            var (openField, a, b, c, style) = (field, pageBreak, seenBreak, seenLater, lastStyle);
            lastStyle = null;
            var found = Blocks(text, path, null, depth + 1);
            (field, pageBreak, seenBreak, seenLater, lastStyle) = (openField, a, b, c, style);
            return found.Any(f => f is not WordParagraph { Parts.Count: 0 }) ? found : [];
        }

        object? Older(XElement shape, string path, int depth, bool outer, double sx = 1, double sy = 1)
        {
            var style = (Value(shape, "style") ?? "").Split(';').Select(s => s.Split(':', 2)).Where(s => s.Length == 2).GroupBy(s => s[0].Trim()).ToDictionary(g => g.Key, g => g.First()[1].Trim());
            double Length(string name, double unit)
            {
                if (!style.TryGetValue(name, out var text)) return 0;
                int digits = text.Length;
                while (digits > 0 && !char.IsAsciiDigit(text[digits - 1])) digits--;
                return double.TryParse(text[..digits], NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value) ? value * text[digits..] switch { "pt" => 96 / 72.0, "in" => 96, "cm" => 96 / 2.54, "mm" => 96 / 25.4, "px" => 1, _ => outer ? 1 : unit } : 0;
            }
            double width = Length("width", sx), height = Length("height", sy);
            if (width < 1 && height < 1 || style.GetValueOrDefault("visibility") == "hidden") return null;
            WordPlace? place = null;
            if (outer && style.GetValueOrDefault("position") == "absolute")
            {
                string? AlignOf(string name) => style.GetValueOrDefault(name) is { } align and not "absolute" ? align : null;
                var wrap = shape.Elements().FirstOrDefault(e => e.Name.LocalName == "wrap");
                place = new(style.GetValueOrDefault("mso-position-horizontal-relative") is { } h ? h == "text" ? "column" : h : "column", AlignOf("mso-position-horizontal"), Length("margin-left", 1), style.GetValueOrDefault("mso-position-vertical-relative") is { } v ? v == "text" ? "paragraph" : v : "paragraph", AlignOf("mso-position-vertical"), Length("margin-top", 1),
                    Value(wrap, "type") switch { "square" or "tight" or "through" => "square", "topAndBottom" => "topAndBottom", _ => "none" }, style.GetValueOrDefault("z-index")?.StartsWith('-') == true);
            }
            if (shape.Name.LocalName == "group")
            {
                double[] Pair(string name, double usual) => (Value(shape, name) ?? "").Split(',') is { Length: 2 } two && double.TryParse(two[0], CultureInfo.InvariantCulture, out double one) && double.TryParse(two[1], CultureInfo.InvariantCulture, out double other) ? [one, other] : [usual, usual];
                double[] from = Pair("coordorigin", 0), size = Pair("coordsize", 1000);
                double kx = width / Math.Max(1, size[0]), ky = height / Math.Max(1, size[1]);
                var inside = new List<(double, double, object)>();
                foreach (var child in shape.Elements().Where(e => e.Name.LocalName is "shape" or "rect" or "roundrect" or "oval").Take(100))
                {
                    var at = (Value(child, "style") ?? "").Split(';').Select(s => s.Split(':', 2)).Where(s => s.Length == 2).GroupBy(s => s[0].Trim()).ToDictionary(g => g.Key, g => g.First()[1].Trim());
                    double At(string name) => double.TryParse(at.GetValueOrDefault(name), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? value : 0;
                    if (Older(child, path, depth, false, kx, ky) is { } drawn) inside.Add(((At("left") - from[0]) * kx, (At("top") - from[1]) * ky, drawn));
                }
                return inside.Count == 0 ? null : new WordFrame(width, height, place, [], null, null, "none", false, default, "t", false) { Inside = inside };
            }
            if (shape.Child("imagedata") is { } image)
                return package.Link(path, OfficePackage.Relation(image, "id")) is { } part && package.Has(part) ? Fitted(new(new PicturePaint(part, (0, 0, 0, 0), 1), null, width, height, "") { Place = place }) : null;
            var box = shape.Child("textbox");
            var blocks = box?.Child("txbxContent") is { } text && depth < 6 ? Apart(text, path, depth) : [];
            Ink? Named(string name, string usual) => Value(shape, name) is { } said ? said.StartsWith('#') ? Rgb(said[1..].Split(' ')[0]) : said switch { "white" or "window" => Rgb("FFFFFF"), "black" => Rgb("000000"), _ => null } : Rgb(usual);
            // A shape that takes its outline from a type is not known: only its text is drawn.
            bool plain = shape.Name.LocalName != "shape" || Value(shape, "type")?.EndsWith("_t202", StringComparison.Ordinal) == true;
            var fill = !plain || Value(shape, "filled") is "f" or "false" ? null : Named("fillcolor", "FFFFFF");
            var edge = !plain || Value(shape, "stroked") is "f" or "false" || Named("strokecolor", "000000") is not { } ink ? null : new WordEdge(ink, 1);
            if (blocks.Count == 0 && fill is null && edge is null) return null;
            return new WordFrame(width, height, place, blocks, fill, edge, shape.Name.LocalName switch { "oval" => "ellipse", "roundrect" => "roundRect", _ => "rect" }, false, new(9.6, 4.8, 9.6, 4.8), "t", (Value(box, "style") ?? "").Contains("mso-fit-shape-to-text:t", StringComparison.Ordinal));
        }

        WordFigure Fitted(WordFigure figure)
        {
            // What has its own place may go over the margins; what is in the line may not.
            double scale = figure.Place is null || figure.Side.Length > 0 ? Math.Min(1, room / figure.Width) : 1;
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
            if (total > (depth == 0 ? room * 1.35 : room * 1.02) || total > room * 1.02 && Value(own?.Child("tblLayout"), "type") != "fixed" && Value(own?.Child("tblW"), "type") is not "dxa" || Value(own?.Child("tblW"), "type") == "pct" && Num(own?.Child("tblW"), "w", 0) >= 4900) columns = columns.Select(c => c * room / total).ToList();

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
                        int heads = rows.TakeWhile(r => r.Child("trPr")?.Child("tblHeader") is { } repeats && On(repeats)).Count();
            var place = own?.Child("tblpPr");
            return new(columns, drawn, properties.Select(p => Value(p.Child("jc"))).FirstOrDefault(j => j is not null) ?? "left", Math.Clamp(Twips(properties.Select(p => p.Child("tblInd")).FirstOrDefault(i => i is not null), "w", 0), -200, room * 0.8))
            {
                Heads = heads == rows.Count ? 0 : heads, Exact = rows.Select(r => Value(r.Child("trPr")?.Child("trHeight"), "hRule") == "exact").ToList(), Whole = rows.Select(r => r.Child("trPr")?.Child("cantSplit") is { } whole && On(whole)).ToList(),
                Place = place is null ? null : (Value(place, "horzAnchor") ?? "text", Value(place, "tblpXSpec"), Twips(place, "tblpX", 0)),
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
