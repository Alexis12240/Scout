using System;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Windows.Data.Pdf;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;

namespace Scout;

// Runs only in a disposable child; Windows codecs never decode media in the UI process.
internal static class MediaVisualWorker
{
    internal delegate bool PdfiumPageRenderer(string path, int pageIndex, int maxPixels, int? previewWidth, out int totalPages, out int width, out int height, out byte[] bgraPixels);
    internal static PdfiumPageRenderer? PdfiumRenderer { get; set; }
    internal sealed record Request(string Path, long Bytes, long Stamp, int Page, int MaxPixels, int? PreviewWidth = null, bool GeometryOnly = false, bool Raw = false);
    internal sealed record Reply(int Total, int Width, int Height, bool Normalized = false, double[]? Aspects = null, bool Raw = false);

    internal static int? TryRun(string[] args)
    {
        if (args.Length == 0 || args[0] != "--media-visual-worker")
        {
            return null;
        }

        if (args.Length == 2 && args[1] == "--server")
        {
            // Startup runs on the WPF dispatcher. Decode outside its synchronization
            // context so asynchronous WinRT/file continuations cannot deadlock startup.
            try
            {
                return Task.Run(RunServerAsync).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(FormatError(ex));
                return 3;
            }
        }

        if (args.Length != 3)
        {
            return 2;
        }

        // Startup runs on the WPF dispatcher. Decode outside its synchronization
        // context so asynchronous WinRT/file continuations cannot deadlock startup.
        try
        {
            return Task.Run(() => Run(args[1], args[2])).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(FormatError(ex));
            return 3;
        }
    }

    static string FormatError(Exception ex)
    {
        string message = (uint)ex.HResult == 0x8007052B
            ? "El PDF requiere una contraseña válida."
            : string.IsNullOrWhiteSpace(ex.Message)
                ? "Windows no pudo decodificar este archivo."
                : ex.Message;
        return $"visual-decode:{ex.GetType().Name}:0x{ex.HResult:X8}: {message[..Math.Min(512, message.Length)]}";
    }

    /// <summary>Largest page that is answered as its pixels: with its reply it has to fit in a message.</summary>
    const int MaxRawBytes = MediaWorkerFraming.MaxResponseBytes - 64 * 1024;

    static bool IsValidRequest(Request request) =>
        Path.IsPathFullyQualified(request.Path)
        && request.Page >= 0
        && request.MaxPixels is >= 1024 and <= 40_000_000
        && request.PreviewWidth is null or (>= 112 and <= 4800);

    static bool IsCurrent(Request request)
    {
        var f = new FileInfo(request.Path);
        return f.Exists && f.Length == request.Bytes && f.LastWriteTimeUtc.Ticks == request.Stamp;
    }

    static async Task<int> RunServerAsync()
    {
        using var input = Console.OpenStandardInput();
        using var output = Console.OpenStandardOutput();
        while (true)
        {
            byte[]? frame = await MediaWorkerFraming.ReadFrameAsync(
                input,
                MediaWorkerFraming.MaxRequestBytes,
                CancellationToken.None).ConfigureAwait(false);
            if (frame is null)
            {
                return 0;
            }

            byte[] envelope;
            try
            {
                var request = JsonSerializer.Deserialize<Request>(frame, new JsonSerializerOptions { MaxDepth = 32 })
                    ?? throw new InvalidDataException("Solicitud visual vacía.");
                var outcome = await RenderCoreAsync(request).ConfigureAwait(false);
                envelope = outcome.Status == 0
                    ? MediaWorkerFraming.EncodeReplyEnvelope(
                        0,
                        JsonSerializer.SerializeToUtf8Bytes(outcome.Reply!),
                        outcome.PngBytes!)
                    : MediaWorkerFraming.EncodeErrorEnvelope((byte)outcome.Status, outcome.Diagnostic);
            }
            catch (Exception ex)
            {
                envelope = MediaWorkerFraming.EncodeErrorEnvelope(3, FormatError(ex));
            }

            await MediaWorkerFraming.WriteFrameAsync(
                output,
                envelope,
                MediaWorkerFraming.MaxResponseBytes,
                CancellationToken.None).ConfigureAwait(false);
        }
    }

