using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Scout.Core;

namespace Scout;

/// <summary>Persistent or single-shot isolated OCR worker. Supervised resource quotas are not a kernel or network sandbox.</summary>
public sealed class MediaOcrWorker : IDisposable, IAsyncDisposable
{
    internal const int RequestLimit = 64 * 1024, ResponseLimit = 32 * 1024 * 1024;
    internal const long MemoryLimit = 2L * 1024 * 1024 * 1024;
    readonly MediaOptions options;
    readonly PersistentMediaWorkerClient client;

    public MediaOcrWorker(MediaOptions options, string? executable = null)
    {
        this.options = JsonSerializer.Deserialize<MediaOptions>(JsonSerializer.Serialize(options))!;
        string workerExecutable = executable ?? Environment.ProcessPath ?? throw new InvalidOperationException("worker_executable_missing");
        client = CreateClient(workerExecutable, TimeSpan.FromSeconds(this.options.TimeoutSeconds), TimeSpan.FromSeconds(20));
    }

    internal static PersistentMediaWorkerClient CreateClient(string executable, TimeSpan timeout, TimeSpan? idleTimeout = null) =>
        new(
            executable,
            ["--media-ocr-worker", "--server"],
            Path.GetTempPath(),
            MemoryLimit,
            20,
            timeout,
            idleTimeout);

    public bool SpeechConfigured => options.AllowExternalProcesses && options.Ffmpeg.IsConfigured && options.Whisper.IsConfigured && options.WhisperModel.IsConfigured;
    public int Version(string path) => options.Version(path);
    ContentExtraction Empty(string path, string reason) => new("", "windows-ocr-isolated-v1", Version(path), ExtractionCoverage.Skipped, reason, []);

    public ContentExtraction? ReadDetailed(string path, CancellationToken token)
    {
        if (MediaFormats.IsAudioVideo(path))
        {
            if (options.TimelineManagedAsr && options.AsrEnabled)
            {
                return new("", "asr-timeline-v1", options.Version(path), ExtractionCoverage.Partial, "timeline_managed", []);
            }

            return MediaLocalAsr.ExtractAsync(path, options, token).GetAwaiter().GetResult();
        }

        if (!MediaFormats.IsImage(path) && !Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (!options.OcrEnabled)
        {
            return Empty(path, "ocr_disabled");
        }

        if (!options.IsValid)
        {
            return Empty(path, "media_invalid_options");
        }

        return RunAsync(Path.GetFullPath(path), token).GetAwaiter().GetResult();
    }

    public sealed record Request(int Protocol, string Nonce, string Path, long Size, long Stamp, MediaOptions Options);
    public sealed record Response(int Protocol, string Nonce, long Size, long Stamp, ContentExtraction Extraction);

    /// <summary>Call before application startup, mutex, settings, or windows. Null means ordinary startup.</summary>
    public static int? TryRun(string[] args)
    {
        if (args.Length == 0 || args[0] != "--media-ocr-worker")
        {
            return null;
        }

        if (args.Length == 2 && args[1] == "--server")
        {
            try
            {
                return Task.Run(RunServerAsync).GetAwaiter().GetResult();
            }
            catch
            {
                return 6;
            }
        }

        if (args.Length != 3)
        {
            return 2;
        }

        try
        {
            var request = ReadBounded<Request>(args[1], RequestLimit);
            var (status, response, _) = ExecuteRequest(request);
            if (status != 0)
            {
                return status;
            }

            using var output = new FileStream(args[2], FileMode.CreateNew, FileAccess.Write, FileShare.None);
            output.Write(response!);
            return 0;
        }
        catch
        {
            return 6;
        }
    }

    static async Task<int> RunServerAsync()
    {
        using var input = Console.OpenStandardInput();
        using var output = Console.OpenStandardOutput();
        while (true)
        {
            byte[]? frame = await MediaWorkerFraming.ReadFrameAsync(
                input,
                RequestLimit,
                CancellationToken.None).ConfigureAwait(false);
            if (frame is null)
            {
                return 0;
            }

            byte[] envelope;
            try
            {
                var request = JsonSerializer.Deserialize<Request>(frame, new JsonSerializerOptions { MaxDepth = 32 })
                    ?? throw new InvalidDataException("worker_protocol_invalid");
                var (status, response, diagnostic) = ExecuteRequest(request);
                envelope = status == 0
                    ? MediaWorkerFraming.EncodeReplyEnvelope(0, response!)
                    : MediaWorkerFraming.EncodeErrorEnvelope((byte)status, diagnostic);
            }
            catch (Exception ex)
            {
                envelope = MediaWorkerFraming.EncodeErrorEnvelope(6, ex.GetType().Name);
            }

            await MediaWorkerFraming.WriteFrameAsync(
                output,
                envelope,
                MediaWorkerFraming.MaxResponseBytes,
                CancellationToken.None).ConfigureAwait(false);
        }
    }

    internal static (int Status, byte[]? Response, string? Diagnostic) ExecuteRequest(Request request)
    {
        if (request.Protocol != 1 || request.Nonce.Length != 32 || !request.Options.IsValid || !request.Options.OcrEnabled
            || !(MediaFormats.IsImage(request.Path) || Path.GetExtension(request.Path).Equals(".pdf", StringComparison.OrdinalIgnoreCase)))
        {
            return (3, null, "invalid_request");
        }

        var source = new FileInfo(request.Path);
        if (!source.Exists || source.Length != request.Size || source.LastWriteTimeUtc.Ticks != request.Stamp)
        {
            return (4, null, "source_changed");
        }

        var result = new MediaContentReader(request.Options).ReadDetailed(request.Path, default);
        source.Refresh();
        if (result is null || !source.Exists || source.Length != request.Size || source.LastWriteTimeUtc.Ticks != request.Stamp)
        {
            return (4, null, "source_changed");
        }

        byte[] response = JsonSerializer.SerializeToUtf8Bytes(new Response(1, request.Nonce, request.Size, request.Stamp, result));
        if (response.Length > ResponseLimit)
        {
            return (5, null, "response_limit");
        }

        return (0, response, null);
    }

    static T ReadBounded<T>(string path, int maxBytes)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length < 2 || file.Length > maxBytes)
        {
            throw new InvalidDataException("worker_protocol_size");
        }

