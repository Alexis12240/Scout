using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Scout.Core;

namespace Scout;

/// <summary>One OCR job per child. Supervised resource quotas are not a kernel or network sandbox.</summary>
public sealed class MediaOcrWorker
{
    const int RequestLimit = 64 * 1024, ResponseLimit = 32 * 1024 * 1024;
    const long MemoryLimit = 2L * 1024 * 1024 * 1024;
    readonly MediaOptions options;
    readonly string executable;
    public MediaOcrWorker(MediaOptions options, string? executable = null)
    {
        this.options = JsonSerializer.Deserialize<MediaOptions>(JsonSerializer.Serialize(options))!;
        this.executable = executable ?? Environment.ProcessPath ?? throw new InvalidOperationException("worker_executable_missing");
    }
    public bool SpeechConfigured=>options.AllowExternalProcesses&&options.Ffmpeg.IsConfigured&&options.Whisper.IsConfigured&&options.WhisperModel.IsConfigured;
    public int Version(string path) => options.Version(path);
    ContentExtraction Empty(string path, string reason) => new("", "windows-ocr-isolated-v1", Version(path), ExtractionCoverage.Skipped, reason, []);
    public ContentExtraction? ReadDetailed(string path, CancellationToken token)
    {
        if (MediaFormats.IsAudioVideo(path))
        {
            if(options.TimelineManagedAsr&&options.AsrEnabled)return new("","asr-timeline-v1",options.Version(path),ExtractionCoverage.Partial,"timeline_managed",[]);
            return MediaLocalAsr.ExtractAsync(path, options, token).GetAwaiter().GetResult();
        }
        if (!MediaFormats.IsImage(path) && !Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase)) return null;
        if (!options.OcrEnabled) return Empty(path, "ocr_disabled");
        if (!options.IsValid) return Empty(path, "media_invalid_options");
        return RunAsync(Path.GetFullPath(path), token).GetAwaiter().GetResult();
    }
    public sealed record Request(int Protocol, string Nonce, string Path, long Size, long Stamp, MediaOptions Options);
    public sealed record Response(int Protocol, string Nonce, long Size, long Stamp, ContentExtraction Extraction);

    /// <summary>Call before application startup, mutex, settings, or windows. Null means ordinary startup.</summary>
    public static int? TryRun(string[] args)
    {
        if (args.Length == 0 || args[0] != "--media-ocr-worker") return null;
        if (args.Length != 3) return 2;
        try
        {
            var request = ReadBounded<Request>(args[1], RequestLimit);
            if (request.Protocol != 1 || request.Nonce.Length != 32 || !request.Options.IsValid || !request.Options.OcrEnabled
                || !(MediaFormats.IsImage(request.Path) || Path.GetExtension(request.Path).Equals(".pdf", StringComparison.OrdinalIgnoreCase))) return 3;
            var source = new FileInfo(request.Path);
            if (!source.Exists || source.Length != request.Size || source.LastWriteTimeUtc.Ticks != request.Stamp) return 4;
            var result = new MediaContentReader(request.Options).ReadDetailed(request.Path, default);
            source.Refresh();
            if (result is null || !source.Exists || source.Length != request.Size || source.LastWriteTimeUtc.Ticks != request.Stamp) return 4;
            byte[] response = JsonSerializer.SerializeToUtf8Bytes(new Response(1, request.Nonce, request.Size, request.Stamp, result));
            if (response.Length > ResponseLimit) return 5;
            using var output = new FileStream(args[2], FileMode.CreateNew, FileAccess.Write, FileShare.None);
            output.Write(response);
            return 0;
        }
        catch { return 6; }
    }

    static T ReadBounded<T>(string path, int maxBytes)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length < 2 || file.Length > maxBytes) throw new InvalidDataException("worker_protocol_size");
        byte[] bytes = new byte[checked((int)file.Length)]; file.ReadExactly(bytes);
        return JsonSerializer.Deserialize<T>(bytes, new JsonSerializerOptions { MaxDepth = 32 }) ?? throw new InvalidDataException("worker_protocol_invalid");
    }
    async Task<ContentExtraction> RunAsync(string path, CancellationToken token)
    {
        string directory = Path.Combine(Path.GetTempPath(), "Scout-ocr-worker-" + Guid.NewGuid().ToString("N"));
        Process? child = null;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(options.TimeoutSeconds));
        try
        {
            var source = new FileInfo(path);
            if (!source.Exists || source.Length > ContentReader.MaxFileBytes) return Empty(path, "file_limit");
            long size = source.Length, stamp = source.LastWriteTimeUtc.Ticks;
            Directory.CreateDirectory(directory);
            string requestFile = Path.Combine(directory, "request.json"), responseFile = Path.Combine(directory, "response.json");
            string nonce = Guid.NewGuid().ToString("N");
            byte[] request = JsonSerializer.SerializeToUtf8Bytes(new Request(1, nonce, path, size, stamp, options));
            if (request.Length > RequestLimit) return Empty(path, "ocr_worker_protocol_size");
            await File.WriteAllBytesAsync(requestFile, request, deadline.Token);
            // Owned Scout worker: Scout.exe in OCR mode under a deadline and killed
            // on timeout; it never outlives the request that started it.
            var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardOutput = true, RedirectStandardError = true };
            start.ArgumentList.Add("--media-ocr-worker"); start.ArgumentList.Add(requestFile); start.ArgumentList.Add(responseFile);
            child = Process.Start(start) ?? throw new IOException("worker_start_failed");
            // Drain without retaining document text or potentially unbounded diagnostic output.
            var stdout = child.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
            var stderr = child.StandardError.BaseStream.CopyToAsync(Stream.Null);
            while (!child.HasExited)
            {
                deadline.Token.ThrowIfCancellationRequested(); child.Refresh();
                if (!child.HasExited && child.WorkingSet64 > MemoryLimit) return Empty(path, "ocr_worker_memory_limit");
                if (Directory.EnumerateFiles(directory).Sum(p => new FileInfo(p).Length) > ResponseLimit + RequestLimit)
                    return Empty(path, "ocr_worker_disk_limit");
                await Task.Delay(100, deadline.Token);
            }
            await Task.WhenAll(stdout, stderr).WaitAsync(deadline.Token);
            // Even a valid response from a crashing native process must never be published.
            if (child.ExitCode != 0) return Empty(path, "ocr_worker_failed");
            var response = ReadBounded<Response>(responseFile, ResponseLimit);
            source.Refresh();
            if (!source.Exists || source.Length != size || source.LastWriteTimeUtc.Ticks != stamp) return Empty(path, "source_changed");
            if (response.Protocol != 1 || response.Nonce != nonce || response.Size != size || response.Stamp != stamp
                || !Valid(response.Extraction, Version(path))) return Empty(path, "ocr_worker_invalid_response");
            return response.Extraction;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return Empty(path, "media_timeout"); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { return Empty(path, "ocr_worker_unavailable_or_invalid"); }
        finally
        {
            if (child is not null)
            {
                try { if (!child.HasExited) { child.Kill(entireProcessTree: true); child.WaitForExit(5000); } } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { }
                child.Dispose();
            }
            try { if (Directory.Exists(directory)) Directory.Delete(directory, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
    static bool Valid(ContentExtraction value, int version)
    {
        if (value is null || value.BodyVersion != version || value.Text is null || value.Text.Length > ContentReader.MaxTextChars
            || value.Units is null || value.ExtractorProfile is null || !value.ExtractorProfile.StartsWith("windows-ocr-v1", StringComparison.Ordinal)
            || !Enum.IsDefined(value.Coverage)) return false;
        bool Span(int start, int length) => start >= 0 && length >= 0 && start <= value.Text.Length && length <= value.Text.Length - start;
        return value.Units.All(u => u is not null && Span(u.StartUtf16, u.LengthUtf16))
            && (value.Media is null || value.Media.All(m => m is not null && Span(m.StartUtf16, m.LengthUtf16)
                && m.Region is { } r && double.IsFinite(r.X) && double.IsFinite(r.Y) && double.IsFinite(r.Width) && double.IsFinite(r.Height)
                && r.X >= 0 && r.Y >= 0 && r.Width >= 0 && r.Height >= 0 && r.BitmapWidth > 0 && r.BitmapHeight > 0));
    }
}
