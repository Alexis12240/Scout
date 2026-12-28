using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Scout;
using Scout.Core;

internal static partial class Program
{
    /// <summary>A Word document as it looks: its paper, styles, lists, pictures and tables, with text that can be found and copied.</summary>
    static async Task Word(string root)
    {
        string library = Path.Combine(root, "library"), path = Path.Combine(library, "residencia.docx");
        WriteReport(path);
        WordSheet sheet;
        using (var file = File.OpenRead(path)) sheet = WordSheet.Read(file, 2500, default)!;
        Check(sheet is { Width: 816, Pages: 3 } && sheet.Margins.Left == 96, "Word paper: its size, its margins and its pages are read");
        var all = sheet.Blocks.OfType<WordParagraph>().ToList();
        var title = all.First(p => p.Text == "Informe del laboratorio");
        Check(title is { Heading: 1, Align: "center" } && title.Parts[0] is WordRun { Bold: true, Font: "Segoe UI Semibold", Color: { R: 0x1F, G: 0x3F, B: 0x77 } }, "Word paper: a title takes its letters from its style and from the theme");
        Check(string.Join("|", all.Where(p => p.Mark is not null).Select(p => p.Mark!.Text)) == "•|•|1.|2.|2.1|3.", "Word paper: the lists have their marks and their numbers, " + string.Join("|", all.Where(p => p.Mark is not null).Select(p => p.Mark!.Text)));
        var table = sheet.Blocks.OfType<WordTable>().Single();
        Check(table.Rows[0][0].Fill is { R: 0x44, G: 0x72, B: 0xC4 } && table.Rows[1][0].Fill is { R: 0xDF } && table.Rows[2][0].Fill is null, "Word paper: the header and the bands of a table come from its style");
        Check(table.Rows[1][3].Rows == 2 && table.Rows[2].Count == 3, "Word paper: joined cells are one");
        Check(all.SelectMany(p => p.Parts).OfType<WordFigure>().Select(f => f.Side + (f.Chart is null ? "p" : "c")).SequenceEqual(["rightp", "c"]), "Word paper: pictures and charts are in their place");

        var store = new IndexStore(Path.Combine(root, "scout.db"));
        store.ConfigureAccess([library]);
        await store.UpdatePathsAsync([path], [library]);
        await With(store, path, "medición", "Word-hoja", async (view, find) =>
        {
            var board = Board(view)!;
            var scroller = Scroller(view);
            await Task.Delay(300);
            Check(Said(view) == "3 páginas" && board.Pages == 3, $"Word paper: its pages are in the header, {Said(view)} of {board.Pages}");
            Check(Count(find) == "1 de 5", "Word paper: titles, text, lists and tables are all searched, " + Count(find));
            Save((FrameworkElement)view.Parent, "Word-hoja-1");
            Check(scroller.HorizontalOffset == 0 && scroller.ExtentWidth <= scroller.ViewportWidth + 1, "Word paper: the whole width of the sheet is seen");
            string? copied = null;
            var clipboard = WordBoard.Copied;
            WordBoard.Copied = text => copied = text;
            try
            {
                board.SelectAll();
                board.ContextMenu.Items.OfType<MenuItem>().Single().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Check(copied!.Contains("no hubo cambios") && copied.Contains("1\t08:10\t21.4 °C\t"), "Word paper: its text can be chosen and copied, with a tab between the cells of a table");
                Save((FrameworkElement)view.Parent, "Word-hoja-elegida");
                // From the middle of a letter of one line to another one, as the mouse does it.
                int piece = board.Paper.Pieces.ToList().FindIndex(p => p.Text.StartsWith("El equipo se revisó"));
                Rect from = board.Place(piece, 3)!.Value, to = board.Place(piece, 9)!.Value;
                var first = board.Nearest(new Point(from.X + 0.5, from.Y + from.Height / 2))!.Value;
                var last = board.Nearest(new Point(to.X + 0.5, to.Y + to.Height / 2))!.Value;
                Check(first.Distance == 0 && last.Distance == 0, "Word paper: a point of the page knows its letter");
                board.Select(first.Letter, last.Letter);
                Check(board.SelectedText == "equipo", "Word paper: and only what is between two of them is chosen, " + board.SelectedText);
                board.Select(null, null);
            }
            finally { WordBoard.Copied = clipboard; }
            foreach (int step in new[] { 2, 3, 4, 5 })
            {
                Press(view, Key.F3); await Settle();
                Save((FrameworkElement)view.Parent, "Word-hoja-" + step);
            }
            Check(Count(find) == "5 de 5" && Placed(view, "La última medición"), "Word paper: the last match is brought to the view, " + Count(find));
            var host = Window.GetWindow(view)!;
            host.Width = 420; await Settle();
            Check(scroller.ExtentWidth <= scroller.ViewportWidth + 1 && board.ActualWidth <= 420 && board.Place(0, 0) is { Left: > 0 }, "Word paper: in a narrow preview the sheet is smaller, never cut");
            Save((FrameworkElement)view.Parent, "Word-hoja-angosta");
        });

        await Form(library, store);
    }