    static async Task<int> Run(string requestPath, string responsePath)
    {
        var input = new FileInfo(requestPath);
        if (input.Length > 32768)
        {
            return 4;
        }

        var request = JsonSerializer.Deserialize<Request>(await File.ReadAllTextAsync(requestPath).ConfigureAwait(false))
            ?? throw new InvalidDataException();
        var outcome = await RenderCoreAsync(request).ConfigureAwait(false);
        if (outcome.Status != 0)
        {
            return outcome.Status;
        }

        if (!request.GeometryOnly)
        {
            using (var output = new FileStream(Path.Combine(Path.GetDirectoryName(responsePath)!, "image.png"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await output.WriteAsync(outcome.PngBytes!).ConfigureAwait(false);
            }
        }

        using var response = new FileStream(responsePath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await JsonSerializer.SerializeAsync(response, outcome.Reply!).ConfigureAwait(false);
        return 0;
    }

    static async Task<(int Status, Reply? Reply, byte[]? PngBytes, string? Diagnostic)> RenderCoreAsync(Request request)
    {
        if (!IsValidRequest(request))
        {
            return (4, null, null, "Solicitud de render fuera de rango.");
        }

        if (!IsCurrent(request))
        {
            return (5, null, null, "El archivo fuente cambió antes de decodificar.");
        }

        int total = 0;
        SoftwareBitmap? bitmap = null;
        bool normalizedPage = false;

        if (Path.GetExtension(request.Path).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            if (request.GeometryOnly)
            {
                var file = await StorageFile.GetFileFromPathAsync(request.Path);
                using var stream = await file.OpenAsync(FileAccessMode.Read);
                var pdf = await PdfDocument.LoadFromStreamAsync(stream);
                total = checked((int)pdf.PageCount);
                if (total is < 1 or > 20000)
                {
                    return (4, null, null, "Conteo de páginas PDF no soportado.");
                }

                var aspects = new double[total];
                for (uint i = 0; i < (uint)total; i++)
                {
                    using var page = pdf.GetPage(i);
                    aspects[i] = page.Size.Height / Math.Max(1, page.Size.Width);
                }

                return (0, new Reply(total, 1, 1, false, aspects), Array.Empty<byte>(), null);
            }

            if (PdfiumRenderer is { } pdfium
                && pdfium(request.Path, request.Page, request.MaxPixels, request.PreviewWidth, out int pdfTotal, out int pdfWidth, out int pdfHeight, out byte[] bgraPixels))
            {
                total = pdfTotal;
                bitmap = SoftwareBitmap.CreateCopyFromBuffer(bgraPixels.AsBuffer(), BitmapPixelFormat.Bgra8, pdfWidth, pdfHeight, BitmapAlphaMode.Ignore);
            }

            if (bitmap is null)
            {
                var file = await StorageFile.GetFileFromPathAsync(request.Path);
                using var stream = await file.OpenAsync(FileAccessMode.Read);
                using var compatible = new InMemoryRandomAccessStream();
                PdfDocument pdf;
                try
                {
                    pdf = await PdfDocument.LoadFromStreamAsync(stream);
                    total = checked((int)pdf.PageCount);
                }
                catch (System.Runtime.InteropServices.COMException ex) when ((uint)ex.HResult == 0x80048040)
                {
                    // Windows rejects some readable AES-256 PDFs. Rebuild only the requested
                    // page in a disposable stream using the existing PDF parser. Password-
                    // protected documents still require their password; originals stay intact.
                    using var source = UglyToad.PdfPig.PdfDocument.Open(Scout.Core.SharedFile.ReadAllBytes(request.Path));
                    total = source.NumberOfPages;
                    if (request.Page >= total)
                    {
                        return (4, null, null, "Página PDF fuera de rango.");
                    }

                    var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
                    builder.AddPage(source, request.Page + 1);
                    byte[] bytes = builder.Build();
                    if (bytes.Length > 16 * 1024 * 1024)
                    {
                        throw new InvalidDataException("Página PDF compatible excesiva.");
                    }

                    using (var writer = new DataWriter(compatible.GetOutputStreamAt(0)))
                    {
                        writer.WriteBytes(bytes);
                        await writer.StoreAsync();
                        writer.DetachStream();
                    }

                    compatible.Seek(0);
                    pdf = await PdfDocument.LoadFromStreamAsync(compatible);
                    normalizedPage = true;
                }

                if (request.Page >= total)
                {
                    return (4, null, null, "Página PDF fuera de rango.");
                }

                using var page = pdf.GetPage(normalizedPage ? 0u : (uint)request.Page);
                using var rendered = new InMemoryRandomAccessStream();
                double scale = Math.Min(
                    request.PreviewWidth is int width ? width / Math.Max(1, page.Size.Width) : 1280 / Math.Max(page.Size.Width, page.Size.Height),
                    Math.Sqrt(request.MaxPixels / (page.Size.Width * page.Size.Height)));
                if (!double.IsFinite(scale) || scale <= 0)
                {
                    return (4, null, null, "Escala de render inválida.");
                }

                await page.RenderToStreamAsync(
                    rendered,
                    new PdfPageRenderOptions
                    {
                        DestinationWidth = (uint)Math.Max(1, page.Size.Width * scale),
                        DestinationHeight = (uint)Math.Max(1, page.Size.Height * scale)
                    });
                rendered.Seek(0);
                var decoder = await BitmapDecoder.CreateAsync(rendered);
                bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore);
            }
        }
        else
        {
            var file = await StorageFile.GetFileFromPathAsync(request.Path);
            using var stream = await file.OpenAsync(FileAccessMode.Read);
            var decoder = await BitmapDecoder.CreateAsync(stream);
            total = checked((int)decoder.FrameCount);
            // MaxPixels bounds the decoded derivative, not the dimensions of the source.
            // The disposable process and its hard job limit also bound codecs which
            // cannot decode at reduced resolution. Never allocate the full bitmap here.
            double scale = Math.Min(
                1,
                Math.Min(
                    1280d / Math.Max(decoder.PixelWidth, decoder.PixelHeight),
                    Math.Sqrt((double)request.MaxPixels / ((double)decoder.PixelWidth * decoder.PixelHeight))));
            bitmap = await decoder.GetSoftwareBitmapAsync(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Ignore,
                new BitmapTransform
                {
                    ScaledWidth = (uint)Math.Max(1, decoder.PixelWidth * scale),
                    ScaledHeight = (uint)Math.Max(1, decoder.PixelHeight * scale)
                },
                ExifOrientationMode.RespectExifOrientation,
                ColorManagementMode.DoNotColorManage);
        }

        if ((long)bitmap.PixelWidth * bitmap.PixelHeight > request.MaxPixels)
        {
            bitmap.Dispose();
            throw new InvalidDataException("El códec no respetó el límite de píxeles del derivado.");
        }

        int raw = checked(bitmap.PixelWidth * bitmap.PixelHeight * 4);
        if (request.Raw && raw <= MaxRawBytes)
        {
            using (bitmap)
            {
                var pixels = new byte[raw];
                bitmap.CopyToBuffer(pixels.AsBuffer());
                return IsCurrent(request)
                    ? (0, new Reply(total, bitmap.PixelWidth, bitmap.PixelHeight, normalizedPage, Raw: true), pixels, null)
                    : (7, null, null, "El derivado superó el tamaño máximo o la fuente cambió.");
            }
        }

        using (bitmap)
        using (var encoded = new InMemoryRandomAccessStream())
        {
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, encoded);
            encoder.SetSoftwareBitmap(bitmap);
            await encoder.FlushAsync();
            if (encoded.Size > 16 * 1024 * 1024 || !IsCurrent(request))
            {
                return (7, null, null, "El derivado superó el tamaño máximo o la fuente cambió.");
            }

            encoded.Seek(0);
            using var reader = new DataReader(encoded.GetInputStreamAt(0));
            await reader.LoadAsync((uint)encoded.Size);
            var bytes = new byte[encoded.Size];
            reader.ReadBytes(bytes);
            return (0, new Reply(total, bitmap.PixelWidth, bitmap.PixelHeight, normalizedPage), bytes, null);
        }
    }
}
