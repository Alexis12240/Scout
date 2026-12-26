using System;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Scout;
using Scout.Core;

internal static partial class Program
{
    const string OfficeNames = "xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"";

    /// <summary>The finer things of the three programs: shadows and drawings made of lines, formulas and rows with their height, icons and tiny charts.</summary>
    static async Task Fine(string root)
    {
        string library = Path.Combine(root, "library"), deck = Path.Combine(library, "sombras.pptx"), word = Path.Combine(library, "formulas.docx"), book = Path.Combine(library, "tablero.xlsx");
        WriteShadows(deck);
        WriteFormulas(word);
        WriteBoard(book);

        using (var file = File.OpenRead(deck))
        {
            var shapes = SlideDeck.Read(file, 10, default)!.Slides[0].Shapes;
            Check(shapes[0].Shadow is { Color: { A: 102, R: 0 }, Blur: 16, Distance: 8, Angle: 45 } && shapes[1].Shadow is null, "Shadows: a shape has the one of the file, and only that one, " + shapes[0].Shadow);
        }
        using (var file = File.OpenRead(word))
        {
            var sheet = WordSheet.Read(file, 100, default)!;
            var formulas = sheet.Blocks.OfType<WordParagraph>().Where(p => p.Parts.OfType<WordRun>().Any(r => r.Font == "Cambria Math")).ToList();
            Check(formulas[0].Text == "x=(-b±√(b2-4ac))/(2a)" && formulas[0].Align == "center", "Formulas: a fraction and a root are read in one line, " + formulas[0].Text);
            Check(formulas[0].Parts.OfType<WordRun>().Any(r => r is { Text: "2", Raised: 1 }) && formulas[1].Text.Contains("∑i=1n\u2009xi"), "Formulas: a power goes above and a limit below, " + formulas[1].Text);
            Check(sheet.Blocks.OfType<WordTable>().Single().Heights.SequenceEqual([0, 80, 60]), "Rows: each one has the height of the file");
        }
        using (var file = File.OpenRead(book))
        {
            var sheet = WorkbookLook.Read(file, CultureInfo.GetCultureInfo("es-MX"), default)!.Sheets[0];
            Check(string.Join(",", Enumerable.Range(1, 5).Select(r => sheet.Cells[(r, 1)].Icon!.Level)) == "0,1,2,1,0" && sheet.Cells[(1, 1)].Icon!.Set == "3Arrows", "Icons: each value has its own");
            Check(sheet.Cells[(1, 2)].Icon is { Set: "3Stars", Level: 2, Alone: true }, "Icons: those that came later are read too");
            Check(sheet.Cells[(1, 7)].Spark is { Kind: "line", Values.Count: 4, Points.Count: 1 } && sheet.Cells[(2, 7)].Spark!.Kind == "column" && sheet.Cells[(3, 7)].Spark is not null, "Tiny charts: they take their numbers from their cells, also from another sheet");
        }

        var store = new IndexStore(Path.Combine(root, "scout.db"));
        store.ConfigureAccess([library]);
        await store.UpdatePathsAsync([deck, word, book], [library]);
        await With(store, deck, "sombra", "PowerPoint-sombras", async (_, _) => await Task.Delay(900));
        await With(store, word, "velocidad", "Word-formulas", async (_, _) => await Task.Delay(400));
        await With(store, book, "Equipo", "Excel-iconos", async (_, _) => await Task.Delay(400));
        var pictures = new OfficePictures(deck, default);
        Check(await pictures.LoadAsync("ppt/media/plano.emf") is System.Windows.Media.Imaging.BitmapSource { PixelWidth: > 1000 }, "Drawings: one made of lines is opened big enough");
    }

    static string OfficeLinks(params (string Id, string Kind, string Target)[] links) => "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">"
        + string.Concat(links.Select(l => $"<Relationship Id=\"{l.Id}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/{l.Kind}\" Target=\"{l.Target}\"/>")) + "</Relationships>";