    /// <summary>What a school or an office sends to be filled in: logos in the header, places marked with tabs, a table with its heading in each page and one page lying down.</summary>
    static async Task Form(string library, IndexStore store)
    {
        string path = Path.Combine(library, "formato.docx");
        WriteForm(path);
        await store.UpdatePathsAsync([path], [library]);
        WordPages pages;
        using (var file = File.OpenRead(path)) pages = WordPages.Lay(WordSheet.Read(file, 20_000, default)!, new PageFonts(), default);
        var texts = pages.Pages.Select(p => p.Marks.OfType<PageText>().ToList()).ToList();
        bool Has(int page, string words) => string.Concat(texts[page].Select(t => t.Text)).Contains(words);
        int all = pages.Pages.Count;
        Check(all >= 3 && pages.Pages[0] is { Width: 816, Height: 1056 } && pages.Pages[^1] is { Width: 1056, Height: 816 }, $"Word pages: each part of the document has its own paper, {all} pages");
        Check(Enumerable.Range(0, all).All(p => Has(p, "Instituto de Prueba") && Has(p, $"Página {p + 1} de {all}") && pages.Pages[p].Marks.OfType<PageFigure>().Count() == 2), "Word pages: the header, its logos and the number are in every page");
        Check(pages.Pieces.Count(p => p.Text == "Instituto de Prueba") == 1, "Word pages: but what is repeated is found only once");
        var left = pages.Pages[0].Marks.OfType<PageFigure>().MinBy(f => f.X)!;
        var right = pages.Pages[0].Marks.OfType<PageFigure>().MaxBy(f => f.X)!;
        Check(left.X < 96 && right.X + right.Figure.Width > 720 && Math.Abs(left.Y - right.Y) < 1, $"Word pages: a logo at each side, {left.X:0} and {right.X:0}");
        PageText At(string words) => texts[0].First(t => t.Text.Contains(words));
        Check(Math.Abs(At("Teléfono:").X - 96 - 384) < 1 && Math.Abs(At("Teléfono:").Y - At("Empresa:").Y) < 0.1, $"Word pages: a tab goes where the document puts it, {At("Teléfono:").X:0}");
        Check(texts[0].Any(t => t.Text.StartsWith("____") && t.X > At("Empresa:").X && t.X + t.Places[^1] <= At("Teléfono:").X + 1), "Word pages: with its line to write on");
        Check(Enumerable.Range(0, all - 1).All(p => Has(p, "Actividad")) && Has(all - 2, "Paso 40"), "Word pages: a table goes on in the next page, under its heading again");
        Check(pages.Pages.SelectMany(p => p.Marks.OfType<PageText>().Select(t => (Page: p, Text: t))).All(m => m.Text.Text.Trim().Length == 0 || m.Text.X >= 0 && m.Text.X + m.Text.Places[^1] <= m.Page.Width && m.Text.Y > 0 && m.Text.Y < m.Page.Height), "Word pages: nothing is written out of the paper");

        await With(store, path, "observaciones", "Word-formato", async (view, find) =>
        {
            var board = Board(view)!;
            var place = (TextBlock)view.FindName("TextLineLabel");
            Check(Count(find) == "1 de 1" && place.Text == $"Página {all} de {all}", $"Word pages: it opens at the page of the match, {Count(find)}, {place.Text}");
            Check(Placed(view, "Observaciones"), "Word pages: with the match in sight");
            Save((FrameworkElement)view.Parent, "Word-formato-final");
            Scroller(view).ScrollToTop(); await Settle();
            Check(place.Text == $"Página 1 de {all}" && board.Drawn.Contains(0), "Word pages: the number follows what is seen, " + place.Text);
            Save((FrameworkElement)view.Parent, "Word-formato-1");
            Scroller(view).ScrollToVerticalOffset(board.Place(0, 0)!.Value.Top + 900); await Settle();
            Save((FrameworkElement)view.Parent, "Word-formato-2");
            // The middle of what is read stays there when the window changes.
            int page = board.Page;
            Window.GetWindow(view)!.Width = 430; await Settle();
            Check(board.Page == page, $"Word pages: another width does not lose the place, {page + 1} and {board.Page + 1}");
        });
    }

