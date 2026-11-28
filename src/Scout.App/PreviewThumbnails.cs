using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using Scout.Core;

namespace Scout;

/// <summary>Result-card thumbnails with a bounded 24-entry LRU cache. PDFs render the matched
/// page out of process (bundled poppler when present, otherwise the supervised Windows PDF
/// worker), HEIC/HEIF photos and video frames decode through pinned FFmpeg.</summary>
public partial class MainWindow
{
    const int ThumbnailCacheCapacity = 24;
    readonly record struct ThumbnailCacheKey(string Path, long Stamp, int PageIndex, long MediaBucket);
    sealed class ThumbnailCacheKeyComparer : IEqualityComparer<ThumbnailCacheKey>
    {
        public bool Equals(ThumbnailCacheKey x, ThumbnailCacheKey y) =>
            x.Stamp == y.Stamp && x.PageIndex == y.PageIndex && x.MediaBucket == y.MediaBucket
            && string.Equals(x.Path, y.Path, StringComparison.OrdinalIgnoreCase);
        public int GetHashCode(ThumbnailCacheKey obj) =>
            HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Path), obj.Stamp, obj.PageIndex, obj.MediaBucket);
    }

    static readonly object thumbnailCacheGate = new();
    static readonly Dictionary<ThumbnailCacheKey, LinkedListNode<(ThumbnailCacheKey Key, BitmapSource Bitmap)>> thumbnailCacheMap = new(new ThumbnailCacheKeyComparer());
    static readonly LinkedList<(ThumbnailCacheKey Key, BitmapSource Bitmap)> thumbnailCacheOrder = new();
    static readonly ConcurrentDictionary<string, (long Length, long Ticks)> verifiedFfmpegCache = new(StringComparer.OrdinalIgnoreCase);

    NativeMediaReader? thumbnailPdfReader;
    bool thumbnailPdfReaderChecked;

    static long MediaBucket(double? mediaSecond) =>
        mediaSecond is double seconds && double.IsFinite(seconds) ? (long)Math.Round(Math.Max(0, seconds) * 10) : -1;

    internal static bool TryGetCachedThumbnail(string path, long stamp, int pageIndex, double? mediaSecond, out BitmapSource? bitmap)
    {
        if (stamp <= 0 || string.IsNullOrWhiteSpace(path))
        {
            bitmap = null;
            return false;
        }
        var key = new ThumbnailCacheKey(path, stamp, Math.Max(0, pageIndex), MediaBucket(mediaSecond));
        lock (thumbnailCacheGate)
        {
            if (thumbnailCacheMap.TryGetValue(key, out var node))
            {
                thumbnailCacheOrder.Remove(node);
                thumbnailCacheOrder.AddFirst(node);
                bitmap = node.Value.Bitmap;
                return true;
            }
        }
        bitmap = null;
        return false;
    }

    static void StoreCachedThumbnail(string path, long stamp, int pageIndex, double? mediaSecond, BitmapSource bitmap)
    {
        if (stamp <= 0 || string.IsNullOrWhiteSpace(path)) return;
        var key = new ThumbnailCacheKey(path, stamp, Math.Max(0, pageIndex), MediaBucket(mediaSecond));
        lock (thumbnailCacheGate)
        {
            if (thumbnailCacheMap.TryGetValue(key, out var existing))
            {
                thumbnailCacheOrder.Remove(existing);
                existing.Value = (key, bitmap);
                thumbnailCacheOrder.AddFirst(existing);
                return;
            }
            var node = new LinkedListNode<(ThumbnailCacheKey, BitmapSource)>((key, bitmap));
            thumbnailCacheOrder.AddFirst(node);
            thumbnailCacheMap[key] = node;
            while (thumbnailCacheMap.Count > ThumbnailCacheCapacity && thumbnailCacheOrder.Last is { } oldest)
            {
                thumbnailCacheOrder.RemoveLast();
                thumbnailCacheMap.Remove(oldest.Value.Key);
            }
        }
    }

    static long ReadFileStamp(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? info.LastWriteTimeUtc.Ticks : -1;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return -1;
        }
    }

    static async Task<bool> VerifyPinnedFfmpegAsync(MediaArtifact ffmpeg, CancellationToken token)
    {
        if (!ffmpeg.IsConfigured) return false;
        var file = new FileInfo(ffmpeg.Path);
        if (!file.Exists) return false;
        string key = file.FullName + "|" + ffmpeg.Sha256.ToUpperInvariant();
        if (verifiedFfmpegCache.TryGetValue(key, out var stamp) && stamp == (file.Length, file.LastWriteTimeUtc.Ticks)) return true;
        if (!await ffmpeg.VerifyAsync(token).ConfigureAwait(false)) return false;
        verifiedFfmpegCache[key] = (file.Length, file.LastWriteTimeUtc.Ticks);
        return true;
    }

    MediaArtifact ResolvePinnedFfmpeg(SemanticEngineOptions engine)
    {
        var tools = FindMediaTools(engine);
        return tools?.Ffmpeg is { IsConfigured: true } ffmpeg ? ffmpeg : settings.Media.Ffmpeg;
    }

    Task<BitmapSource?> LoadThumbnail(string path, CancellationToken token) =>
        LoadThumbnail(path, 0, token, null, null);

    Task<BitmapSource?> LoadThumbnail(string path, int pageIndex, CancellationToken token, double? mediaSecond = null) =>
        LoadThumbnail(path, pageIndex, token, mediaSecond, null);

    async Task<BitmapSource?> LoadThumbnail(string path, int pageIndex, CancellationToken token, double? mediaSecond, long? knownStamp)
    {
        int targetPageIndex = Math.Max(0, pageIndex);
        long stamp = knownStamp ?? await Task.Run(() => ReadFileStamp(path), token);
        if (stamp <= 0) return null;
        if (TryGetCachedThumbnail(path, stamp, targetPageIndex, mediaSecond, out var cached) && cached is not null) return cached;

        var extension = Path.GetExtension(path).ToLowerInvariant();
        BitmapSource? loaded;
        if (extension == ".pdf")
        {
            loaded = await LoadPdfThumbnailAsync(path, targetPageIndex, token);
        }
        else if (IsVideoExtension(path))
        {
            var engine = CurrentEngineOptions;
            var ffmpeg = await Task.Run(() => ResolvePinnedFfmpeg(engine), token);
            loaded = await LoadVideoFrameThumbnailAsync(path, mediaSecond ?? 1.0, ffmpeg, token);
        }
        else if (HeifImage.IsHeif(path))
        {
            var engine = CurrentEngineOptions;
            var ffmpeg = await Task.Run(() => ResolvePinnedFfmpeg(engine), token);
            loaded = await PreviewThumbnail.Load(path, token, ffmpeg);
        }
        else
        {
            loaded = await PreviewThumbnail.Load(path, token);
        }

        if (loaded is not null) StoreCachedThumbnail(path, stamp, targetPageIndex, mediaSecond, loaded);
        return loaded;
    }

    async Task<BitmapSource?> LoadPdfThumbnailAsync(string path, int pageIndex, CancellationToken token)
    {
        if (!thumbnailPdfReaderChecked)
        {
            thumbnailPdfReaderChecked = true;
            try
            {
                var engine = CurrentEngineOptions;
                var tools = await Task.Run(() => FindMediaTools(engine), token);
                if (tools?.Pdf is not null)
                {
                    var reader = new NativeMediaReader(new MediaOptions(), Environment.ProcessPath!, tools.Ffmpeg, tools.Ffprobe, tools.Pdf);
                    await reader.VerifyPdfTools(token);
                    thumbnailPdfReader = reader;
                }
            }
            catch (OperationCanceledException) { thumbnailPdfReaderChecked = false; throw; }
            catch (Exception) { thumbnailPdfReader = null; /* Fall back to the Windows PDF worker. */ }
        }
        string work = Path.Combine(Path.GetTempPath(), "Scout-pdf-thumb-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            if (thumbnailPdfReader is { } poppler) await poppler.RenderPdfPage(path, pageIndex, work, null, token, 360, preview: true);
            else await new NativeMediaReader(new MediaOptions(), Environment.ProcessPath!, new MediaArtifact(), new MediaArtifact()).RenderWindowsPdfPreview(path, pageIndex, work, 360, token);
            byte[] png = await File.ReadAllBytesAsync(Path.Combine(work, "image.png"), token);
            return await DecodePngBytesAsync(png, 360, token);
        }
        finally
        {
            foreach (string name in new[] { "request.json", "response.json", "image.png" })
            {
                try { File.Delete(Path.Combine(work, name)); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
            try { Directory.Delete(work); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    static async Task<BitmapSource?> LoadVideoFrameThumbnailAsync(string path, double seconds, MediaArtifact ffmpeg, CancellationToken token)
    {
        if (!await VerifyPinnedFfmpegAsync(ffmpeg, token)) return null;
        string work = Path.Combine(Path.GetTempPath(), "Scout-video-thumb-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        string frame = Path.Combine(work, "frame.png");
        try
        {
            double requested = double.IsFinite(seconds) ? Math.Max(0, seconds) : 1.0;
            bool extracted = await TryExtractVideoFrameAsync(ffmpeg.Path, path, frame, work, requested, token);
            if (!extracted && requested > 0) extracted = await TryExtractVideoFrameAsync(ffmpeg.Path, path, frame, work, 0, token);
            if (!extracted || !File.Exists(frame)) return null;
            var file = new FileInfo(frame);
            if (file.Length is < 12 or > 16L * 1024 * 1024) return null;
            byte[] png = await File.ReadAllBytesAsync(frame, token);
            return await DecodePngBytesAsync(png, 360, token);
        }
        finally
        {
            try { File.Delete(frame); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            try { Directory.Delete(work); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    static async Task<bool> TryExtractVideoFrameAsync(string ffmpegPath, string videoPath, string framePath, string work, double seconds, CancellationToken token)
    {
        try { File.Delete(framePath); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        string seek = seconds.ToString("0.###", CultureInfo.InvariantCulture);
        string[] args =
        [
            "-v", "error", "-nostdin", "-protocol_whitelist", "file",
            "-format_whitelist", "wav,mp3,mov,matroska,webm,flac,ogg,aac,asf,avi,m4v",
            "-ss", seek, "-i", videoPath, "-map", "0:v:0", "-frames:v", "1", "-an",
            "-vf", "scale=360:360:force_original_aspect_ratio=decrease",
            "-update", "1", "-fs", "4000000", "-y", framePath
        ];
        try
        {
            await NativeMediaReader.Run(ffmpegPath, args, work, token, interactive: true);
            return File.Exists(framePath) && new FileInfo(framePath).Length >= 12;
        }
        catch (OperationCanceledException) { throw; }
        catch { return false; }
    }

    internal static Task<BitmapSource> DecodePngBytesAsync(byte[] png, int decodeWidth, CancellationToken token) =>
        Task.Run(() =>
        {
            using var input = new MemoryStream(png);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = decodeWidth;
            image.StreamSource = input;
            image.EndInit();
            image.Freeze();
            return (BitmapSource)image;
        }, token);
}
