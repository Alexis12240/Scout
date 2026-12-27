using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Threading.Tasks;

namespace Scout.Glass;

/// <summary>
/// Half-size copy of the desktop, blurred with a full Gaussian. The shader stretches it and only has to add a little more
/// blur of its own, so text behind the glass leaves no grain. It knows nothing about WPF: it runs on the capture thread.
/// </summary>
internal sealed class BackdropCopy
{
    /// <summary>Desktop pixels per pixel of the copy, in each direction.</summary>
    internal const int Factor = 2;

    /// <summary>Blur of the copy, in DIPs: the least that any piece of glass asks for.</summary>
    internal const double Blur = 3.0;

    const int Channels = 4;
    const int Bands = 4;

    internal int Width { get; private set; }
    internal int Height { get; private set; }

    /// <summary>Bgr32, row by row.</summary>
    internal int[] Pixels { get; private set; } = [];

    // 8.8 fixed point, so the two passes do not add steps to a smooth background.
    ushort[] reduced = [];
    uint[] weights = [];
    double weightsSigma = -1;

    /// <summary>Blur the shader still has to add to the copy to reach <paramref name="wanted"/>, in the same unit.</summary>
    internal static double Rest(double wanted, double copied) => Math.Sqrt(Math.Max(0.0, wanted * wanted - copied * copied));

    /// <param name="source">Bgr32 pixels.</param>
    /// <param name="stride">Pixels per row of <paramref name="source"/>.</param>
    /// <param name="left">First column to read. What is outside the given area never mixes in.</param>
    /// <param name="sigma">Blur, in pixels of <paramref name="source"/>.</param>
    internal void Update(int[] source, int stride, int left, int top, int width, int height, double sigma)
    {
        int w = (width + 1) / Factor, h = (height + 1) / Factor;
        if (w != Width || h != Height)
        {
            Width = w;
            Height = h;
            Pixels = new int[w * h];
            reduced = new ushort[w * h * Channels];
        }
        if (w == 0 || h == 0)
            return;
        // Averaging blocks of n by n already blurs by (n² - 1) / 12.
        PrepareWeights(Math.Sqrt(Math.Max(sigma * sigma - (Factor * Factor - 1) / 12.0, 0.09)) / Factor);
        Parallel.For(0, Bands, band =>
        {
            int radius = weights.Length - 1, row = w * Channels;
            var line = new ushort[row + 2 * radius * Channels];
            for (int y = band * h / Bands; y < (band + 1) * h / Bands; y++)
            {
                int first = (top + y * Factor) * stride + left;
                int second = y * Factor + 1 < height ? first + stride : first;
                var middle = line.AsSpan(radius * Channels, row);
                Reduce(source.AsSpan(first, width), source.AsSpan(second, width), middle);
                for (int i = 0; i < radius; i++)
                {
                    middle[..Channels].CopyTo(line.AsSpan(i * Channels));
                    middle[^Channels..].CopyTo(line.AsSpan(row + (radius + i) * Channels));
                }
                Horizontal(line, reduced.AsSpan(y * row, row), radius);
            }
        });
        Parallel.For(0, Bands, band =>
        {
            for (int y = band * h / Bands; y < (band + 1) * h / Bands; y++)
                Vertical(y, w * Channels, weights.Length - 1);
        });
    }

    void PrepareWeights(double sigma)
    {
        if (sigma == weightsSigma)
            return;
        weightsSigma = sigma;
        int radius = (int)Math.Ceiling(sigma * 2.6);
        var exact = new double[radius + 1];
        double sum = 0;
        for (int i = 0; i <= radius; i++)
        {
            exact[i] = Math.Exp(-i * i / (2 * sigma * sigma));
            sum += i == 0 ? exact[i] : 2 * exact[i];
        }
        weights = new uint[radius + 1];
        uint total = 0;
        for (int i = radius; i > 0; i--)
        {
            weights[i] = (uint)Math.Round(exact[i] / sum * 65536);
            total += 2 * weights[i];
        }
        weights[0] = 65536 - total; // An exact sum: a flat colour comes out the same.
    }

