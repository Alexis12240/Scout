using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Scout.Core;

namespace Scout;

/// <summary>Isolated --dictation-worker child process. Verifies SHA-256 of whisper.dll,
/// its dependency DLLs, model, and optional Silero VAD before loading. Keeps the Whisper
/// model resident in memory across utterances, transcribes in-memory 16 kHz mono PCM,
/// zeroes audio immediately after inference, and never persists audio or transcripts.</summary>
public static class DictationWorker
{
    const long LargeArtifactThresholdBytes = 1024 * 1024;
    const int MaxCachedArtifacts = 32;
    static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(30);

    readonly record struct VerifiedStamp(long Length, long LastWriteUtcTicks);
    static readonly ConcurrentDictionary<string, VerifiedStamp> VerifiedLargeArtifacts = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Call before application startup, mutex, settings, or windows. Null means ordinary startup.</summary>
    public static int? TryRun(string[] args)
    {
        if (args.Length == 0 || args[0] != "--dictation-worker")
        {
            return null;
        }

        try
        {
            return Task.Run(RunServerAsync).GetAwaiter().GetResult();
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
        var artifactLocks = new List<FileStream>();
        NativeWhisperApi? whisper = null;
        ILiveRecognizer? live = null;

        try
        {
            (DictationMessageKind Kind, byte[] Body)? initFrame;
            using (var startupCts = new CancellationTokenSource(StartupTimeout))
            {
                initFrame = await DictationFraming.ReadFrameAsync(input, DictationFraming.MaxControlFrameBytes, startupCts.Token).ConfigureAwait(false);
            }

            if (initFrame is null || initFrame.Value.Kind == DictationMessageKind.Shutdown)
            {
                return 0;
            }

            if (initFrame.Value.Kind != DictationMessageKind.Init)
            {
                await TryWriteErrorAsync(output, "unexpected_init_frame", CancellationToken.None).ConfigureAwait(false);
                return 2;
            }

            DictationWorkerInit init;
            try
            {
                init = DictationFraming.DecodeInit(initFrame.Value.Body);
                await VerifyAndLockArtifactsAsync(init, artifactLocks, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception)
            {
                await TryWriteErrorAsync(output, "artifact_verification_failed", CancellationToken.None).ConfigureAwait(false);
                return 3;
            }

            try
            {
                if (init.Tiny is not null)
                {
                    live = new TinyRecognizer(init.Tiny);
                }
                else if (init.Live is not null)
                {
                    live = new LiveRecognizer(init.Live);
                }
                else
                {
                    whisper = new NativeWhisperApi(init.WhisperDllPath, init.ModelPath, init.UseGpu, init.GpuDevice, init.RequireGpu);
                    if (whisper.UsingGpu)
                    {
                        // The graphics card prepares its programs on the first use, about ten seconds: now, and not with the first words.
                        whisper.Transcribe(new float[16000], "es", 4, partial: true);
                    }
                }
            }
            catch (InvalidDataException)
            {
                await TryWriteErrorAsync(output, "whisper_abi_mismatch", CancellationToken.None).ConfigureAwait(false);
                return 4;
            }
            catch (Exception)
            {
                await TryWriteErrorAsync(output, "whisper_init_failed", CancellationToken.None).ConfigureAwait(false);
                return 4;
            }

            await DictationFraming.WriteFrameAsync(output, DictationMessageKind.Ready, whisper is { UsingGpu: true } ? "gpu"u8.ToArray() : "cpu"u8.ToArray(), DictationFraming.MaxResponseFrameBytes, CancellationToken.None).ConfigureAwait(false);

            TimeSpan idleTimeout = TimeSpan.FromSeconds(Math.Clamp(init.IdleTimeoutSeconds <= 0 ? 90 : init.IdleTimeoutSeconds, 15, 86400));
            int threads = Math.Clamp(init.Threads <= 0 ? 4 : init.Threads, 1, Math.Max(1, Environment.ProcessorCount));

            while (true)
            {
                (DictationMessageKind Kind, byte[] Body)? frame;
                try
                {
                    using var idleCts = new CancellationTokenSource(idleTimeout);
                    frame = await DictationFraming.ReadFrameAsync(input, DictationFraming.MaxTranscribeFrameBytes, idleCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Clean idle retirement.
                    return 0;
                }

                if (frame is null || frame.Value.Kind == DictationMessageKind.Shutdown)
                {
                    return 0;
                }

                if (frame.Value.Kind is not (DictationMessageKind.Transcribe or DictationMessageKind.TranscribePartial))
                {
                    await TryWriteErrorAsync(output, "unsupported_operation", CancellationToken.None).ConfigureAwait(false);
                    continue;
                }

                float[]? samples = null;
                try
                {
                    var (language, decodedSamples) = DictationFraming.DecodeTranscribe(frame.Value.Body);
                    samples = decodedSamples;
                    bool partial = frame.Value.Kind == DictationMessageKind.TranscribePartial;
                    string transcript = samples.Length == 0
                        ? string.Empty
                        : (live?.Transcribe(samples, partial) ?? whisper?.Transcribe(samples, language, threads, init.VadModelPath, init.InitialPrompt, partial: partial) ?? string.Empty).Trim();
                    byte[] payload = DictationFraming.EncodeTranscript(transcript);
                    await DictationFraming.WriteFrameAsync(output, DictationMessageKind.Transcript, payload, DictationFraming.MaxResponseFrameBytes, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    await TryWriteErrorAsync(output, "transcription_failed", CancellationToken.None).ConfigureAwait(false);
                }
                finally
                {
                    if (samples is not null && samples.Length > 0)
                    {
                        CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(samples.AsSpan()));
                    }

                    CryptographicOperations.ZeroMemory(frame.Value.Body);
                }
            }
        }
        finally
        {
            whisper?.Dispose();
            live?.Dispose();
            foreach (var stream in artifactLocks)
            {
                await stream.DisposeAsync().ConfigureAwait(false);
            }

            artifactLocks.Clear();
        }
    }

    static async Task VerifyAndLockArtifactsAsync(DictationWorkerInit init, List<FileStream> locks, CancellationToken token)
    {
        if ((init.Tiny?.Files ?? init.Live?.Files) is { } files)
        {
            foreach (var file in files)
            {
                if (!Path.IsPathFullyQualified(file.Path))
                {
                    throw new InvalidDataException("Absolute paths required.");
                }

                await VerifyAndLockAsync(Path.GetFullPath(file.Path), file.Sha256, locks, token).ConfigureAwait(false);
            }

            return;
        }

        if (!Path.IsPathFullyQualified(init.WhisperDllPath) || !Path.IsPathFullyQualified(init.ModelPath))
        {
            throw new InvalidDataException("Absolute paths required.");
        }

        RuntimeAssetPaths.ValidateDependencies(init.Dependencies);

        string whisperDir = Path.GetDirectoryName(Path.GetFullPath(init.WhisperDllPath))
            ?? throw new InvalidDataException("Invalid whisper directory.");

        var toVerify = new List<(string Path, string Sha256)>
        {
            (Path.GetFullPath(init.WhisperDllPath), init.WhisperDllSha256),
            (Path.GetFullPath(init.ModelPath), init.ModelSha256)
        };

        if (!string.IsNullOrWhiteSpace(init.VadModelPath))
        {
            if (!Path.IsPathFullyQualified(init.VadModelPath) || string.IsNullOrWhiteSpace(init.VadModelSha256))
            {
                throw new InvalidDataException("Invalid VAD artifact.");
            }

            toVerify.Add((Path.GetFullPath(init.VadModelPath), init.VadModelSha256));
        }

        foreach (var (name, sha256) in init.Dependencies)
        {
            string depPath = Path.GetFullPath(Path.Combine(whisperDir, name));
            if (string.Equals(depPath, Path.GetFullPath(init.WhisperDllPath), StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            toVerify.Add((depPath, sha256));
        }

        foreach (var (path, expectedHex) in toVerify)
        {
            await VerifyAndLockAsync(path, expectedHex, locks, token).ConfigureAwait(false);
        }
    }

    static async Task VerifyAndLockAsync(string path, string expectedHex, List<FileStream> locks, CancellationToken token)
    {
        if (expectedHex is not { Length: 64 })
        {
            throw new InvalidDataException("Invalid artifact hash.");
        }

        byte[] expectedBytes = Convert.FromHexString(expectedHex);
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        locks.Add(stream);

        string cacheKey = path + "|" + expectedHex.ToUpperInvariant();
        long length = stream.Length;
        long lastWriteTicks = File.GetLastWriteTimeUtc(stream.SafeFileHandle).Ticks;

        if (length > LargeArtifactThresholdBytes
            && VerifiedLargeArtifacts.TryGetValue(cacheKey, out var cached)
            && cached.Length == length
            && cached.LastWriteUtcTicks == lastWriteTicks)
        {
            return;
        }

        byte[] actual = await SHA256.HashDataAsync(stream, token).ConfigureAwait(false);
        if (!CryptographicOperations.FixedTimeEquals(actual, expectedBytes))
        {
            throw new InvalidDataException("Artifact SHA-256 mismatch.");
        }

        if (length > LargeArtifactThresholdBytes)
        {
            if (VerifiedLargeArtifacts.Count >= MaxCachedArtifacts)
            {
                VerifiedLargeArtifacts.Clear();
            }

            VerifiedLargeArtifacts[cacheKey] = new VerifiedStamp(length, lastWriteTicks);
        }
    }

    static async Task TryWriteErrorAsync(Stream output, string errorCode, CancellationToken token)
    {
        try
        {
            byte[] payload = DictationFraming.EncodeError(errorCode);
            await DictationFraming.WriteFrameAsync(output, DictationMessageKind.Error, payload, DictationFraming.MaxResponseFrameBytes, token).ConfigureAwait(false);
        }
        catch
        {
            // Parent pipe already closed.
        }
    }
}
