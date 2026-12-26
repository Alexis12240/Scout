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

internal sealed record CellEdge(Ink Color, double Width, bool Dashed);
/// <param name="Across">left, center, right, fill, justify or empty: numbers to the right and text to the left.</param>
internal sealed record CellLook(string? Font, double Size, bool Bold, bool Italic, bool Underline, bool Strike, Ink Color, Ink? Fill, string Across, string Down, bool Wrap, int Indent, double Angle, CellEdge? Left, CellEdge? Top, CellEdge? Right, CellEdge? Bottom);
/// <param name="Raw">The number as it is kept, which can also be looked for. Null when the cell is text.</param>
/// <param name="Bar">How much of the cell its data bar fills, or a negative number.</param>
internal sealed record SheetCell(string Text, string? Raw, CellLook Look, double Bar = -1, Ink BarColor = default)
{
    public SheetIcon? Icon { get; init; }
    public SheetSpark? Spark { get; init; }
}
/// <param name="Set">The name that Excel gives to the group of icons.</param>
/// <param name="Alone">The icon takes the place of the number.</param>
internal sealed record SheetIcon(string Set, int Level, int Levels, bool Alone);
/// <summary>A tiny chart inside a cell.</summary>
/// <param name="Kind">line, column or stacked, which only tells what is above and below zero.</param>
/// <param name="Points">The points that have a colour of their own.</param>
internal sealed record SheetSpark(string Kind, IReadOnlyList<double?> Values, Ink Color, double Weight, IReadOnlyDictionary<int, Ink> Points);
internal sealed record SheetFigure(double Left, double Top, double Width, double Height, PicturePaint? Picture, SlideChart? Chart);

/// <summary>A sheet as it looks. Rows and columns are counted from 0 and carry their size; one that is hidden has none.</summary>
internal sealed class SheetLook
{
    public string Name { get; init; } = "";
    public Dictionary<(int Row, int Column), SheetCell> Cells { get; init; } = [];
    public double[] Columns { get; init; } = [];
    public double[] Rows { get; init; } = [];
    /// <summary>First and last cell of each group of joined cells.</summary>
    public IReadOnlyList<(int Top, int Left, int Bottom, int Right)> Joined { get; init; } = [];
    public IReadOnlyList<SheetFigure> Figures { get; init; } = [];
    public bool Lines { get; init; } = true;
    public int FixedRows { get; init; }
    public int FixedColumns { get; init; }
    public Ink? Tab { get; init; }
    public bool Truncated { get; init; }
}

/// <summary>
/// An Excel book as it looks: the number formats, sizes, colours, borders, joined cells, tables, pictures and charts of each sheet.
/// It knows nothing of the screen. What it does not understand is left out, never guessed.
/// </summary>
internal sealed class WorkbookLook
{
    const int MostRows = 4000, MostColumns = 256;
    public IReadOnlyList<SheetLook> Sheets { get; private init; } = [];
    public int Active { get; private init; }

    /// <summary>Null when the file does not say how it looks; its text can still be read.</summary>
    public static WorkbookLook? Read(Stream file, CultureInfo culture, CancellationToken token)
    {
        using var zip = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
        return new Reader(new OfficePackage(zip), culture, token).Book();
    }

    sealed class Reader(OfficePackage package, CultureInfo culture, CancellationToken token)
    {
        const string Main = "xl/workbook.xml";
        OfficeLook look = new(null, "", null);
        List<XElement> fonts = [], fills = [], borders = [], formats = [], changes = [];
        readonly Dictionary<int, string> written = [];
        readonly Dictionary<int, (CellLook Look, string Format)> known = [];
        List<string> shared = [];
        bool from1904;
        CellLook plain = new(null, 14.67, false, false, false, false, new(255, 0, 0, 0), null, "", "bottom", false, 0, 0, null, null, null, null);

