using System;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace Scout;

/// <summary>The small drawings that go inside a cell: the icons that depend on its value and the tiny charts.</summary>
internal static class SheetMarks
{
    static readonly Color Green = Color.FromRgb(0x3D, 0xA3, 0x5D), Amber = Color.FromRgb(0xE8, 0xB0, 0x1E), Red = Color.FromRgb(0xD6, 0x45, 0x3D), Gray = Color.FromRgb(0x7A, 0x80, 0x8A), Pale = Color.FromRgb(0xD3, 0xD7, 0xDD), Blue = Color.FromRgb(0x3E, 0x74, 0xB8);

    /// <summary>Drawn in a square of 16.</summary>
    public static void Icon(DrawingContext pen, Rect place, SheetIcon icon)
    {
        double size = Math.Min(16, Math.Min(place.Height - 2, place.Width - 2));
        if (size < 5) return;
        pen.PushTransform(new MatrixTransform(size / 16, 0, 0, size / 16, icon.Alone ? place.X + (place.Width - size) / 2 : place.X + 2, place.Y + (place.Height - size) / 2));
        string kind = icon.Set.TrimStart('3', '4', '5');
        double part = icon.Levels > 1 ? icon.Level / (double)(icon.Levels - 1) : 1;
        var color = part <= 0 ? Red : part >= 1 ? Green : Amber;
        var white = Pen(Colors.White, 1.8);
        switch (kind)
        {
            case "Arrows" or "ArrowsGray":
                pen.PushTransform(new RotateTransform(180 - 180 * part, 8, 8));
                pen.DrawGeometry(Fill(kind == "Arrows" ? color : Gray), null, Shape("M8,1 L14.5,8 L10.5,8 L10.5,15 L5.5,15 L5.5,8 L1.5,8 Z"));
                pen.Pop();
                break;
            case "Triangles":
                if (part <= 0) pen.DrawGeometry(Fill(Red), null, Shape("M2,5 L14,5 L8,12.5 Z"));
                else if (part >= 1) pen.DrawGeometry(Fill(Green), null, Shape("M2,11.5 L14,11.5 L8,4 Z"));
                else pen.DrawRectangle(Fill(Amber), null, new Rect(2, 6.5, 12, 3.4));
                break;
            case "Flags":
                pen.DrawLine(Pen(Gray, 1.4), new(3.5, 2), new(3.5, 15));
                pen.DrawGeometry(Fill(color), null, Shape("M4.2,2 L14,5.5 L4.2,9.5 Z"));
                break;
            case "Signs" when part <= 0: pen.DrawGeometry(Fill(Red), null, Shape("M8,1 L15,8 L8,15 L1,8 Z")); break;
            case "Signs" when part < 1: pen.DrawGeometry(Fill(Amber), null, Shape("M8,1.5 L15,14.5 L1,14.5 Z")); break;
            case "Symbols" or "Symbols2":
            {
                // With a circle behind the mark is white; without it, it takes the colour.
                bool bare = kind == "Symbols2";
                if (!bare) pen.DrawEllipse(Fill(color), null, new(8, 8), 7, 7);
                var mark = bare ? Pen(color, 2.4) : white;
                pen.DrawGeometry(null, mark, Shape(part <= 0 ? "M5,5 L11,11 M11,5 L5,11" : part >= 1 ? "M4.2,8.4 L7,11.2 L11.8,5.2" : "M8,3.8 L8,8.8 M8,11.6 L8,12"));
                break;
            }
            case "RedToBlack":
                pen.DrawEllipse(Fill(icon.Level switch { 0 => Color.FromRgb(0x40, 0x40, 0x40), 1 => Color.FromRgb(0xA9, 0xA9, 0xA9), 2 => Color.FromRgb(0xF0, 0xA9, 0xA4), _ => Red }), null, new(8, 8), 7, 7);
                break;
            case "Rating":
                for (int i = 0; i < 4; i++) pen.DrawRectangle(Fill(i < icon.Level + (icon.Levels == 4 ? 1 : 0) ? Blue : Pale), null, new Rect(1 + i * 3.7, 11 - i * 3, 2.9, 4 + i * 3));
                break;
            case "Quarters":
                pen.DrawEllipse(Fill(Colors.White), Pen(Gray, 1.2), new(8, 8), 6.4, 6.4);
                if (part >= 1) pen.DrawEllipse(Fill(Gray), null, new(8, 8), 6.4, 6.4);
                else if (part > 0)
                {
                    double angle = 2 * Math.PI * part;
                    pen.DrawGeometry(Fill(Gray), null, Shape(FormattableString.Invariant($"M8,8 L8,1.6 A6.4,6.4 0 {(part > 0.5 ? 1 : 0)} 1 {8 + 6.4 * Math.Sin(angle)},{8 - 6.4 * Math.Cos(angle)} Z")));
                }
                break;
            case "Stars":
                pen.DrawGeometry(Fill(part >= 1 ? Amber : Pale), Pen(Amber, 0.8), Star);
                if (part is > 0 and < 1) { pen.PushClip(new RectangleGeometry(new Rect(0, 0, 8, 16))); pen.DrawGeometry(Fill(Amber), null, Star); pen.Pop(); }
                break;
            case "Boxes":
                for (int i = 0; i < 4; i++) pen.DrawRectangle(Fill(i < icon.Level ? Blue : Pale), null, new Rect(i % 2 * 7.2 + 1.2, (i < 2 ? 1 : 0) * 7.2 + 1.2, 6.2, 6.2));
                break;
            default:
                if (kind == "TrafficLights2") pen.DrawRoundedRectangle(Fill(Color.FromRgb(0x33, 0x36, 0x3B)), null, new Rect(0.5, 0.5, 15, 15), 2.5, 2.5);
                pen.DrawEllipse(Fill(icon.Levels == 4 ? icon.Level switch { 0 => Color.FromRgb(0x40, 0x40, 0x40), 1 => Red, 2 => Amber, _ => Green } : color), null, new(8, 8), kind == "TrafficLights2" ? 5.6 : 7, kind == "TrafficLights2" ? 5.6 : 7);
                break;
        }
        pen.Pop();
    }

