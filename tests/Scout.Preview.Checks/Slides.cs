using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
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
    /// <summary>The slides as they look: places, colours, fonts, pictures, tables, charts and what can be copied of them.</summary>
    static async Task Slides(string root)
    {
        string library = Path.Combine(root, "library"), path = Path.Combine(library, "proyecto.pptx"), bare = Path.Combine(library, "apuntes.pptx");
        WriteDeck(path);
        WriteSlides(bare);
        SlideDeck deck;
        using (var file = File.OpenRead(path)) deck = SlideDeck.Read(file, 200, default)!;
        Check(deck.Width == 1280 && deck.Height == 720 && deck.Slides.Count == 6, "Slides: the size and the number of the presentation are read");
        Check(string.Join(",", deck.Slides.Select(s => s.FileNumber)) == "2,1,3,4,5,6", "Slides: they go in the order of the presentation, not in that of its files");
        Check(deck.Slides[0].Background is GradientPaint { Stops.Count: 2 }, "Slides: a slide has its own background");
        var title = deck.Slides[1].Shapes.First(s => s.Text?.Paragraphs[0].Text == "Resultados de la medición");
        Check(title is { X: 64, Y: 40, Width: 1152 } && title.Text!.Paragraphs[0].Runs[0] is { Size: > 53 and < 54, Bold: true, Color: { R: 0x17, G: 0x32, B: 0x5F }, Font: "Segoe UI Semibold" }, "Slides: a title takes its place from the layout, and its letters from the master and the theme");
        var body = deck.Slides[1].Shapes.First(s => s.Text?.Paragraphs[0].Text == "Tres pruebas completas").Text!;
        Check(body.Paragraphs[0].Bullet == "•" && body.Paragraphs[2].Bullet == "–" && body.Paragraphs[2].Left > body.Paragraphs[0].Left, "Slides: each level has its mark and its margin");
        Check(deck.Slides[1].Shapes.Any(s => s.Chart is { Kind: "bar", Series.Count: 2 }) && deck.Slides[2].Shapes.Any(s => s.Fill is PicturePaint) && deck.Slides[3].Shapes.Any(s => s.Table is { Cells.Count: 5 }), "Slides: charts, pictures and tables are read");
        var inner = deck.Slides[2].Shapes.First(s => s.Text?.Paragraphs[0].Text == "Dentro del grupo");
        Check(Math.Abs(inner.X - 900) < 1 && Math.Abs(inner.Width - 200) < 1, "Slides: what is in a group is put where the group is, " + inner.X);
        using (var file = File.OpenRead(bare)) Check(SlideDeck.Read(file, 200, default) is null, "Slides: a file that does not say how it looks is not guessed");

        var store = new IndexStore(Path.Combine(root, "scout.db"));
        store.ConfigureAccess([library]);
        await store.UpdatePathsAsync([path, bare], [library]);
        string copied = "";
        SlideSelection.Copied = text => copied = text;
        await With(store, path, "medición", "Diapositivas", async (view, find) =>
        {
            var cards = (ListBox)view.FindName("SlidesScroller");
            Canvas Slide(int index) => Visuals(cards.ItemContainerGenerator.ContainerFromIndex(index)).OfType<Canvas>().First(c => c.Width == 1280);
            await Until(() => ((ListBox)view.FindName("SlideThumbs")).ItemsSource.Cast<object>().Take(3).All(t => t.GetType().GetProperty("Picture")!.GetValue(t) is ImageSource), "Slides: the small ones are drawn too");
            Check(Count(find) == "1 de 4", "Slides: every match is counted, also in tables and notes, " + Count(find));
            Check((string)((Button)view.FindName("SlideLabel")).Content == "Diapositiva 2 de 6", "Slides: it opens where the word is");
            var strong = Visuals(Slide(1)).OfType<TextBlock>().SelectMany(t => t.Inlines.OfType<Run>()).Single(r => IsAmber(r.Background, 0xD9));
            Check(strong.Text == "medición", "Slides: the match is amber on the slide itself");
            double top = Slide(1).TransformToAncestor(cards).Transform(new Point()).Y;
            Check(Math.Abs(top) < 12, $"Slides: the slide of the match is seen whole, from {top:0}");
            Save((FrameworkElement)view.Parent, "Diapositiva-2");
            Press(view, Key.F3); await Settle();
            Check(strong.Foreground is SolidColorBrush { Color: { R: 0x17, G: 0x32, B: 0x5F } } && IsAmber(strong.Background, 0x59), "Slides: a match that is left has its own colour again");

            var chosen = (SlideSelection)view.GetType().GetField("slideSelection", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(view)!;
            Check(chosen is null, "Slides: nothing is selected until it is asked for");
            foreach (int index in new[] { 0, 2, 3, 4, 5 })
            {
                Call(view, "JumpToSlideIndex", index); await Settle();
                await Task.Delay(300);
                Save((FrameworkElement)view.Parent, "Diapositiva-" + (index + 1));
            }
            Call(view, "JumpToSlideIndex", 3); await Settle();
            var table = Slide(3);
            table.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
            chosen = (SlideSelection)view.GetType().GetField("slideSelection", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(view)!;
            Check(chosen is not null, "Slides: a press takes the selection");
            chosen!.All(); await Settle();
            Check(chosen.Text.Contains("Costos" + Environment.NewLine) && chosen.Text.Contains("Sensores\t$4,200\t$0\t$1,150" + Environment.NewLine), "Slides: a table is copied with its columns, " + chosen.Text.Replace("\t", "|").Replace(Environment.NewLine, "/"));
            Save((FrameworkElement)view.Parent, "Diapositiva-seleccion");
            table.ContextMenu.Items.OfType<MenuItem>().First().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Check(copied == chosen.Text && copied.Length > 0, "Slides: and the menu puts it in the clipboard");
            var words = Visuals(table).OfType<TextBlock>().First(t => t.Text == "Costos" || new TextRange(t.ContentStart, t.ContentEnd).Text == "Costos");
            chosen.Choose(words, 1, words, 4); await Settle();
            Check(chosen.Text == "ost", "Slides: a few letters can be chosen, " + chosen.Text);
            chosen.Clear();
            Check(chosen.Text == "", "Slides: and left");
        });
        await With(store, bare, "medición", "Diapositivas-solo-texto", (view, find) =>
        {
            Check(Count(find) == "1 de 3" && ((ListBox)view.FindName("SlidesScroller")).Items.Count == 6, "Slides: without its looks, the text of the file is still read");
            return Task.CompletedTask;
        });
    }

    static void WriteDeck(string path)
    {
        const string names = "xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" xmlns:p=\"http://schemas.openxmlformats.org/presentationml/2006/main\"";
        const string kinds = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/";
        static long E(double pixels) => (long)Math.Round(pixels * 9525);
        static string Links(params (string Id, string Kind, string Target)[] links) => "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" + string.Concat(links.Select(l => $"<Relationship Id=\"{l.Id}\" Type=\"{kinds}{l.Kind}\" Target=\"{l.Target}\"/>")) + "</Relationships>";
        static string Box(double x, double y, double w, double h, string more = "") => $"<a:xfrm{more}><a:off x=\"{E(x)}\" y=\"{E(y)}\"/><a:ext cx=\"{E(w)}\" cy=\"{E(h)}\"/></a:xfrm>";
        static string P(string text, int level = 0, string letters = "", string paragraph = "") => $"<a:p><a:pPr lvl=\"{level}\"{paragraph}/><a:r><a:rPr{(letters.StartsWith('<') ? ">" + letters + "</a:rPr>" : letters + "/>")}<a:t>{text}</a:t></a:r></a:p>";
        static string Holder(string kind, string text, string box = "") => $"<p:sp><p:nvSpPr><p:cNvPr id=\"2\" name=\"x\"/><p:cNvSpPr/><p:nvPr><p:ph {kind}/></p:nvPr></p:nvSpPr><p:spPr>{box}</p:spPr><p:txBody><a:bodyPr/><a:lstStyle/>{text}</p:txBody></p:sp>";
        static string Shape(string kind, string box, string paint, string text) => $"<p:sp><p:nvSpPr><p:cNvPr id=\"3\" name=\"y\"/><p:cNvSpPr/><p:nvPr/></p:nvSpPr><p:spPr>{box}<a:prstGeom prst=\"{kind}\"><a:avLst/></a:prstGeom>{paint}</p:spPr><p:txBody><a:bodyPr anchor=\"ctr\"/><a:lstStyle/>{text}</p:txBody></p:sp>";
        static string Fill(string color) => $"<a:solidFill><a:schemeClr val=\"{color}\"/></a:solidFill>";
        static string Tree(string shapes, string background = "") => $"<p:cSld>{background}<p:spTree><p:nvGrpSpPr><p:cNvPr id=\"1\" name=\"\"/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr><p:grpSpPr/>{shapes}</p:spTree></p:cSld>";
        static string Slide(string shapes, string background = "") => $"<p:sld {names}>{Tree(shapes, background)}</p:sld>";
        static string Graph(string box, string id) => $"<p:graphicFrame><p:nvGraphicFramePr><p:cNvPr id=\"5\" name=\"g\"/><p:cNvGraphicFramePr/><p:nvPr/></p:nvGraphicFramePr>{box.Replace("a:xfrm", "p:xfrm")}<a:graphic><a:graphicData uri=\"c\"><c:chart xmlns:c=\"http://schemas.openxmlformats.org/drawingml/2006/chart\" r:id=\"{id}\"/></a:graphicData></a:graphic></p:graphicFrame>";
        static string Points(string tag, string cache, params string[] values) => $"<c:{tag}><c:x><c:{cache}><c:ptCount val=\"{values.Length}\"/>{string.Concat(values.Select((v, i) => $"<c:pt idx=\"{i}\"><c:v>{v}</c:v></c:pt>"))}</c:{cache}></c:x></c:{tag}>";
        static string Series(string name, string[] categories, params string[] values) => $"<c:ser>{Points("tx", "strCache", name)}{Points("cat", "strCache", categories)}{Points("val", "numCache", values)}</c:ser>";
        static string Chart(string plot, string title = "") => $"<c:chartSpace xmlns:c=\"http://schemas.openxmlformats.org/drawingml/2006/chart\" {names}><c:chart>{(title.Length > 0 ? $"<c:title><c:tx><c:rich><a:p><a:r><a:t>{title}</a:t></a:r></a:p></c:rich></c:tx></c:title>" : "")}<c:plotArea>{plot}</c:plotArea><c:legend><c:legendPos val=\"b\"/></c:legend></c:chart></c:chartSpace>";
        static string Cell(string text) => $"<a:tc><a:txBody><a:bodyPr/><a:lstStyle/><a:p><a:r><a:t>{text}</a:t></a:r></a:p></a:txBody><a:tcPr anchor=\"ctr\"/></a:tc>";
        string[] months = ["Ene", "Feb", "Mar", "Abr"];
        string Color(string name, string rgb) => $"<a:{name}><a:srgbClr val=\"{rgb}\"/></a:{name}>";
        string plainFill = "<a:solidFill><a:schemeClr val=\"phClr\"/></a:solidFill>", bar = $"<p:sp><p:nvSpPr><p:cNvPr id=\"9\" name=\"raya\"/><p:cNvSpPr/><p:nvPr/></p:nvSpPr><p:spPr>{Box(64, 132, 90, 6)}<a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom>{Fill("accent2")}</p:spPr></p:sp>";

        Zip(path,
            ("ppt/presentation.xml", $"<p:presentation {names}><p:sldIdLst>{string.Concat(new[] { 2, 1, 3, 4, 5, 6 }.Select(i => $"<p:sldId id=\"{255 + i}\" r:id=\"s{i}\"/>"))}</p:sldIdLst><p:sldSz cx=\"12192000\" cy=\"6858000\"/></p:presentation>"),
            ("ppt/_rels/presentation.xml.rels", Links([.. Enumerable.Range(1, 6).Select(i => ("s" + i, "slide", $"slides/slide{i}.xml"))])),
            ("ppt/theme/theme1.xml", $"<a:theme {names}><a:themeElements><a:clrScheme name=\"x\">{Color("dk1", "222222")}{Color("lt1", "FFFFFF")}{Color("dk2", "17325F")}{Color("lt2", "EEF2F8")}{Color("accent1", "2B5AA0")}{Color("accent2", "ED7D31")}{Color("accent3", "7A9ED6")}{Color("accent4", "F2B705")}{Color("accent5", "3E8E7E")}{Color("accent6", "8C6BB1")}</a:clrScheme><a:fontScheme name=\"x\"><a:majorFont><a:latin typeface=\"Segoe UI Semibold\"/></a:majorFont><a:minorFont><a:latin typeface=\"Segoe UI\"/></a:minorFont></a:fontScheme><a:fmtScheme name=\"x\"><a:fillStyleLst>{plainFill}{plainFill}{plainFill}</a:fillStyleLst><a:lnStyleLst><a:ln w=\"9525\">{plainFill}</a:ln></a:lnStyleLst><a:bgFillStyleLst>{plainFill}</a:bgFillStyleLst></a:fmtScheme></a:themeElements></a:theme>"),
            ("ppt/slideMasters/slideMaster1.xml", $"<p:sldMaster {names}>{Tree(Holder("type=\"title\"", P("Título"), Box(64, 40, 1152, 90)) + Holder("type=\"body\" idx=\"1\"", P("Texto"), Box(64, 170, 1152, 480)), "<p:bg><p:bgRef idx=\"1001\"><a:schemeClr val=\"bg1\"/></p:bgRef></p:bg>")}<p:clrMap bg1=\"lt1\" tx1=\"dk1\" bg2=\"lt2\" tx2=\"dk2\" accent1=\"accent1\" accent2=\"accent2\" accent3=\"accent3\" accent4=\"accent4\" accent5=\"accent5\" accent6=\"accent6\"/><p:txStyles><p:titleStyle><a:lvl1pPr><a:defRPr sz=\"4000\" b=\"1\">{Fill("tx2")}<a:latin typeface=\"+mj-lt\"/></a:defRPr></a:lvl1pPr></p:titleStyle><p:bodyStyle><a:lvl1pPr marL=\"342900\" indent=\"-342900\"><a:spcBef><a:spcPct val=\"30000\"/></a:spcBef><a:buChar char=\"•\"/><a:defRPr sz=\"2400\">{Fill("tx1")}<a:latin typeface=\"+mn-lt\"/></a:defRPr></a:lvl1pPr><a:lvl2pPr marL=\"742950\" indent=\"-285750\"><a:buChar char=\"–\"/><a:defRPr sz=\"2000\">{Fill("tx1")}<a:latin typeface=\"+mn-lt\"/></a:defRPr></a:lvl2pPr></p:bodyStyle></p:txStyles></p:sldMaster>"),
            ("ppt/slideMasters/_rels/slideMaster1.xml.rels", Links(("t", "theme", "../theme/theme1.xml"))),
            ("ppt/slideLayouts/slideLayout1.xml", $"<p:sldLayout {names}>{Tree(Holder("type=\"title\"", P("Título")) + Holder("idx=\"1\"", P("Texto")) + bar)}</p:sldLayout>"),
            ("ppt/slideLayouts/slideLayout2.xml", $"<p:sldLayout {names}>{Tree(Holder("type=\"title\"", P("Título")) + Holder("idx=\"1\"", P("Texto")))}</p:sldLayout>"),
            ("ppt/slideLayouts/_rels/slideLayout1.xml.rels", Links(("m", "slideMaster", "../slideMasters/slideMaster1.xml"))),
            ("ppt/slideLayouts/_rels/slideLayout2.xml.rels", Links(("m", "slideMaster", "../slideMasters/slideMaster1.xml"))),
            ("ppt/slides/slide2.xml", Slide(Holder("type=\"title\"", P("Avance del proyecto", 0, "<a:solidFill><a:srgbClr val=\"FFFFFF\"/></a:solidFill>"), Box(110, 250, 1000, 100)) + Shape("rect", Box(110, 360, 120, 8), Fill("accent2"), "<a:p/>") + Shape("rect", Box(102, 380, 900, 60), "<a:noFill/>", P("Residencia profesional, diciembre de 2026", 0, "<a:solidFill><a:srgbClr val=\"CFDCF2\"/></a:solidFill>")),
                "<p:bg><p:bgPr><a:gradFill><a:gsLst><a:gs pos=\"0\"><a:srgbClr val=\"17325F\"/></a:gs><a:gs pos=\"100000\"><a:srgbClr val=\"2B5AA0\"/></a:gs></a:gsLst><a:lin ang=\"1800000\"/></a:gradFill></p:bgPr></p:bg>")),
            ("ppt/slides/slide1.xml", Slide(Holder("type=\"title\"", P("Resultados de la medición")) + Holder("idx=\"1\"", P("Tres pruebas completas") + P("Sin fugas en la bomba") + P("Revisada dos veces", 1) + P("Falta revisar el sensor") + P("Siguiente reunión: 8 de enero"), Box(64, 170, 560, 460)) + Graph(Box(660, 170, 556, 460), "c"))),
            ("ppt/slides/slide3.xml", Slide(Holder("type=\"title\"", P("Cómo funciona"))
                + Shape("roundRect", Box(64, 190, 220, 120), Fill("accent1"), P("Medir", 0, "<a:solidFill><a:srgbClr val=\"FFFFFF\"/></a:solidFill>", " algn=\"ctr\"")) + Shape("rightArrow", Box(304, 215, 100, 70), Fill("accent3"), "<a:p/>")
                + Shape("ellipse", Box(424, 180, 220, 140, " rot=\"-600000\""), Fill("accent2"), P("Revisar", 0, "<a:solidFill><a:srgbClr val=\"FFFFFF\"/></a:solidFill>", " algn=\"ctr\"")) + Shape("chevron", Box(664, 190, 200, 120), Fill("accent5"), P("Listo", 0, "<a:solidFill><a:srgbClr val=\"FFFFFF\"/></a:solidFill>", " algn=\"ctr\""))
                + $"<p:pic><p:nvPicPr><p:cNvPr id=\"4\" name=\"foto\"/><p:cNvPicPr/><p:nvPr/></p:nvPicPr><p:blipFill><a:blip r:embed=\"f\"/><a:srcRect t=\"10000\" b=\"10000\"/></p:blipFill><p:spPr>{Box(64, 360, 460, 288)}<a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></p:spPr></p:pic>"
                + $"<p:cxnSp><p:nvCxnSpPr><p:cNvPr id=\"7\" name=\"l\"/><p:cNvCxnSpPr/><p:nvPr/></p:nvCxnSpPr><p:spPr>{Box(560, 420, 240, 120)}<a:prstGeom prst=\"bentConnector3\"><a:avLst/></a:prstGeom><a:ln w=\"28575\">{Fill("tx2")}<a:tailEnd type=\"triangle\"/></a:ln></p:spPr></p:cxnSp>"
                + $"<p:grpSp><p:nvGrpSpPr><p:cNvPr id=\"8\" name=\"g\"/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr><p:grpSpPr><a:xfrm><a:off x=\"{E(860)}\" y=\"{E(400)}\"/><a:ext cx=\"{E(360)}\" cy=\"{E(240)}\"/><a:chOff x=\"0\" y=\"0\"/><a:chExt cx=\"{E(180)}\" cy=\"{E(120)}\"/></a:xfrm></p:grpSpPr>"
                + Shape("rect", Box(0, 0, 180, 120), Fill("bg2"), "<a:p/>") + Shape("roundRect", Box(20, 30, 100, 60), Fill("accent6"), P("Dentro del grupo", 0, "<a:solidFill><a:srgbClr val=\"FFFFFF\"/></a:solidFill>", " algn=\"ctr\"")) + "</p:grpSp>")),
            ("ppt/slides/slide4.xml", Slide(Holder("type=\"title\"", P("Costos")) + $"<p:graphicFrame><p:nvGraphicFramePr><p:cNvPr id=\"6\" name=\"t\"/><p:cNvGraphicFramePr/><p:nvPr/></p:nvGraphicFramePr>{Box(64, 180, 1152, 300).Replace("a:xfrm", "p:xfrm")}<a:graphic><a:graphicData uri=\"t\"><a:tbl><a:tblPr firstRow=\"1\" bandRow=\"1\"><a:tableStyleId>{{5C22544A-7EE6-4342-B048-85BDC9FD1C3A}}</a:tableStyleId></a:tblPr><a:tblGrid>{string.Concat(Enumerable.Repeat($"<a:gridCol w=\"{E(288)}\"/>", 4))}</a:tblGrid>"
                + string.Concat(new[] { new[] { "Concepto", "Enero", "Febrero", "Marzo" }, ["Sensores", "$4,200", "$0", "$1,150"], ["Gabinete", "$0", "$2,800", "$0"], ["Medición del agua", "$640", "$320", "$0"], ["Total", "$4,840", "$3,120", "$1,150"] }.Select(r => $"<a:tr h=\"{E(60)}\">{string.Concat(r.Select(Cell))}</a:tr>")) + "</a:tbl></a:graphicData></a:graphic></p:graphicFrame>")),
            ("ppt/slides/slide5.xml", Slide(Holder("type=\"title\"", P("Medición final")) + Graph(Box(64, 170, 540, 480), "c") + Graph(Box(650, 170, 566, 480), "d"))),
            ("ppt/slides/slide6.xml", Slide(Holder("type=\"title\"", P("Cierre")) + Holder("idx=\"1\"", P("Entregar el informe") + P("Guardar los datos")))),
            ("ppt/notesSlides/notesSlide6.xml", $"<p:notes {names}>{Tree(Holder("type=\"body\" idx=\"1\"", P("Recordar la medición del viernes.")))}</p:notes>"),
            ("ppt/slides/_rels/slide2.xml.rels", Links(("l", "slideLayout", "../slideLayouts/slideLayout2.xml"))),
            ("ppt/slides/_rels/slide1.xml.rels", Links(("l", "slideLayout", "../slideLayouts/slideLayout1.xml"), ("c", "chart", "../charts/chart1.xml"))),
            ("ppt/slides/_rels/slide3.xml.rels", Links(("l", "slideLayout", "../slideLayouts/slideLayout1.xml"), ("f", "image", "../media/foto.png"))),
            ("ppt/slides/_rels/slide4.xml.rels", Links(("l", "slideLayout", "../slideLayouts/slideLayout1.xml"))),
            ("ppt/slides/_rels/slide5.xml.rels", Links(("l", "slideLayout", "../slideLayouts/slideLayout1.xml"), ("c", "chart", "../charts/chart2.xml"), ("d", "chart", "../charts/chart3.xml"))),
            ("ppt/slides/_rels/slide6.xml.rels", Links(("l", "slideLayout", "../slideLayouts/slideLayout1.xml"), ("n", "notesSlide", "../notesSlides/notesSlide6.xml"))),
            ("ppt/charts/chart1.xml", Chart("<c:barChart><c:barDir val=\"col\"/><c:grouping val=\"clustered\"/>" + Series("Litros", months, "65", "125", "185", "150") + Series("Meta", months, "80", "120", "160", "170") + "</c:barChart>", "Litros por mes")),
            ("ppt/charts/chart2.xml", Chart("<c:pieChart>" + Series("Gasto", ["Sensores", "Bomba", "Cables"], "50", "30", "20") + "<c:dLbls><c:showPercent val=\"1\"/></c:dLbls></c:pieChart>", "Reparto del gasto")),
            ("ppt/charts/chart3.xml", Chart("<c:lineChart><c:grouping val=\"standard\"/>" + Series("Agua", months, "21.4", "22", "22.3", "21.8") + Series("Ambiente", months, "25", "24", "26", "27") + "</c:lineChart>", "Temperatura")));
        AddPicture(path, "ppt/media/foto.png");
    }

    static void AddPicture(string path, string name)
    {
        // A landscape of a few shapes, to see that a picture has its place and its cut.
        var scene = new DrawingVisual();
        using (var pen = scene.RenderOpen())
        {
            pen.DrawRectangle(new LinearGradientBrush(System.Windows.Media.Color.FromRgb(70, 130, 200), System.Windows.Media.Color.FromRgb(210, 225, 235), 90), null, new Rect(0, 0, 640, 480));
            pen.DrawEllipse(Brushes.Gold, null, new Point(500, 120), 45, 45);
            pen.DrawGeometry(Brushes.SeaGreen, null, Geometry.Parse("M0,480 L210,200 L420,480 Z"));
            pen.DrawGeometry(Brushes.DarkSlateGray, null, Geometry.Parse("M240,480 L470,250 L640,480 Z"));
        }
        var bitmap = new RenderTargetBitmap(640, 480, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(scene);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var bytes = new MemoryStream();
        encoder.Save(bytes);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Update);
        using var into = zip.CreateEntry(name).Open();
        into.Write(bytes.ToArray());
    }
}