    static void WriteShadows(string path)
    {
        static string Box(double x, double y, double w, double h) => $"<a:xfrm><a:off x=\"{(long)(x * 9525)}\" y=\"{(long)(y * 9525)}\"/><a:ext cx=\"{(long)(w * 9525)}\" cy=\"{(long)(h * 9525)}\"/></a:xfrm>";
        static string Card(double x, string text, string effect) => $"<p:sp><p:nvSpPr><p:cNvPr id=\"3\" name=\"y\"/><p:cNvSpPr/><p:nvPr/></p:nvSpPr><p:spPr>{Box(x, 140, 480, 200)}<a:prstGeom prst=\"roundRect\"><a:avLst/></a:prstGeom><a:solidFill><a:srgbClr val=\"FFFFFF\"/></a:solidFill><a:ln w=\"9525\"><a:solidFill><a:srgbClr val=\"D5DAE2\"/></a:solidFill></a:ln>{effect}</p:spPr><p:txBody><a:bodyPr anchor=\"ctr\"/><a:lstStyle/><a:p><a:pPr algn=\"ctr\"/><a:r><a:rPr sz=\"2800\"/><a:t>{text}</a:t></a:r></a:p></p:txBody></p:sp>";
        Zip(path,
            ("ppt/presentation.xml", $"<p:presentation xmlns:p=\"p\" {OfficeNames}><p:sldIdLst><p:sldId id=\"256\" r:id=\"s\"/></p:sldIdLst><p:sldSz cx=\"12192000\" cy=\"6858000\"/></p:presentation>"),
            ("ppt/_rels/presentation.xml.rels", OfficeLinks(("s", "slide", "slides/slide1.xml"))),
            ("ppt/slides/slide1.xml", $"<p:sld xmlns:p=\"p\" {OfficeNames}><p:cSld><p:bg><p:bgPr><a:solidFill><a:srgbClr val=\"EEF2F8\"/></a:solidFill></p:bgPr></p:bg><p:spTree>"
                + Card(100, "Con sombra", "<a:effectLst><a:outerShdw blurRad=\"152400\" dist=\"76200\" dir=\"2700000\"><a:srgbClr val=\"000000\"><a:alpha val=\"40000\"/></a:srgbClr></a:outerShdw></a:effectLst>") + Card(700, "Sin sombra", "<a:effectLst/>")
                + $"<p:pic><p:nvPicPr><p:cNvPr id=\"4\" name=\"plano\"/><p:cNvPicPr/><p:nvPr/></p:nvPicPr><p:blipFill><a:blip r:embed=\"e\"/></p:blipFill><p:spPr>{Box(400, 400, 480, 240)}<a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></p:spPr></p:pic>"
                + "</p:spTree></p:cSld></p:sld>"),
            ("ppt/slides/_rels/slide1.xml.rels", OfficeLinks(("e", "image", "../media/plano.emf"))));
        using var drawn = new MemoryStream();
        using (var screen = System.Drawing.Graphics.FromHwnd(IntPtr.Zero))
        {
            IntPtr device = screen.GetHdc();
            using var plan = new System.Drawing.Imaging.Metafile(drawn, device, new System.Drawing.Rectangle(0, 0, 400, 200), System.Drawing.Imaging.MetafileFrameUnit.Pixel, System.Drawing.Imaging.EmfType.EmfOnly);
            screen.ReleaseHdc(device);
            using var page = System.Drawing.Graphics.FromImage(plan);
            using var pen = new System.Drawing.Pen(System.Drawing.Color.FromArgb(0x1F, 0x4E, 0x79), 3);
            page.DrawRectangle(pen, 4, 4, 390, 190);
            page.DrawLine(pen, 4, 100, 394, 100);
            page.DrawEllipse(pen, 150, 50, 100, 100);
        }
        using var zip = ZipFile.Open(path, ZipArchiveMode.Update);
        using var into = zip.CreateEntry("ppt/media/plano.emf").Open();
        into.Write(drawn.ToArray());
    }

