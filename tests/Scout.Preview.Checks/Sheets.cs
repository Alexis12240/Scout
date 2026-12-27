using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Scout;
using Scout.Core;

internal static partial class Program
{
    /// <summary>A book of Excel as it looks: formats, colours, sizes, tables and charts, with cells that can be found and copied.</summary>
    static async Task Sheets(string root)
    {
        var mexico = CultureInfo.GetCultureInfo("es-MX");
        foreach (var (value, format, expected) in new[]
        {
            (1234.5, "$#,##0.00", "$1,234.50"), (-1234.5, "#,##0.00;[Red](#,##0.00)", "(1,234.50)"), (0.453, "0%", "45%"), (46382d, "dd/mm/yyyy", "26/12/2026"), (46382.36, "h:mm AM/PM", "8:38 a. m."), (1.5, "[h]:mm", "36:00"),
            (0d, "#,##0.00;-#,##0.00;\"-\"", "-"), (1234567d, "0.0,,\"M\"", "1.2M"), (5d, "000", "005"), (0.1 + 0.2, "General", "0.3"), (12d, "[$€-2] #,##0", "€ 12"), (3d, "[<5]\"bajo\";\"alto\"", "bajo"), (45.5, "mm:ss", "00:00")
        }) Check(NumberLook.Write(value, format, false, mexico).Text is var written && (written == expected), $"Numbers: {value.ToString(CultureInfo.InvariantCulture)} with {format} is {expected}, {written}");

        string library = Path.Combine(root, "library"), path = Path.Combine(library, "presupuesto.xlsx");
        WriteBudget(path);
        WorkbookLook book;
        using (var file = File.OpenRead(path)) book = WorkbookLook.Read(file, mexico, default)!;
        var costs = book.Sheets[0];
        Check(string.Join("|", book.Sheets.Select(s => s.Name)) == "Gastos|Equipo", "Sheets: a hidden sheet is not shown");
        Check(costs.Columns[0] == 180 && costs.Rows[0] == 32 && costs is { FixedRows: 2, FixedColumns: 1 }, $"Sheets: columns and rows have their size, {costs.Columns[0]} × {costs.Rows[0]}");
        Check(costs.Cells[(0, 0)].Look is { Bold: true, Color: { R: 0x17, G: 0x32, B: 0x5F } } && costs.Joined.Single() == (0, 0, 0, 4), "Sheets: a title keeps its letters and its joined cells");
        Check(costs.Cells[(2, 1)] is { Text: "$4,200.00", Raw: "4200" } && costs.Cells[(3, 1)].Look.Color is { R: 255, G: 0 } && costs.Cells[(2, 4)] is { Text: "100%", Bar: 1 } && costs.Cells[(4, 4)].Bar is > 0.44 and < 0.46, "Sheets: money, negative numbers, percentages and data bars");
        Check(book.Sheets[1].Cells[(0, 0)].Look is { Bold: true, Fill: { R: 0x2B }, Color.R: 255 } && book.Sheets[1].Cells[(1, 0)].Look.Fill is not null && book.Sheets[1].Cells[(2, 0)].Look.Fill is null, "Sheets: a table takes its colours from the theme");
        Check(costs.Figures.Single() is { Chart.Kind: "bar", Width: > 300 }, "Sheets: the charts are in their place");

        var store = new IndexStore(Path.Combine(root, "scout.db"));
        store.ConfigureAccess([library]);
        await store.UpdatePathsAsync([path], [library]);
        string copied = "";
        SheetBoard.Copied = text => copied = text;
        await With(store, path, "medición", "Excel-hoja", async (view, find) =>
        {
            SheetBoard Board() => Visuals((Grid)view.FindName("SheetGridHost")).OfType<SheetBoard>().Single();
            await Task.Delay(200);
            Check(Count(find) == "1 de 4", "Sheets: every cell with the word is a match, " + Count(find));
            Check(Board().Lit.Current == (4, 0) && Board().Lit.Matches >= 1, "Sheets: the first one is marked, " + Board().Lit);
            Save((FrameworkElement)view.Parent, "Excel-hoja-1");
            Board().Choose(2, 0, 4, 2); await Settle();
            Save((FrameworkElement)view.Parent, "Excel-hoja-seleccion");
            string expected = "Sensores\t$4,200.00\t$0.00" + Environment.NewLine + "Gabinete\t-$350.50\t$2,800.00" + Environment.NewLine + "Medición del agua\t$6,000.00\t$6,000.00";
            Check(Board().SelectedText == expected, "Sheets: the chosen cells keep their columns, " + Board().SelectedText.Replace("\t", "|").Replace(Environment.NewLine, "/"));
            Board().ContextMenu.Items.OfType<MenuItem>().First().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Check(copied == expected, "Sheets: and the menu puts them in the clipboard");
            Board().Choose(0, 0, 0, 0);
            Check(Board().SelectedText.StartsWith("Gastos del proyecto 2026"), "Sheets: joined cells are chosen whole");
            Press(view, Key.F3); await Settle();
            Check(Count(find) == "2 de 4" && Board().Lit.Current == (59, 0) && Board().VerticalOffset > 400, "Sheets: a match far down is brought to the view, " + Board().VerticalOffset);
            Save((FrameworkElement)view.Parent, "Excel-hoja-abajo");
            Press(view, Key.F3); await Settle();
            Check(Board().HorizontalOffset > 0, "Sheets: and one at the side too");
            Press(view, Key.F3); await Settle();
            Check(Count(find) == "4 de 4" && ((StackPanel)view.FindName("SheetTabsPanel")).Children.OfType<Button>().Last().FontWeight == FontWeights.SemiBold, "Sheets: the next one opens its own sheet");
            Save((FrameworkElement)view.Parent, "Excel-hoja-tabla");
            await Write(find, "4200");
            Check(Count(find) == "1 de 1", "Sheets: a number is found without its money sign or its commas, " + Count(find));
        });
    }

