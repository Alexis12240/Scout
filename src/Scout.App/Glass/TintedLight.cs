using System;

namespace Scout.Glass;

/// <summary>How much a tinted button lightens or darkens with what is behind it. It knows nothing about WPF.</summary>
internal static class TintedLight
{
    internal const double Darkest = 0.08, Lightest = 0.12;

    /// <summary>From -0.08 (black mixed in) to 0.12 (white mixed in). A middle gray behind changes nothing.</summary>
    internal static double Amount(double light)
    {
        double t = Math.Clamp(2.0 * light - 1.0, -1.0, 1.0);
        return t < 0 ? t * Darkest : t * Lightest;
    }

    /// <summary>Averages the light of a Bgr32 rectangle in as many columns as <paramref name="light"/> holds. False when
    /// the rectangle is not completely inside.</summary>
    internal static unsafe bool Read(IntPtr pixels, int stride, int width, int height, int left, int top, int right, int bottom, Span<double> light)
    {
        if (pixels == IntPtr.Zero || left < 0 || top < 0 || right > width || bottom > height || right - left < light.Length || bottom <= top)
        {
            return false;
        }
        for (int i = 0; i < light.Length; i++)
        {
            int from = left + (right - left) * i / light.Length, to = left + (right - left) * (i + 1) / light.Length;
            double sum = 0;
            for (int y = top; y < bottom; y++)
            {
                byte* pixel = (byte*)pixels + (long)y * stride + from * 4L;
                for (int x = from; x < to; x++, pixel += 4)
                {
                    sum += 0.0722 * pixel[0] + 0.7152 * pixel[1] + 0.2126 * pixel[2];
                }
            }
            light[i] = sum / ((bottom - top) * (to - from) * 255.0);
        }
        return true;
    }
}