        public WorkbookLook? Book()
        {
            var book = package.Part(Main);
            if (book is null || package.LinkOf(Main, "/styles") is not { } stylesPath || package.Part(stylesPath) is not { } styles) return null;
            if (package.LinkOf(Main, "/theme") is { } theme) look = new(package.Part(theme), theme, null);
            fonts = All(styles.Child("fonts"));
            fills = All(styles.Child("fills"));
            borders = All(styles.Child("borders"));
            formats = All(styles.Child("cellXfs"));
            changes = All(styles.Child("dxfs"));
            foreach (var format in All(styles.Child("numFmts"))) written[(int)Number(format, "numFmtId", -1)] = format.Attribute("formatCode")?.Value ?? "General";
            from1904 = Yes(book.Child("workbookPr"), "date1904");
            if (package.LinkOf(Main, "/sharedStrings") is { } strings)
            {
                // Without its texts the sheet would be read wrong.
                if (package.Part(strings) is not { } table) return null;
                shared = table.Elements().Where(e => e.Name.LocalName == "si").Select(Text).ToList();
            }
            if (formats.Count > 0) plain = LookOf(0).Look;

            var sheets = new List<SheetLook>();
            var figures = new Dictionary<string, Dictionary<(int, int), double>>(StringComparer.OrdinalIgnoreCase);
            var sparks = new List<(SheetLook Sheet, string Name, XElement Part)>();
            int active = 0, wanted = (int)Number(book.Child("bookViews")?.Child("workbookView"), "activeTab", 0), index = -1;
            foreach (var sheet in All(book.Child("sheets")).Take(64))
            {
                token.ThrowIfCancellationRequested();
                index++;
                if (sheet.Attribute("state")?.Value is "hidden" or "veryHidden") continue;
                if (package.Link(Main, OfficePackage.Relation(sheet, "id")) is not { } path || package.Part(path) is not { } part) return null;
                if (part.Name.LocalName != "worksheet") continue;
                if (index == wanted) active = sheets.Count;
                string name = sheet.Attribute("name")?.Value ?? "";
                var read = Sheet(name, path, part, out var numbers);
                sheets.Add(read);
                figures[name] = numbers;
                sparks.AddRange(Sparks(part).Select(group => (read, name, group)));
                package.Forget(path);
            }
            // A tiny chart may take its numbers from a sheet that comes later.
            foreach (var (sheet, name, group) in sparks) Spark(sheet, name, group, figures);
            return sheets.Count == 0 ? null : new() { Sheets = sheets, Active = active };
        }

