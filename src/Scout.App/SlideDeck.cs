using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Xml;
using System.Xml.Linq;

namespace Scout;

internal readonly record struct Ink(byte A, byte R, byte G, byte B);

internal abstract record SlidePaint;
internal sealed record SolidPaint(Ink Color) : SlidePaint;
/// <param name="Angle">Degrees, clockwise from left to right.</param>
internal sealed record GradientPaint(IReadOnlyList<(double Offset, Ink Color)> Stops, double Angle, bool Radial) : SlidePaint;
/// <param name="Crop">What is cut from each side: left, top, right and bottom, from 0 to 1.</param>
internal sealed record PicturePaint(string Part, (double Left, double Top, double Right, double Bottom) Crop, double Opacity) : SlidePaint;

internal sealed record SlideStroke(SlidePaint Paint, double Width, string Dash, string Head, string Tail);

internal sealed record SlideRun(string Text, double Size, bool Bold, bool Italic, bool Underline, bool Strike, Ink Color, string? Font, double Baseline);

internal sealed record SlideParagraph(IReadOnlyList<SlideRun> Runs, string Align, double Left, double Indent, double Before, double After, double LinePercent, double LineExact,
    string? Bullet, Ink BulletColor, double BulletSize, string? BulletFont, double Size)
{
    public string Text { get; } = string.Concat(Runs.Select(r => r.Text));
}

internal sealed record SlideText(IReadOnlyList<SlideParagraph> Paragraphs, double Left, double Top, double Right, double Bottom, string Anchor, bool Wrap, double Scale, bool Shrinks, double Angle);

internal sealed record SlideCell(SlideText Text, SlidePaint? Fill, SlideStroke?[] Borders, int Columns, int Rows, bool Covered);
internal sealed record SlideTable(IReadOnlyList<double> Columns, IReadOnlyList<double> Rows, IReadOnlyList<IReadOnlyList<SlideCell>> Cells);

internal sealed record ChartSeries(string Name, IReadOnlyList<double?> Values, Ink Color, IReadOnlyDictionary<int, Ink> Points);
/// <param name="Kind">bar (upright), row (lying), line, area, pie or ring.</param>
internal sealed record SlideChart(string Kind, bool Stacked, bool Percent, string Title, IReadOnlyList<string> Categories, IReadOnlyList<ChartSeries> Series, string Legend, bool Labels, Ink Text, IReadOnlyList<Ink> Palette);

/// <summary>One figure of a drawn path, in the units of the shape.</summary>
internal sealed record SlidePath(double Width, double Height, bool Filled, bool Stroked, IReadOnlyList<(char Kind, double[] Points)> Steps);

internal sealed record SlideShape(double X, double Y, double Width, double Height, double Angle, bool FlipX, bool FlipY)
{
    public string Geometry { get; init; } = "rect";
    public IReadOnlyDictionary<string, double> Adjust { get; init; } = new Dictionary<string, double>();
    public IReadOnlyList<SlidePath>? Paths { get; init; }
    public SlidePaint? Fill { get; init; }
    public SlideStroke? Line { get; init; }
    public SlideText? Text { get; init; }
    public SlideTable? Table { get; init; }
    public SlideChart? Chart { get; init; }
}

internal sealed record DeckSlide(int FileNumber, SlidePaint Background, IReadOnlyList<SlideShape> Shapes);

/// <summary>
/// A presentation as it looks: the place, the colours, the letters and the pictures of each slide, with what it takes from its layout, its master and its theme.
/// It knows nothing of the screen. What it does not understand is left out, never guessed.
/// </summary>
internal sealed class SlideDeck
{
    const long MostXml = 24 * 1024 * 1024;
    const int MostShapes = 1500;

    public double Width { get; private init; }
    public double Height { get; private init; }
    /// <summary>In the order of the presentation, which is not always that of its files.</summary>
    public IReadOnlyList<DeckSlide> Slides { get; private init; } = [];

    /// <summary>Null when the file does not say how it looks; its text can still be read.</summary>
    public static SlideDeck? Read(Stream file, int maxSlides, CancellationToken token)
    {
        using var zip = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
        return new Reader(zip, token).Deck(maxSlides);
    }