    public static void Spark(DrawingContext pen, Rect place, SheetSpark spark)
    {
        var known = spark.Values.Where(v => v is not null).Select(v => v!.Value).ToList();
        double left = place.X + 5, top = place.Y + 4, width = place.Width - 10, height = place.Height - 8;
        int count = spark.Values.Count;
        if (known.Count == 0 || width < 6 || height < 4) return;
        double low = known.Min(), high = known.Max();
        if (spark.Kind == "line")
        {
            Point At(int i) => new(left + (count > 1 ? width * i / (count - 1) : width / 2), high > low ? top + height * (high - spark.Values[i]!.Value) / (high - low) : top + height / 2);
            var line = Pen(Of(spark.Color), spark.Weight);
            for (int i = 1; i < count; i++) if (spark.Values[i - 1] is not null && spark.Values[i] is not null) pen.DrawLine(line, At(i - 1), At(i));
            for (int i = 0; i < count; i++)
                if (spark.Values[i] is not null && (spark.Points.TryGetValue(i, out var ink) || count == 1)) pen.DrawEllipse(Fill(Of(count == 1 ? spark.Color : ink)), null, At(i), 2.2, 2.2);
            return;
        }
        double step = width / count, gap = Math.Min(3, step * 0.25);
        bool wins = spark.Kind == "stacked";
        // The smallest column is still seen when none goes below zero.
        double floor = low >= 0 ? low - (high > low ? (high - low) * 0.12 : 1) : low, roof = Math.Max(high, low >= 0 ? high : 0), zero = low >= 0 ? floor : 0;
        double Y(double value) => top + height * (roof - value) / Math.Max(1e-12, roof - floor);
        for (int i = 0; i < count; i++)
        {
            if (spark.Values[i] is not { } value || wins && value == 0) continue;
            var fill = Fill(Of(spark.Points.TryGetValue(i, out var ink) ? ink : spark.Color));
            double x = left + step * i + gap / 2, a = wins ? value > 0 ? top : top + height / 2 : Y(Math.Max(value, zero)), b = wins ? a + height / 2 : Y(Math.Min(value, zero));
            pen.DrawRectangle(fill, null, new Rect(x, a, Math.Max(1, step - gap), Math.Max(1, b - a)));
        }
    }

    static readonly Geometry Star = Shape("M8,0.8 L10.2,5.6 L15.4,6.2 L11.5,9.7 L12.6,14.9 L8,12.3 L3.4,14.9 L4.5,9.7 L0.6,6.2 L5.8,5.6 Z");
    static Color Of(Ink ink) => Color.FromArgb(ink.A, ink.R, ink.G, ink.B);
    static Brush Fill(Color color) { var brush = new SolidColorBrush(color); brush.Freeze(); return brush; }
    static Pen Pen(Color color, double width) { var pen = new Pen(Fill(color), width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }; pen.Freeze(); return pen; }
    static Geometry Shape(string data) { var shape = Geometry.Parse(data); shape.Freeze(); return shape; }
}
