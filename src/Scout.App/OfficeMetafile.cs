using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PixelFormat = System.Drawing.Imaging.PixelFormat;

namespace Scout;

/// <summary>The drawings made of lines that Office keeps in EMF and WMF, which the pictures of Windows do not open.</summary>
internal static class OfficeMetafile
{
    const int Most = 1600, MostBytes = 64 * 1024 * 1024;

    public static bool Is(string part) => Path.GetExtension(part).ToLowerInvariant() is ".emf" or ".wmf" or ".emz" or ".wmz";

    public static ImageSource? Read(byte[] bytes, string part)
    {
        if (Path.GetExtension(part).ToLowerInvariant() is ".emz" or ".wmz")
        {
            if (Unpack(bytes) is not { } open) return null;
            bytes = open;
        }
        try
        {
            using var stream = new MemoryStream(bytes);
            using var drawing = new Metafile(stream);
            double wide = drawing.Width, tall = drawing.Height;
            if (wide < 1 || tall < 1) return null;
            // It has no pixels of its own: it is drawn big enough for a slide that takes the whole screen.
            double scale = Most / Math.Max(wide, tall);
            int width = Math.Max(1, (int)(wide * scale)), height = Math.Max(1, (int)(tall * scale));
            using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
            using (var page = Graphics.FromImage(bitmap))
            {
                page.SmoothingMode = SmoothingMode.AntiAlias;
                page.InterpolationMode = InterpolationMode.HighQualityBicubic;
                page.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                page.DrawImage(drawing, new Rectangle(0, 0, width, height));
            }
            var data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
            try
            {
                var picture = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, data.Scan0, data.Stride * height, data.Stride);
                picture.Freeze();
                return picture;
            }
            finally { bitmap.UnlockBits(data); }
        }
        // A drawing that is damaged leaves its place empty, as any other picture.
        catch (System.Runtime.InteropServices.ExternalException) { return null; }
    }

    static byte[]? Unpack(byte[] bytes)
    {
        using var from = new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress);
        using var open = new MemoryStream();
        var buffer = new byte[81920];
        for (int read; (read = from.Read(buffer)) > 0;)
        {
            if (open.Length + read > MostBytes) return null;
            open.Write(buffer, 0, read);
        }
        return open.ToArray();
    }
}
