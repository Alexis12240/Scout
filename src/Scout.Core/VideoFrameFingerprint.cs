using System.Numerics;

namespace Scout.Core;

/// <summary>Zero-dependency 64-bit perceptual difference hash (dHash) over a 9x8 luminance grid.
/// Used to skip near-duplicate consecutive video frames caused by H.264 compression noise
/// without discarding scene changes.</summary>
public static class VideoFrameFingerprint
{
    public const int GridWidth = 9;
    public const int GridHeight = 8;
    public const int GridLength = GridWidth * GridHeight;
    public const int DefaultNearDuplicateThreshold = 4;

    /// <summary>Computes a 64-bit horizontal gradient hash from 72 (9x8) grayscale luminance bytes.</summary>
    public static ulong ComputeDHash(ReadOnlySpan<byte> luminance9x8)
    {
        if (luminance9x8.Length < GridLength)
        {
            throw new ArgumentException($"Expected at least {GridLength} luminance samples.", nameof(luminance9x8));
        }

        ulong hash = 0;
        int bit = 0;
        for (int y = 0; y < GridHeight; y++)
        {
            int row = y * GridWidth;
            for (int x = 0; x < GridWidth - 1; x++)
            {
                if (luminance9x8[row + x] > luminance9x8[row + x + 1])
                {
                    hash |= 1UL << bit;
                }
                bit++;
            }
        }

        return hash;
    }

    public static int HammingDistance(ulong a, ulong b) => BitOperations.PopCount(a ^ b);

    public static bool IsNearDuplicate(ulong previous, ulong current, int maxDistance = DefaultNearDuplicateThreshold) =>
        HammingDistance(previous, current) <= Math.Max(0, maxDistance);

    /// <summary>Downsamples an RGB/BGR/BGRA/RGBA buffer into a 9x8 luminance grid using box-center sampling.</summary>
    public static ulong ComputeDHashFromPixels(ReadOnlySpan<byte> pixels, int width, int height, int stride, int bytesPerPixel, bool bgra = true)
    {
        if (width <= 0 || height <= 0 || stride <= 0 || bytesPerPixel < 3)
        {
            throw new ArgumentOutOfRangeException(nameof(width));
        }

        Span<byte> grid = stackalloc byte[GridLength];
        for (int gy = 0; gy < GridHeight; gy++)
        {
            int py = Math.Clamp((int)(((gy + 0.5) * height) / GridHeight), 0, height - 1);
            int rowOffset = py * stride;
            for (int gx = 0; gx < GridWidth; gx++)
            {
                int px = Math.Clamp((int)(((gx + 0.5) * width) / GridWidth), 0, width - 1);
                int idx = rowOffset + px * bytesPerPixel;
                if (idx + 2 >= pixels.Length)
                {
                    grid[gy * GridWidth + gx] = 0;
                    continue;
                }

                byte r = bgra ? pixels[idx + 2] : pixels[idx];
                byte g = pixels[idx + 1];
                byte b = bgra ? pixels[idx] : pixels[idx + 2];
                // Integer BT.601 luma approximation
                grid[gy * GridWidth + gx] = (byte)((77 * r + 150 * g + 29 * b) >> 8);
            }
        }

        return ComputeDHash(grid);
    }
}
