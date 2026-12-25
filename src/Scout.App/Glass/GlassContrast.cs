using System;
using System.Runtime.InteropServices;
using System.Windows.Media;

namespace Scout.Glass;

/// <summary>What the desktop looks like behind one piece of glass, in sRGB levels (0-255).</summary>
/// <param name="Darkest">Fifth percentile, so a few stray pixels do not decide.</param>
/// <param name="Brightest">Ninety-fifth percentile.</param>
/// <param name="Busy">0 over a flat colour, 1 over text or a detailed picture.</param>
public readonly record struct BackdropSample(double Darkest, double Brightest, double Busy)
{
    public const int Columns = 24;
    public const int Rows = 6;

    /// <summary>Reads a sparse grid of Bgr32 pixels. Points outside the bitmap are skipped.</summary>
    public static BackdropSample? Read(IntPtr pixels, int stride, int width, int height, int left, int top, int right, int bottom)
    {
        if (pixels == IntPtr.Zero || right <= left || bottom <= top)
        {
            return null;
        }
        Span<byte> levels = stackalloc byte[Columns * Rows];
        int count = 0;
        double steps = 0;
        int pairs = 0;
        for (int row = 0; row < Rows; row++)
        {
            int y = top + (int)((row + 0.5) * (bottom - top) / Rows);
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
                if (previous >= 0)
                {
                    steps += Math.Abs(level - previous);
                    pairs++;
                }
                previous = level;
            }
        }
        if (count < 8)
        {
            return null;
        }
        var seen = levels[..count];
        seen.Sort();
        double busy = pairs == 0 ? 0 : Math.Clamp((steps / pairs - 3.0) / 25.0, 0.0, 1.0);
        return new(seen[count / 20], seen[count - 1 - count / 20], busy);
    }
}

/// <summary>How much tint a piece of glass needs for its text to stay at 4.5:1 over a given background.</summary>
internal static class GlassContrast
{
    /// <summary>Share of the chosen tint that may be given back over a flat, harmless background.</summary>
    internal const double MaxRelief = 0.22;

    internal static LinearGradientBrush Adapt(LinearGradientBrush source, bool dark, Color text, double backdrop, double busy)
    {
        double keep = 1.0 - MaxRelief * (1.0 - busy);
        double lens = ThroughLens(backdrop);
        double limit = BackgroundLimit(text, dark);
        var result = source.Clone();
        foreach (var stop in result.GradientStops)
        {
            var c = stop.Color;
            double needed = NeededOpacity(Level(c), lens, limit, dark);
            double alpha = Math.Max(c.A / 255.0 * keep, needed);
            stop.Color = Color.FromArgb((byte)Math.Clamp((int)Math.Ceiling(alpha * 255.0), 0, 255), c.R, c.G, c.B);
        }
        result.Freeze();
        return result;
    }

    /// <summary>Same highlight compression as the lens shader, for the level it hands to the tint.</summary>
    internal static double ThroughLens(double level)
    {
        double v = level / 255.0;
        return 255.0 * v * (1.0 - Math.Clamp(v - 0.58, 0.0, 1.0) * 0.62);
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
