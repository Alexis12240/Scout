using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Scout.Core;

/// <summary>Opt-in adapters for locally selected FFmpeg and whisper.cpp; never discovers/downloads engines.</summary>
public static class MediaLocalAsr
{
    public static async Task<ContentExtraction> ExtractAsync(string path, MediaOptions options, CancellationToken token)
    {
        string profile = "whisper-local-v1:" + options.WhisperModel?.Sha256;
        ContentExtraction Empty(string reason) => new("", profile, options.Version(path), ExtractionCoverage.Skipped, reason, []);
        if (!options.AsrEnabled || !options.AllowExternalProcesses) return Empty("asr_disabled");
        if (!options.IsValid) return Empty("media_invalid_options");
        if (!MediaFormats.IsAudioVideo(path)) return Empty("format_unsupported");
        var source = new FileInfo(path);
        if (!source.Exists || source.Length > ContentReader.MaxFileBytes) return Empty("file_limit");
        long expectedSize = source.Length; var expectedStamp = source.LastWriteTimeUtc;
        string directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Scout-media-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(options.TimeoutSeconds));
        try
        {
            var ffmpeg=options.Ffmpeg;var whisper=options.Whisper;var model=options.WhisperModel;
            if (ffmpeg is null || whisper is null || model is null || !await ffmpeg.VerifyAsync(deadline.Token) || !await whisper.VerifyAsync(deadline.Token) || !await model.VerifyAsync(deadline.Token))
                return Empty("media_artifact_missing_or_mismatch");
            string wave = System.IO.Path.Combine(directory, "audio.wav"), prefix = System.IO.Path.Combine(directory, "transcript");
            // A protocol allowlist prevents network URLs or playlists from opening remote resources.
            // Only the first bounded window of the first audio track is processed.
            await RunAsync(ffmpeg.Path,
                ["-nostdin", "-hide_banner", "-loglevel", "error", "-protocol_whitelist", "file", "-format_whitelist", "wav,mp3,mov,matroska,webm,flac,ogg,aac,asf", "-threads", "2", "-i", System.IO.Path.GetFullPath(path),
                 "-map", "0:a:0", "-vn", "-t", options.MaxSeconds.ToString(CultureInfo.InvariantCulture), "-ac", "1", "-ar", "16000", "-c:a", "pcm_s16le", "-fs", "20000000", "-y", wave], directory, deadline.Token);
            if (!File.Exists(wave) || new FileInfo(wave).Length > 20_000_000) return Empty("audio_output_limit");
            await RunAsync(whisper.Path,
                ["-m", model.Path, "-f", wave, "-l", options.AsrLanguage, "-t", "2", "-ng", "-oj", "-of", prefix, "-nth", "0.6"], directory, deadline.Token);
            string jsonPath = prefix + ".json";
            if (!File.Exists(jsonPath) || new FileInfo(jsonPath).Length > 8_000_000) return Empty("asr_output_missing_or_limit");
            var text = MediaTranscript.ParseWhisperJson(await File.ReadAllTextAsync(jsonPath, deadline.Token), options.MaxSeconds);
            source.Refresh();
            if (!source.Exists || source.Length != expectedSize || source.LastWriteTimeUtc != expectedStamp) return Empty("source_changed");
            return new(text.Text, profile, options.Version(path), string.IsNullOrWhiteSpace(text.Text) ? ExtractionCoverage.Empty : ExtractionCoverage.Partial,
                string.IsNullOrWhiteSpace(text.Text) ? "no_speech_or_no_text" : "first_audio_track_bounded_window_unvalidated_asr",
                text.Evidence.Select(e => new ExtractionUnit("audio_segment", e.StartUtf16, e.LengthUtf16)).ToArray(), Media: text.Evidence);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return Empty("media_timeout"); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { return Empty("media_engine_failed"); }
        finally
        {
            // This unique owned directory contains only derived files; never delete the source.
            try { Directory.Delete(directory, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    static async Task RunAsync(string executable, IReadOnlyList<string> arguments, string directory, CancellationToken token)
    {
        var info = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = directory };
        foreach (var arg in arguments) info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new IOException("media_process_start_failed");
        // Drain without retaining or logging source text and diagnostics, preventing pipe deadlocks.
        Task stdout = DrainAsync(process.StandardOutput), stderr = DrainAsync(process.StandardError);
        try
        {
            while (!process.HasExited)
            {
                token.ThrowIfCancellationRequested(); process.Refresh();
                if (process.WorkingSet64 > 2L * 1024 * 1024 * 1024 || Directory.EnumerateFiles(directory).Sum(f => new FileInfo(f).Length) > 32_000_000)
                    throw new IOException("media_resource_limit");
                await Task.Delay(100, token);
            }
            await Task.WhenAll(stdout, stderr);
            if (process.ExitCode != 0) throw new IOException("media_process_exit");
        }
        finally
        {
            if (!process.HasExited) { try { process.Kill(true); } catch (InvalidOperationException) { } }
            try { await process.WaitForExitAsync(CancellationToken.None); } catch (InvalidOperationException) { }
            await Task.WhenAll(stdout, stderr);
        }
    }

    static async Task DrainAsync(StreamReader reader)
    {
        char[] buffer = new char[2048];
        while (await reader.ReadAsync(buffer.AsMemory()) > 0) { }
    }
}
