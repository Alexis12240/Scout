using System;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Scout.Glass;

/// <summary>Turns the tint of the islands into the picture that the glass shader reads: one column per island.</summary>
internal static class GlassRamp
{
    const int Rows = 128;
    static readonly ConditionalWeakTable<Brush, ImageBrush> single = [];

    /// <summary>No tint at all.</summary>
    internal static readonly ImageBrush None = Create([null]);

    /// <summary>The ramp of one island. Its tint takes few values, so each one is drawn once.</summary>
    internal static ImageBrush For(Brush? tint)
    {
        if (tint is not { IsFrozen: true })
            return tint is null ? None : Create(tint);
        if (!single.TryGetValue(tint, out var ramp))
            single.Add(tint, ramp = Create(tint));
        return ramp;
    }

    internal static ImageBrush Create(params ReadOnlySpan<Brush?> tints)
    {
        // Three columns per island, so filtering at a column's centre never mixes in its neighbours.
        int columns = tints.Length * 3;
        int[] pixels = new int[columns * Rows];
        for (int row = 0; row < Rows; row++)
        {
            double v = (row + 0.5) / Rows;
            for (int column = 0; column < columns; column++)
            {
                Color tint = Sample(tints[column / 3], v);
                int Channel(byte value) => (int)Math.Round(value * tint.A / 255.0);
                pixels[row * columns + column] = tint.A << 24 | Channel(tint.R) << 16 | Channel(tint.G) << 8 | Channel(tint.B);
            }
        }
        var bitmap = BitmapSource.Create(columns, Rows, 96, 96, PixelFormats.Pbgra32, null, pixels, columns * 4);
        bitmap.Freeze();
        var brush = new ImageBrush(bitmap) { Stretch = Stretch.Fill };
        brush.Freeze();
        return brush;
    }

    internal static Color Sample(Brush? brush, double v)
    {
        if (brush is SolidColorBrush solid)
            return solid.Color;
        if (brush is not GradientBrush { GradientStops.Count: > 0 } gradient)
            return Colors.Transparent;
        GradientStop? below = null, above = null;
        foreach (var stop in gradient.GradientStops)
        {
            if (stop.Offset <= v && (below is null || stop.Offset >= below.Offset))
                below = stop;
            if (stop.Offset >= v && (above is null || stop.Offset < above.Offset))
                above = stop;
        }
        if (below is null || above is null || above.Offset <= below.Offset)
            return (below ?? above)!.Color;
        double t = (v - below.Offset) / (above.Offset - below.Offset);
        byte Mix(byte from, byte to) => (byte)Math.Round(from + (to - from) * t);
        return Color.FromArgb(Mix(below.Color.A, above.Color.A), Mix(below.Color.R, above.Color.R),
            Mix(below.Color.G, above.Color.G), Mix(below.Color.B, above.Color.B));
    }
}