        byte[] bytes = new byte[checked((int)file.Length)];
        file.ReadExactly(bytes);
        return JsonSerializer.Deserialize<T>(bytes, new JsonSerializerOptions { MaxDepth = 32 })
            ?? throw new InvalidDataException("worker_protocol_invalid");
    }

    async Task<ContentExtraction> RunAsync(string path, CancellationToken token)
    {
        try
        {
            var source = new FileInfo(path);
            if (!source.Exists || source.Length > ContentReader.MaxFileBytes)
            {
                return Empty(path, "file_limit");
            }

            long size = source.Length, stamp = source.LastWriteTimeUtc.Ticks;
            string nonce = Guid.NewGuid().ToString("N");
            byte[] request = JsonSerializer.SerializeToUtf8Bytes(new Request(1, nonce, path, size, stamp, options));
            if (request.Length > RequestLimit)
            {
                return Empty(path, "ocr_worker_protocol_size");
            }

            byte[] frame = await client.RequestAsync(request, token).ConfigureAwait(false);
            var (status, primary, _) = MediaWorkerFraming.DecodeReplyEnvelope(frame);
            if (status != 0)
            {
                return Empty(path, status == 4 ? "source_changed" : "ocr_worker_failed");
            }

            if (primary.Length < 2 || primary.Length > ResponseLimit)
            {
                return Empty(path, "ocr_worker_invalid_response");
            }

            var response = JsonSerializer.Deserialize<Response>(primary, new JsonSerializerOptions { MaxDepth = 32 })
                ?? throw new InvalidDataException("worker_protocol_invalid");
            source.Refresh();
            if (!source.Exists || source.Length != size || source.LastWriteTimeUtc.Ticks != stamp)
            {
                return Empty(path, "source_changed");
            }

            if (response.Protocol != 1 || response.Nonce != nonce || response.Size != size || response.Stamp != stamp
                || !Valid(response.Extraction, Version(path)))
            {
                return Empty(path, "ocr_worker_invalid_response");
            }

            return response.Extraction;
        }
        catch (TimeoutException)
        {
            return Empty(path, "media_timeout");
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return Empty(path, "media_timeout");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or System.ComponentModel.Win32Exception or InvalidDataException)
        {
            return Empty(path, "ocr_worker_unavailable_or_invalid");
        }
    }

    internal static bool Valid(ContentExtraction value, int version)
    {
        if (value is null || value.BodyVersion != version || value.Text is null || value.Text.Length > ContentReader.MaxTextChars
            || value.Units is null || value.ExtractorProfile is null || !value.ExtractorProfile.StartsWith("windows-ocr-v2", StringComparison.Ordinal)
            || !Enum.IsDefined(value.Coverage))
        {
            return false;
        }

        bool Span(int start, int length) => start >= 0 && length >= 0 && start <= value.Text.Length && length <= value.Text.Length - start;
        return value.Units.All(u => u is not null && Span(u.StartUtf16, u.LengthUtf16))
            && (value.Media is null || value.Media.All(m => m is not null && Span(m.StartUtf16, m.LengthUtf16)
                && m.Region is { } r && double.IsFinite(r.X) && double.IsFinite(r.Y) && double.IsFinite(r.Width) && double.IsFinite(r.Height)
                && r.X >= 0 && r.Y >= 0 && r.Width >= 0 && r.Height >= 0 && r.BitmapWidth > 0 && r.BitmapHeight > 0));
    }

    public ValueTask DisposeAsync() => client.DisposeAsync();

    public void Dispose() => client.Dispose();
}
