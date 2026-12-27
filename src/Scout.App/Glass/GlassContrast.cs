using System;
using System.Runtime.InteropServices;
using System.Windows.Media;

namespace Scout.Glass;

/// <summary>What the desktop looks like behind one piece of glass, in sRGB levels (0-255).</summary>
/// <param name="Darkest">Fifth percentile, so a few stray pixels do not decide.</param>
/// <param name="Brightest">Ninety-fifth percentile.</param>
/// <param name="Busy">0 over a flat colour, 1 over text or a detailed picture.</param>
/// <param name="Average">Mean of the whole sample.</param>
public readonly record struct BackdropSample(double Darkest, double Brightest, double Busy, double Average)
{
    public const int Columns = 24;
    public const int Rows = 6;
    // Lines read in each row: with only one, half a strip could be white without anyone knowing.
    const int Lines = 3;

    /// <summary>The same two limits for each row, from the top, so a tall piece can protect only the strip that needs it.</summary>
    internal (double Darkest, double Brightest)[]? Strips { get; init; }

    /// <summary>Reads a sparse grid of Bgr32 pixels. Points outside the bitmap are skipped.</summary>
    public static BackdropSample? Read(IntPtr pixels, int stride, int width, int height, int left, int top, int right, int bottom)
    {
        if (pixels == IntPtr.Zero || right <= left || bottom <= top)
        {
            return null;
        }
        Span<byte> levels = stackalloc byte[Columns * Rows * Lines];
        int count = 0, total = 0;
        double steps = 0;
        int pairs = 0;
        var strips = new (double Darkest, double Brightest)[Rows];
        int first = 0;
        for (int read = 0; read < Rows * Lines; read++)
        {
            int y = top + (int)((read + 0.5) * (bottom - top) / (Rows * Lines));
            int previous = -1;
            for (int column = 0; column < Columns; column++)
            {
                int x = left + (int)((column + 0.5) * (right - left) / Columns);
                if (x < 0 || y < 0 || x >= width || y >= height)
                {
                    previous = -1;
                    continue;
                }
                int c = Marshal.ReadInt32(pixels, y * stride + x * 4);
                int level = (54 * ((c >> 16) & 255) + 183 * ((c >> 8) & 255) + 19 * (c & 255)) >> 8;
                levels[count++] = (byte)level;
                total += level;
                if (previous >= 0)
                {
                    steps += Math.Abs(level - previous);
                    pairs++;
                }
                previous = level;
            }
            if (read % Lines != Lines - 1) continue;
            // Fewer points than these, at the edge of the screen, say too little of a strip.
            var strip = levels[first..count];
            strip.Sort();
            strips[read / Lines] = strip.Length < Columns / 4 ? (-1, -1) : (strip[strip.Length / 20], strip[strip.Length - 1 - strip.Length / 20]);
            first = count;
        }
        if (count < 8)
        {
            return null;
        }
        var seen = levels[..count];
        seen.Sort();
        double busy = pairs == 0 ? 0 : Math.Clamp((steps / pairs - 3.0) / 25.0, 0.0, 1.0);
        double darkest = seen[count / 20], brightest = seen[count - 1 - count / 20];
        for (int row = 0; row < Rows; row++)
            if (strips[row].Darkest < 0) strips[row] = (darkest, brightest);
        return new(darkest, brightest, busy, (double)total / count) { Strips = strips };
    }
}

/// <summary>How much tint a piece of glass needs for its text to stay at 4.5:1 over a given background.</summary>
internal static class GlassContrast
{
    /// <summary>Brightest level under a card of the settings: with the card over it, it is still dark enough for small text.</summary>
    internal const double UnderCards = 59.0;

