using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Scout;

/// <summary>The pages that the PDF readers draw, taken as they are. Packing a scanned page as PNG, only to unpack it here, took
/// longer than drawing it.</summary>
internal static class PdfRaster
{
    /// <summary>The width and the height that a PPM file says it has, and where its pixels start. The file has to be whole.</summary>
    internal static (int Width, int Height, int Start) ReadHeader(Stream file, int maxPixels)
    {
        Span<byte> head = stackalloc byte[64];
        int count = file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        int at = 2;
        if (count < 12 || head[0] != (byte)'P' || head[1] != (byte)'6')
        {
            throw new InvalidDataException("El lector PDF no produjo una página válida.");
        }

        int width = Number(head[..count], ref at), height = Number(head[..count], ref at), top = Number(head[..count], ref at);
        // Exactly one space separates the header from the pixels.
        int start = at + 1;
        if (width < 1 || height < 1 || top != 255 || (long)width * height > maxPixels || file.Length != start + width * 3L * height)
        {
            throw new InvalidDataException("El lector PDF no produjo una página válida.");
        }

        return (width, height, start);
    }

    static int Number(ReadOnlySpan<byte> head, ref int at)
    {
        while (at < head.Length && head[at] is (byte)' ' or (byte)'\n' or (byte)'\r' or (byte)'\t')
        {
            at++;
        }

        int value = 0, digits = 0;
        for (; at < head.Length && head[at] is >= (byte)'0' and <= (byte)'9'; at++)
        {
            if (++digits > 7)
            {
                return -1;
            }

            value = value * 10 + head[at] - '0';
        }

        return digits > 0 && at < head.Length ? value : -1;
    }

    /// <summary>A page in the format in which the window draws it, so that it is not converted again each time it is painted.</summary>
    internal static unsafe BitmapSource ReadPpm(string path, int maxPixels)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan);
        var (width, height, start) = ReadHeader(file, maxPixels);
        file.Position = start;
        int stride = width * 4;
        long size = (long)stride * height;
        // Outside the managed heap: a page is several megabytes that are only needed for an instant.
        void* pixels = NativeMemory.Alloc((nuint)size);
        try
        {
            byte[] row = new byte[width * 3];
            for (int y = 0; y < height; y++)
            {
                file.ReadExactly(row);
                uint* to = (uint*)((byte*)pixels + (long)y * stride);
                for (int x = 0, from = 0; x < width; x++, from += 3)
                {
                    to[x] = 0xFF000000u | (uint)row[from] << 16 | (uint)row[from + 1] << 8 | row[from + 2];
                }
            }

            var page = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, (IntPtr)pixels, checked((int)size), stride);
            page.Freeze();
            return page;
        }
        finally
        {
            NativeMemory.Free(pixels);
        }
    }

    /// <summary>A page as the visual worker draws it: its pixels, or a PNG when they do not fit in a message.</summary>
    internal static BitmapSource FromWorker(MediaVisualWorker.Reply reply, byte[] data)
    {
        BitmapSource page;
        if (reply.Raw)
        {
            if (data.LongLength != reply.Width * 4L * reply.Height)
            {
                throw new InvalidDataException("El lector PDF no produjo una página válida.");
            }

            page = BitmapSource.Create(reply.Width, reply.Height, 96, 96, PixelFormats.Bgr32, null, data, reply.Width * 4);
        }
        else
        {
            using var input = new MemoryStream(data);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = input;
            image.EndInit();
            page = image;
        }

        page.Freeze();
        return page;
    }
}