    /// <summary>The bytes of a picture of the presentation, or null if it is not there or is too large.</summary>
    public static byte[]? ReadPart(string path, string part, long most = 64 * 1024 * 1024)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var zip = new ZipArchive(file, ZipArchiveMode.Read);
        if (zip.GetEntry(part) is not { } entry || entry.Length > most) return null;
        using var from = entry.Open();
        using var bytes = new MemoryStream((int)Math.Min(entry.Length, 1 << 20));
        var buffer = new byte[81920];
        for (int read; (read = from.Read(buffer)) > 0;)
        {
            if (bytes.Length + read > most) return null;
            bytes.Write(buffer, 0, read);
        }
        return bytes.ToArray();
    }

    sealed class Reader(ZipArchive zip, CancellationToken token)
    {
        readonly Dictionary<string, XElement?> parts = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, Dictionary<string, (string Type, string Target)>> links = new(StringComparer.OrdinalIgnoreCase);
        XElement? tableStyles, defaultText;
        int shapes;

        public SlideDeck? Deck(int maxSlides)
        {
            const string Root = "ppt/presentation.xml";
            var deck = Part(Root);
            var list = deck?.Child("sldIdLst")?.Elements().ToList();
            if (deck is null || list is null || list.Count == 0) return null;
            double width = Emu(deck.Child("sldSz"), "cx", 9144000), height = Emu(deck.Child("sldSz"), "cy", 6858000);
            if (width < 10 || height < 10) return null;
            defaultText = deck.Child("defaultTextStyle");
            tableStyles = Links(Root).Values.Where(l => l.Type.EndsWith("/tableStyles", StringComparison.Ordinal)).Select(l => Part(l.Target)).FirstOrDefault();
            var slides = new List<DeckSlide>();
            foreach (var item in list.Take(maxSlides))
            {
                token.ThrowIfCancellationRequested();
                if (Link(Root, item.Attributes().FirstOrDefault(a => a.Name.LocalName == "id" && a.Name.NamespaceName.Length > 0)?.Value) is not { } path) continue;
                string name = Path.GetFileNameWithoutExtension(path);
                if (!name.StartsWith("slide", StringComparison.OrdinalIgnoreCase) || !int.TryParse(name.AsSpan(5), NumberStyles.None, CultureInfo.InvariantCulture, out int number)) return null;
                if (Part(path) is { } slide) slides.Add(Slide(path, slide, number, width, height));
            }
            return slides.Count == 0 ? null : new SlideDeck { Width = width, Height = height, Slides = slides };
        }

        DeckSlide Slide(string path, XElement slide, int number, double width, double height)
        {
            string? layoutPath = LinkOf(path, "/slideLayout"), masterPath = layoutPath is null ? null : LinkOf(layoutPath, "/slideMaster");
            var layout = layoutPath is null ? null : Part(layoutPath);
            var master = masterPath is null ? null : Part(masterPath);
            string? themePath = masterPath is null ? null : LinkOf(masterPath, "/theme");
            var look = new Look(themePath is null ? null : Part(themePath), themePath ?? "", (slide.Child("clrMapOvr")?.Child("overrideClrMapping") ?? layout?.Child("clrMapOvr")?.Child("overrideClrMapping")) ?? master?.Child("clrMap"));

            SlidePaint background = Background(slide, path, look) ?? Background(layout, layoutPath, look) ?? Background(master, masterPath, look) ?? new SolidPaint(look.Scheme("bg1") ?? new Ink(255, 255, 255, 255));
            var found = new List<SlideShape>();
            var frame = new Frame(0, 0, 1, 1, 0, 0, 0);
            if (master is not null && Shown(slide) && Shown(layout)) Tree(master.Child("cSld")?.Child("spTree"), new Place(masterPath!, look, null, master, true), frame, null, found);
            if (layout is not null && Shown(slide)) Tree(layout.Child("cSld")?.Child("spTree"), new Place(layoutPath!, look, null, master, true), frame, null, found);
            Tree(slide.Child("cSld")?.Child("spTree"), new Place(path, look, layout, master, false), frame, null, found);
            return new(number, background, found);

            static bool Shown(XElement? part) => part?.Attribute("showMasterSp")?.Value is not ("0" or "false");
        }

        SlidePaint? Background(XElement? part, string? path, Look look)
        {
            var bg = part?.Child("cSld")?.Child("bg");
            if (bg is null || path is null) return null;
            if (bg.Child("bgPr") is { } own) return Fill(own, path, look, null, null);
            if (bg.Child("bgRef") is not { } reference) return null;
            return look.StyleFill((int)Number(reference, "idx", 0), look.Color(reference), (fill, color) => Fill(fill, look.Path, look, color, null)) ?? (look.Color(reference) is { } plain ? new SolidPaint(plain) : null);
        }

        // ---- Shapes

        /// <param name="Backdrop">The shapes of a master or a layout, whose placeholders are only a model.</param>
        sealed record Place(string Path, Look Look, XElement? Layout, XElement? Master, bool Backdrop);

        /// <summary>From the units of a group to those of the slide, with the turn of the group about its centre.</summary>
        readonly record struct Frame(double X, double Y, double ScaleX, double ScaleY, double Angle, double CenterX, double CenterY)
        {
            public (double X, double Y, double Width, double Height, double Angle) Put(double x, double y, double width, double height, double angle)
            {
                double w = width * ScaleX, h = height * ScaleY, cx = X + x * ScaleX + w / 2, cy = Y + y * ScaleY + h / 2;
                if (Angle != 0)
                {
                    double turn = Angle * Math.PI / 180, dx = cx - CenterX, dy = cy - CenterY;
                    (cx, cy) = (CenterX + dx * Math.Cos(turn) - dy * Math.Sin(turn), CenterY + dx * Math.Sin(turn) + dy * Math.Cos(turn));
                }
                return (cx - w / 2, cy - h / 2, w, h, angle + Angle);
            }
        }

        void Tree(XElement? tree, Place place, Frame frame, SlidePaint? groupFill, List<SlideShape> found, int depth = 0)
        {
            if (tree is null || depth > 24) return;
            foreach (var each in tree.Elements())
            {
                token.ThrowIfCancellationRequested();
                if (++shapes > MostShapes * 200 || found.Count >= MostShapes) return;
                var item = each;
                if (item.Name.LocalName == "AlternateContent")
                {
                    // The other form is drawn by any program; the first one may ask for something new.
                    var other = item.Child("Fallback");
                    if (other is null || !other.Elements().Any()) other = item.Child("Choice");
                    Tree(other, place, frame, groupFill, found, depth + 1);
                    continue;
                }
                var about = item.Elements().FirstOrDefault(e => e.Name.LocalName.StartsWith("nv", StringComparison.Ordinal));
                if (about?.Child("cNvPr") is { } id && Yes(id, "hidden")) continue;
                switch (item.Name.LocalName)
                {
                    case "sp" or "cxnSp": if (Shape(item, about, place, frame, groupFill) is { } shape) found.Add(shape); break;
                    case "pic": if (Picture(item, about, place, frame) is { } picture) found.Add(picture); break;
                    case "graphicFrame": Graphic(item, about, place, frame, found, depth); break;
                    case "grpSp":
                    {
                        var own = item.Child("grpSpPr");
                        if (Box(own?.Child("xfrm")) is not { } box) { Tree(item, place, frame, groupFill, found, depth + 1); break; }
                        var inner = own!.Child("xfrm")!;
                        double fromX = Emu(inner.Child("chOff"), "x", 0), fromY = Emu(inner.Child("chOff"), "y", 0), wide = Emu(inner.Child("chExt"), "cx", 0), tall = Emu(inner.Child("chExt"), "cy", 0);
                        var (x, y, w, h, angle) = frame.Put(box.X, box.Y, box.Width, box.Height, box.Angle);
                        double sx = wide > 0 ? w / wide : 1, sy = tall > 0 ? h / tall : 1;
                        Tree(item, place, new Frame(x - fromX * sx, y - fromY * sy, sx, sy, angle, x + w / 2, y + h / 2), Fill(own!, place.Path, place.Look, null, groupFill) ?? groupFill, found, depth + 1);
                        break;
                    }
                }
            }
        }

        static (double X, double Y, double Width, double Height, double Angle, bool FlipX, bool FlipY)? Box(XElement? xfrm) => xfrm?.Child("off") is not { } at || xfrm.Child("ext") is not { } size ? null
            : (Emu(at, "x", 0), Emu(at, "y", 0), Emu(size, "cx", 0), Emu(size, "cy", 0), Number(xfrm, "rot", 0) / 60000, Yes(xfrm, "flipH"), Yes(xfrm, "flipV"));

        SlideShape? Shape(XElement item, XElement? about, Place place, Frame frame, SlidePaint? groupFill)
        {
            var holder = about?.Child("nvPr")?.Child("ph");
            if (holder is not null && place.Backdrop) return null;
            var chain = new List<XElement> { item };
            string role = holder?.Attribute("type")?.Value ?? (holder is null ? "" : "body");
            if (holder is not null)
            {
                if (Model(place.Layout, holder, false) is { } inLayout) chain.Add(inLayout);
                var modelRole = chain.Count > 1 ? chain[1].Descendants().FirstOrDefault(e => e.Name.LocalName == "ph") ?? holder : holder;
                if (Model(place.Master, modelRole, true) is { } inMaster) chain.Add(inMaster);
                if (holder.Attribute("type") is null && modelRole.Attribute("type")?.Value is { } known) role = known;
            }
            var looks = chain.Select(e => e.Child("spPr")).Where(e => e is not null).Select(e => e!).ToList();
            if (looks.Select(l => Box(l.Child("xfrm"))).FirstOrDefault(b => b is not null) is not { } box) return null;
            var (x, y, width, height, angle) = frame.Put(box.X, box.Y, box.Width, box.Height, box.Angle);

            var style = item.Child("style");
            var look = place.Look;
            SlidePaint? fill = null;
            foreach (var one in looks)
            {
                if (!HasFill(one)) continue;
                fill = Fill(one, place.Path, look, null, groupFill);
                goto filled;
            }
            if (style?.Child("fillRef") is { } fillStyle) fill = look.StyleFill((int)Number(fillStyle, "idx", 0), look.Color(fillStyle), (f, c) => Fill(f, look.Path, look, c, null));
            filled:
            var line = Line(looks, style, place.Path, look);

            var shape = looks.FirstOrDefault(l => l.Child("prstGeom") is not null || l.Child("custGeom") is not null);
            string geometry = shape?.Child("prstGeom")?.Attribute("prst")?.Value ?? "rect";
            var adjust = Guides(shape?.Child("prstGeom")?.Child("avLst"));
            var paths = shape?.Child("custGeom") is { } drawn ? Paths(drawn, box.Width * 9525, box.Height * 9525) : null;
            var text = TextOf(item.Child("txBody") ?? item.Child("txXfrm")?.Parent?.Child("txBody"), chain, role, style, place);
            if (geometry is "line" or "straightConnector1" || item.Name.LocalName == "cxnSp") fill = null;
            if (fill is null && line is null && text is null) return null;
            return new(x, y, width, height, angle, box.FlipX, box.FlipY) { Geometry = geometry, Adjust = adjust, Paths = paths, Fill = fill, Line = line, Text = text };
        }

        /// <summary>The placeholder that this one follows. In a layout its number says which; in a master, only its type.</summary>
        static XElement? Model(XElement? part, XElement holder, bool byType)
        {
            var all = part?.Child("cSld")?.Child("spTree")?.Elements().Where(e => e.Name.LocalName == "sp")
                .Select(e => (Shape: e, Holder: e.Child("nvSpPr")?.Child("nvPr")?.Child("ph"))).Where(e => e.Holder is not null).ToList();
            if (all is null) return null;
            string type = holder.Attribute("type")?.Value ?? "obj";
            string? index = holder.Attribute("idx")?.Value;
            if (!byType && index is not null && all.FirstOrDefault(e => e.Holder!.Attribute("idx")?.Value == index) is { Shape: { } same }) return same;
            string family = Family(type);
            return all.FirstOrDefault(e => (e.Holder!.Attribute("type")?.Value ?? "obj") == type).Shape ?? all.FirstOrDefault(e => Family(e.Holder!.Attribute("type")?.Value ?? "obj") == family).Shape;

            static string Family(string type) => type switch { "title" or "ctrTitle" => "title", "sldNum" or "dt" or "ftr" or "hdr" => type, _ => "body" };
        }

        SlideShape? Picture(XElement item, XElement? about, Place place, Frame frame)
        {
            var own = item.Child("spPr");
            var box = Box(own?.Child("xfrm"));
            if (box is null && about?.Child("nvPr")?.Child("ph") is { } holder)
                box = Box(Model(place.Layout, holder, false)?.Child("spPr")?.Child("xfrm")) ?? Box(Model(place.Master, holder, true)?.Child("spPr")?.Child("xfrm"));
            if (box is not { } at) return null;
            var (x, y, width, height, angle) = frame.Put(at.X, at.Y, at.Width, at.Height, at.Angle);
            var picture = item.Child("blipFill") is { } fill ? Blip(fill, place.Path) : null;
            var line = own is null ? null : Line([own], item.Child("style"), place.Path, place.Look);
            if (picture is null && line is null) return null;
            return new(x, y, width, height, angle, at.FlipX, at.FlipY)
            {
                Geometry = own?.Child("prstGeom")?.Attribute("prst")?.Value ?? "rect", Adjust = Guides(own?.Child("prstGeom")?.Child("avLst")),
                Paths = own?.Child("custGeom") is { } drawn ? Paths(drawn, at.Width * 9525, at.Height * 9525) : null, Fill = picture, Line = line
            };
        }

        void Graphic(XElement item, XElement? about, Place place, Frame frame, List<SlideShape> found, int depth)
        {
            var box = Box(item.Child("xfrm"));
            if (box is null && about?.Child("nvPr")?.Child("ph") is { } holder) box = Box(Model(place.Layout, holder, false)?.Child("spPr")?.Child("xfrm"));
            if (box is not { } at || item.Child("graphic")?.Child("graphicData") is not { } data) return;
            var (x, y, width, height, angle) = frame.Put(at.X, at.Y, at.Width, at.Height, at.Angle);
            var shape = new SlideShape(x, y, width, height, angle, false, false);
            if (data.Child("tbl") is { } table) found.Add(shape with { Table = Table(table, place) });
            else if (data.Child("chart") is { } chart && Link(place.Path, Relation(chart, "id")) is { } chartPath && Part(chartPath) is { } drawn && Chart(drawn, place.Look) is { } known)
                found.Add(shape with { Chart = known });
            else if (data.Child("relIds") is { } diagram)
            {
                // A diagram keeps the shapes that were last drawn beside its data.
                string? drawing = Links(place.Path).Values.Where(l => l.Type.EndsWith("/diagramDrawing", StringComparison.Ordinal)).Select(l => l.Target)
                    .FirstOrDefault(t => SameNumber(t, Link(place.Path, Relation(diagram, "dm")))) ?? LinkOf(place.Path, "/diagramDrawing");
                if (drawing is not null) Tree(Part(drawing)?.Child("spTree"), place with { Path = drawing, Backdrop = false, Layout = null }, new Frame(x, y, 1, 1, 0, 0, 0), null, found, depth + 1);
            }
            else if (data.Descendants().FirstOrDefault(e => e.Name.LocalName == "pic") is { } preview && Picture(preview, null, place, frame) is { } picture) found.Add(picture);

            static bool SameNumber(string a, string? b) => b is not null && new string(a.Where(char.IsDigit).ToArray()) == new string(b.Where(char.IsDigit).ToArray());
        }

        // ---- Paint

        static bool HasFill(XElement own) => own.Elements().Any(e => e.Name.LocalName is "solidFill" or "gradFill" or "blipFill" or "pattFill" or "noFill" or "grpFill");

        SlidePaint? Fill(XElement own, string path, Look look, Ink? style, SlidePaint? group)
        {
            foreach (var fill in own.Name.LocalName.EndsWith("Fill", StringComparison.Ordinal) ? [own] : own.Elements())
                switch (fill.Name.LocalName)
                {
                    case "noFill": return null;
                    case "grpFill": return group;
                    case "solidFill": return look.Color(fill, style) is { } color ? new SolidPaint(color) : null;
                    case "pattFill":
                    {
                        if (look.Color(fill.Child("fgClr"), style) is not { } front) return null;
                        var back = look.Color(fill.Child("bgClr"), style) ?? front;
                        return new SolidPaint(new(255, (byte)((front.R + back.R) / 2), (byte)((front.G + back.G) / 2), (byte)((front.B + back.B) / 2)));
                    }
                    case "gradFill":
                    {
                        var stops = (fill.Child("gsLst")?.Elements() ?? []).Select(s => (Offset: Number(s, "pos", 0) / 100000, Color: look.Color(s, style))).Where(s => s.Color is not null).Select(s => (s.Offset, s.Color!.Value)).OrderBy(s => s.Offset).ToList();
                        if (stops.Count == 0) return null;
                        return stops.Count == 1 ? new SolidPaint(stops[0].Value) : new GradientPaint(stops, Number(fill.Child("lin"), "ang", 0) / 60000, fill.Child("path") is not null);
                    }
                    case "blipFill": return Blip(fill, path);
                }
            return null;
        }

        PicturePaint? Blip(XElement fill, string path)
        {
            if (fill.Child("blip") is not { } blip || Link(path, Relation(blip, "embed")) is not { } part || zip.GetEntry(part) is null) return null;
            var cut = fill.Child("srcRect");
            double Side(string name) => Math.Clamp(Number(cut, name, 0) / 100000, 0, 0.99);
            return new(part, (Side("l"), Side("t"), Side("r"), Side("b")), Math.Clamp(Number(blip.Child("alphaModFix"), "amt", 100000) / 100000, 0, 1));
        }

        SlideStroke? Line(IReadOnlyList<XElement> looks, XElement? style, string path, Look look)
        {
            var lines = looks.Select(l => l.Name.LocalName is "ln" ? l : l.Child("ln")).Where(l => l is not null).Select(l => l!).ToList();
            var reference = style?.Child("lnRef");
            int index = (int)Number(reference, "idx", 0);
            if (index > 0 && look.StyleLine(index) is { } themed) lines.Add(themed);
            var painted = lines.FirstOrDefault(HasFill);
            if (painted is null) return null;
            var paint = Fill(painted, path, look, reference is null ? null : look.Color(reference), null);
            if (paint is null) return null;
            string? Kind(string child, string name) => lines.Select(l => l.Child(child)?.Attribute(name)?.Value).FirstOrDefault(v => v is not null);
            double width = lines.Select(l => l.Attribute("w") is null ? -1 : Emu(l, "w", 9525)).FirstOrDefault(w => w >= 0, 1);
            return new(paint, Math.Max(width, 0.75), Kind("prstDash", "val") ?? "solid", Kind("headEnd", "type") ?? "none", Kind("tailEnd", "type") ?? "none");
        }

        // ---- Text

        SlideText? TextOf(XElement? body, IReadOnlyList<XElement> chain, string role, XElement? style, Place place)
        {
            if (body is null || !body.Descendants().Any(e => e.Name.LocalName is "t" && e.Value.Length > 0)) return null;
            var masters = place.Master?.Child("txStyles");
            var common = role switch { "title" or "ctrTitle" => masters?.Child("titleStyle"), "" or "sldNum" or "dt" or "ftr" or "hdr" => masters?.Child("otherStyle"), _ => masters?.Child("bodyStyle") };
            var lists = chain.Select(e => e == chain[0] ? body.Child("lstStyle") : e.Child("txBody")?.Child("lstStyle")).Append(common).Append(role.Length == 0 ? place.Look.TextDefault : null).Append(defaultText).Where(l => l is not null).Select(l => l!).ToList();
            var bodies = chain.Select(e => e == chain[0] ? body.Child("bodyPr") : e.Child("txBody")?.Child("bodyPr")).Where(b => b is not null).Select(b => b!).ToList();
            Ink? styled = style?.Child("fontRef") is { } font ? place.Look.Color(font) : null;
            return Paragraphs(body, bodies, lists, styled, false, role is "title" or "ctrTitle", place);
        }

        SlideText Paragraphs(XElement body, IReadOnlyList<XElement> bodies, IReadOnlyList<XElement> lists, Ink? styled, bool bold, bool title, Place place)
        {
            var look = place.Look;
            string? Of(string name) => bodies.Select(b => b.Attribute(name)?.Value).FirstOrDefault(v => v is not null);
            double Inset(string name, double usual) => double.TryParse(Of(name), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? value / 9525 : usual;
            var fit = bodies.SelectMany(b => b.Elements()).FirstOrDefault(e => e.Name.LocalName is "normAutofit" or "spAutoFit" or "noAutofit");
            double scale = fit?.Name.LocalName == "normAutofit" ? Math.Clamp(Number(fit, "fontScale", 100000) / 100000, 0.1, 1) : 1;
            double tighter = fit?.Name.LocalName == "normAutofit" ? Math.Clamp(Number(fit, "lnSpcReduction", 0) / 100000, 0, 0.8) : 0;

            var counters = new int[9];
            var paragraphs = new List<SlideParagraph>();
            foreach (var p in body.Elements().Where(e => e.Name.LocalName == "p"))
            {
                var own = p.Child("pPr");
                int level = Math.Clamp((int)Number(own, "lvl", 0), 0, 8);
                var levels = new List<XElement>();
                if (own is not null) levels.Add(own);
                foreach (var list in lists)
                {
                    if (list.Child($"lvl{level + 1}pPr") is { } at) levels.Add(at);
                    if (list.Child("defPPr") is { } usual) levels.Add(usual);
                }
                XElement? First(string name) => levels.Select(l => l.Child(name)).FirstOrDefault(e => e is not null);
                double Side(string name) => levels.Where(l => l.Attribute(name) is not null).Select(l => Emu(l, name, 0)).FirstOrDefault();
                var letters = levels.Select(l => l.Child("defRPr")).Where(e => e is not null).Select(e => e!).ToList();

                SlideRun Run(string text, XElement? format)
                {
                    var all = format is null ? letters : [format, .. letters];
                    string? Value(string name) => all.Select(e => e.Attribute(name)?.Value).FirstOrDefault(v => v is not null);
                    Ink? color = null;
                    foreach (var one in all)
                    {
                        // The colour of the shape's style goes after what the text says and before the usual one of the presentation.
                        if (one != format && styled is not null && lists.Skip(1).Any(l => one.Ancestors().Contains(l))) break;
                        if (HasFill(one) && Fill(one, place.Path, look, null, null) is { } paint) { color = paint switch { SolidPaint solid => solid.Color, GradientPaint gradient => gradient.Stops[0].Color, _ => null }; if (color is not null) break; }
                    }
                    double size = (double.TryParse(Value("sz"), NumberStyles.Float, CultureInfo.InvariantCulture, out double points) ? points / 100 : 18) * 96 / 72 * scale;
                    string? face = all.Select(e => e.Child("latin")?.Attribute("typeface")?.Value).FirstOrDefault(v => !string.IsNullOrEmpty(v));
                    bool heavy = Value("b") is { } b ? b is "1" or "true" : bold;
                    string caps = Value("cap") ?? "none";
                    return new(caps == "all" ? text.ToUpper(CultureInfo.CurrentCulture) : text, Math.Max(size, 1), heavy, Value("i") is "1" or "true", Value("u") is { } u && u != "none", Value("strike") is { } s && s != "noStrike",
                        color ?? styled ?? look.Scheme("tx1") ?? new Ink(255, 0, 0, 0), look.Font(face ?? (title ? "+mj-lt" : "+mn-lt")), Number(all.FirstOrDefault(e => e.Attribute("baseline") is not null), "baseline", 0) / 100000);
                }

                var runs = new List<SlideRun>();
                foreach (var part in p.Elements())
                    if (part.Name.LocalName is "r" or "fld" && part.Child("t")?.Value is { Length: > 0 } text) runs.Add(Run(text.Replace('\v', '\n'), part.Child("rPr")));
                    else if (part.Name.LocalName == "br") runs.Add(Run("\n", part.Child("rPr")));
                var start = runs.Count > 0 ? runs[0] : Run("", p.Child("endParaRPr"));

                string? bullet = null;
                var mark = levels.SelectMany(l => l.Elements()).FirstOrDefault(e => e.Name.LocalName is "buNone" or "buChar" or "buAutoNum" or "buBlip");
                if (runs.Count > 0)
                {
                    if (mark?.Name.LocalName == "buAutoNum")
                    {
                        counters[level] = counters[level] == 0 ? (int)Number(mark, "startAt", 1) : counters[level] + 1;
                        bullet = Numbered(mark.Attribute("type")?.Value ?? "arabicPeriod", counters[level]);
                    }
                    else
                    {
                        counters[level] = 0;
                        bullet = mark?.Name.LocalName switch { "buChar" => mark.Attribute("char")?.Value, "buBlip" => "•", _ => null };
                    }
                    Array.Clear(counters, level + 1, counters.Length - level - 1);
                }
                string? bulletFont = mark?.Name.LocalName == "buChar" ? First("buFont")?.Attribute("typeface")?.Value : null;
                if (bullet is { Length: 1 } && bulletFont is not null) (bullet, bulletFont) = Symbol(bullet[0], bulletFont);
                double bulletSize = First("buSzPct") is { } percent ? start.Size * Number(percent, "val", 100000) / 100000 : First("buSzPts") is { } exact ? Number(exact, "val", 1800) / 100 * 96 / 72 : start.Size;

                (double Percent, double Points) Space(string name)
                {
                    var space = First(name);
                    return space?.Child("spcPct") is { } percent ? (Percentage(percent), -1) : (0, space?.Child("spcPts") is { } points ? Number(points, "val", 0) / 100 * 96 / 72 : -1);
                }
                var (linePercent, lineExact) = Space("lnSpc");
                var (beforePercent, before) = Space("spcBef");
                var (afterPercent, after) = Space("spcAft");
                paragraphs.Add(new(runs, levels.Select(l => l.Attribute("algn")?.Value).FirstOrDefault(v => v is not null) ?? "l", Side("marL"), Side("indent"),
                    (before >= 0 ? before * scale : beforePercent * start.Size * 1.2), after >= 0 ? after * scale : afterPercent * start.Size * 1.2, Math.Max(0.4, (linePercent > 0 ? linePercent : 1) - tighter), lineExact >= 0 ? lineExact : 0,
                    bullet, First("buClr") is { } tint && look.Color(tint) is { } dyed ? dyed : start.Color, bulletSize, bulletFont, start.Size));
            }
            double turned = Of("vert") switch { "vert" or "eaVert" => 90, "vert270" => 270, _ => 0 };
            return new(paragraphs, Inset("lIns", 9.6), Inset("tIns", 4.8), Inset("rIns", 9.6), Inset("bIns", 4.8), Of("anchor") ?? "t", Of("wrap") != "none", scale, fit?.Name.LocalName == "normAutofit", turned + Number(bodies.FirstOrDefault(b => b.Attribute("rot") is not null), "rot", 0) / 60000);
        }

        static double Percentage(XElement e) => e.Attribute("val")?.Value is { } text && text.EndsWith('%') ? double.Parse(text[..^1], CultureInfo.InvariantCulture) / 100 : Number(e, "val", 100000) / 100000;

        /// <summary>The marks of the symbol fonts, as letters that any font has.</summary>
        static (string, string?) Symbol(char mark, string font)
        {
            char low = (char)(mark >= 0xF000 ? mark - 0xF000 : mark);
            if (font.StartsWith("Wingdings", StringComparison.OrdinalIgnoreCase)) return (low switch { '§' => "▪", 'Ø' => "➢", 'ü' => "✓", 'v' => "❖", 'q' => "❑", 'n' => "■", 'l' => "●", 'à' => "→", 'û' => "✗", 'o' => "□", _ => "•" }, null);
            if (font.StartsWith("Symbol", StringComparison.OrdinalIgnoreCase)) return (low is '·' ? "•" : low is '-' ? "−" : low.ToString(), null);
            return (mark.ToString(), font.StartsWith('+') ? null : font);
        }

        static string Numbered(string type, int number)
        {
            string text = type switch
            {
                _ when type.StartsWith("alphaLc", StringComparison.Ordinal) => Letters(number).ToLowerInvariant(),
                _ when type.StartsWith("alphaUc", StringComparison.Ordinal) => Letters(number),
                _ when type.StartsWith("romanLc", StringComparison.Ordinal) => Roman(number).ToLowerInvariant(),
                _ when type.StartsWith("romanUc", StringComparison.Ordinal) => Roman(number),
                _ => number.ToString(CultureInfo.InvariantCulture)
            };
            return type.EndsWith("ParenBoth", StringComparison.Ordinal) ? $"({text})" : type.EndsWith("ParenR", StringComparison.Ordinal) ? text + ")" : type.EndsWith("Plain", StringComparison.Ordinal) ? text : text + ".";

            static string Letters(int n) { string s = ""; for (; n > 0; n = (n - 1) / 26) s = (char)('A' + (n - 1) % 26) + s; return s; }
            static string Roman(int n)
            {
                string s = "";
                foreach (var (value, sign) in new[] { (1000, "M"), (900, "CM"), (500, "D"), (400, "CD"), (100, "C"), (90, "XC"), (50, "L"), (40, "XL"), (10, "X"), (9, "IX"), (5, "V"), (4, "IV"), (1, "I") })
                    for (; n >= value && s.Length < 32; n -= value) s += sign;
                return s;
            }
        }

        // ---- Tables

        SlideTable Table(XElement table, Place place)
        {
            var look = place.Look;
            var options = table.Child("tblPr");
            string? styleId = options?.Child("tableStyleId")?.Value.Trim();
            var style = tableStyles?.Elements().FirstOrDefault(e => string.Equals(e.Attribute("styleId")?.Value, styleId, StringComparison.OrdinalIgnoreCase));
            // PowerPoint does not write down the style that it gives to every new table.
            bool usual = style is null && string.Equals(styleId, "{5C22544A-7EE6-4342-B048-85BDC9FD1C3A}", StringComparison.OrdinalIgnoreCase);
            bool head = Yes(options, "firstRow"), banded = Yes(options, "bandRow"), firstColumn = Yes(options, "firstCol"), lastRow = Yes(options, "lastRow"), lastColumn = Yes(options, "lastCol");
            var columns = (table.Child("tblGrid")?.Elements() ?? []).Take(64).Select(c => Emu(c, "w", 0)).ToList();
            var source = table.Elements().Where(e => e.Name.LocalName == "tr").Take(200).ToList();
            var rows = new List<IReadOnlyList<SlideCell>>();
            var accent = look.Scheme("accent1") ?? new Ink(255, 0x44, 0x72, 0xC4);
            var paper = look.Scheme("bg1") ?? new Ink(255, 255, 255, 255);
            for (int r = 0; r < source.Count; r++)
            {
                var cells = new List<SlideCell>();
                var given = source[r].Elements().Where(e => e.Name.LocalName == "tc").Take(columns.Count).ToList();
                for (int c = 0; c < given.Count; c++)
                {
                    var cell = given[c];
                    var own = cell.Child("tcPr");
                    // From the most particular to the most general, as they win.
                    var pieces = new List<XElement?>();
                    if (head && r == 0) pieces.Add(style?.Child("firstRow"));
                    if (lastRow && r == source.Count - 1) pieces.Add(style?.Child("lastRow"));
                    if (firstColumn && c == 0) pieces.Add(style?.Child("firstCol"));
                    if (lastColumn && c == given.Count - 1) pieces.Add(style?.Child("lastCol"));
                    if (banded && !(head && r == 0)) pieces.Add(style?.Child((r - (head ? 1 : 0)) % 2 == 0 ? "band1H" : "band2H"));
                    pieces.Add(style?.Child("wholeTbl"));
                    var known = pieces.Where(p => p is not null).Select(p => p!).ToList();

                    SlidePaint? fill = null;
                    if (own is not null && HasFill(own)) fill = Fill(own, place.Path, look, null, null);
                    else if (known.Select(p => p.Child("tcStyle")).FirstOrDefault(s => s?.Child("fill") is not null || s?.Child("fillRef") is not null) is { } filled)
                        fill = filled.Child("fill") is { } plain ? Fill(plain, place.Path, look, null, null) : look.StyleFill((int)Number(filled.Child("fillRef"), "idx", 0), look.Color(filled.Child("fillRef")), (f, k) => Fill(f, look.Path, look, k, null));
                    bool heading = usual && ((head && r == 0) || (firstColumn && c == 0) || (lastColumn && c == given.Count - 1) || (lastRow && r == source.Count - 1));
                    if (usual && fill is null && (own is null || !HasFill(own)))
                        fill = new SolidPaint(heading ? accent : Mix(accent, paper, banded && (r - (head ? 1 : 0)) % 2 == 0 ? 0.6 : 0.8));

                    var borders = new SlideStroke?[4];
                    string[] sides = ["left", "top", "right", "bottom"], marks = ["lnL", "lnT", "lnR", "lnB"];
                    for (int s = 0; s < 4; s++)
                    {
                        if (own?.Child(marks[s]) is { } line && HasFill(line)) { borders[s] = Line([line], null, place.Path, look); continue; }
                        bool edge = s switch { 0 => c == 0, 1 => r == 0, 2 => c == given.Count - 1, _ => r == source.Count - 1 };
                        string inside = s is 0 or 2 ? "insideV" : "insideH";
                        foreach (var piece in known)
                        {
                            var all = piece.Child("tcStyle")?.Child("tcBdr");
                            var side = all?.Child(edge || piece.Name.LocalName is not "wholeTbl" ? sides[s] : inside) ?? (edge ? null : all?.Child(inside));
                            if (side is null) continue;
                            borders[s] = side.Child("ln") is { } drawn ? Line([drawn], null, place.Path, look)
                                : side.Child("lnRef") is { } themed && look.StyleLine((int)Number(themed, "idx", 0)) is { } from && look.Color(themed) is { } dye ? new(new SolidPaint(dye), Math.Max(0.75, Emu(from, "w", 9525)), "solid", "none", "none") : null;
                            break;
                        }
                        if (usual) borders[s] ??= new(new SolidPaint(paper), 1.34, "solid", "none", "none");
                    }

                    var letters = known.Select(p => p.Child("tcTxStyle")).Where(t => t is not null).Select(t => t!).ToList();
                    Ink? color = letters.Select(t => look.Color(t)).FirstOrDefault(k => k is not null) ?? (heading ? paper : null);
                    bool bold = heading || letters.Select(t => t.Attribute("b")?.Value).FirstOrDefault(b => b is not null) == "on";
                    var body = cell.Child("txBody") ?? new XElement("txBody");
                    // The style of the table comes after what the cell says and before the usual one.
                    var lists = new[] { body.Child("lstStyle") ?? new XElement("lstStyle"), defaultText }.Where(l => l is not null).Select(l => l!).ToList();
                    var text = Paragraphs(body, [], lists, color ?? look.Scheme("tx1"), bold, false, place) with { Left = Emu(own, "marL", 91440), Right = Emu(own, "marR", 91440), Top = Emu(own, "marT", 45720), Bottom = Emu(own, "marB", 45720), Anchor = own?.Attribute("anchor")?.Value ?? "t" };
                    cells.Add(new(text, fill, borders, Math.Clamp((int)Number(cell, "gridSpan", 1), 1, columns.Count - c), Math.Clamp((int)Number(cell, "rowSpan", 1), 1, source.Count - r), Yes(cell, "hMerge") || Yes(cell, "vMerge")));
                }
                rows.Add(cells);
            }
            return new(columns, source.Select(r => Emu(r, "h", 0)).ToList(), rows);
        }

        static Ink Mix(Ink color, Ink paper, double amount) =>
            new(255, (byte)(color.R + (paper.R - color.R) * amount), (byte)(color.G + (paper.G - color.G) * amount), (byte)(color.B + (paper.B - color.B) * amount));

        // ---- Charts

        static SlideChart? Chart(XElement part, Look look)
        {
            var chart = part.Child("chart");
            var area = chart?.Child("plotArea")?.Elements().FirstOrDefault(e => e.Name.LocalName is "barChart" or "bar3DChart" or "lineChart" or "line3DChart" or "areaChart" or "area3DChart" or "pieChart" or "pie3DChart" or "doughnutChart");
            if (chart is null || area is null) return null;
            string kind = area.Name.LocalName switch
            {
                "barChart" or "bar3DChart" => area.Child("barDir")?.Attribute("val")?.Value == "bar" ? "row" : "bar",
                "lineChart" or "line3DChart" => "line", "areaChart" or "area3DChart" => "area", "doughnutChart" => "ring", _ => "pie"
            };
            var palette = Enumerable.Range(1, 6).Select(i => look.Scheme("accent" + i) ?? new Ink(255, 0x44, 0x72, 0xC4)).ToList();
            var categories = new List<string>();
            var series = new List<ChartSeries>();
            foreach (var one in area.Elements().Where(e => e.Name.LocalName == "ser").Take(24))
            {
                var names = Points(one.Child("cat"));
                if (names.Count > categories.Count) categories = names.Select(n => n ?? "").ToList();
                var values = Points(one.Child("val")).Select(v => double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) && double.IsFinite(number) ? number : (double?)null).ToList();
                var own = one.Child("spPr");
                Ink? color = look.Color(own?.Child("solidFill")) ?? look.Color(own?.Child("gradFill")?.Child("gsLst")?.Elements().FirstOrDefault()) ?? (kind == "line" ? look.Color(own?.Child("ln")?.Child("solidFill")) : null);
                var points = one.Elements().Where(e => e.Name.LocalName == "dPt").Select(p => (Index: (int)Number(p.Child("idx"), "val", -1), Color: look.Color(p.Child("spPr")?.Child("solidFill")))).Where(p => p.Color is not null).GroupBy(p => p.Index).ToDictionary(g => g.Key, g => g.First().Color!.Value);
                series.Add(new(string.Concat(Points(one.Child("tx")).Take(1)), values, color ?? palette[series.Count % 6], points));
            }
            if (series.Count == 0 || series.All(s => s.Values.Count == 0)) return null;
            string grouping = area.Child("grouping")?.Attribute("val")?.Value ?? "";
            string title = string.Concat(chart.Child("title")?.Descendants().Where(e => e.Name.LocalName == "t").Select(e => e.Value) ?? []);
            bool labels = area.Descendants().Any(e => e.Name.LocalName is "showVal" or "showPercent" && Yes(e, "val"));
            Ink text = look.Color(part.Child("txPr")?.Descendants().FirstOrDefault(e => e.Name.LocalName == "solidFill")) ?? look.Scheme("tx1") ?? new Ink(255, 64, 64, 64);
            return new(kind, grouping is "stacked" or "percentStacked", grouping == "percentStacked", title, categories, series, chart.Child("legend") is { } legend ? legend.Child("legendPos")?.Attribute("val")?.Value ?? "r" : "", labels, text, palette);

            static List<string?> Points(XElement? from)
            {
                var cache = from?.DescendantsAndSelf().FirstOrDefault(e => e.Name.LocalName is "strCache" or "numCache" or "strLit" or "numLit" or "lvl");
                if (cache is null) return [];
                var found = cache.Elements().Where(e => e.Name.LocalName == "pt").Take(400).Select(p => (At: (int)Number(p, "idx", 0), Value: p.Child("v")?.Value)).Where(p => p.At is >= 0 and < 400).ToList();
                var all = new string?[Math.Clamp((int)Number(cache.Child("ptCount"), "val", 0), found.Count == 0 ? 0 : found.Max(p => p.At) + 1, 400)];
                foreach (var (at, value) in found) all[at] = value;
                return [.. all];
            }
        }

        // ---- Drawn paths

        static Dictionary<string, double> Guides(XElement? list)
        {
            var found = new Dictionary<string, double>();
            foreach (var guide in list?.Elements() ?? [])
                if (guide.Attribute("name")?.Value is { } name && guide.Attribute("fmla")?.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries) is ["val", var value] && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number)) found[name] = number;
            return found;
        }

        static List<SlidePath>? Paths(XElement drawn, double width, double height)
        {
            var known = Guides(drawn.Child("avLst"));
            double side = Math.Min(width, height);
            foreach (var (name, value) in new[] { ("w", width), ("h", height), ("l", 0), ("t", 0), ("r", width), ("b", height), ("hc", width / 2), ("vc", height / 2), ("wd2", width / 2), ("hd2", height / 2), ("wd4", width / 4), ("hd4", height / 4), ("ss", side), ("ls", Math.Max(width, height)), ("ssd2", side / 2),
                ("cd4", 5400000), ("cd2", 10800000), ("3cd4", 16200000), ("cd8", 2700000) }) known[name] = value;
            double Get(string? text) => text is null ? 0 : double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ? number : known.GetValueOrDefault(text);
            foreach (var guide in drawn.Child("gdLst")?.Elements() ?? [])
            {
                var f = guide.Attribute("fmla")?.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (f is null || f.Length < 2 || guide.Attribute("name")?.Value is not { } name) continue;
                double a = Get(f[1]), b = f.Length > 2 ? Get(f[2]) : 0, c = f.Length > 3 ? Get(f[3]) : 0;
                double Turn(double angle) => angle / 60000 * Math.PI / 180;
                double value = f[0] switch
                {
                    "val" => a, "*/" => c == 0 ? 0 : a * b / c, "+-" => a + b - c, "+/" => c == 0 ? 0 : (a + b) / c, "?:" => a > 0 ? b : c, "abs" => Math.Abs(a), "sqrt" => Math.Sqrt(Math.Max(0, a)),
                    "max" => Math.Max(a, b), "min" => Math.Min(a, b), "mod" => Math.Sqrt(a * a + b * b + c * c), "pin" => b < a ? a : b > c ? c : b, "sin" => a * Math.Sin(Turn(b)), "cos" => a * Math.Cos(Turn(b)), "tan" => a * Math.Tan(Turn(b)),
                    "at2" => Math.Atan2(b, a) * 180 / Math.PI * 60000, "cat2" => a * Math.Cos(Math.Atan2(c, b)), "sat2" => a * Math.Sin(Math.Atan2(c, b)), _ => 0
                };
                known[name] = double.IsFinite(value) ? value : 0;
            }
            var paths = new List<SlidePath>();
            foreach (var path in drawn.Child("pathLst")?.Elements() ?? [])
            {
                double wide = Number(path, "w", 0), tall = Number(path, "h", 0);
                var steps = new List<(char, double[])>();
                foreach (var step in path.Elements())
                {
                    double[] points = step.Elements().Where(e => e.Name.LocalName == "pt").SelectMany(p => new[] { Get(p.Attribute("x")?.Value), Get(p.Attribute("y")?.Value) }).ToArray();
                    switch (step.Name.LocalName)
                    {
                        case "moveTo" when points.Length == 2: steps.Add(('M', points)); break;
                        case "lnTo" when points.Length == 2: steps.Add(('L', points)); break;
                        case "cubicBezTo" when points.Length == 6: steps.Add(('C', points)); break;
                        case "quadBezTo" when points.Length == 4: steps.Add(('Q', points)); break;
                        case "arcTo": steps.Add(('A', [Get(step.Attribute("wR")?.Value), Get(step.Attribute("hR")?.Value), Get(step.Attribute("stAng")?.Value) / 60000, Get(step.Attribute("swAng")?.Value) / 60000])); break;
                        case "close": steps.Add(('Z', [])); break;
                    }
                    if (steps.Count > 20000) return null;
                }
                if (steps.Count > 0 && steps[0].Item1 == 'M') paths.Add(new(wide > 0 ? wide : Math.Max(width, 1), tall > 0 ? tall : Math.Max(height, 1), path.Attribute("fill")?.Value != "none", path.Attribute("stroke")?.Value is not ("0" or "false"), steps));
            }
            return paths.Count > 0 ? paths : null;
        }

        // ---- The file

        XElement? Part(string path)
        {
            if (parts.TryGetValue(path, out var known)) return known;
            XElement? root = null;
            if (zip.GetEntry(path) is { } entry && entry.Length <= MostXml)
                try
                {
                    using var stream = entry.Open();
                    using var xml = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MostXml, IgnoreComments = true, IgnoreProcessingInstructions = true });
                    root = XDocument.Load(xml).Root;
                }
                catch (XmlException) { }
            return parts[path] = root;
        }

        Dictionary<string, (string Type, string Target)> Links(string path)
        {
            if (links.TryGetValue(path, out var known)) return known;
            var found = new Dictionary<string, (string, string)>();
            int slash = path.LastIndexOf('/');
            string folder = slash < 0 ? "" : path[..slash];
            foreach (var link in Part($"{folder}/_rels/{path[(slash + 1)..]}.rels")?.Elements() ?? [])
                if (link.Attribute("TargetMode")?.Value != "External" && link.Attribute("Id")?.Value is { } id && link.Attribute("Target")?.Value is { } target)
                    found[id] = (link.Attribute("Type")?.Value ?? "", Whole(folder, target));
            return links[path] = found;

            static string Whole(string folder, string target)
            {
                if (target.StartsWith('/')) return target[1..];
                var steps = new List<string>(folder.Split('/', StringSplitOptions.RemoveEmptyEntries));
                foreach (string step in target.Split('/', StringSplitOptions.RemoveEmptyEntries))
                    if (step == "..") { if (steps.Count > 0) steps.RemoveAt(steps.Count - 1); }
                    else if (step != ".") steps.Add(step);
                return string.Join('/', steps);
            }
        }

        string? Link(string path, string? id) => id is not null && Links(path).TryGetValue(id, out var link) ? link.Target : null;
        string? LinkOf(string path, string type) => Links(path).Values.Where(l => l.Type.EndsWith(type, StringComparison.Ordinal)).Select(l => l.Target).FirstOrDefault();
        static string? Relation(XElement e, string name) => e.Attributes().FirstOrDefault(a => a.Name.LocalName == name && a.Name.NamespaceName.Length > 0)?.Value;

        static bool Yes(XElement? e, string name) => e?.Attribute(name)?.Value is "1" or "true" or "on";
        static double Emu(XElement? e, string name, double usual) => Number(e, name, usual) / 9525;
    }

    internal static double Number(XElement? e, string name, double usual) =>
        double.TryParse(e?.Attribute(name)?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value) ? value : usual;

    /// <summary>The colours, fonts and styles of a theme, seen through the colour map of its master.</summary>
    sealed class Look
    {
        readonly Dictionary<string, Ink> scheme = new();
        readonly XElement? map, styles, fonts;
        public string Path { get; }
        public XElement? TextDefault { get; }

        public Look(XElement? theme, string path, XElement? map)
        {
            Path = path;
            this.map = map;
            var elements = theme?.Child("themeElements");
            styles = elements?.Child("fmtScheme");
            fonts = elements?.Child("fontScheme");
            TextDefault = theme?.Child("objectDefaults")?.Child("txDef")?.Child("lstStyle");
            foreach (var color in elements?.Child("clrScheme")?.Elements() ?? [])
                if (Color(color) is { } ink) scheme[color.Name.LocalName] = ink;
        }

        public Ink? Scheme(string name)
        {
            string real = map?.Attribute(name)?.Value ?? name switch { "bg1" => "lt1", "tx1" => "dk1", "bg2" => "lt2", "tx2" => "dk2", _ => name };
            return scheme.TryGetValue(real, out var color) ? color : null;
        }

        public string? Font(string face)
        {
            if (!face.StartsWith('+')) return face;
            string? real = fonts?.Child(face.StartsWith("+mj", StringComparison.Ordinal) ? "majorFont" : "minorFont")?.Child("latin")?.Attribute("typeface")?.Value;
            return string.IsNullOrEmpty(real) ? null : real;
        }

        public SlidePaint? StyleFill(int index, Ink? color, Func<XElement, Ink?, SlidePaint?> read)
        {
            var fill = index >= 1001 ? styles?.Child("bgFillStyleLst")?.Elements().ElementAtOrDefault(index - 1001) : index >= 1 ? styles?.Child("fillStyleLst")?.Elements().ElementAtOrDefault(index - 1) : null;
            return fill is null ? null : read(fill, color);
        }

        public XElement? StyleLine(int index) => index < 1 ? null : styles?.Child("lnStyleLst")?.Elements().ElementAtOrDefault(index - 1);

        /// <param name="style">What the shape gives where the theme leaves the colour open.</param>
        public Ink? Color(XElement? holder, Ink? style = null)
        {
            foreach (var color in holder?.Elements() ?? [])
            {
                string? value = color.Attribute("val")?.Value;
                Ink? ink = color.Name.LocalName switch
                {
                    "srgbClr" => Hex(value),
                    "sysClr" => Hex(color.Attribute("lastClr")?.Value) ?? (value == "window" ? new Ink(255, 255, 255, 255) : new Ink(255, 0, 0, 0)),
                    "schemeClr" => value == "phClr" ? style : value is null ? null : Scheme(value),
                    "scrgbClr" => new Ink(255, Linear(Number(color, "r", 0) / 100000), Linear(Number(color, "g", 0) / 100000), Linear(Number(color, "b", 0) / 100000)),
                    "hslClr" => FromHsl(Number(color, "hue", 0) / 21600000, Number(color, "sat", 0) / 100000, Number(color, "lum", 0) / 100000, 255),
                    "prstClr" => Named(value),
                    _ => null
                };
                if (ink is { } plain) return Changed(plain, color);
            }
            return null;
        }

        static Ink Changed(Ink ink, XElement color)
        {
            foreach (var change in color.Elements())
            {
                double by = Number(change, "val", 100000) / 100000;
                switch (change.Name.LocalName)
                {
                    case "alpha": ink = ink with { A = Byte(by * 255) }; break;
                    case "alphaMod": ink = ink with { A = Byte(ink.A * by) }; break;
                    // White and black are mixed in linear light, as the format asks.
                    case "tint": ink = new(ink.A, Linear(1 - (1 - Light(ink.R)) * by), Linear(1 - (1 - Light(ink.G)) * by), Linear(1 - (1 - Light(ink.B)) * by)); break;
                    case "shade": ink = new(ink.A, Linear(Light(ink.R) * by), Linear(Light(ink.G) * by), Linear(Light(ink.B) * by)); break;
                    case "lumMod" or "lumOff" or "satMod" or "satOff" or "hueMod" or "hueOff":
                    {
                        var (h, s, l) = ToHsl(ink);
                        switch (change.Name.LocalName)
                        {
                            case "lumMod": l *= by; break;
                            case "lumOff": l += by; break;
                            case "satMod": s *= by; break;
                            case "satOff": s += by; break;
                            case "hueMod": h *= by; break;
                            default: h += Number(change, "val", 0) / 21600000; break;
                        }
                        ink = FromHsl(h, Math.Clamp(s, 0, 1), Math.Clamp(l, 0, 1), ink.A);
                        break;
                    }
                    case "gray": { byte g = Byte(0.299 * ink.R + 0.587 * ink.G + 0.114 * ink.B); ink = new(ink.A, g, g, g); break; }
                    case "inv": ink = new(ink.A, (byte)(255 - ink.R), (byte)(255 - ink.G), (byte)(255 - ink.B)); break;
                }
            }
            return ink;
        }

        static byte Byte(double value) => (byte)Math.Clamp(Math.Round(value), 0, 255);
        static double Light(byte value) => value / 255.0 is var c && c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        static byte Linear(double value) => Byte(255 * (value <= 0.0031308 ? value * 12.92 : 1.055 * Math.Pow(value, 1 / 2.4) - 0.055));
        static Ink? Hex(string? text) => text is { Length: 6 } && int.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb) ? new Ink(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb) : null;

        static Ink? Named(string? name) => name switch
        {
            "black" => Hex("000000"), "white" => Hex("FFFFFF"), "red" => Hex("FF0000"), "green" => Hex("008000"), "blue" => Hex("0000FF"), "yellow" => Hex("FFFF00"), "orange" => Hex("FFA500"),
            "gray" or "grey" => Hex("808080"), "ltGray" or "lightGray" => Hex("D3D3D3"), "dkGray" or "darkGray" => Hex("A9A9A9"), "purple" => Hex("800080"), "cyan" => Hex("00FFFF"), "magenta" => Hex("FF00FF"),
            "navy" => Hex("000080"), "teal" => Hex("008080"), "maroon" => Hex("800000"), "silver" => Hex("C0C0C0"), "gold" => Hex("FFD700"), "pink" => Hex("FFC0CB"), "brown" => Hex("A52A2A"), _ => null
        };

        static (double H, double S, double L) ToHsl(Ink ink)
        {
            double r = ink.R / 255.0, g = ink.G / 255.0, b = ink.B / 255.0, most = Math.Max(r, Math.Max(g, b)), least = Math.Min(r, Math.Min(g, b)), l = (most + least) / 2, d = most - least;
            if (d == 0) return (0, 0, l);
            double h = most == r ? (g - b) / d + (g < b ? 6 : 0) : most == g ? (b - r) / d + 2 : (r - g) / d + 4;
            return (h / 6, l > 0.5 ? d / (2 - most - least) : d / (most + least), l);
        }

        static Ink FromHsl(double h, double s, double l, byte alpha)
        {
            h -= Math.Floor(h);
            double q = l < 0.5 ? l * (1 + s) : l + s - l * s, p = 2 * l - q;
            return new(alpha, Part(h + 1 / 3.0), Part(h), Part(h - 1 / 3.0));
            byte Part(double t)
            {
                t -= Math.Floor(t);
                return Byte(255 * (t < 1 / 6.0 ? p + (q - p) * 6 * t : t < 0.5 ? q : t < 2 / 3.0 ? p + (q - p) * (2 / 3.0 - t) * 6 : p));
            }
        }
    }
}

internal static class SlideXml
{
    /// <summary>The first child of that name, whatever its namespace: a diagram and a strict file use their own.</summary>
    public static XElement? Child(this XElement e, string name) => e.Elements().FirstOrDefault(c => c.Name.LocalName == name);
}
