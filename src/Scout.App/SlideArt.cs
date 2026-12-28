using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Scout.Core;
using Path = System.Windows.Shapes.Path;

namespace Scout;

/// <summary>The pictures of one document, read once and never on the thread of the screen.</summary>
internal sealed class OfficePictures(string path, CancellationToken token)
{
    readonly ConcurrentDictionary<string, Lazy<Task<ImageSource?>>> known = new();

    public Task<ImageSource?> LoadAsync(string part) => known.GetOrAdd(part, name => new(() => Task.Run(() => Read(name)))).Value;

    ImageSource? Read(string part)
    {
        if (token.IsCancellationRequested) return null;
        try
        {
            if (OfficePackage.ReadPart(path, part) is not { } bytes) return null;
            if (OfficeMetafile.Is(part)) return OfficeMetafile.Read(bytes, part);
            using var size = new MemoryStream(bytes);
            var frame = BitmapDecoder.Create(size, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];
            int width = frame.PixelWidth, height = frame.PixelHeight;
            using var from = new MemoryStream(bytes);
            var picture = new BitmapImage();
            picture.BeginInit();
            picture.CacheOption = BitmapCacheOption.OnLoad;
            picture.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (width >= height && width > 1920) picture.DecodePixelWidth = 1920;
            else if (height > width && height > 1920) picture.DecodePixelHeight = 1920;
            picture.StreamSource = from;
            picture.EndInit();
            picture.Freeze();
            return picture;
        }
        // A picture of a kind that Windows does not open leaves its place empty; the rest of the slide is still seen.
        catch (Exception error) when (error is IOException or InvalidDataException or NotSupportedException or FileFormatException or ArgumentException or OverflowException or OutOfMemoryException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { return null; }
    }
}

/// <summary>Draws the slides of a <see cref="SlideDeck"/>, at their own size: who shows them scales them.</summary>
internal static class SlideArt
{
    /// <param name="marks">Receives the matches of the terms, in the order of <see cref="Texts"/>.</param>
    public static Canvas Draw(SlideDeck deck, DeckSlide slide, OfficePictures pictures, IReadOnlyList<string> terms, List<MatchMark> marks)
    {
        var canvas = new Canvas { Width = deck.Width, Height = deck.Height, ClipToBounds = true, FlowDirection = FlowDirection.LeftToRight, UseLayoutRounding = false, SnapsToDevicePixels = false };
        TextOptions.SetTextFormattingMode(canvas, TextFormattingMode.Ideal);
        canvas.Children.Add(new Rectangle { Width = deck.Width, Height = deck.Height, Fill = Brush(slide.Background, pictures) });
        foreach (var shape in slide.Shapes) canvas.Children.Add(Draw(shape, pictures, terms, marks));
        return canvas;
    }

    /// <summary>The texts that can be found in a slide, in the order in which they are drawn.</summary>
    public static IEnumerable<string> Texts(DeckSlide slide) => slide.Shapes.SelectMany(shape =>
        (shape.Text is { } text ? text.Paragraphs : []).Concat(shape.Table is { } table ? table.Cells.SelectMany(row => row).Where(cell => !cell.Covered).SelectMany(cell => cell.Text.Paragraphs) : [])).Select(p => p.Text);

    /// <summary>A small picture of the slide, with all its pictures in place.</summary>
    public static async Task<ImageSource?> ThumbAsync(SlideDeck deck, DeckSlide slide, OfficePictures pictures, double width, CancellationToken token)
    {
        await Task.WhenAll(slide.Shapes.Select(s => s.Fill).Append(slide.Background).OfType<PicturePaint>().Select(p => pictures.LoadAsync(p.Part)));
        await Application.Current.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
        if (token.IsCancellationRequested) return null;
        double scale = width / deck.Width;
        var drawn = Draw(deck, slide, pictures, [], []);
        drawn.LayoutTransform = new ScaleTransform(scale, scale);
        var size = new Size(width, deck.Height * scale);
        var room = new Border { Child = drawn };
        room.Measure(size);
        room.Arrange(new Rect(size));
        room.UpdateLayout();
        var picture = new RenderTargetBitmap(Math.Max(1, (int)Math.Round(size.Width * 2)), Math.Max(1, (int)Math.Round(size.Height * 2)), 192, 192, PixelFormats.Pbgra32);
        picture.Render(room);
        picture.Freeze();
        return picture;
    }

    // ---- Shapes

    static UIElement Draw(SlideShape shape, OfficePictures pictures, IReadOnlyList<string> terms, List<MatchMark> marks)
    {
        var place = new Canvas { Width = shape.Width, Height = shape.Height };
        Canvas.SetLeft(place, shape.X);
        Canvas.SetTop(place, shape.Y);
        if (shape.Angle != 0) { place.RenderTransformOrigin = new Point(0.5, 0.5); place.RenderTransform = new RotateTransform(shape.Angle); }

        if (shape.Fill is not null || shape.Line is not null)
        {
            var fill = Brush(shape.Fill, pictures);
            foreach (var (outline, filled, stroked) in Outline(shape))
            {
                var path = new Path { Data = outline, Fill = filled ? fill : null };
                if (stroked && shape.Line is { } line) Stroke(path, line, pictures);
                if (shape.FlipX || shape.FlipY) path.RenderTransform = new ScaleTransform(shape.FlipX ? -1 : 1, shape.FlipY ? -1 : 1, shape.Width / 2, shape.Height / 2);
                if (shape.Shadow is { } shadow) path.Effect = Fall(shadow);
                place.Children.Add(path);
            }
        }
        if (shape.Table is { } table) Table(place, shape, table, pictures, terms, marks);
        if (shape.Chart is { } chart) Chart(place, shape.Width, shape.Height, chart);
        if (shape.Text is { } text)
        {
            var (left, top, right, bottom) = Room(shape);
            var box = Write(text, Math.Max(1, shape.Width - left - right), Math.Max(1, shape.Height - top - bottom), terms, marks, out _);
            Canvas.SetLeft(box, left);
            Canvas.SetTop(box, top);
            place.Children.Add(box);
        }
        return place;
    }