        SheetLook Sheet(string name, string path, XElement part, out Dictionary<(int, int), double> numbers)
        {
            var cells = new Dictionary<(int, int), SheetCell>();
            numbers = new Dictionary<(int, int), double>();
            var heights = new Dictionary<int, double>();
            var usual = part.Child("sheetFormatPr");
            double usualHeight = Number(usual, "defaultRowHeight", 15) * 96 / 72;
            bool truncated = false;
            int lastRow = -1, lastColumn = -1, nextRow = 0;
            foreach (var row in All(part.Child("sheetData")))
            {
                token.ThrowIfCancellationRequested();
                int r = (int)Number(row, "r", nextRow + 1) - 1, nextColumn = 0;
                nextRow = r + 1;
                if (r < 0) continue;
                if (r >= MostRows) { truncated = true; break; }
                bool given = row.Attribute("ht") is not null;
                if (Yes(row, "hidden")) heights[r] = 0;
                else if (given) heights[r] = Number(row, "ht", 15) * 96 / 72;
                double tallest = 0;
                foreach (var cell in row.Elements().Where(e => e.Name.LocalName == "c"))
                {
                    int c = Place(cell.Attribute("r")?.Value) is { } at ? at.Column : nextColumn;
                    nextColumn = c + 1;
                    if (c >= MostColumns) { truncated = true; continue; }
                    var (style, format) = LookOf((int)Number(cell, "s", 0));
                    var read = Cell(cell, style, format, out double? number);
                    if (read.Text.Length == 0 && style == plain) continue;
                    cells[(r, c)] = read;
                    if (number is { } n) numbers[(r, c)] = n;
                    if (read.Text.Length > 0) { lastRow = Math.Max(lastRow, r); lastColumn = Math.Max(lastColumn, c); tallest = Math.Max(tallest, style.Size * 1.36); }
                    else if (style.Fill is not null || style.Bottom is not null || style.Top is not null) { lastRow = Math.Max(lastRow, r); lastColumn = Math.Max(lastColumn, c); }
                }
                if (!heights.ContainsKey(r) && tallest > usualHeight) heights[r] = tallest;
            }

            var joined = All(part.Child("mergeCells")).Select(m => Area(m.Attribute("ref")?.Value)).Where(a => a is not null).Select(a => a!.Value).Where(a => a.Top < MostRows && a.Left < MostColumns).Take(5000)
                .Select(a => (a.Top, a.Left, Bottom: Math.Min(a.Bottom, MostRows - 1), Right: Math.Min(a.Right, MostColumns - 1))).ToList();
            foreach (var place in Sparks(part).SelectMany(Tiny).Select(s => Place(s.Child("sqref")?.Value)))
                if (place is { } at && at.Row < MostRows && at.Column < MostColumns) { lastRow = Math.Max(lastRow, at.Row); lastColumn = Math.Max(lastColumn, at.Column); }
            foreach (var area in joined) if (cells.ContainsKey((area.Top, area.Left))) { lastRow = Math.Max(lastRow, area.Bottom); lastColumn = Math.Max(lastColumn, area.Right); }

            double usualWidth = usual?.Attribute("defaultColWidth") is not null ? Pixels(Number(usual, "defaultColWidth", 9.14)) : Pixels(Number(usual, "baseColWidth", 8) + 1.14);
            var widths = new Dictionary<int, double>();
            foreach (var column in All(part.Child("cols")))
                for (int c = (int)Number(column, "min", 1) - 1; c < Math.Min(MostColumns, (int)Number(column, "max", 1)); c++)
                    if (c >= 0) widths[c] = Yes(column, "hidden") ? 0 : Pixels(Number(column, "width", 9.14));
            // Some empty room after the last cell, as in any sheet.
            int rows = Math.Min(MostRows, Math.Max(lastRow + 4, 24)), columns = Math.Min(MostColumns, Math.Max(lastColumn + 2, 10));

            var figures = new List<SheetFigure>();
            if (package.Link(path, OfficePackage.Relation(part.Child("drawing") ?? new XElement("none"), "id")) is { } drawing && package.Part(drawing) is { } drawn)
                foreach (var anchor in drawn.Elements().Take(200))
                    if (Figure(anchor, drawing) is var (figure, bottom, right) && figure is not null) { figures.Add(figure); rows = Math.Clamp(bottom + 3, rows, MostRows); columns = Math.Clamp(right + 2, columns, MostColumns); }

            Tables(path, cells);
            Conditions(part, cells, numbers);
            var view = part.Child("sheetViews")?.Child("sheetView");
            var pane = view?.Child("pane");
            bool frozen = pane?.Attribute("state")?.Value is "frozen" or "frozenSplit";
            return new()
            {
                Name = name, Cells = cells, Columns = Enumerable.Range(0, columns).Select(Width).ToArray(), Rows = Enumerable.Range(0, rows).Select(Height).ToArray(), Joined = joined, Figures = figures,
                Lines = view?.Attribute("showGridLines")?.Value is not ("0" or "false"), FixedRows = frozen ? Math.Clamp((int)Number(pane, "ySplit", 0), 0, Math.Min(rows, 20)) : 0, FixedColumns = frozen ? Math.Clamp((int)Number(pane, "xSplit", 0), 0, Math.Min(columns, 12)) : 0,
                Tab = Color(part.Child("sheetPr")?.Child("tabColor")), Truncated = truncated
            };

            double Width(int c) => widths.GetValueOrDefault(c, usualWidth);
            double Height(int r) => heights.TryGetValue(r, out double own) ? own : Yes(usual, "zeroHeight") ? 0 : usualHeight;

            (SheetFigure?, int, int) Figure(XElement anchor, string drawing)
            {
                (double X, double Y, int Row, int Column)? At(XElement? corner)
                {
                    if (corner is null) return null;
                    double Value(string child) => double.TryParse(corner.Child(child)?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ? number : 0;
                    int column = Math.Clamp((int)Value("col"), 0, MostColumns), row = Math.Clamp((int)Value("row"), 0, MostRows);
                    double x = 0, y = 0;
                    for (int c = 0; c < column; c++) x += Width(c);
                    for (int r = 0; r < row; r++) y += Height(r);
                    return (x + Math.Min(Value("colOff") / 9525, Width(column)), y + Math.Min(Value("rowOff") / 9525, Height(row)), row, column);
                }
                var from = At(anchor.Child("from"));
                var to = At(anchor.Child("to"));
                var size = anchor.Child("ext");
                double left = from?.X ?? Number(anchor.Child("pos"), "x", 0) / 9525, top = from?.Y ?? Number(anchor.Child("pos"), "y", 0) / 9525;
                double width = to is { } end ? end.X - left : Number(size, "cx", 0) / 9525, height = to is { } low ? low.Y - top : Number(size, "cy", 0) / 9525;
                if (width < 2 || height < 2) return (null, 0, 0);
                int bottomRow = to?.Row ?? (from?.Row ?? 0) + (int)(height / Math.Max(1, usualHeight)), rightColumn = to?.Column ?? (from?.Column ?? 0) + (int)(width / Math.Max(1, usualWidth));
                if (anchor.Descendants().FirstOrDefault(e => e.Name.LocalName == "blipFill") is { } fill && fill.Child("blip") is { } blip && package.Link(drawing, OfficePackage.Relation(blip, "embed")) is { } image && package.Has(image))
                {
                    double Cut(string side) => Math.Clamp(Number(fill.Child("srcRect"), side, 0) / 100000, 0, 0.99);
                    return (new(left, top, width, height, new PicturePaint(image, (Cut("l"), Cut("t"), Cut("r"), Cut("b")), 1), null), bottomRow, rightColumn);
                }
                if (anchor.Descendants().FirstOrDefault(e => e.Name.LocalName == "chart") is { } chart && package.Link(drawing, OfficePackage.Relation(chart, "id")) is { } chartPath && package.Part(chartPath) is { } source && SlideDeck.Reader.Chart(source, look) is { } known)
                    return (new(left, top, width, height, null, known), bottomRow, rightColumn);
                return (null, 0, 0);
            }
        }

        static double Pixels(double width) => Math.Truncate((256 * width + Math.Truncate(128 / 7d)) / 256 * 7);

        SheetCell Cell(XElement cell, CellLook style, string format, out double? number)
        {
            number = null;
            string value = cell.Child("v")?.Value ?? "";
            switch (cell.Attribute("t")?.Value)
            {
                case "s": return new(int.TryParse(value, out int at) && at >= 0 && at < shared.Count ? shared[at] : "", null, style);
                case "inlineStr": return new(cell.Child("is") is { } own ? Text(own) : "", null, style);
                case "str": return new(value, null, style);
                case "b": return new(value == "1" ? culture.TwoLetterISOLanguageName == "es" ? "VERDADERO" : "TRUE" : culture.TwoLetterISOLanguageName == "es" ? "FALSO" : "FALSE", null, style.Across.Length == 0 ? style with { Across = "center" } : style);
                case "e": return new(value, null, style.Across.Length == 0 ? style with { Across = "center" } : style);
                case "d": return new(DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? NumberLook.Write(day.ToOADate(), format == "General" ? "*short" : format, false, culture).Text : value, value, style);
            }
            if (value.Length == 0 || !double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double found) || !double.IsFinite(found)) return new(value, null, style);
            number = found;
            var (text, color) = NumberLook.Write(found, format, from1904, culture);
            return new(text, NumberLook.General(found, CultureInfo.InvariantCulture), color is not null && Hex(color) is { } ink ? style with { Color = ink } : style);
        }

