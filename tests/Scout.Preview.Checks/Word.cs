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
            var box = (RichTextBox)view.FindName("Text");
            await Task.Delay(300);
            Check(((TextBlock)view.FindName("Fact")).Text == "3 páginas", "Word paper: its pages are in the header");
            Check(Count(find) == "1 de 5", "Word paper: titles, text, lists and tables are all searched, " + Count(find));
            Save((FrameworkElement)view.Parent, "Word-hoja-1");
            Check(box.HorizontalOffset == 0 && box.ExtentWidth <= box.ViewportWidth + 1, "Word paper: the whole width of the sheet is seen");
            box.SelectAll();
            string copied = box.Selection.Text;
            Check(copied.Contains("no hubo cambios") && copied.Contains("21.4 °C"), "Word paper: its text can be chosen and copied");
            box.Selection.Select(box.Document.ContentStart, box.Document.ContentStart);
            foreach (int step in new[] { 2, 3, 4, 5 })
            {
                Press(view, Key.F3); await Settle();
                Save((FrameworkElement)view.Parent, "Word-hoja-" + step);
            }
            Check(Count(find) == "5 de 5" && InMiddle5(box), "Word paper: the last match is brought to the view, " + Count(find));
            var host = Window.GetWindow(view)!;
            host.Width = 420; await Settle();
            Check(box.ExtentWidth <= box.ViewportWidth + 1 && ((FrameworkElement)view.FindName("TextCardFrame")).ActualWidth <= 420, "Word paper: in a narrow preview the sheet is smaller, never cut");
            Save((FrameworkElement)view.Parent, "Word-hoja-angosta");
        });

        static bool InMiddle5(RichTextBox box)
        {
            var mark = Deep(box.Document.Blocks).FirstOrDefault(r => IsAmber(r.Background, 0xD9));
            return mark is not null && mark.ContentStart.GetCharacterRect(LogicalDirection.Forward) is var place && place.Top >= 0 && place.Bottom <= box.ActualHeight;
        }
    }

    static System.Collections.Generic.IEnumerable<Run> Deep(System.Collections.Generic.IEnumerable<Block> blocks) => blocks.SelectMany(block => block switch
    {
        Paragraph paragraph => paragraph.Inlines.OfType<Run>(),
        Section section => Deep(section.Blocks),
        Table table => table.RowGroups.SelectMany(g => g.Rows).SelectMany(r => r.Cells).SelectMany(c => Deep(c.Blocks)),
        _ => []
    });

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