    /// <summary>Only the shape of a box of Word, from its corner.</summary>
    internal static void Outline(DrawingContext dc, WordFrame frame)
    {
        if (frame.Fill is null && frame.Line is null) return;
        var fill = frame.Fill is { } ink ? Solid(ink) : null;
        var pen = frame.Line is { } line ? new Pen(Solid(line.Color), line.Width) { LineJoin = PenLineJoin.Round } : null;
        if (frame.Flip) dc.PushTransform(new ScaleTransform(1, -1, 0, frame.Height / 2));
        foreach (var (outline, filled, stroked) in Outline(new SlideShape(0, 0, frame.Width, frame.Height, 0, false, false) { Geometry = frame.Shape })) dc.DrawGeometry(filled ? fill : null, stroked ? pen : null, outline);
        if (frame.Flip) dc.Pop();
    }

    static System.Windows.Media.Effects.Effect Fall(SlideShadow shadow)
    {
        var effect = new System.Windows.Media.Effects.DropShadowEffect
        {
            Color = System.Windows.Media.Color.FromRgb(shadow.Color.R, shadow.Color.G, shadow.Color.B), Opacity = shadow.Color.A / 255.0, BlurRadius = shadow.Blur, ShadowDepth = shadow.Distance,
            // Windows counts the angle the other way round.
            Direction = ((-shadow.Angle % 360) + 360) % 360
        };
        effect.Freeze();
        return effect;
    }

    static void Stroke(Shape path, SlideStroke line, OfficePictures pictures)
    {
        path.Stroke = Brush(line.Paint, pictures);
        path.StrokeThickness = line.Width;
        path.StrokeLineJoin = PenLineJoin.Round;
        double[]? dashes = line.Dash switch { "dot" or "sysDot" => [1, 2], "dash" => [4, 3], "sysDash" => [3, 1], "lgDash" => [8, 3], "dashDot" or "sysDashDot" => [4, 3, 1, 3], "lgDashDot" => [8, 3, 1, 3], "lgDashDotDot" or "sysDashDotDot" => [8, 3, 1, 3, 1, 3], _ => null };
        if (dashes is not null) path.StrokeDashArray = new DoubleCollection(dashes);
    }

    internal static Brush? Brush(SlidePaint? paint, OfficePictures pictures)
    {
        switch (paint)
        {
            case SolidPaint solid: return Solid(solid.Color);
            case GradientPaint gradient:
            {
                var stops = new GradientStopCollection(gradient.Stops.Select(s => new GradientStop(Color(s.Color), s.Offset)));
                Brush brush;
                if (gradient.Radial) brush = new RadialGradientBrush(stops) { RadiusX = 0.71, RadiusY = 0.71 };
                else
                {
                    // The line goes from side to side of the shape, whatever its angle.
                    double angle = gradient.Angle * Math.PI / 180, x = Math.Cos(angle), y = Math.Sin(angle), reach = (Math.Abs(x) + Math.Abs(y)) / 2;
                    brush = new LinearGradientBrush(stops, new Point(0.5 - x * reach, 0.5 - y * reach), new Point(0.5 + x * reach, 0.5 + y * reach));
                }
                brush.Freeze();
                return brush;
            }
            case PicturePaint picture:
            {
                var (left, top, right, bottom) = picture.Crop;
                var brush = new ImageBrush { Stretch = Stretch.Fill, Opacity = picture.Opacity, Viewbox = new Rect(left, top, Math.Max(0.01, 1 - left - right), Math.Max(0.01, 1 - top - bottom)) };
                RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.HighQuality);
                var load = pictures.LoadAsync(picture.Part);
                if (load.IsCompletedSuccessfully) brush.ImageSource = load.Result;
                else _ = Later();
                return brush;
                async Task Later() => brush.ImageSource = await load;
            }
            default: return null;
        }
    }

    static Color Color(Ink ink) => System.Windows.Media.Color.FromArgb(ink.A, ink.R, ink.G, ink.B);
    internal static SolidColorBrush Solid(Ink ink)
    {
        var brush = new SolidColorBrush(Color(ink));
        brush.Freeze();
        return brush;
    }

    /// <summary>What the outline of the shape leaves for its text.</summary>
    static (double, double, double, double) Room(SlideShape shape)
    {
        double w = shape.Width, h = shape.Height;
        return shape.Paths is not null ? (0, 0, 0, 0) : shape.Geometry switch
        {
            "ellipse" => (w * 0.146, h * 0.146, w * 0.146, h * 0.146),
            "diamond" => (w * 0.25, h * 0.25, w * 0.25, h * 0.25),
            "triangle" => (w * 0.25, h * 0.5, w * 0.25, 0),
            "hexagon" or "chevron" or "parallelogram" => (Math.Min(w, h) * 0.25, 0, Math.Min(w, h) * 0.25, 0),
            "homePlate" => (0, 0, Math.Min(w, h) * 0.25, 0),
            "rightArrow" => (0, h * 0.25, Math.Min(w, h) * 0.25, h * 0.25),
            "leftArrow" => (Math.Min(w, h) * 0.25, h * 0.25, 0, h * 0.25),
            "roundRect" => Even(Math.Min(w, h) * 0.05),
            _ => (0, 0, 0, 0)
        };
        static (double, double, double, double) Even(double x) => (x, x, x, x);
    }