    static string Said(PreviewView view) => ((TextBlock)view.FindName("Fact")).Text;
    static WordBoard? Board(PreviewView view) => Visuals((Grid)view.FindName("PaperHost")).OfType<WordBoard>().SingleOrDefault();
    static ScrollViewer Scroller(PreviewView view) => Visuals((Grid)view.FindName("PaperHost")).OfType<ScrollViewer>().First();

    /// <summary>The paragraph that has those words is inside what is seen.</summary>
    static bool Placed(PreviewView view, string words)
    {
        if (Board(view) is not { IsVisible: true } board) return false;
        var scroller = Scroller(view);
        int piece = board.Paper.Pieces.ToList().FindLastIndex(p => p.Text.Contains(words));
        return piece >= 0 && board.Place(piece, board.Paper.Pieces[piece].Text.IndexOf(words, StringComparison.Ordinal)) is { } place
            && place.Top >= scroller.VerticalOffset && place.Bottom <= scroller.VerticalOffset + scroller.ViewportHeight && board.Drawn.Contains(board.Page);
    }

    static void WriteForm(string path)
    {
        const string names = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\"";
        static string R(string text, string format = "") => $"<w:r><w:rPr>{format}</w:rPr>{string.Join("<w:tab/>", text.Split('\t').Select(t => $"<w:t xml:space=\"preserve\">{t}</w:t>"))}</w:r>";
        static string P(string runs, string more = "") => $"<w:p><w:pPr>{more}</w:pPr>{runs}</w:p>";
        static string Field(string name) => $"<w:fldSimple w:instr=\" {name} \"><w:r><w:t>1</w:t></w:r></w:fldSimple>";
        static string Logo(string side) => $"<w:r><w:drawing><wp:anchor behindDoc=\"0\"><wp:positionH relativeFrom=\"page\"><wp:posOffset>{(side == "left" ? 571500 : 6248400)}</wp:posOffset></wp:positionH><wp:positionV relativeFrom=\"page\"><wp:posOffset>285750</wp:posOffset></wp:positionV><wp:extent cx=\"952500\" cy=\"571500\"/><wp:wrapNone/><a:graphic><a:graphicData uri=\"p\"><pic:pic xmlns:pic=\"p\"><pic:blipFill><a:blip r:embed=\"f\"/></pic:blipFill></pic:pic></a:graphicData></a:graphic></wp:anchor></w:drawing></w:r>";
        static string Cell(string text, int width) => $"<w:tc><w:tcPr><w:tcW w:w=\"{width}\" w:type=\"dxa\"/></w:tcPr>{P(R(text))}</w:tc>";
        static string Row(string number, string what, bool head = false) => $"<w:tr><w:trPr>{(head ? "<w:tblHeader/>" : "")}</w:trPr>{Cell(number, 900)}{Cell(what, 5760)}{Cell(head ? "Firma" : "", 2700)}</w:tr>";
        static string Paper(bool across) => $"<w:sectPr><w:headerReference w:type=\"default\" r:id=\"h\"/><w:footerReference w:type=\"default\" r:id=\"p\"/><w:pgSz w:w=\"{(across ? 15840 : 12240)}\" w:h=\"{(across ? 12240 : 15840)}\"/><w:pgMar w:top=\"1701\" w:right=\"1440\" w:bottom=\"1440\" w:left=\"1440\" w:header=\"600\" w:footer=\"600\"/></w:sectPr>";
        const string center = "<w:jc w:val=\"center\"/>", blank = "<w:tabs><w:tab w:val=\"left\" w:leader=\"underscore\" w:pos=\"5760\"/><w:tab w:val=\"right\" w:leader=\"underscore\" w:pos=\"9360\"/></w:tabs><w:spacing w:after=\"160\"/>";
        string lines = string.Concat(new[] { "top", "left", "bottom", "right", "insideH", "insideV" }.Select(s => $"<w:{s} w:val=\"single\" w:sz=\"4\" w:color=\"000000\"/>"));
        string body = P(R("PROYECTOS DE RESIDENCIA", "<w:b/><w:sz w:val=\"28\"/>"), center) + P(R("Empresa:\tTeléfono:\t"), blank) + P(R("Alumno:\t\t"), blank)
            + $"<w:tbl><w:tblPr><w:tblBorders>{lines}</w:tblBorders></w:tblPr><w:tblGrid><w:gridCol w:w=\"900\"/><w:gridCol w:w=\"5760\"/><w:gridCol w:w=\"2700\"/></w:tblGrid>" + Row("No.", "Actividad", true)
            + string.Concat(Enumerable.Range(1, 40).Select(i => Row(i.ToString(), $"Paso {i}: revisar la bomba y anotar la hora, la temperatura del agua y quién estaba a cargo."))) + "</w:tbl>"
            + P("", Paper(false)) + P(R("Observaciones", "<w:b/>")) + P(R("La hoja acostada es para el croquis.")) + Paper(true);
        Zip(path,
            ("word/document.xml", $"<w:document {names}><w:body>{body}</w:body></w:document>"),
            ("word/_rels/document.xml.rels", OfficeLinks(("s", "styles", "styles.xml"), ("h", "header", "header1.xml"), ("p", "footer", "footer1.xml"))),
            ("word/_rels/header1.xml.rels", OfficeLinks(("f", "image", "media/foto.png"))),
            ("word/header1.xml", $"<w:hdr {names}>{P(Logo("left") + Logo("right") + R("Instituto de Prueba", "<w:b/>"), center)}{P(R("Subdirección Académica"), center)}</w:hdr>"),
            ("word/footer1.xml", $"<w:ftr {names}>{P(R("Página ") + Field("PAGE") + R(" de ") + Field("NUMPAGES"), center)}</w:ftr>"),
            ("word/styles.xml", $"<w:styles {names}><w:docDefaults><w:rPrDefault><w:rPr><w:rFonts w:ascii=\"Arial\"/><w:sz w:val=\"20\"/></w:rPr></w:rPrDefault></w:docDefaults></w:styles>"));
        AddPicture(path, "word/media/foto.png");
    }

    static void WriteReport(string path)
    {
        const string names = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\"";
        const string kinds = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/";
        static string R(string text, string format = "") => $"<w:r><w:rPr>{format}</w:rPr><w:t xml:space=\"preserve\">{text}</w:t></w:r>";
        static string P(string runs, string style = "", string more = "") => $"<w:p><w:pPr>{(style.Length > 0 ? $"<w:pStyle w:val=\"{style}\"/>" : "")}{more}</w:pPr>{(runs.StartsWith('<') ? runs : R(runs))}</w:p>";
        static string Item(string text, int list, int level = 0) => P(text, "", $"<w:numPr><w:ilvl w:val=\"{level}\"/><w:numId w:val=\"{list}\"/></w:numPr>");
        static string Cell(string text, string more = "") => $"<w:tc><w:tcPr><w:tcW w:w=\"2340\" w:type=\"dxa\"/>{more}</w:tcPr>{P(text, "", "<w:spacing w:before=\"40\" w:after=\"40\"/>")}</w:tc>";
        static string Row(params string[] cells) => $"<w:tr>{string.Concat(cells.Select(c => c.StartsWith('<') ? c : Cell(c)))}</w:tr>";
        static string Side(string name, string color) => $"<w:{name} w:val=\"single\" w:sz=\"4\" w:color=\"{color}\"/>";
        static string Links(params (string Id, string Kind, string Target)[] links) => "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" + string.Concat(links.Select(l => $"<Relationship Id=\"{l.Id}\" Type=\"{kinds}{l.Kind}\" Target=\"{l.Target}\"/>")) + "</Relationships>";
        static string Level(int level, string format, string text, int left) => $"<w:lvl w:ilvl=\"{level}\"><w:start w:val=\"1\"/><w:numFmt w:val=\"{format}\"/><w:lvlText w:val=\"{text}\"/><w:pPr><w:ind w:left=\"{left}\" w:hanging=\"360\"/></w:pPr></w:lvl>";
        string picture = "<w:r><w:drawing><wp:anchor><wp:positionH relativeFrom=\"margin\"><wp:align>right</wp:align></wp:positionH><wp:extent cx=\"2286000\" cy=\"1714500\"/><wp:wrapSquare wrapText=\"bothSides\"/><a:graphic><a:graphicData uri=\"p\"><pic:pic xmlns:pic=\"p\"><pic:blipFill><a:blip r:embed=\"f\"/></pic:blipFill></pic:pic></a:graphicData></a:graphic></wp:anchor></w:drawing></w:r>";
        string chart = "<w:r><w:drawing><wp:inline><wp:extent cx=\"4572000\" cy=\"2286000\"/><a:graphic><a:graphicData uri=\"c\"><c:chart xmlns:c=\"c\" r:id=\"g\"/></a:graphicData></a:graphic></wp:inline></w:drawing></w:r>";
        string filler = "Después de cada prueba se anotó la hora, la temperatura del agua y el nombre de quien estaba a cargo del turno. Las lecturas se guardaron en el archivo del día.";
        string body = P("Informe del laboratorio", "Heading1") + P("Residencia profesional, diciembre de 2026", "Subtitle")
            + P(R("El equipo se revisó antes de empezar y ") + R("no hubo cambios", "<w:b/>") + R(". Falta ") + R("confirmar la fecha", "<w:highlight w:val=\"yellow\"/>") + R(" con el ") + R("responsable", "<w:i/><w:u w:val=\"single\"/>") + R(" del área."), "", "<w:jc w:val=\"both\"/>")
            + P("Primera medición", "Heading2") + P(picture + R("La medición se tomó tres veces con el tanque lleno. " + filler), "", "<w:jc w:val=\"both\"/>") + P(filler, "", "<w:jc w:val=\"both\"/>")
            + Item("Sin fugas en la bomba", 1) + Item("Falta revisar el sensor", 1)
            + P("Pasos", "Heading2") + Item("Llenar el tanque", 2) + Item("Repetir la medición", 2) + Item("Esperar cinco minutos", 2, 1) + Item("Guardar los datos", 2)
            + P("<w:r><w:lastRenderedPageBreak/></w:r>" + R("Resultados"), "Heading2")
            + "<w:tbl><w:tblPr><w:tblStyle w:val=\"Grid\"/><w:tblLook w:val=\"0420\" w:firstRow=\"1\" w:noHBand=\"0\" w:firstColumn=\"0\" w:lastRow=\"0\" w:lastColumn=\"0\" w:noVBand=\"1\"/></w:tblPr><w:tblGrid>" + string.Concat(Enumerable.Repeat("<w:gridCol w:w=\"2340\"/>", 4)) + "</w:tblGrid>"
            + Row("Prueba", "Hora", "Temperatura", "Nota") + Row("1", "08:10", "21.4 °C", Cell("Misma medición", "<w:vMerge w:val=\"restart\"/>")) + Row("2", "09:25", "22.0 °C", Cell("", "<w:vMerge/>")) + Row("3", "10:40", "22.3 °C", "Última") + "</w:tbl>"
            + P(chart, "", "<w:spacing w:before=\"240\"/><w:jc w:val=\"center\"/>") + P(filler) + P(filler)
            + P("Cierre", "Heading2", "<w:pageBreakBefore/>") + P("La última medición salió dentro de lo esperado.")
            + "<w:sectPr><w:headerReference w:type=\"default\" r:id=\"h\"/><w:pgSz w:w=\"12240\" w:h=\"15840\"/><w:pgMar w:top=\"1440\" w:right=\"1440\" w:bottom=\"1440\" w:left=\"1440\"/></w:sectPr>";
        string styles = "<w:docDefaults><w:rPrDefault><w:rPr><w:rFonts w:asciiTheme=\"minorHAnsi\"/><w:sz w:val=\"22\"/></w:rPr></w:rPrDefault><w:pPrDefault><w:pPr><w:spacing w:after=\"160\" w:line=\"259\" w:lineRule=\"auto\"/></w:pPr></w:pPrDefault></w:docDefaults>"
            + "<w:style w:type=\"paragraph\" w:default=\"1\" w:styleId=\"Normal\"/>"
            + $"<w:style w:type=\"paragraph\" w:styleId=\"Title0\"><w:basedOn w:val=\"Normal\"/><w:pPr><w:spacing w:before=\"240\" w:after=\"80\"/></w:pPr><w:rPr><w:rFonts w:asciiTheme=\"majorHAnsi\"/><w:color w:val=\"1F3F77\"/></w:rPr></w:style>"
            + "<w:style w:type=\"paragraph\" w:styleId=\"Heading1\"><w:basedOn w:val=\"Title0\"/><w:pPr><w:pBdr><w:bottom w:val=\"single\" w:sz=\"12\" w:color=\"4472C4\"/></w:pBdr><w:jc w:val=\"center\"/><w:outlineLvl w:val=\"0\"/></w:pPr><w:rPr><w:b/><w:sz w:val=\"40\"/></w:rPr></w:style>"
            + "<w:style w:type=\"paragraph\" w:styleId=\"Heading2\"><w:basedOn w:val=\"Title0\"/><w:pPr><w:outlineLvl w:val=\"1\"/></w:pPr><w:rPr><w:color w:val=\"2F5496\"/><w:sz w:val=\"28\"/></w:rPr></w:style>"
            + "<w:style w:type=\"paragraph\" w:styleId=\"Subtitle\"><w:basedOn w:val=\"Normal\"/><w:pPr><w:jc w:val=\"center\"/></w:pPr><w:rPr><w:color w:val=\"767676\"/></w:rPr></w:style>"
            + $"<w:style w:type=\"table\" w:styleId=\"Grid\"><w:tblPr><w:tblBorders>{Side("top", "8EAADB")}{Side("left", "8EAADB")}{Side("bottom", "8EAADB")}{Side("right", "8EAADB")}{Side("insideH", "8EAADB")}{Side("insideV", "8EAADB")}</w:tblBorders></w:tblPr><w:tblStylePr w:type=\"firstRow\"><w:rPr><w:b/><w:color w:val=\"FFFFFF\"/></w:rPr><w:tcPr><w:shd w:val=\"clear\" w:fill=\"4472C4\"/></w:tcPr></w:tblStylePr><w:tblStylePr w:type=\"band1Horz\"><w:tcPr><w:shd w:val=\"clear\" w:fill=\"DFE7F5\"/></w:tcPr></w:tblStylePr></w:style>";
        static string Points(string tag, string cache, params string[] values) => $"<c:{tag}><c:{cache}><c:ptCount val=\"{values.Length}\"/>{string.Concat(values.Select((v, i) => $"<c:pt idx=\"{i}\"><c:v>{v}</c:v></c:pt>"))}</c:{cache}></c:{tag}>";
        Zip(path,
            ("_rels/.rels", Links(("a", "extended-properties", "docProps/app.xml"))),
            ("docProps/app.xml", "<Properties><Pages>3</Pages></Properties>"),
            ("word/document.xml", $"<w:document {names}><w:body>{body}</w:body></w:document>"),
            ("word/_rels/document.xml.rels", Links(("s", "styles", "styles.xml"), ("n", "numbering", "numbering.xml"), ("t", "theme", "theme/theme1.xml"), ("h", "header", "header1.xml"), ("f", "image", "media/foto.png"), ("g", "chart", "charts/chart1.xml"))),
            ("word/styles.xml", $"<w:styles {names}>{styles}</w:styles>"),
            ("word/header1.xml", $"<w:hdr {names}>{P("Proyecto Bomba", "", "<w:jc w:val=\"right\"/>")}</w:hdr>"),
            ("word/numbering.xml", $"<w:numbering {names}><w:abstractNum w:abstractNumId=\"0\">{Level(0, "bullet", "\uF0B7", 720).Replace("</w:lvl>", "<w:rPr><w:rFonts w:ascii=\"Symbol\"/></w:rPr></w:lvl>")}</w:abstractNum><w:abstractNum w:abstractNumId=\"1\">{Level(0, "decimal", "%1.", 720)}{Level(1, "decimal", "%1.%2", 1440)}</w:abstractNum><w:num w:numId=\"1\"><w:abstractNumId w:val=\"0\"/></w:num><w:num w:numId=\"2\"><w:abstractNumId w:val=\"1\"/></w:num></w:numbering>"),
            ("word/theme/theme1.xml", $"<a:theme {names}><a:themeElements><a:clrScheme name=\"x\"><a:dk1><a:srgbClr val=\"222222\"/></a:dk1><a:lt1><a:srgbClr val=\"FFFFFF\"/></a:lt1><a:accent1><a:srgbClr val=\"4472C4\"/></a:accent1><a:accent2><a:srgbClr val=\"ED7D31\"/></a:accent2></a:clrScheme><a:fontScheme name=\"x\"><a:majorFont><a:latin typeface=\"Segoe UI Semibold\"/></a:majorFont><a:minorFont><a:latin typeface=\"Segoe UI\"/></a:minorFont></a:fontScheme></a:themeElements></a:theme>"),
            ("word/charts/chart1.xml", $"<c:chartSpace xmlns:c=\"c\"><c:chart><c:plotArea><c:barChart><c:barDir val=\"col\"/><c:ser>{Points("cat", "strCache", "1", "2", "3")}{Points("val", "numCache", "65", "125", "185")}</c:ser></c:barChart></c:plotArea></c:chart></c:chartSpace>"));
        AddPicture(path, "word/media/foto.png");
    }
}