    static void WriteFormulas(string path)
    {
        const string names = "xmlns:w=\"w\" xmlns:m=\"m\" " + OfficeNames;
        static string M(string text) => $"<m:r><m:t>{text}</m:t></m:r>";
        static string Part(string name, string inner) => $"<m:{name}>{inner}</m:{name}>";
        static string P(string text, string more = "") => $"<w:p><w:pPr>{more}</w:pPr><w:r><w:t>{text}</w:t></w:r></w:p>";
        static string Row(int height, params string[] cells) => $"<w:tr>{(height > 0 ? $"<w:trPr><w:trHeight w:val=\"{height}\"/></w:trPr>" : "")}{string.Concat(cells.Select((c, i) => $"<w:tc><w:tcPr><w:tcW w:w=\"3100\" w:type=\"dxa\"/><w:vAlign w:val=\"{(i == 0 ? "center" : i == 1 ? "bottom" : "top")}\"/></w:tcPr>{P(c)}</w:tc>"))}</w:tr>";
        string root = Part("rad", "<m:radPr><m:degHide m:val=\"1\"/></m:radPr>" + Part("deg", "") + Part("e", Part("sSup", Part("e", M("b")) + Part("sup", M("2"))) + M("-4ac")));
        string quadratic = Part("oMathPara", Part("oMath", M("x=") + Part("f", Part("num", M("-b±") + root) + Part("den", M("2a")))));
        string mean = Part("oMath", M("v=") + Part("f", Part("num", M("1")) + Part("den", M("n"))) + Part("nary", "<m:naryPr><m:chr m:val=\"∑\"/></m:naryPr>" + Part("sub", M("i=1")) + Part("sup", M("n")) + Part("e", Part("sSub", Part("e", M("x")) + Part("sub", M("i"))))));
        string edge(string side) => $"<w:{side} w:val=\"single\" w:sz=\"4\" w:color=\"8EAADB\"/>";
        Zip(path,
            ("_rels/.rels", OfficeLinks()),
            ("word/document.xml", $"<w:document {names}><w:body>{P("La velocidad del agua se calcula así:")}<w:p>{quadratic}</w:p><w:p><w:r><w:t xml:space=\"preserve\">El promedio es </w:t></w:r>{mean}<w:r><w:t xml:space=\"preserve\"> con todas las lecturas.</w:t></w:r></w:p>"
                + $"<w:tbl><w:tblPr><w:tblBorders>{string.Concat(new[] { "top", "left", "bottom", "right", "insideH", "insideV" }.Select(edge))}</w:tblBorders></w:tblPr><w:tblGrid><w:gridCol w:w=\"3100\"/><w:gridCol w:w=\"3100\"/><w:gridCol w:w=\"3100\"/></w:tblGrid>{Row(0, "Nombre", "Firma", "Fecha")}{Row(1200, "Al centro", "Abajo", "Arriba")}{Row(900, "", "", "")}</w:tbl>"
                + "<w:sectPr><w:pgSz w:w=\"12240\" w:h=\"15840\"/></w:sectPr></w:body></w:document>"),
            ("word/_rels/document.xml.rels", OfficeLinks(("s", "styles", "styles.xml"))),
            ("word/styles.xml", $"<w:styles {names}><w:docDefaults><w:rPrDefault><w:rPr><w:sz w:val=\"24\"/></w:rPr></w:rPrDefault></w:docDefaults></w:styles>"));
    }

    static void WriteBoard(string path)
    {
        const string names = "xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:x14=\"x14\" xmlns:xm=\"xm\" " + OfficeNames;
        static string T(string place, string text) => $"<c r=\"{place}\" t=\"inlineStr\"><is><t>{text}</t></is></c>";
        static string Points(string type, params int[] limits) => string.Concat(limits.Select(l => $"<cfvo type=\"{type}\" val=\"{l}\"/>"));
        static string Tiny(string kind, string more, string from, string at) => $"<x14:sparklineGroup type=\"{kind}\" {more}><x14:colorSeries rgb=\"FF1F4E79\"/><x14:colorNegative rgb=\"FFD6453D\"/><x14:colorHigh rgb=\"FFE07B39\"/><x14:sparklines><x14:sparkline><xm:f>{from}</xm:f><xm:sqref>{at}</xm:sqref></x14:sparkline></x14:sparklines></x14:sparklineGroup>";
        double[][] values = [[12, 5, 10, 14, 9, 16], [55, 4, 8, -3, 6, -5], [98, 1, 20, 15, 11, 7], [60, 3, 5, 6, 7, 9], [8, 2, 9, 9, 4, 12]];
        string rows = "<row r=\"1\" ht=\"20\">" + T("A1", "Equipo") + T("B1", "Avance") + T("C1", "Nota") + T("D1", "Ene") + T("E1", "Feb") + T("F1", "Mar") + T("G1", "Abr") + T("H1", "Tendencia") + "</row>"
            + string.Concat(values.Select((v, i) => $"<row r=\"{i + 2}\" ht=\"24\">{T("A" + (i + 2), "Equipo " + (i + 1))}{string.Concat(v.Select((n, c) => $"<c r=\"{(char)('B' + c)}{i + 2}\"><v>{n.ToString(CultureInfo.InvariantCulture)}</v></c>"))}</row>"));
        Zip(path,
            ("xl/workbook.xml", $"<workbook {names}><sheets><sheet name=\"Tablero\" sheetId=\"1\" r:id=\"a\"/><sheet name=\"Datos de 2026\" sheetId=\"2\" r:id=\"b\"/></sheets></workbook>"),
            ("xl/_rels/workbook.xml.rels", OfficeLinks(("a", "worksheet", "worksheets/sheet1.xml"), ("b", "worksheet", "worksheets/sheet2.xml"), ("s", "styles", "styles.xml"))),
            ("xl/styles.xml", $"<styleSheet {names}><fonts><font><sz val=\"11\"/><name val=\"Segoe UI\"/></font></fonts><fills><fill/></fills><borders><border/></borders><cellXfs><xf/></cellXfs></styleSheet>"),
            ("xl/worksheets/sheet1.xml", $"<worksheet {names}><cols><col min=\"1\" max=\"1\" width=\"14\"/><col min=\"8\" max=\"8\" width=\"24\"/></cols><sheetData>{rows}</sheetData>"
                + $"<conditionalFormatting sqref=\"B2:B6\"><cfRule type=\"iconSet\" priority=\"1\"><iconSet iconSet=\"3Arrows\">{Points("percent", 0, 33, 67)}</iconSet></cfRule></conditionalFormatting>"
                + "<extLst><ext><x14:conditionalFormattings><x14:conditionalFormatting><x14:cfRule type=\"iconSet\" priority=\"2\"><x14:iconSet iconSet=\"3Stars\" showValue=\"0\">" + string.Concat(new[] { 0, 3, 5 }.Select(l => $"<x14:cfvo type=\"num\"><xm:f>{l}</xm:f></x14:cfvo>")) + "</x14:iconSet></x14:cfRule><xm:sqref>C2:C6</xm:sqref></x14:conditionalFormatting></x14:conditionalFormattings></ext>"
                + "<ext><x14:sparklineGroups>" + Tiny("line", "high=\"1\"", "Tablero!D2:G2", "H2") + Tiny("column", "negative=\"1\"", "Tablero!D3:G3", "H3") + Tiny("column", "", "'Datos de 2026'!A1:F1", "H4") + Tiny("stacked", "negative=\"1\"", "Tablero!D3:G3", "H5") + Tiny("line", "markers=\"1\"", "Tablero!D6:G6", "H6") + "</x14:sparklineGroups></ext></extLst></worksheet>"),
            ("xl/worksheets/sheet2.xml", $"<worksheet {names}><sheetData><row r=\"1\">{string.Concat(new[] { 3, 7, 5, 9, 12, 8 }.Select((n, c) => $"<c r=\"{(char)('A' + c)}1\"><v>{n}</v></c>"))}</row></sheetData></worksheet>"));
    }
}
