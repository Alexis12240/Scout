using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Scout.Core;
using Windows.Data.Pdf;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage;
using Windows.Storage.Streams;

namespace Scout;

/// <summary>Local Windows OCR and explicitly configured ASR; no engine or language downloads.</summary>
public sealed class MediaContentReader
{
    static readonly object EngineSync = new();
    static readonly Dictionary<string, OcrEngine> Engines = new(StringComparer.OrdinalIgnoreCase);
    static readonly SemaphoreSlim OcrGate = new(1);
    readonly MediaOptions options;
    public MediaContentReader(MediaOptions options) => this.options = options;
    public static string[] InstalledOcrLanguages => OcrEngine.AvailableRecognizerLanguages.Select(x => x.LanguageTag).ToArray();
    public int Version(string path) => options.Version(path);
    public ContentExtraction? ReadDetailed(string path, CancellationToken token)
    {
        bool pdf = Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase);
        if (!pdf && !MediaFormats.IsImage(path) && !MediaFormats.IsAudioVideo(path)) return null;
        if (MediaFormats.IsAudioVideo(path))
            return Task.Run(() => MediaLocalAsr.ExtractAsync(path, options, token), token).GetAwaiter().GetResult();
        if (!options.OcrEnabled) return Empty(path, "ocr_disabled");
        if (!options.IsValid) return Empty(path, "media_invalid_options");
        return Task.Run(() => OcrAsync(path, pdf, token), token).GetAwaiter().GetResult();
    }

    ContentExtraction Empty(string path, string reason) => new("", "windows-ocr-v1", options.Version(path), ExtractionCoverage.Skipped, reason, []);

    static OcrEngine? GetEngine(string language)
    {
        lock (EngineSync)
        {
            if (Engines.TryGetValue(language, out var existing)) return existing;
            var created = string.IsNullOrEmpty(language) ? OcrEngine.TryCreateFromUserProfileLanguages()
                : OcrEngine.TryCreateFromLanguage(new Language(language));
            if (created is null) return null;
            Engines[language] = created;
            Engines.TryAdd(created.RecognizerLanguage.LanguageTag, created);
            return created;
        }
    }

    async Task<ContentExtraction> OcrAsync(string path, bool pdf, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(options.TimeoutSeconds));
        var ct = deadline.Token;
        try
        {
            var source = new FileInfo(path);
            if (!source.Exists || source.Length > ContentReader.MaxFileBytes) return Empty(path, "file_limit");
            long size = source.Length; var stamp = source.LastWriteTimeUtc;
            var engine = GetEngine(options.OcrLanguage);
            if (engine is null) return Empty(path, "ocr_language_not_installed");
            var file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(path)).AsTask(ct);
            var output = new StringBuilder(); var units = new List<ExtractionUnit>(); var evidence = new List<MediaEvidence>();
            int total = 1, processed = 0; bool truncated = false;
            if (pdf)
            {
                using var stream = await file.OpenAsync(FileAccessMode.Read).AsTask(ct);
                var document = await PdfDocument.LoadFromStreamAsync(stream).AsTask(ct);
                total = checked((int)document.PageCount);
                for (uint i = 0; i < Math.Min(document.PageCount, (uint)options.MaxPages); i++)
                {
                    ct.ThrowIfCancellationRequested();
                    using var page = document.GetPage(i);
                    using var rendered = new InMemoryRandomAccessStream();
                    double scale = Math.Min(2, Math.Min(OcrEngine.MaxImageDimension / page.Size.Width, OcrEngine.MaxImageDimension / page.Size.Height));
                    double pixelScale = Math.Sqrt(options.MaxPixels / (page.Size.Width * page.Size.Height));
                    scale = Math.Min(scale, pixelScale);
                    if (!double.IsFinite(scale) || scale <= 0) return Empty(path, "pdf_invalid_page_size");
                    await page.RenderToStreamAsync(rendered, new PdfPageRenderOptions { DestinationWidth = (uint)Math.Max(1, page.Size.Width * scale),
                        DestinationHeight = (uint)Math.Max(1, page.Size.Height * scale) }).AsTask(ct);
                    rendered.Seek(0);
                    var decoder = await BitmapDecoder.CreateAsync(rendered).AsTask(ct);
                    using var bitmap = await DecodeAsync(decoder, ct);
                    int start = output.Length;
                    truncated |= await AppendOcrAsync(engine, bitmap, (int)i + 1, output, evidence, ct);
                    units.Add(new("ocr_page", start, output.Length - start, (int)i + 1)); processed++;
                    if (truncated || output.Length >= ContentReader.MaxTextChars) { truncated = true; break; }
                }
            }
            else
            {
                using var stream = await file.OpenAsync(FileAccessMode.Read).AsTask(ct);
                var decoder = await BitmapDecoder.CreateAsync(stream).AsTask(ct);
                total = checked((int)decoder.FrameCount);
                // First image/frame only; animated GIF and multipage TIFF explicitly partial.
                using var bitmap = await DecodeAsync(decoder, ct);
                truncated = await AppendOcrAsync(engine, bitmap, null, output, evidence, ct);
                units.Add(new("image_ocr", 0, output.Length)); processed = 1;
                truncated |= output.Length >= ContentReader.MaxTextChars;
            }
            source.Refresh();
            if (!source.Exists || source.Length != size || source.LastWriteTimeUtc != stamp) return Empty(path, "source_changed");
            bool partial = truncated || processed < total;
            return new(output.ToString(), "windows-ocr-v1:" + engine.RecognizerLanguage.LanguageTag, options.Version(path),
                partial ? ExtractionCoverage.Partial : output.Length == 0 ? ExtractionCoverage.Empty : ExtractionCoverage.Complete,
                truncated ? "char_limit" : processed < total ? "page_or_frame_limit" : output.Length == 0 ? "no_text" : "",
                units, total, processed, evidence);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return Empty(path, "media_timeout"); }
        catch (IOException error) when (error.Message == "pixel_limit") { return Empty(path, "pixel_limit"); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or System.Runtime.InteropServices.COMException)
        { return Empty(path, "ocr_decode_or_engine_failed"); }
    }

    async Task<SoftwareBitmap> DecodeAsync(BitmapDecoder decoder, CancellationToken token)
    {
        if ((ulong)decoder.PixelWidth * decoder.PixelHeight > (ulong)options.MaxPixels) throw new IOException("pixel_limit");
        uint max = OcrEngine.MaxImageDimension;
        double scale = Math.Min(1d, Math.Min((double)max / decoder.PixelWidth, (double)max / decoder.PixelHeight));
        return await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            new BitmapTransform { ScaledWidth = (uint)Math.Max(1, decoder.PixelWidth * scale), ScaledHeight = (uint)Math.Max(1, decoder.PixelHeight * scale) },
            ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage).AsTask(token);
    }

    static async Task<bool> AppendOcrAsync(OcrEngine engine, SoftwareBitmap bitmap, int? page, StringBuilder output, List<MediaEvidence> evidence, CancellationToken token)
    {
        await OcrGate.WaitAsync(token);
        try
        {
        var result = await engine.RecognizeAsync(bitmap).AsTask(token);
        foreach (var line in result.Lines)
        {
            foreach (var word in line.Words)
            {
                if (output.Length + word.Text.Length + 1 > ContentReader.MaxTextChars) return true;
                int start = output.Length; output.Append(word.Text).Append(' ');
                var r = word.BoundingRect;
                evidence.Add(new("ocr", start, word.Text.Length, page, Region: new(r.X, r.Y, r.Width, r.Height, bitmap.PixelWidth, bitmap.PixelHeight)));
            }
            if (output.Length < ContentReader.MaxTextChars) output.Append('\n');
        }
        return false;
        }
        finally { OcrGate.Release(); }
    }
}