    static void Reduce(ReadOnlySpan<int> above, ReadOnlySpan<int> below, Span<ushort> result)
    {
        var a = MemoryMarshal.AsBytes(above);
        var b = MemoryMarshal.AsBytes(below);
        int last = a.Length - Channels, i = 0, x = 0;
        // Four pixels of each row become two of the copy.
        for (; x <= a.Length - Vector128<byte>.Count; i += 2 * Channels, x += Vector128<byte>.Count)
        {
            var (aboveLow, aboveHigh) = Vector128.Widen(Vector128.Create(a[x..]));
            var (belowLow, belowHigh) = Vector128.Widen(Vector128.Create(b[x..]));
            var low = (aboveLow + belowLow).AsUInt64();
            var high = (aboveHigh + belowHigh).AsUInt64();
            var even = Vector128.Create(low.GetLower(), high.GetLower()).AsUInt16();
            var odd = Vector128.Create(low.GetUpper(), high.GetUpper()).AsUInt16();
            ((even + odd) << 6).CopyTo(result[i..]);
        }
        for (; i < result.Length; i += Channels, x += Factor * Channels)
        {
            int next = Math.Min(x + Channels, last);
            for (int c = 0; c < 3; c++)
                result[i + c] = (ushort)((a[x + c] + a[next + c] + b[x + c] + b[next + c]) << 6);
        }
    }

    static Vector<ushort> Load(ref ushort origin, int index) => Vector.LoadUnsafe(ref Unsafe.Add(ref origin, index));

    void Horizontal(ReadOnlySpan<ushort> source, Span<ushort> result, int radius)
    {
        int center = radius * Channels, i = 0;
        ref ushort origin = ref MemoryMarshal.GetReference(source);
        for (; i <= result.Length - Vector<ushort>.Count; i += Vector<ushort>.Count)
        {
            Vector.Widen(Load(ref origin, center + i), out var low, out var high);
            low *= weights[0];
            high *= weights[0];
            for (int k = 1; k <= radius; k++)
            {
                Vector.Widen(Load(ref origin, center + i - k * Channels), out var beforeLow, out var beforeHigh);
                Vector.Widen(Load(ref origin, center + i + k * Channels), out var afterLow, out var afterHigh);
                low += (beforeLow + afterLow) * weights[k];
                high += (beforeHigh + afterHigh) * weights[k];
            }
            Vector.Narrow(Vector.ShiftRightLogical(low, 16), Vector.ShiftRightLogical(high, 16)).CopyTo(result[i..]);
        }
        for (; i < result.Length; i++)
        {
            uint sum = source[center + i] * weights[0];
            for (int k = 1; k <= radius; k++)
                sum += ((uint)source[center + i - k * Channels] + source[center + i + k * Channels]) * weights[k];
            result[i] = (ushort)(sum >> 16);
        }
    }

    void Vertical(int y, int row, int radius)
    {
        var result = MemoryMarshal.AsBytes(Pixels.AsSpan(y * Width, Width));
        var half = new Vector<uint>(1u << 23);
        int i = 0;
        Span<ushort> rounded = stackalloc ushort[Vector<ushort>.Count];
        ref ushort origin = ref MemoryMarshal.GetArrayDataReference(reduced);
        for (; i <= row - Vector<ushort>.Count; i += Vector<ushort>.Count)
        {
            Vector.Widen(Load(ref origin, y * row + i), out var low, out var high);
            low *= weights[0];
            high *= weights[0];
            for (int k = 1; k <= radius; k++)
            {
                Vector.Widen(Load(ref origin, Math.Max(0, y - k) * row + i), out var beforeLow, out var beforeHigh);
                Vector.Widen(Load(ref origin, Math.Min(Height - 1, y + k) * row + i), out var afterLow, out var afterHigh);
                low += (beforeLow + afterLow) * weights[k];
                high += (beforeHigh + afterHigh) * weights[k];
            }
            // The largest sum is 65280 * 65536, so adding one half cannot overflow.
            Vector.Narrow(Vector.ShiftRightLogical(low + half, 24), Vector.ShiftRightLogical(high + half, 24)).CopyTo(rounded);
            for (int j = 0; j < rounded.Length; j++)
                result[i + j] = (byte)rounded[j];
        }
        for (; i < row; i++)
        {
            uint sum = reduced[y * row + i] * weights[0];
            for (int k = 1; k <= radius; k++)
                sum += ((uint)reduced[Math.Max(0, y - k) * row + i] + reduced[Math.Min(Height - 1, y + k) * row + i]) * weights[k];
            result[i] = (byte)((sum + (1u << 23)) >> 24);
        }
    }
}