    /// <param name="textBottom">Where the text ends, from the top. Below it the glass stays as clear as it was designed.</param>
    internal static LinearGradientBrush Adapt(LinearGradientBrush source, bool dark, Color text, double backdrop, double textBottom = 1.0)
    {
        double limit = BackgroundLimit(text, dark);
        var result = source.Clone();
        foreach (var stop in result.GradientStops)
        {
            var c = stop.Color;
            double needed = stop.Offset > textBottom ? 0.0 : NeededOpacity(Level(c), backdrop, limit, dark);
            double alpha = Math.Max(c.A / 255.0, needed);
            stop.Color = Color.FromArgb((byte)Math.Clamp((int)Math.Ceiling(alpha * 255.0), 0, 255), c.R, c.G, c.B);
        }
        result.Freeze();
        return result;
    }

    /// <summary>The same for a tall piece: each strip closes as much as what is behind it asks for, and where nothing does the glass
    /// stays as open as it was designed.</summary>
    /// <param name="strips">Level behind each strip, from the top, all of the same height.</param>
    /// <param name="cards">The text is on cards, which are a little lighter than the glass.</param>
    internal static LinearGradientBrush Adapt(LinearGradientBrush source, bool dark, Color text, ReadOnlySpan<double> strips, bool cards = false)
    {
        double limit = BackgroundLimit(text, dark);
        if (cards && dark) limit = Math.Min(limit, UnderCards);
        var offsets = new System.Collections.Generic.SortedSet<double>();
        foreach (var stop in source.GradientStops) offsets.Add(Math.Clamp(stop.Offset, 0.0, 1.0));
        // What is behind one strip can go on into the next one as far as the first line read there. Up to that point both count, and
        // from there to the middle the glass opens again.
        const double shared = 1.0 / 6.0;
        for (int i = 0; i < strips.Length; i++)
            foreach (double within in (ReadOnlySpan<double>)[0.0, shared, 0.5, 1.0 - shared]) offsets.Add((i + within) / strips.Length);
        offsets.Add(1.0);
        var result = source.Clone();
        result.GradientStops.Clear();
        foreach (double offset in offsets)
        {
            var c = GlassRamp.Sample(source, offset);
            double place = offset * strips.Length;
            int from = Math.Clamp((int)Math.Floor(place - shared - 1e-6), 0, strips.Length - 1);
            int to = Math.Clamp((int)Math.Floor(place + shared + 1e-6), 0, strips.Length - 1);
            double needed = 0.0;
            for (int i = from; i <= to; i++) needed = Math.Max(needed, NeededOpacity(Level(c), strips[i], limit, dark));
            byte alpha = Math.Max(c.A, (byte)Math.Clamp((int)Math.Ceiling(needed * 255.0), 0, 255));
            result.GradientStops.Add(new GradientStop(Color.FromArgb(alpha, c.R, c.G, c.B), offset));
        }
        result.Freeze();
        return result;
    }

    /// <summary>The brightest (dark theme) or darkest (light theme) level that still gives the text 4.5:1.</summary>
    internal static double BackgroundLimit(Color text, bool dark)
    {
        double l = AccentTheme.Contrast(text, Colors.Black) * 0.05 - 0.05;
        double background = dark
            ? (l + 0.05) / ThemePalette.MinWcagContrast - 0.05
            : (l + 0.05) * ThemePalette.MinWcagContrast - 0.05;
        background = Math.Clamp(background, 0.0, 1.0);
        return 255.0 * (background <= 0.0031308 ? background * 12.92 : 1.055 * Math.Pow(background, 1.0 / 2.4) - 0.055);
    }

    internal static double NeededOpacity(double tintLevel, double backdrop, double limit, bool dark)
    {
        bool clear = dark ? backdrop <= limit : backdrop >= limit;
        if (clear)
        {
            return 0.0;
        }
        bool reachable = dark ? tintLevel < limit : tintLevel > limit;
        return reachable ? Math.Clamp((backdrop - limit) / (backdrop - tintLevel), 0.0, 1.0) : 1.0;
    }

    static double Level(Color c) => 0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B;
}