    static IEnumerable<(Geometry, bool Filled, bool Stroked)> Outline(SlideShape shape)
    {
        double w = shape.Width, h = shape.Height, side = Math.Min(w, h);
        if (shape.Paths is { } paths)
        {
            foreach (var path in paths) yield return (Drawn(path, w, h), path.Filled, path.Stroked);
            yield break;
        }
        double Adjust(string name, double usual) => shape.Adjust.GetValueOrDefault(name, usual) / 100000;
        Geometry Rounded(double radius) => new RectangleGeometry(new Rect(0, 0, w, h), radius, radius);
        Geometry Points(params (double X, double Y)[] points) => Polygon(points.Select(p => new Point(p.X, p.Y)));
        bool open = false;
        Geometry outline;
        switch (shape.Geometry)
        {
            case "line" or "straightConnector1": outline = new LineGeometry(new Point(0, 0), new Point(w, h)); open = true; break;
            case "bentConnector2": outline = Trace((0, 0), (w, 0), (w, h)); open = true; break;
            case "bentConnector3" or "bentConnector4" or "bentConnector5": { double x = w * Adjust("adj1", 50000); outline = Trace((0, 0), (x, 0), (x, h), (w, h)); open = true; break; }
            case "curvedConnector2" or "curvedConnector3" or "curvedConnector4" or "curvedConnector5":
                outline = Curve(new Point(0, 0), new Point(w / 2, 0), new Point(w / 2, h), new Point(w, h)); open = true; break;
            case "roundRect" or "flowChartAlternateProcess": outline = Rounded(side * Math.Clamp(Adjust("adj", 16667), 0, 0.5)); break;
            case "flowChartTerminator": outline = Rounded(side / 2); break;
            case "round2SameRect": outline = TopRounded(w, h, side * Math.Clamp(Adjust("adj1", 16667), 0, 0.5)); break;
            case "snip1Rect": { double c = side * Adjust("adj", 16667); outline = Points((0, 0), (w - c, 0), (w, c), (w, h), (0, h)); break; }
            case "ellipse" or "flowChartConnector": outline = new EllipseGeometry(new Rect(0, 0, w, h)); break;
            case "donut": { double c = side * Math.Clamp(Adjust("adj", 25000), 0, 0.5); outline = new CombinedGeometry(GeometryCombineMode.Exclude, new EllipseGeometry(new Rect(0, 0, w, h)), new EllipseGeometry(new Rect(c, c, Math.Max(0, w - 2 * c), Math.Max(0, h - 2 * c)))); break; }
            case "triangle" or "flowChartExtract": outline = Points((w * Adjust("adj", 50000), 0), (w, h), (0, h)); break;
            case "rtTriangle": outline = Points((0, 0), (w, h), (0, h)); break;
            case "diamond" or "flowChartDecision": outline = Points((w / 2, 0), (w, h / 2), (w / 2, h), (0, h / 2)); break;
            case "parallelogram" or "flowChartInputOutput": { double c = Math.Min(w, side * Adjust("adj", 25000)); outline = Points((c, 0), (w, 0), (w - c, h), (0, h)); break; }
            case "trapezoid": { double c = Math.Min(w / 2, side * Adjust("adj", 25000)); outline = Points((c, 0), (w - c, 0), (w, h), (0, h)); break; }
            case "hexagon": { double c = Math.Min(w / 2, side * Adjust("adj", 25000)); outline = Points((c, 0), (w - c, 0), (w, h / 2), (w - c, h), (c, h), (0, h / 2)); break; }
            case "octagon": { double c = side * Adjust("adj", 29289); outline = Points((c, 0), (w - c, 0), (w, c), (w, h - c), (w - c, h), (c, h), (0, h - c), (0, c)); break; }
            case "pentagon": outline = Points((w / 2, 0), (w, h * 0.382), (w * 0.809, h), (w * 0.191, h), (0, h * 0.382)); break;
            case "homePlate": { double c = Math.Min(w, side * Adjust("adj", 50000)); outline = Points((0, 0), (w - c, 0), (w, h / 2), (w - c, h), (0, h)); break; }
            case "chevron": { double c = Math.Min(w, side * Adjust("adj", 50000)); outline = Points((0, 0), (w - c, 0), (w, h / 2), (w - c, h), (0, h), (c, h / 2)); break; }
            case "rightArrow" or "leftArrow" or "leftRightArrow":
            {
                double body = h * Math.Clamp(Adjust("adj1", 50000), 0, 1) / 2, head = Math.Min(shape.Geometry == "leftRightArrow" ? w / 2 : w, side * Adjust("adj2", 50000)), top = h / 2 - body, low = h / 2 + body;
                outline = shape.Geometry switch
                {
                    "rightArrow" => Points((0, top), (w - head, top), (w - head, 0), (w, h / 2), (w - head, h), (w - head, low), (0, low)),
                    "leftArrow" => Points((w, top), (head, top), (head, 0), (0, h / 2), (head, h), (head, low), (w, low)),
                    _ => Points((0, h / 2), (head, 0), (head, top), (w - head, top), (w - head, 0), (w, h / 2), (w - head, h), (w - head, low), (head, low), (head, h))
                };
                break;
            }
            case "downArrow" or "upArrow":
            {
                double body = w * Math.Clamp(Adjust("adj1", 50000), 0, 1) / 2, head = Math.Min(h, side * Adjust("adj2", 50000)), left = w / 2 - body, right = w / 2 + body;
                outline = shape.Geometry == "downArrow" ? Points((left, 0), (right, 0), (right, h - head), (w, h - head), (w / 2, h), (0, h - head), (left, h - head)) : Points((left, h), (right, h), (right, head), (w, head), (w / 2, 0), (0, head), (left, head));
                break;
            }
            case "star5": outline = Star(5, w, h, 0.382); break;
            case "star4": outline = Star(4, w, h, 0.25); break;
            case "star6": outline = Star(6, w, h, 0.577); break;
            case "star8": outline = Star(8, w, h, 0.75); break;
            case "plus" or "mathPlus": { double c = side * (shape.Geometry == "plus" ? Adjust("adj", 25000) : 0.38); outline = Points((c, 0), (w - c, 0), (w - c, c), (w, c), (w, h - c), (w - c, h - c), (w - c, h), (c, h), (c, h - c), (0, h - c), (0, c), (c, c)); break; }
            case "can" or "flowChartMagneticDisk":
            {
                double c = Math.Min(h / 2, side * Adjust("adj", 25000)) / 2;
                outline = Geometry.Parse(FormattableString.Invariant($"M0,{c} A{w / 2},{c} 0 0 1 {w},{c} L{w},{h - c} A{w / 2},{c} 0 0 1 0,{h - c} Z M{w},{c} A{w / 2},{c} 0 0 1 0,{c}"));
                break;
            }
            case "wedgeRectCallout" or "wedgeRoundRectCallout" or "wedgeEllipseCallout":
            {
                Geometry body = shape.Geometry == "wedgeRectCallout" ? new RectangleGeometry(new Rect(0, 0, w, h)) : shape.Geometry == "wedgeEllipseCallout" ? new EllipseGeometry(new Rect(0, 0, w, h)) : Rounded(side * Adjust("adj3", 16667));
                double tipX = w * (0.5 + Adjust("adj1", -20833)), tipY = h * (0.5 + Adjust("adj2", 62500)), wide = side * 0.12;
                bool across = Math.Abs(tipX - w / 2) / Math.Max(1, w) > Math.Abs(tipY - h / 2) / Math.Max(1, h);
                double baseX = Math.Clamp(tipX, w * 0.25, w * 0.75), baseY = Math.Clamp(tipY, h * 0.25, h * 0.75);
                var tail = across ? Points((baseX, h / 2 - wide), (tipX, tipY), (baseX, h / 2 + wide)) : Points((baseX - wide, h / 2), (tipX, tipY), (baseX + wide, h / 2));
                outline = new CombinedGeometry(GeometryCombineMode.Union, body, tail);
                break;
            }
            case "leftBracket": outline = Trace((w, 0), (0, 0), (0, h), (w, h)); open = true; break;
            case "rightBracket": outline = Trace((0, 0), (w, 0), (w, h), (0, h)); open = true; break;
            case "leftBrace": outline = Geometry.Parse(FormattableString.Invariant($"M{w},0 Q{w / 2},0 {w / 2},{h * 0.1} L{w / 2},{h * 0.4} Q{w / 2},{h / 2} 0,{h / 2} Q{w / 2},{h / 2} {w / 2},{h * 0.6} L{w / 2},{h * 0.9} Q{w / 2},{h} {w},{h}")); open = true; break;
            case "rightBrace": outline = Geometry.Parse(FormattableString.Invariant($"M0,0 Q{w / 2},0 {w / 2},{h * 0.1} L{w / 2},{h * 0.4} Q{w / 2},{h / 2} {w},{h / 2} Q{w / 2},{h / 2} {w / 2},{h * 0.6} L{w / 2},{h * 0.9} Q{w / 2},{h} 0,{h}")); open = true; break;
            // An arc or a frame drawn as a full rectangle would hide what is under it.
            case "arc" or "bracketPair" or "bracePair": yield break;
            case "frame": { double c = side * Adjust("adj1", 12500); outline = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(0, 0, w, h)), new RectangleGeometry(new Rect(c, c, Math.Max(0, w - 2 * c), Math.Max(0, h - 2 * c)))); break; }
            default: outline = new RectangleGeometry(new Rect(0, 0, w, h)); break;
        }
        yield return (outline, !open, true);
        if (open && shape.Line is { } line && Ends(shape.Geometry, w, h) is var (start, from, end, to))
        {
            if (line.Head != "none") yield return (Arrow(start, from, line.Width), true, true);
            if (line.Tail != "none") yield return (Arrow(end, to, line.Width), true, true);
        }
    }

    // Where each end of a line is, and the point it comes from.
    static (Point Start, Point From, Point End, Point To) Ends(string geometry, double w, double h) => geometry switch
    {
        "bentConnector2" => (new(0, 0), new(1, 0), new(w, h), new(w, h - 1)),
        _ when geometry.StartsWith("bent", StringComparison.Ordinal) || geometry.StartsWith("curved", StringComparison.Ordinal) => (new(0, 0), new(1, 0), new(w, h), new(w - 1, h)),
        _ => (new(0, 0), new(w, h), new(w, h), new(0, 0))
    };

    static Geometry Arrow(Point tip, Point from, double width)
    {
        var back = from - tip;
        if (back.Length < 0.01) return Geometry.Empty;
        back.Normalize();
        double size = Math.Max(7, width * 3);
        var side = new Vector(-back.Y, back.X) * size / 2;
        // Drawn as an outline, so it takes the colour of the line and needs no fill of its own.
        return Polygon([tip, tip + back * size + side, tip + back * size - side, tip, tip + back * size * 0.9]);
    }

    static Geometry Polygon(IEnumerable<Point> points)
    {
        var all = points.ToList();
        var figure = new PathFigure(all[0], [new PolyLineSegment(all.Skip(1), true)], true);
        return new PathGeometry([figure]);
    }

    static Geometry Trace(params (double X, double Y)[] points) => new PathGeometry([new PathFigure(new Point(points[0].X, points[0].Y), [new PolyLineSegment(points.Skip(1).Select(p => new Point(p.X, p.Y)), true)], false)]);
    static Geometry Curve(Point a, Point b, Point c, Point d) => new PathGeometry([new PathFigure(a, [new BezierSegment(b, c, d, true)], false)]);
    static Geometry TopRounded(double w, double h, double r) => Geometry.Parse(FormattableString.Invariant($"M0,{r} A{r},{r} 0 0 1 {r},0 L{w - r},0 A{r},{r} 0 0 1 {w},{r} L{w},{h} L0,{h} Z"));

    static Geometry Star(int points, double w, double h, double inner) => Polygon(Enumerable.Range(0, points * 2).Select(i =>
    {
        double reach = i % 2 == 0 ? 0.5 : 0.5 * inner, angle = Math.PI * i / points - Math.PI / 2;
        return new Point(w * (0.5 + reach * Math.Cos(angle)), h * (0.5 + reach * Math.Sin(angle)));
    }));

    static Geometry Drawn(SlidePath path, double width, double height)
    {
        var geometry = new StreamGeometry { FillRule = FillRule.EvenOdd };
        double sx = width / path.Width, sy = height / path.Height;
        using (var pen = geometry.Open())
        {
            Point at = default, first = default;
            bool begun = false;
            foreach (var (kind, p) in path.Steps)
            {
                Point To(int i) => new(p[i] * sx, p[i + 1] * sy);
                if (kind != 'M' && kind != 'Z' && !begun) { pen.BeginFigure(at, true, false); begun = true; }
                switch (kind)
                {
                    case 'M': at = first = To(0); pen.BeginFigure(at, true, Closes(path.Steps, p)); begun = true; break;
                    case 'L': pen.LineTo(at = To(0), true, true); break;
                    case 'Q': pen.QuadraticBezierTo(To(0), at = To(2), true, true); break;
                    case 'C': pen.BezierTo(To(0), To(2), at = To(4), true, true); break;
                    case 'A':
                    {
                        double rx = p[0] * sx, ry = p[1] * sy, start = p[2] * Math.PI / 180, sweep = Math.Clamp(p[3], -359.99, 359.99) * Math.PI / 180;
                        if (rx <= 0 || ry <= 0) break;
                        // The angles of the format are those of the ellipse as it is seen, not of the circle it comes from.
                        double from = Math.Atan2(Math.Sin(start) * rx, Math.Cos(start) * ry), cx = at.X - rx * Math.Cos(from), cy = at.Y - ry * Math.Sin(from);
                        double end = start + sweep, to = Math.Atan2(Math.Sin(end) * rx, Math.Cos(end) * ry);
                        at = new(cx + rx * Math.Cos(to), cy + ry * Math.Sin(to));
                        pen.ArcTo(at, new Size(rx, ry), 0, Math.Abs(sweep) > Math.PI, sweep > 0 ? SweepDirection.Clockwise : SweepDirection.Counterclockwise, true, true);
                        break;
                    }
                    case 'Z': at = first; begun = false; break;
                }
            }
        }
        geometry.Freeze();
        return geometry;

        static bool Closes(IReadOnlyList<(char Kind, double[] Points)> steps, double[] start)
        {
            int i = 0;
            while (i < steps.Count && !ReferenceEquals(steps[i].Points, start)) i++;
            for (i++; i < steps.Count && steps[i].Kind != 'M'; i++) if (steps[i].Kind == 'Z') return true;
            return false;
        }
    }

    // ---- Text

    static Canvas Write(SlideText text, double width, double height, IReadOnlyList<string> terms, List<MatchMark> marks, out double needed)
    {
        bool standing = text.Angle is 90 or 270;
        double wide = standing ? height : width, tall = standing ? width : height;
        double room = Math.Max(1, wide - text.Left - text.Right), free = tall - text.Top - text.Bottom;
        double shrink = 1;
        StackPanel lines;
        List<MatchMark> found;
        while (true)
        {
            found = [];
            lines = new StackPanel();
            bool first = true;
            foreach (var paragraph in text.Paragraphs)
            {
                lines.Children.Add(Write(paragraph, text.Wrap, shrink, first, terms, found));
                first = false;
            }
            lines.Measure(new Size(text.Wrap ? room : double.PositiveInfinity, double.PositiveInfinity));
            // The fonts of this computer may be wider than those of the author.
            if (!text.Shrinks || lines.DesiredSize.Height <= free + 1 || shrink < 0.45) break;
            shrink *= 0.92;
        }
        marks.AddRange(found);
        needed = lines.DesiredSize.Height + text.Top + text.Bottom;
        string align = text.Paragraphs.Count > 0 ? text.Paragraphs[0].Align : "l";
        double left = text.Left;
        lines.Width = room;
        if (!text.Wrap)
        {
            lines.Width = lines.DesiredSize.Width;
            left += align switch { "ctr" => (room - lines.Width) / 2, "r" => room - lines.Width, _ => 0 };
        }
        Canvas.SetLeft(lines, left);
        Canvas.SetTop(lines, text.Top + text.Anchor switch { "ctr" => (free - lines.DesiredSize.Height) / 2, "b" => free - lines.DesiredSize.Height, _ => 0 });
        var box = new Canvas { Width = width, Height = height };
        if (text.Angle == 0) { box.Children.Add(lines); return box; }
        var turned = new Canvas { Width = wide, Height = tall, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new RotateTransform(text.Angle) };
        turned.Children.Add(lines);
        Canvas.SetLeft(turned, (width - wide) / 2);
        Canvas.SetTop(turned, (height - tall) / 2);
        box.Children.Add(turned);
        return box;
    }

    static FrameworkElement Write(SlideParagraph paragraph, bool wrap, double shrink, bool first, IReadOnlyList<string> terms, List<MatchMark> marks)
    {
        double size = Math.Max(1, paragraph.Size * shrink), before = first ? 0 : paragraph.Before * shrink, after = paragraph.After * shrink;
        var line = Block(paragraph.Runs.Count > 0 ? paragraph.Runs[0].Font : null, size, paragraph.Runs.Count > 0 ? paragraph.Runs[0].Color : paragraph.BulletColor);
        line.TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap;
        line.TextAlignment = paragraph.Align switch { "ctr" => TextAlignment.Center, "r" => TextAlignment.Right, "just" or "dist" => TextAlignment.Justify, _ => TextAlignment.Left };
        // What goes between this line and the next one when both are copied.
        line.Tag = "\n";
        double hanging = paragraph.Bullet is null && paragraph.Indent > 0 ? paragraph.Indent : 0;
        line.Margin = new Thickness(Math.Max(0, paragraph.Left), before, 0, after);
        double most = paragraph.Runs.Count > 0 ? paragraph.Runs.Max(r => r.Size) * shrink : size;
        if (paragraph.LineExact > 0) SetLine(paragraph.LineExact * shrink);
        else if (Math.Abs(paragraph.LinePercent - 1) > 0.01) SetLine(Math.Max(1, most * line.FontFamily.LineSpacing * paragraph.LinePercent));
        void SetLine(double height) { line.LineHeight = height; line.LineStackingStrategy = LineStackingStrategy.BlockLineHeight; }

        if (hanging > 0) line.Inlines.Add(new InlineUIContainer(new Border { Width = hanging }));
        OfficeText.Append(line.Inlines, paragraph.Runs.Select(run => (run.Text, (Func<string, Inline>)(text => Piece(run, text, shrink)))), terms, marks);
        if (paragraph.Runs.Count == 0) line.Text = " ";
        if (paragraph.Bullet is null) return line;

        var row = new Grid();
        double bulletSize = Math.Max(1, paragraph.BulletSize * shrink);
        var bullet = Block(paragraph.BulletFont ?? (paragraph.Runs.Count > 0 ? paragraph.Runs[0].Font : null), bulletSize, paragraph.BulletColor);
        bullet.Text = paragraph.Bullet;
        bullet.HorizontalAlignment = HorizontalAlignment.Left;
        // A smaller mark rests on the same line as the text.
        double drop = Math.Max(0, (size - bulletSize) * line.FontFamily.Baseline);
        bullet.Margin = new Thickness(Math.Max(0, paragraph.Left + paragraph.Indent), before + drop, 0, 0);
        if (line.LineStackingStrategy == LineStackingStrategy.BlockLineHeight) { bullet.LineHeight = line.LineHeight; bullet.LineStackingStrategy = LineStackingStrategy.BlockLineHeight; }
        row.Children.Add(bullet);
        row.Children.Add(line);
        return row;
    }

    static TextBlock Block(string? font, double size, Ink color) => new()
    {
        FontFamily = Face(font), FontSize = size, FontWeight = FontWeights.Normal, FontStyle = FontStyles.Normal, Foreground = Solid(color), LineStackingStrategy = LineStackingStrategy.MaxHeight, LineHeight = double.NaN, Padding = new Thickness(0)
    };

    // The name comes from the file: only a name, never the address of a font.
    internal static FontFamily Face(string? name) => string.IsNullOrWhiteSpace(name) || name.IndexOfAny(['#', '/', '\\', ':', '%']) >= 0 ? new FontFamily("Segoe UI") : new FontFamily(name + ", Segoe UI");

    static Run Piece(SlideRun source, string text, double shrink)
    {
        var run = new Run(text) { FontFamily = Face(source.Font), FontSize = Math.Max(1, source.Size * shrink * (source.Baseline != 0 ? 0.66 : 1)), Foreground = Solid(source.Color) };
        if (source.Bold) run.FontWeight = FontWeights.Bold;
        if (source.Italic) run.FontStyle = FontStyles.Italic;
        if (source.Baseline != 0) run.BaselineAlignment = source.Baseline > 0 ? BaselineAlignment.Superscript : BaselineAlignment.Subscript;
        if (OfficeText.Lines(source.Underline, source.Strike) is { } lines) run.TextDecorations = lines;
        return run;
    }

    // ---- Tables

    static void Table(Canvas place, SlideShape shape, SlideTable table, OfficePictures pictures, IReadOnlyList<string> terms, List<MatchMark> marks)
    {
        double total = table.Columns.Sum(), fit = total > 0 && shape.Width > 0 ? shape.Width / total : 1;
        var lefts = new double[table.Columns.Count + 1];
        for (int c = 0; c < table.Columns.Count; c++) lefts[c + 1] = lefts[c] + table.Columns[c] * fit;
        var heights = table.Rows.ToArray();
        var texts = new Dictionary<(int, int), (Canvas Box, double Width, SlideCell Cell)>();
        for (int r = 0; r < table.Cells.Count; r++)
            for (int c = 0; c < table.Cells[r].Count; c++)
            {
                var cell = table.Cells[r][c];
                if (cell.Covered) continue;
                double width = lefts[Math.Min(c + cell.Columns, table.Columns.Count)] - lefts[c];
                // The row grows with its text, as it does when it is written.
                var box = Write(cell.Text with { Anchor = "t" }, width, 1, terms, marks, out double needed);
                if (c + 1 < table.Cells[r].Count && Lines(box).LastOrDefault() is { } last) last.Tag = "\t";
                texts[(r, c)] = (box, needed, cell);
                if (cell.Rows == 1) heights[r] = Math.Max(heights[r], needed);
            }
        var tops = new double[heights.Length + 1];
        for (int r = 0; r < heights.Length; r++) tops[r + 1] = tops[r] + heights[r];

        var lines = new List<UIElement>();
        foreach (var ((r, c), (box, needed, cell)) in texts)
        {
            double x = lefts[c], y = tops[r], right = lefts[Math.Min(c + cell.Columns, table.Columns.Count)], bottom = tops[Math.Min(r + cell.Rows, heights.Length)];
            if (cell.Fill is not null) Put(new Rectangle { Width = Math.Max(0, right - x), Height = Math.Max(0, bottom - y), Fill = Brush(cell.Fill, pictures) }, x, y);
            Put(box, x, y + cell.Text.Anchor switch { "ctr" => Math.Max(0, (bottom - y - needed) / 2), "b" => Math.Max(0, bottom - y - needed), _ => 0 });
            foreach (var (border, x1, y1, x2, y2) in new[] { (cell.Borders[0], x, y, x, bottom), (cell.Borders[1], x, y, right, y), (cell.Borders[2], right, y, right, bottom), (cell.Borders[3], x, bottom, right, bottom) })
            {
                if (border is null) continue;
                var line = new Line { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2 };
                Stroke(line, border, pictures);
                lines.Add(line);
            }
        }
        foreach (var line in lines) place.Children.Add(line);
        void Put(UIElement e, double x, double y) { Canvas.SetLeft(e, x); Canvas.SetTop(e, y); place.Children.Add(e); }
    }

    static IEnumerable<TextBlock> Lines(DependencyObject from) => LogicalTreeHelper.GetChildren(from).OfType<UIElement>().SelectMany(child => child is TextBlock { Tag: string } line ? [line] : child is Panel ? Lines(child) : []);

    // ---- Charts

    internal static void Chart(Canvas place, double w, double h, SlideChart chart)
    {
        double size = Math.Clamp(Math.Min(w, h) / 22, 9, 20), top = size * 0.6, bottom = h - size * 0.6, left = size * 0.6, right = w - size * 0.6;
        var ink = Solid(chart.Text);
        var faint = Solid(chart.Text with { A = 48 });
        TextBlock Label(string text, double scale = 1) => new() { Text = text, FontFamily = new FontFamily("Segoe UI"), FontSize = size * scale, Foreground = ink, FontWeight = FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis, LineStackingStrategy = LineStackingStrategy.MaxHeight };
        Size Of(TextBlock label) { label.Measure(new Size(w, h)); return label.DesiredSize; }
        void Put(UIElement e, double x, double y) { Canvas.SetLeft(e, x); Canvas.SetTop(e, y); place.Children.Add(e); }

        string title = chart.Title;
        if (title.Length > 0) { var head = Label(title, 1.3); var s = Of(head); Put(head, Math.Max(0, (w - s.Width) / 2), top); top += s.Height + size * 0.5; }

        bool round = chart.Kind is "pie" or "ring";
        Ink PointInk(ChartSeries series, int i) => series.Points.TryGetValue(i, out var own) ? own : round ? chart.Palette[i % chart.Palette.Count] : series.Color;
        if (chart.Legend.Length > 0)
        {
            var names = round ? chart.Categories.Select((c, i) => (c, PointInk(chart.Series[0], i))).ToList() : chart.Series.Select(s => (s.Name, s.Color)).ToList();
            var keys = new WrapPanel { Orientation = chart.Legend is "t" or "b" ? Orientation.Horizontal : Orientation.Vertical };
            foreach (var (name, color) in names.Where(n => n.Item1.Length > 0).Take(16))
            {
                var key = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(size * 0.4, 1, size * 0.4, 1) };
                key.Children.Add(new Rectangle { Width = size * 0.6, Height = size * 0.6, Fill = Solid(color), Margin = new Thickness(0, 0, size * 0.4, 0), VerticalAlignment = VerticalAlignment.Center });
                var word = Label(name);
                word.MaxWidth = w * 0.25;
                key.Children.Add(word);
                keys.Children.Add(key);
            }
            keys.Measure(new Size(w, Math.Max(1, bottom - top)));
            var s = keys.DesiredSize;
            keys.Width = s.Width;
            switch (chart.Legend)
            {
                case "t": Put(keys, (w - s.Width) / 2, top); top += s.Height + size * 0.5; break;
                case "b": bottom -= s.Height; Put(keys, (w - s.Width) / 2, bottom); bottom -= size * 0.5; break;
                case "l": Put(keys, left, (top + bottom - s.Height) / 2); left += s.Width + size * 0.5; break;
                default: right -= s.Width; Put(keys, right, (top + bottom - s.Height) / 2); right -= size * 0.5; break;
            }
        }
        if (right - left < 10 || bottom - top < 10) return;

        if (round)
        {
            var values = chart.Series[0].Values.Select(v => Math.Max(0, v ?? 0)).ToList();
            double sum = values.Sum(), radius = Math.Min(right - left, bottom - top) / 2, angle = -Math.PI / 2;
            var center = new Point((left + right) / 2, (top + bottom) / 2);
            if (sum <= 0) return;
            for (int i = 0; i < values.Count; i++)
            {
                if (values[i] <= 0) continue;
                double turn = values[i] / sum * Math.PI * 2, end = angle + turn;
                Geometry slice;
                if (turn > Math.PI * 1.9999) slice = new EllipseGeometry(center, radius, radius);
                else
                {
                    Point At(double a) => new(center.X + radius * Math.Cos(a), center.Y + radius * Math.Sin(a));
                    slice = new PathGeometry([new PathFigure(center, [new LineSegment(At(angle), true), new ArcSegment(At(end), new Size(radius, radius), 0, turn > Math.PI, SweepDirection.Clockwise, true)], true)]);
                }
                if (chart.Kind == "ring") slice = new CombinedGeometry(GeometryCombineMode.Exclude, slice, new EllipseGeometry(center, radius * 0.55, radius * 0.55));
                place.Children.Add(new Path { Data = slice, Fill = Solid(PointInk(chart.Series[0], i)), Stroke = Brushes.White, StrokeThickness = 1 });
                if (chart.Labels && turn > 0.2)
                {
                    var label = Label((values[i] / sum).ToString("P0", CultureInfo.CurrentCulture));
                    label.Foreground = Brushes.White;
                    var s = Of(label);
                    double middle = angle + turn / 2, reach = radius * (chart.Kind == "ring" ? 0.78 : 0.65);
                    Put(label, center.X + reach * Math.Cos(middle) - s.Width / 2, center.Y + reach * Math.Sin(middle) - s.Height / 2);
                }
                angle = end;
            }
            return;
        }

        int count = Math.Max(1, Math.Max(chart.Categories.Count, chart.Series.Max(s => s.Values.Count)));
        double Value(int series, int i) => i < chart.Series[series].Values.Count ? chart.Series[series].Values[i] ?? 0 : 0;
        double Whole(int i) => Math.Max(1e-9, Enumerable.Range(0, chart.Series.Count).Sum(s => Math.Abs(Value(s, i))));
        double Seen(int series, int i) => chart.Percent ? Value(series, i) / Whole(i) : Value(series, i);
        double high = 0, low = 0;
        for (int i = 0; i < count; i++)
            if (chart.Stacked)
            {
                high = Math.Max(high, Enumerable.Range(0, chart.Series.Count).Sum(s => Math.Max(0, Seen(s, i))));
                low = Math.Min(low, Enumerable.Range(0, chart.Series.Count).Sum(s => Math.Min(0, Seen(s, i))));
            }
            else for (int s = 0; s < chart.Series.Count; s++) { high = Math.Max(high, Seen(s, i)); low = Math.Min(low, Seen(s, i)); }
        if (high <= low) high = low + 1;
        double step = Math.Pow(10, Math.Floor(Math.Log10((high - low) / 5)));
        foreach (double by in new[] { 1, 2, 5, 10 }) if ((high - low) / (step * by) <= 6) { step *= by; break; }
        high = Math.Ceiling(high / step - 1e-9) * step;
        low = Math.Floor(low / step + 1e-9) * step;
        if (chart.Percent) high = Math.Min(high, 1);

        bool lying = chart.Kind == "row";
        var ticks = new List<double>();
        for (double t = low; t <= high + step / 2 && ticks.Count < 20; t += step) ticks.Add(Math.Abs(t) < step / 1000 ? 0 : t);
        var tickLabels = ticks.Select(t => Label(chart.Percent ? t.ToString("P0", CultureInfo.CurrentCulture) : t.ToString("#,##0.####", CultureInfo.CurrentCulture))).ToList();
        var names2 = Enumerable.Range(0, count).Select(i => Label(i < chart.Categories.Count ? chart.Categories[i] : (i + 1).ToString(CultureInfo.CurrentCulture))).ToList();
        if (lying) { left += Math.Min(w * 0.35, names2.Max(n => Of(n).Width)) + size * 0.5; bottom -= Of(tickLabels[0]).Height + size * 0.3; }
        else { left += tickLabels.Max(t => Of(t).Width) + size * 0.5; bottom -= Of(names2[0]).Height + size * 0.3; }
        if (right - left < 10 || bottom - top < 10) return;
        double Along(double value) => lying ? left + (value - low) / (high - low) * (right - left) : bottom - (value - low) / (high - low) * (bottom - top);

        for (int t = 0; t < ticks.Count; t++)
        {
            double at = Along(ticks[t]);
            place.Children.Add(lying ? new Line { X1 = at, X2 = at, Y1 = top, Y2 = bottom, Stroke = faint, StrokeThickness = 1 } : new Line { X1 = left, X2 = right, Y1 = at, Y2 = at, Stroke = faint, StrokeThickness = 1 });
            var s = Of(tickLabels[t]);
            if (lying) Put(tickLabels[t], at - s.Width / 2, bottom + size * 0.3); else Put(tickLabels[t], left - s.Width - size * 0.5, at - s.Height / 2);
        }
        double each = (lying ? bottom - top : right - left) / count;
        int skip = lying ? Math.Max(1, (int)Math.Ceiling(size * 1.4 / each)) : Math.Max(1, (int)Math.Ceiling(Math.Min(names2.Max(n => Of(n).Width), size * 6) / Math.Max(1, each)));
        for (int i = 0; i < count; i += skip)
        {
            if (!lying) names2[i].MaxWidth = each * skip;
            var s = Of(names2[i]);
            // The bars that lie are counted from below, as PowerPoint draws them.
            if (lying) Put(names2[i], left - Math.Min(s.Width, w * 0.35) - size * 0.5, bottom - each * (i + 0.5) - s.Height / 2);
            else Put(names2[i], left + each * (i + 0.5) - s.Width / 2, bottom + size * 0.3);
        }

        void Number(double value, Rect bar)
        {
            var label = Label(value.ToString("#,##0.##", CultureInfo.CurrentCulture), 0.9);
            var s = Of(label);
            if (lying) Put(label, bar.Right + 3, bar.Top + (bar.Height - s.Height) / 2); else Put(label, bar.Left + (bar.Width - s.Width) / 2, bar.Top - s.Height);
        }

        if (chart.Kind is "bar" or "row")
        {
            double thick = each * 0.7 / (chart.Stacked ? 1 : chart.Series.Count);
            for (int i = 0; i < count; i++)
            {
                double up = 0, down = 0;
                for (int s = 0; s < chart.Series.Count; s++)
                {
                    double value = Seen(s, i), from = 0;
                    if (chart.Stacked) { from = value >= 0 ? up : down; if (value >= 0) up += value; else down += value; }
                    if (value == 0) continue;
                    double a = Along(from), b = Along(from + value), across = each * i + each * 0.15 + (chart.Stacked ? 0 : thick * s);
                    var bar = lying ? new Rect(Math.Min(a, b), bottom - across - thick, Math.Abs(a - b), thick) : new Rect(left + across, Math.Min(a, b), thick, Math.Abs(a - b));
                    Put(new Rectangle { Width = bar.Width, Height = bar.Height, Fill = Solid(PointInk(chart.Series[s], i)) }, bar.X, bar.Y);
                    if (chart.Labels && !chart.Stacked) Number(Value(s, i), bar);
                }
            }
        }
        else
        {
            var below = new double[count];
            for (int s = 0; s < chart.Series.Count; s++)
            {
                var points = new List<Point>();
                var under = new List<Point>();
                for (int i = 0; i < count; i++)
                {
                    if (chart.Kind == "line" && (i >= chart.Series[s].Values.Count || chart.Series[s].Values[i] is null)) continue;
                    double x = left + each * (i + 0.5), from = chart.Stacked ? below[i] : 0;
                    under.Add(new(x, Along(from)));
                    points.Add(new(x, Along(from + Seen(s, i))));
                    if (chart.Stacked) below[i] += Seen(s, i);
                }
                if (points.Count == 0) continue;
                var color = Solid(chart.Series[s].Color);
                if (chart.Kind == "area") { under.Reverse(); place.Children.Add(new Path { Data = Polygon(points.Concat(under)), Fill = color, Opacity = chart.Stacked ? 1 : 0.8 }); continue; }
                place.Children.Add(new Polyline { Points = new PointCollection(points), Stroke = color, StrokeThickness = Math.Max(2, size / 6), StrokeLineJoin = PenLineJoin.Round });
                if (points.Count <= 40) foreach (var p in points) Put(new Ellipse { Width = size * 0.5, Height = size * 0.5, Fill = color }, p.X - size * 0.25, p.Y - size * 0.25);
                if (chart.Labels && points.Count <= 40) for (int i = 0; i < points.Count; i++) Number(Value(s, i), new Rect(points[i].X, points[i].Y - size * 0.3, 0, 0));
            }
        }
        double zero = Along(Math.Clamp(0, low, high));
        place.Children.Add(lying ? new Line { X1 = zero, X2 = zero, Y1 = top, Y2 = bottom, Stroke = ink, StrokeThickness = 1, Opacity = 0.6 } : new Line { X1 = left, X2 = right, Y1 = zero, Y2 = zero, Stroke = ink, StrokeThickness = 1, Opacity = 0.6 });
    }
}