    static void WriteBudget(string path)
    {
        const string names = "xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"";
        const string kinds = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/";
        static string Links(params (string Id, string Kind, string Target)[] links) => "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" + string.Concat(links.Select(l => $"<Relationship Id=\"{l.Id}\" Type=\"{kinds}{l.Kind}\" Target=\"{l.Target}\"/>")) + "</Relationships>";
        static string T(string place, string text, int style = 0) => $"<c r=\"{place}\" s=\"{style}\" t=\"inlineStr\"><is><t>{text}</t></is></c>";
        static string N(string place, double value, int style) => $"<c r=\"{place}\" s=\"{style}\"><v>{value.ToString(CultureInfo.InvariantCulture)}</v></c>";
        static string Row(int number, string more, params string[] cells) => $"<row r=\"{number}\"{more}>{string.Concat(cells)}</row>";
        static string Cost(int row, string name, double a, double b, double date, double done) => Row(row, "", T("A" + row, name, 6), N("B" + row, a, 3), N("C" + row, b, 3), N("D" + row, date, 4), N("E" + row, done, 5));
        string filler = string.Concat(Enumerable.Range(9, 60).Select(r => r == 60 ? Row(r, "", T("A60", "Otra medición"), T("Z60", "Medición de lado")) : Row(r, "", T("A" + r, "Renglón " + r), N("B" + r, r * 12.5, 3))));
        string sheet = $"<worksheet {names}><sheetViews><sheetView><pane xSplit=\"1\" ySplit=\"2\" state=\"frozen\"/></sheetView></sheetViews><sheetFormatPr defaultRowHeight=\"15\"/><cols><col min=\"1\" max=\"1\" width=\"25.7109375\"/><col min=\"2\" max=\"4\" width=\"14.7109375\"/></cols><sheetData>"
            + Row(1, " ht=\"24\" customHeight=\"1\"", T("A1", "Gastos del proyecto 2026", 1)) + Row(2, "", T("A2", "Concepto", 2), T("B2", "Enero", 2), T("C2", "Febrero", 2), T("D2", "Entrega", 2), T("E2", "Avance", 2))
            + Cost(3, "Sensores", 4200, 0, 46030, 1) + Cost(4, "Gabinete", -350.5, 2800, 46062, 0.8) + Cost(5, "Medición del agua", 6000, 6000, 46095, 0.45)
            + Row(6, "", T("A6", "Total", 7), N("B6", 9849.5, 8), N("C6", 8800, 8), T("D6", "", 7), T("E6", "", 7)) + filler
            + "</sheetData><mergeCells><mergeCell ref=\"A1:E1\"/></mergeCells><conditionalFormatting sqref=\"E3:E5\"><cfRule type=\"dataBar\" priority=\"1\"><dataBar><cfvo type=\"num\" val=\"0\"/><cfvo type=\"num\" val=\"1\"/><color rgb=\"FF63BE7B\"/></dataBar></cfRule></conditionalFormatting><drawing r:id=\"d\"/></worksheet>";
        string team = $"<worksheet {names}><cols><col min=\"1\" max=\"2\" width=\"24.7109375\"/></cols><sheetData>" + Row(1, "", T("A1", "Persona"), T("B1", "Tarea")) + Row(2, "", T("A2", "Ana"), T("B2", "Equipo de medición")) + Row(3, "", T("A3", "Luis"), T("B3", "Cableado")) + Row(4, "", T("A4", "Marta"), T("B4", "Informe")) + "</sheetData></worksheet>";
        string styles = "<numFmts><numFmt numFmtId=\"164\" formatCode=\"&quot;$&quot;#,##0.00;[Red]-&quot;$&quot;#,##0.00\"/><numFmt numFmtId=\"165\" formatCode=\"d mmm yyyy\"/></numFmts>"
            + "<fonts><font><sz val=\"11\"/><color theme=\"1\"/><name val=\"Segoe UI\"/></font><font><b/><sz val=\"15\"/><color rgb=\"FF17325F\"/><name val=\"Segoe UI\"/></font><font><b/><sz val=\"11\"/><color theme=\"0\"/><name val=\"Segoe UI\"/></font><font><b/><sz val=\"11\"/><color theme=\"1\"/><name val=\"Segoe UI\"/></font></fonts>"
            + "<fills><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill><fill><patternFill patternType=\"solid\"><fgColor rgb=\"FF1F4E79\"/></patternFill></fill><fill><patternFill patternType=\"solid\"><fgColor theme=\"4\" tint=\"0.8\"/></patternFill></fill></fills>"
            + "<borders><border/><border><top style=\"medium\"><color rgb=\"FF1F4E79\"/></top></border></borders>"
            + "<cellXfs><xf/><xf fontId=\"1\"><alignment vertical=\"center\"/></xf><xf fontId=\"2\" fillId=\"2\"><alignment horizontal=\"center\"/></xf><xf numFmtId=\"164\"/><xf numFmtId=\"165\"><alignment horizontal=\"center\"/></xf><xf numFmtId=\"9\"/><xf/><xf fontId=\"3\" fillId=\"3\" borderId=\"1\"/><xf numFmtId=\"164\" fontId=\"3\" fillId=\"3\" borderId=\"1\"/></cellXfs>";
        static string Points(string tag, string cache, params string[] values) => $"<c:{tag}><c:{cache}><c:ptCount val=\"{values.Length}\"/>{string.Concat(values.Select((v, i) => $"<c:pt idx=\"{i}\"><c:v>{v}</c:v></c:pt>"))}</c:{cache}></c:{tag}>";
        static string Shade(string name, string rgb) => $"<a:{name}><a:srgbClr val=\"{rgb}\"/></a:{name}>";
        Zip(path,
            ("xl/workbook.xml", $"<workbook {names}><sheets><sheet name=\"Gastos\" sheetId=\"1\" r:id=\"a\"/><sheet name=\"Oculta\" sheetId=\"2\" state=\"hidden\" r:id=\"a\"/><sheet name=\"Equipo\" sheetId=\"3\" r:id=\"b\"/></sheets></workbook>"),
            ("xl/_rels/workbook.xml.rels", Links(("a", "worksheet", "worksheets/sheet1.xml"), ("b", "worksheet", "worksheets/sheet2.xml"), ("s", "styles", "styles.xml"), ("t", "theme", "theme/theme1.xml"))),
            ("xl/styles.xml", $"<styleSheet {names}>{styles}</styleSheet>"),
            ("xl/theme/theme1.xml", $"<a:theme xmlns:a=\"a\"><a:themeElements><a:clrScheme name=\"x\">{Shade("dk1", "222222")}{Shade("lt1", "FFFFFF")}{Shade("dk2", "17325F")}{Shade("lt2", "EEF2F8")}{Shade("accent1", "2B5AA0")}{Shade("accent2", "ED7D31")}</a:clrScheme></a:themeElements></a:theme>"),
            ("xl/worksheets/sheet1.xml", sheet), ("xl/worksheets/sheet2.xml", team),
            ("xl/worksheets/_rels/sheet1.xml.rels", Links(("d", "drawing", "../drawings/drawing1.xml"))),
            ("xl/worksheets/_rels/sheet2.xml.rels", Links(("t", "table", "../tables/table1.xml"))),
            ("xl/tables/table1.xml", $"<table {names} ref=\"A1:B4\"><tableStyleInfo name=\"TableStyleMedium2\" showRowStripes=\"1\"/></table>"),
            ("xl/drawings/drawing1.xml", "<d:wsDr xmlns:d=\"d\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><d:twoCellAnchor><d:from><d:col>1</d:col><d:colOff>0</d:colOff><d:row>7</d:row><d:rowOff>0</d:rowOff></d:from><d:to><d:col>5</d:col><d:colOff>0</d:colOff><d:row>19</d:row><d:rowOff>0</d:rowOff></d:to><d:graphicFrame><c:chart xmlns:c=\"c\" r:id=\"c\"/></d:graphicFrame></d:twoCellAnchor></d:wsDr>"),
            ("xl/drawings/_rels/drawing1.xml.rels", Links(("c", "chart", "../charts/chart1.xml"))),
            ("xl/charts/chart1.xml", $"<c:chartSpace xmlns:c=\"c\"><c:chart><c:plotArea><c:barChart><c:barDir val=\"col\"/><c:ser>{Points("tx", "strCache", "Enero")}{Points("cat", "strCache", "Sensores", "Gabinete", "Agua")}{Points("val", "numCache", "4200", "0", "6000")}</c:ser><c:ser>{Points("tx", "strCache", "Febrero")}{Points("val", "numCache", "0", "2800", "6000")}</c:ser></c:barChart></c:plotArea><c:legend><c:legendPos val=\"b\"/></c:legend></c:chart></c:chartSpace>"));
    }
}
