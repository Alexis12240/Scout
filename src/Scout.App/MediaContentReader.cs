using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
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
    internal delegate bool PdfiumPageRenderer(string path, int pageIndex, int maxPixels, int? previewWidth, out int totalPages, out int width, out int height, out byte[] bgraPixels);
    internal static PdfiumPageRenderer? PdfiumRenderer { get; set; }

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

    ContentExtraction Empty(string path, string reason) => new("", "windows-ocr-v2", options.Version(path), ExtractionCoverage.Skipped, reason, []);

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

    static volatile string? preferredLanguage;
    /// <summary>The configured language alone; otherwise every installed recognizer of the
    /// user's profile languages, the one that last won first so most pages run once.</summary>
    IReadOnlyList<OcrEngine> Candidates()
    {
        if (!string.IsNullOrEmpty(options.OcrLanguage)) return GetEngine(options.OcrLanguage) is { } fixedEngine ? [fixedEngine] : [];
        var installed = OcrEngine.AvailableRecognizerLanguages.Select(l => l.LanguageTag).ToArray();
        var engines = new List<OcrEngine>();
        foreach (string profile in Windows.System.UserProfile.GlobalizationPreferences.Languages)
        {
            string? tag = installed.FirstOrDefault(t => t.Equals(profile, StringComparison.OrdinalIgnoreCase))
                ?? installed.FirstOrDefault(t => t.Split('-')[0].Equals(profile.Split('-')[0], StringComparison.OrdinalIgnoreCase));
            if (tag is not null && GetEngine(tag) is { } engine && !engines.Contains(engine)) engines.Add(engine);
        }
        if (engines.Count == 0 && GetEngine("") is { } fallback) engines.Add(fallback);
        string? preferred = preferredLanguage;
        return engines.OrderBy(e => e.RecognizerLanguage.LanguageTag.Equals(preferred, StringComparison.OrdinalIgnoreCase) ? 0 : 1).ToArray();
    }

    /// <summary>Reads with the preferred recognizer; when that reading is not clearly its own
    /// language, the other candidates read too and the best-scored reading is kept.</summary>
    static async Task<(OcrResult Result, string Language)> RecognizeAsync(IReadOnlyList<OcrEngine> engines, SoftwareBitmap bitmap, CancellationToken token)
    {
        await OcrGate.WaitAsync(token);
        try
        {
            var readings = new List<(OcrResult Result, string Language, string Text)>();
            foreach (var engine in engines)
            {
                var result = await engine.RecognizeAsync(bitmap).AsTask(token);
                string tag = engine.RecognizerLanguage.LanguageTag, text = string.Join("\n", result.Lines.Select(l => l.Text));
                readings.Add((result, tag, text));
                if (readings.Count == 1 && OcrLanguageChoice.Settled(text, tag)) break;
            }
            var best = readings[OcrLanguageChoice.Best(readings.Select(r => (r.Language, r.Text)).ToArray())];
            if (OcrLanguageChoice.Words(best.Text) >= OcrLanguageChoice.MinimumWords) preferredLanguage = best.Language;
            return (best.Result, best.Language);
        }
        finally { OcrGate.Release(); }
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
            var engines = Candidates();
            if (engines.Count == 0) return Empty(path, "ocr_language_not_installed");
            var languages = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            var output = new StringBuilder(); var units = new List<ExtractionUnit>(); var evidence = new List<MediaEvidence>();
            int total = 1, processed = 0; bool truncated = false;
            if (pdf)
            {
                string fullPath = Path.GetFullPath(path);
                if (PdfiumRenderer is { } pdfium
                    && pdfium(fullPath, 0, options.MaxPixels, null, out int pdfTotal, out int pdfW, out int pdfH, out byte[] pdfPixels)
                    && (uint)pdfW <= OcrEngine.MaxImageDimension
                    && (uint)pdfH <= OcrEngine.MaxImageDimension)
                {
                    total = pdfTotal;
                    int pagesToRead = Math.Min(pdfTotal, options.MaxPages);
                    for (int i = 0; i < pagesToRead; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (i > 0 && (!pdfium(fullPath, i, options.MaxPixels, null, out _, out pdfW, out pdfH, out pdfPixels)
                            || (uint)pdfW > OcrEngine.MaxImageDimension || (uint)pdfH > OcrEngine.MaxImageDimension))
                        {
                            break;
                        }
                        using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(pdfPixels.AsBuffer(), BitmapPixelFormat.Bgra8, pdfW, pdfH, BitmapAlphaMode.Premultiplied);
                        int start = output.Length;
                        truncated |= await AppendOcrAsync(engines, languages, bitmap, i + 1, output, evidence, ct);
                        units.Add(new("ocr_page", start, output.Length - start, i + 1)); processed++;
                        if (truncated || output.Length >= ContentReader.MaxTextChars) { truncated = true; break; }
                    }
                }
                else
                {
                    var file = await StorageFile.GetFileFromPathAsync(fullPath).AsTask(ct);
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
                        truncated |= await AppendOcrAsync(engines, languages, bitmap, (int)i + 1, output, evidence, ct);
                        units.Add(new("ocr_page", start, output.Length - start, (int)i + 1)); processed++;
                        if (truncated || output.Length >= ContentReader.MaxTextChars) { truncated = true; break; }
                    }
                }
            }
            else
            {
                // HEIC/HEIF: FFmpeg in software, not the Windows HEVC hardware path that
                // crashed the image worker in the AMD driver (OCR reads the same photos).
                string? heifPng = null;
                StorageFile file;
                if (HeifImage.IsHeif(path) && options.Ffmpeg.IsConfigured)
                {
                    heifPng = Path.Combine(Path.GetTempPath(), "Scout-ocr-heif-" + Guid.NewGuid().ToString("N") + ".png");
                    await HeifImage.ToPngAsync(options.Ffmpeg, path, heifPng, (int)Math.Min(OcrEngine.MaxImageDimension, 4096), ct);
                    file = await StorageFile.GetFileFromPathAsync(heifPng).AsTask(ct);
                }
                else
                {
                    file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(path)).AsTask(ct);
                }
                try
                {
                using var stream = await file.OpenAsync(FileAccessMode.Read).AsTask(ct);
                var decoder = await BitmapDecoder.CreateAsync(stream).AsTask(ct);
                total = checked((int)decoder.FrameCount);
                // First image/frame only; animated GIF and multipage TIFF explicitly partial.
                using var bitmap = await DecodeAsync(decoder, ct);
                truncated = await AppendOcrAsync(engines, languages, bitmap, null, output, evidence, ct);
                units.Add(new("image_ocr", 0, output.Length)); processed = 1;
                truncated |= output.Length >= ContentReader.MaxTextChars;
                }
                finally { if (heifPng is not null) try { File.Delete(heifPng); } catch (IOException) { } }
            }
            source.Refresh();
            if (!source.Exists || source.Length != size || source.LastWriteTimeUtc != stamp) return Empty(path, "source_changed");
            bool partial = truncated || processed < total;
            return new(output.ToString(), "windows-ocr-v2:" + (languages.Count == 0 ? engines[0].RecognizerLanguage.LanguageTag : string.Join("+", languages)), options.Version(path),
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

    static async Task<bool> AppendOcrAsync(IReadOnlyList<OcrEngine> engines, SortedSet<string> languages, SoftwareBitmap bitmap, int? page, StringBuilder output, List<MediaEvidence> evidence, CancellationToken token)
    {
        var (result, language) = await RecognizeAsync(engines, bitmap, token);
        if (result.Lines.Count > 0) languages.Add(language);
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
}
