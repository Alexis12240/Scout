using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;

namespace Scout.Core;

/// <summary>Verified speech artifacts stay read-locked for the document session;
/// no repeated full-model hash for every audio window.</summary>
public sealed class WhisperWindowSession : IAsyncDisposable
{
    const long LargeArtifactThresholdBytes = 1024 * 1024;
    const int MaxCachedArtifacts = 64;
    readonly record struct VerifiedStamp(long Length, long LastWriteUtcTicks);
    static readonly ConcurrentDictionary<string, VerifiedStamp> VerifiedLargeArtifacts = new(StringComparer.OrdinalIgnoreCase);

    // Each whisper process loads its own copy of the model (1.5 GB): one at a time in all of
    // Scout. Waiting for the turn happens before the time limit of the reading starts.
    static readonly SemaphoreSlim Turn = new(1);
    internal static async Task<IDisposable> EnterTurnAsync(CancellationToken token)
    { await Turn.WaitAsync(token).ConfigureAwait(false); return new TurnLease(); }
    sealed class TurnLease : IDisposable
    { int done; public void Dispose() { if (Interlocked.Exchange(ref done, 1) == 0) Turn.Release(); } }

    readonly MediaOptions options;
    readonly List<FileStream> locks = [];
    volatile bool gpuFailed;
    WhisperWindowSession(MediaOptions options) => this.options = options;
    public string Profile => ProfileFor(options);
    /// <summary>Transcript identity. v2 suppresses non-speech tokens and, with a VAD model,
    /// transcribes only detected speech; its windows replace v1 readings.</summary>
    public static string ProfileFor(MediaOptions options) => "whisper-window-v2|" + options.Whisper.Sha256 + "|" + options.WhisperModel.Sha256 + "|" + options.AsrLanguage
        + "|sns|vad:" + (options.WhisperVad.IsConfigured ? options.WhisperVad.Sha256 : "none");
    /// <summary>Decoder arguments after the input paths: CPU unless a GPU is named.</summary>
    public static IEnumerable<string> DecoderArguments(MediaOptions options, bool gpu = true)
    {
        if (gpu && options.AsrDevice.StartsWith("Vulkan", StringComparison.Ordinal) && int.TryParse(options.AsrDevice.AsSpan(6), out int device) && device >= 0)
        { yield return "-dev"; yield return device.ToString(System.Globalization.CultureInfo.InvariantCulture); }
        else yield return "-ng";
        yield return "-sns";
        if (options.WhisperVad.IsConfigured) { yield return "--vad"; yield return "-vm"; yield return options.WhisperVad.Path; }
    }
    public static async Task<WhisperWindowSession?> CreateAsync(MediaOptions options, CancellationToken token)
    {
        if (!options.AsrEnabled || !options.AllowExternalProcesses || !options.Whisper.IsConfigured || !options.WhisperModel.IsConfigured) return null;
        var session = new WhisperWindowSession(options);
        try
        {
            if (options.WhisperDependencies.Keys.Any(name => string.IsNullOrWhiteSpace(name) || name != Path.GetFileName(name) || name.Contains('/') || name.Contains('\\')))
                throw new InvalidDataException("Nombre de dependencia ASR inválido.");
            var artifacts = new[] { options.Whisper, options.WhisperModel }.Concat(options.WhisperVad.IsConfigured ? [options.WhisperVad] : Array.Empty<MediaArtifact>()).Concat(options.WhisperDependencies.Select(d => new MediaArtifact { Path = Path.Combine(Path.GetDirectoryName(options.Whisper.Path)!, d.Key), Sha256 = d.Value, Build = options.Whisper.Build, License = options.Whisper.License }));
            foreach (var artifact in artifacts)
            {
                if (!artifact.IsConfigured) throw new InvalidDataException("Artefacto ASR inválido.");
                var stream = new FileStream(artifact.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan); session.locks.Add(stream);
                string cacheKey = Path.GetFullPath(artifact.Path) + "|" + artifact.Sha256.ToUpperInvariant();
                long length = stream.Length;
                long lastWriteTicks = File.GetLastWriteTimeUtc(stream.SafeFileHandle).Ticks;
                // Large GGUF models are verified once per process when locked with FileShare.Read
                // and unchanged on disk, avoiding full GB re-hashing on every 60s window.
                if (length > LargeArtifactThresholdBytes
                    && VerifiedLargeArtifacts.TryGetValue(cacheKey, out var cached)
                    && cached.Length == length
                    && cached.LastWriteUtcTicks == lastWriteTicks)
                {
                    continue;
                }
                var hash = await SHA256.HashDataAsync(stream, token).ConfigureAwait(false);
                if (!CryptographicOperations.FixedTimeEquals(hash, Convert.FromHexString(artifact.Sha256))) throw new InvalidDataException("Huella ASR incompatible.");
                if (length > LargeArtifactThresholdBytes)
                {
                    if (VerifiedLargeArtifacts.Count >= MaxCachedArtifacts)
                    {
                        VerifiedLargeArtifacts.Clear();
                    }
                    VerifiedLargeArtifacts[cacheKey] = new(length, lastWriteTicks);
                }
            }
            return session;
        }
        catch { await session.DisposeAsync(); throw; }
    }
    public async Task<MediaText> TranscribeAsync(byte[] wave, double start, double duration, CancellationToken token)
    {
        using var turn = await EnterTurnAsync(token).ConfigureAwait(false);
        return await TranscribeInTurnAsync(wave, start, duration, token).ConfigureAwait(false);
    }
    /// <summary>For a caller that already holds the turn.</summary>
    internal async Task<MediaText> TranscribeInTurnAsync(byte[] wave, double start, double duration, CancellationToken token)
    {
        if (wave.Length is < 44 or > 20_000_000 || !double.IsFinite(start) || start < 0 || duration <= 0 || duration > 600) throw new ArgumentException("Ventana ASR inválida.");
        await ResourceGovernor.Process.WaitAsync(token).ConfigureAwait(false);
        string directory = Path.Combine(Path.GetTempPath(), "Scout-asr-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromSeconds(options.TimeoutSeconds));
        try
        {
            string input = Path.Combine(directory, "audio.wav"), prefix = Path.Combine(directory, "transcript");
            await File.WriteAllBytesAsync(input, wave, deadline.Token).ConfigureAwait(false);
            // A GPU decoder that fails (driver reset, missing device) is not retried on
            // the GPU for this session: the window is read again on CPU.
            for (bool gpu = !gpuFailed && DecoderArguments(options).First() == "-dev"; ; gpu = false)
            {
                try
                {
                    var info = new ProcessStartInfo(options.Whisper.Path) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(options.Whisper.Path)!, RedirectStandardOutput = true, RedirectStandardError = true };
                    foreach (string arg in new[] { "-m", options.WhisperModel.Path, "-f", input, "-l", options.AsrLanguage, "-t", ResourceGovernor.Process.Policy.BatchSize == 1 ? "2" : "4", "-oj", "-of", prefix, "-nth", "0.6" }.Concat(DecoderArguments(options, gpu))) info.ArgumentList.Add(arg);
                    Process? process = null;
                    ProcessResourceJob? job = null;
                    Task? stdout = null;
                    Task? stderr = null;
                    try
                    {
                        process = Process.Start(info) ?? throw new IOException("No se pudo iniciar whisper.cpp.");
                        stdout = Drain(process.StandardOutput);
                        stderr = Drain(process.StandardError);
                        job = new ProcessResourceJob(2L * 1024 * 1024 * 1024, ResourceGovernor.Process.Policy.BatchSize == 1 ? 20 : 50);
                        job.Assign(process);
                        await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false); await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
                        if (process.ExitCode != 0) throw new IOException("Falló la transcripción local.");
                        string json = prefix + ".json"; if (!File.Exists(json) || new FileInfo(json).Length > 8_000_000) throw new InvalidDataException("Salida ASR inválida.");
                        var text = MediaTranscript.ParseWhisperJson(await File.ReadAllTextAsync(json, deadline.Token).ConfigureAwait(false), duration);
                        return text with { Evidence = text.Evidence.Select(e => e with { StartSeconds = e.StartSeconds + start, EndSeconds = e.EndSeconds + start }).ToArray() };
                    }
                    finally
                    {
                        if (process is not null)
                        {
                            if (!process.HasExited)
                            {
                                try { process.Kill(true); }
                                catch (InvalidOperationException) { }
                            }
                            // Wait for OS handle teardown before deleting the temp directory in %TEMP%.
                            try { await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false); }
                            catch (InvalidOperationException) { }
                            if (stdout is not null && stderr is not null)
                            {
                                await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
                            }
                            process.Dispose();
                        }
                        job?.Dispose();
                    }
                }
                catch (IOException) when (gpu && !deadline.IsCancellationRequested) { gpuFailed = true; }
            }
        }
        finally { try { Directory.Delete(directory, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }
    static async Task Drain(StreamReader reader) { char[] buffer = new char[2048]; while (await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false) > 0) { } }
    public async ValueTask DisposeAsync() { foreach (var stream in locks) await stream.DisposeAsync().ConfigureAwait(false); locks.Clear(); }
}