        // The pieces with their own letters are joined; how to say them in another writing is not part of the text.
        static string Text(XElement item) => string.Concat(item.Elements().Where(e => e.Name.LocalName is "t" or "r").Select(e => e.Name.LocalName == "t" ? e.Value : e.Child("t")?.Value ?? "")).Replace("\r\n", "\n");

        // ---- Styles

        (CellLook Look, string Format) LookOf(int index)
        {
            if (known.TryGetValue(index, out var found)) return found;
            if (index < 0 || index >= formats.Count) return (plain, "General");
            var format = formats[index];
            int id = (int)Number(format, "numFmtId", 0);
            var font = fonts.ElementAtOrDefault((int)Number(format, "fontId", 0));
            var fill = fills.ElementAtOrDefault((int)Number(format, "fillId", 0));
            var place = format.Child("alignment");
            var made = Framed(Lettered(plain with { Fill = Fill(fill), Across = place?.Attribute("horizontal")?.Value is { } across && across != "general" ? across : "", Down = place?.Attribute("vertical")?.Value ?? "bottom", Wrap = Yes(place, "wrapText"), Indent = (int)Number(place, "indent", 0),
                Angle = Number(place, "textRotation", 0) is var turn && turn > 90 && turn <= 180 ? turn - 90 : turn == 255 ? 0 : -turn, Left = null, Top = null, Right = null, Bottom = null }, font, true), borders.ElementAtOrDefault((int)Number(format, "borderId", 0)));
            return known[index] = (made, written.TryGetValue(id, out var own) ? own : NumberLook.Format(id));
        }

        CellLook Lettered(CellLook had, XElement? font, bool whole)
        {
            if (font is null) return had;
            bool? Is(string name) => font.Child(name) is { } e ? e.Attribute("val")?.Value is not ("0" or "false" or "none") : whole ? false : null;
            return had with
            {
                Font = font.Child("name")?.Attribute("val")?.Value ?? had.Font, Size = font.Child("sz") is { } size ? Math.Clamp(Number(size, "val", 11), 1, 400) * 96 / 72 : had.Size,
                Bold = Is("b") ?? had.Bold, Italic = Is("i") ?? had.Italic, Underline = Is("u") ?? had.Underline, Strike = Is("strike") ?? had.Strike, Color = Color(font.Child("color")) ?? (whole ? new Ink(255, 0, 0, 0) : had.Color)
            };
        }

        CellLook Framed(CellLook had, XElement? border)
        {
            CellEdge? Edge(string name, string other, CellEdge? usual)
            {
                var edge = border?.Child(name) ?? border?.Child(other);
                string kind = edge?.Attribute("style")?.Value ?? "none";
                return kind == "none" ? usual : new(Color(edge!.Child("color")) ?? new Ink(255, 0, 0, 0), kind switch { "medium" or "mediumDashed" or "mediumDashDot" => 2, "thick" or "double" => 3, _ => 1 }, kind.Contains("ash", StringComparison.Ordinal) || kind is "dotted" or "hair");
            }
            return had with { Left = Edge("left", "start", had.Left), Top = Edge("top", "top", had.Top), Right = Edge("right", "end", had.Right), Bottom = Edge("bottom", "bottom", had.Bottom) };
        }

        Ink? Fill(XElement? fill, bool change = false)
        {
            if (fill?.Child("gradientFill") is { } gradient) return Color(gradient.Elements().FirstOrDefault()?.Child("color"));
            var pattern = fill?.Child("patternFill");
            string kind = pattern?.Attribute("patternType")?.Value ?? (change ? "solid" : "none");
            if (pattern is null || kind == "none") return null;
            // In a change of format the colour of a plain fill is the one of behind.
            var front = Color(pattern.Child("fgColor"));
            var back = Color(pattern.Child("bgColor"));
            if (change) return back ?? front;
            return kind == "solid" ? front : kind == "gray125" ? new Ink(255, 0xE8, 0xE8, 0xE8) : back ?? front;
        }

        Ink? Color(XElement? color)
        {
            if (color is null) return null;
            Ink? found = null;
            if (color.Attribute("rgb")?.Value is { Length: >= 6 } rgb) found = Hex(rgb[^6..]);
            else if (color.Attribute("theme") is not null) found = look.Scheme((int)Number(color, "theme", 0) switch { 0 => "lt1", 1 => "dk1", 2 => "lt2", 3 => "dk2", var n => "accent" + (n - 3) });
            else if (color.Attribute("indexed") is not null) found = Indexed((int)Number(color, "indexed", 64));
            return found is { } ink ? OfficeLook.Tinted(ink, Number(color, "tint", 0)) : null;
        }

        static Ink? Indexed(int index)
        {
            const string palette = "000000FFFFFFFF000000FF000000FFFFFF00FF00FF00FFFF800000008000000080808000800080008080C0C0C08080809999FF993366FFFFCCCCFFFF660066FF80800066CCCCCCFF000080FF00FFFFFF0000FFFF8000808000000080800000FF00CCFFCCFFFFCCFFCCFFFF9999CCFFFF99CCCC99FFFFCC993366FF33CCCC99CC00FFCC00FF9900FF6600666699969696003366339966003300333300993300993366333399333333";
            if (index is 64) return new Ink(255, 0, 0, 0);
            if (index is >= 0 and < 8) index += 8;
            return index is >= 8 and < 64 ? Hex(palette.Substring((index - 8) * 6, 6)) : null;
        }

        static Ink? Hex(string text) => int.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb) ? new Ink(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb) : null;

        // ---- Tables

        /// <summary>The usual styles of a table are only a name in the file: their colours come from the theme.</summary>
        void Tables(string path, Dictionary<(int, int), SheetCell> cells)
        {
            foreach (var link in package.Links(path).Values.Where(l => l.Type.EndsWith("/table", StringComparison.Ordinal)))
            {
                var table = package.Part(link.Target);
                var info = table?.Child("tableStyleInfo");
                if (Area(table?.Attribute("ref")?.Value) is not { } area || info?.Attribute("name")?.Value is not { } name || !name.StartsWith("TableStyle", StringComparison.Ordinal)) continue;
                int number = int.TryParse(new string(name.Where(char.IsDigit).ToArray()), out int n) ? n : 1;
                bool light = name.StartsWith("TableStyleLight", StringComparison.Ordinal), dark = name.StartsWith("TableStyleDark", StringComparison.Ordinal);
                if (dark) number = (number - 1) % 7 + 1;
                var accent = look.Scheme((number - 1) % 7 is var which && which == 0 ? "dk1" : "accent" + which) ?? new Ink(255, 0x44, 0x72, 0xC4);
                int family = (number - 1) / 7;
                bool heads = table!.Attribute("headerRowCount")?.Value != "0", totals = Number(table, "totalsRowCount", 0) > 0, banded = Yes(info, "showRowStripes");
                bool filledHead = !light || family == 1;
                var line = new CellEdge(light ? accent : OfficeLook.Tinted(accent, 0.4), 1, false);
                for (int r = area.Top; r <= Math.Min(area.Bottom, MostRows - 1); r++)
                    for (int c = area.Left; c <= Math.Min(area.Right, MostColumns - 1); c++)
                    {
                        var cell = cells.GetValueOrDefault((r, c)) ?? new SheetCell("", null, plain);
                        var had = cell.Look;
                        bool head = heads && r == area.Top, total = totals && r == area.Bottom, odd = (r - area.Top - (heads ? 1 : 0)) % 2 == 0;
                        Ink? fill = head ? filledHead ? accent : null : total ? null : !light && family == 1 ? OfficeLook.Tinted(accent, banded && odd ? 0.6 : 0.8) : banded && odd ? OfficeLook.Tinted(accent, 0.8) : null;
                        cells[(r, c)] = cell with
                        {
                            // What the cell says of itself goes over the table.
                            Look = had with
                            {
                                Fill = had.Fill ?? fill, Bold = had.Bold || head || total || (Yes(info, "showFirstColumn") && c == area.Left) || (Yes(info, "showLastColumn") && c == area.Right),
                                Color = head && filledHead && had.Fill is null && had.Color == plain.Color ? new Ink(255, 255, 255, 255) : had.Color,
                                Top = had.Top ?? (r == area.Top || total ? line : null), Bottom = had.Bottom ?? (r == area.Bottom || head || !light && family == 0 ? line : null),
                                Left = had.Left ?? (c == area.Left && !(light && family == 0) ? line : null), Right = had.Right ?? (c == area.Right && !(light && family == 0) ? line : null)
                            }
                        };
                    }
            }
        }

        // ---- Colours that depend on the value

        void Conditions(XElement part, Dictionary<(int, int), SheetCell> cells, Dictionary<(int, int), double> numbers)
        {
            var done = new HashSet<(int, int)>();
            // The newest groups of icons are written apart, with another way to say their place.
            var newer = Extra(part, "conditionalFormattings").SelectMany(e => e.Elements()).Where(f => f.Elements().Any(r => r.Name.LocalName == "cfRule" && r.Attribute("type")?.Value == "iconSet"));
            var rules = part.Elements().Concat(newer).Where(e => e.Name.LocalName == "conditionalFormatting").SelectMany(f => f.Elements().Where(e => e.Name.LocalName == "cfRule").Select(rule => (Rule: rule, Areas: (f.Attribute("sqref")?.Value ?? f.Child("sqref")?.Value ?? "").Split(' ').Select(Area).Where(a => a is not null).Select(a => a!.Value).ToList())))
                .OrderBy(r => Number(r.Rule, "priority", 0)).Take(200);
            foreach (var (rule, areas) in rules)
            {
                token.ThrowIfCancellationRequested();
                var inside = cells.Keys.Where(k => areas.Any(a => k.Item1 >= a.Top && k.Item1 <= a.Bottom && k.Item2 >= a.Left && k.Item2 <= a.Right)).ToList();
                var values = inside.Where(numbers.ContainsKey).Select(k => numbers[k]).Order().ToList();
                double Limit(XElement? point, bool low)
                {
                    if (values.Count == 0) return 0;
                    double given = point?.Child("f")?.Value is { } apart && double.TryParse(apart, NumberStyles.Float, CultureInfo.InvariantCulture, out double told) ? told : Number(point, "val", low ? 0 : 100);
                    return point?.Attribute("type")?.Value switch
                    {
                        "num" => given, "percent" => values[0] + (values[^1] - values[0]) * given / 100, "percentile" => values[(int)Math.Round((values.Count - 1) * Math.Clamp(given, 0, 100) / 100)],
                        "max" => values[^1], "min" => values[0], _ => low ? Math.Min(0, values[0]) : values[^1]
                    };
                }
                switch (rule.Attribute("type")?.Value)
                {
                    case "dataBar" when rule.Child("dataBar") is { } bar && values.Count > 0:
                    {
                        var points = bar.Elements().Where(e => e.Name.LocalName == "cfvo").ToList();
                        double low = Limit(points.ElementAtOrDefault(0), true), high = Limit(points.ElementAtOrDefault(1), false);
                        if (points.ElementAtOrDefault(0)?.Attribute("type")?.Value == "min") low = Math.Min(low, 0);
                        var color = Color(bar.Child("color")) ?? new Ink(255, 0x63, 0x8E, 0xC6);
                        foreach (var key in inside) if (numbers.TryGetValue(key, out double value)) cells[key] = cells[key] with { Bar = high > low ? Math.Clamp((value - low) / (high - low), 0, 1) : 1, BarColor = OfficeLook.Tinted(color, 0.35) };
                        break;
                    }
                    case "iconSet" when rule.Child("iconSet") is { } icons && values.Count > 0:
                    {
                        var points = icons.Elements().Where(e => e.Name.LocalName == "cfvo").ToList();
                        // One that is not a number has to be worked out, and is left alone.
                        if (points.Count is < 2 or > 5 || points.Any(p => p.Attribute("type")?.Value is "formula" || p.Child("f")?.Value is { } f && !double.TryParse(f, NumberStyles.Float, CultureInfo.InvariantCulture, out _))) break;
                        var limits = points.Select((p, i) => Limit(p, i == 0)).ToList();
                        bool alone = icons.Attribute("showValue")?.Value is "0" or "false";
                        foreach (var key in inside)
                        {
                            if (!numbers.TryGetValue(key, out double value) || cells[key].Icon is not null) continue;
                            int level = 0;
                            for (int i = 1; i < limits.Count; i++) if (points[i].Attribute("gte")?.Value is "0" or "false" ? value > limits[i] : value >= limits[i]) level = i;
                            if (Yes(icons, "reverse")) level = limits.Count - 1 - level;
                            cells[key] = cells[key] with { Icon = new(icons.Attribute("iconSet")?.Value ?? "3TrafficLights1", level, limits.Count, alone) };
                        }
                        break;
                    }
                    case "colorScale" when rule.Child("colorScale") is { } scale && values.Count > 0:
                    {
                        var points = scale.Elements().Where(e => e.Name.LocalName == "cfvo").ToList();
                        var colors = scale.Elements().Where(e => e.Name.LocalName == "color").Select(Color).ToList();
                        if (points.Count < 2 || colors.Count != points.Count || colors.Any(c => c is null)) break;
                        var limits = points.Select((p, i) => Limit(p, i == 0)).ToList();
                        foreach (var key in inside)
                        {
                            if (!numbers.TryGetValue(key, out double value) || !done.Add(key)) continue;
                            int i = 0;
                            while (i < limits.Count - 2 && value > limits[i + 1]) i++;
                            double at = limits[i + 1] > limits[i] ? Math.Clamp((value - limits[i]) / (limits[i + 1] - limits[i]), 0, 1) : 0;
                            Ink a = colors[i]!.Value, b = colors[i + 1]!.Value;
                            cells[key] = cells[key] with { Look = cells[key].Look with { Fill = new Ink(255, (byte)(a.R + (b.R - a.R) * at), (byte)(a.G + (b.G - a.G) * at), (byte)(a.B + (b.B - a.B) * at)) } };
                        }
                        break;
                    }
                    case "cellIs" or "containsText" or "notContainsText" or "beginsWith" or "endsWith" or "duplicateValues" when changes.ElementAtOrDefault((int)Number(rule, "dxfId", -1)) is { } change:
                    {
                        string kind = rule.Attribute("type")!.Value, sign = rule.Attribute("operator")?.Value ?? "", word = rule.Attribute("text")?.Value ?? "";
                        var formulas = rule.Elements().Where(e => e.Name.LocalName == "formula").Select(f => f.Value.Trim()).ToList();
                        // A formula that has to be worked out is left alone.
                        var limits = formulas.Select(f => double.TryParse(f, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : (double?)null).ToList();
                        string? said = formulas.Count > 0 && formulas[0].Length >= 2 && formulas[0][0] == '"' && formulas[0][^1] == '"' ? formulas[0][1..^1].Replace("\"\"", "\"") : null;
                        var repeated = kind == "duplicateValues" ? inside.Select(k => cells[k].Text).Where(t => t.Length > 0).GroupBy(t => t, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase) : [];
                        foreach (var key in inside)
                        {
                            string text = cells[key].Text;
                            bool fits = kind switch
                            {
                                "duplicateValues" => repeated.Contains(text), "containsText" => word.Length > 0 && text.Contains(word, StringComparison.OrdinalIgnoreCase), "notContainsText" => !text.Contains(word, StringComparison.OrdinalIgnoreCase),
                                "beginsWith" => word.Length > 0 && text.StartsWith(word, StringComparison.OrdinalIgnoreCase), "endsWith" => word.Length > 0 && text.EndsWith(word, StringComparison.OrdinalIgnoreCase),
                                _ when said is not null => sign == "equal" ? string.Equals(text, said, StringComparison.OrdinalIgnoreCase) : sign == "notEqual" && !string.Equals(text, said, StringComparison.OrdinalIgnoreCase),
                                _ => numbers.TryGetValue(key, out double value) && limits.Count > 0 && limits[0] is { } a && sign switch
                                {
                                    "lessThan" => value < a, "lessThanOrEqual" => value <= a, "greaterThan" => value > a, "greaterThanOrEqual" => value >= a, "equal" => value == a, "notEqual" => value != a,
                                    "between" => limits.Count > 1 && limits[1] is { } b && value >= a && value <= b, "notBetween" => limits.Count > 1 && limits[1] is { } b && (value < a || value > b), _ => false
                                }
                            };
                            if (!fits || !done.Add(key)) continue;
                            var style = Framed(Lettered(cells[key].Look, change.Child("font"), false), change.Child("border"));
                            cells[key] = cells[key] with { Look = Fill(change.Child("fill"), true) is { } painted ? style with { Fill = painted } : style };
                        }
                        break;
                    }
                }
            }
        }

        // ---- Tiny charts

        /// <summary>What Excel added later goes at the end of the sheet, each thing in its own box.</summary>
        static IEnumerable<XElement> Extra(XElement part, string name) => part.Child("extLst")?.Elements().SelectMany(e => e.Elements()).Where(e => e.Name.LocalName == name) ?? [];
        static IEnumerable<XElement> Sparks(XElement part) => Extra(part, "sparklineGroups").SelectMany(e => e.Elements()).Take(500);
        static IEnumerable<XElement> Tiny(XElement group) => group.Child("sparklines")?.Elements().Take(2000) ?? [];

        void Spark(SheetLook sheet, string name, XElement group, Dictionary<string, Dictionary<(int, int), double>> figures)
        {
            var color = Color(group.Child("colorSeries")) ?? new Ink(255, 0x37, 0x60, 0x92);
            foreach (var one in Tiny(group))
            {
                token.ThrowIfCancellationRequested();
                string source = one.Child("f")?.Value ?? "";
                int cut = source.LastIndexOf('!');
                string from = cut < 0 ? name : source[..cut].Trim('\'').Replace("''", "'");
                if (Place(one.Child("sqref")?.Value) is not { } at || Area(source[(cut + 1)..]) is not { } area || !figures.TryGetValue(from, out var numbers)) continue;
                if (at.Row >= MostRows || at.Column >= MostColumns || (area.Bottom - area.Top + 1L) * (area.Right - area.Left + 1L) > 1000) continue;
                var values = new List<double?>();
                for (int r = area.Top; r <= area.Bottom; r++) for (int c = area.Left; c <= area.Right; c++) values.Add(numbers.TryGetValue((r, c), out double value) ? value : null);
                if (values.All(v => v is null)) continue;
                var points = new Dictionary<int, Ink>();
                void Mark(string wanted, string paint, Func<int, bool> which)
                {
                    if (!Yes(group, wanted)) return;
                    var ink = Color(group.Child(paint)) ?? color;
                    for (int i = 0; i < values.Count; i++) if (values[i] is not null && which(i)) points[i] = ink;
                }
                double? high = values.Max(), low = values.Min();
                if (group.Attribute("type")?.Value is null or "line") Mark("markers", "colorMarkers", _ => true);
                Mark("negative", "colorNegative", i => values[i] < 0);
                Mark("first", "colorFirst", i => i == values.FindIndex(v => v is not null));
                Mark("last", "colorLast", i => i == values.FindLastIndex(v => v is not null));
                Mark("low", "colorLow", i => values[i] == low);
                Mark("high", "colorHigh", i => values[i] == high);
                var cell = sheet.Cells.GetValueOrDefault((at.Row, at.Column)) ?? new SheetCell("", null, plain);
                sheet.Cells[(at.Row, at.Column)] = cell with { Spark = new(group.Attribute("type")?.Value ?? "line", values, color, Math.Clamp(Number(group, "lineWeight", 0.75) * 96 / 72, 0.75, 6), points) };
            }
        }

        // ---- Places

        static List<XElement> All(XElement? holder) => holder?.Elements().ToList() ?? [];
        static bool Yes(XElement? e, string name) => e?.Attribute(name)?.Value is "1" or "true";

        static (int Row, int Column)? Place(string? name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            int column = 0, i = 0;
            for (; i < name.Length && (char.IsAsciiLetter(name[i]) || name[i] == '$'); i++) if (name[i] != '$') { column = column * 26 + (char.ToUpperInvariant(name[i]) - 'A' + 1); if (column > 20000) return null; }
            return column > 0 && int.TryParse(name.AsSpan(i).TrimStart('$'), NumberStyles.None, CultureInfo.InvariantCulture, out int row) && row > 0 ? (row - 1, column - 1) : null;
        }

        static (int Top, int Left, int Bottom, int Right)? Area(string? name)
        {
            var ends = name?.Split(':');
            if (Place(ends?[0]) is not { } from) return null;
            var to = ends!.Length > 1 && Place(ends[1]) is { } last ? last : from;
            return (Math.Min(from.Row, to.Row), Math.Min(from.Column, to.Column), Math.Max(from.Row, to.Row), Math.Max(from.Column, to.Column));
        }
    }
}
