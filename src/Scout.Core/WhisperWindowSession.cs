using System.Diagnostics;
using System.Security.Cryptography;

namespace Scout.Core;

/// <summary>Verified speech artifacts stay read-locked for the document session;
/// no repeated full-model hash for every audio window.</summary>
public sealed class WhisperWindowSession : IAsyncDisposable
{
    readonly MediaOptions options;
    readonly List<FileStream> locks = [];
    WhisperWindowSession(MediaOptions options) => this.options = options;
    public string Profile => "whisper-window-v1|" + options.Whisper.Sha256 + "|" + options.WhisperModel.Sha256 + "|" + options.AsrLanguage;
    public static async Task<WhisperWindowSession?> CreateAsync(MediaOptions options, CancellationToken token)
    {
        if (!options.AsrEnabled || !options.AllowExternalProcesses || !options.Whisper.IsConfigured || !options.WhisperModel.IsConfigured) return null;
        var session = new WhisperWindowSession(options);
        try
        {
            if (options.WhisperDependencies.Keys.Any(name => string.IsNullOrWhiteSpace(name) || name != Path.GetFileName(name) || name.Contains('/') || name.Contains('\\')))
                throw new InvalidDataException("Nombre de dependencia ASR inválido.");
            var artifacts = new[] { options.Whisper, options.WhisperModel }.Concat(options.WhisperDependencies.Select(d => new MediaArtifact { Path = Path.Combine(Path.GetDirectoryName(options.Whisper.Path)!, d.Key), Sha256 = d.Value, Build = options.Whisper.Build, License = options.Whisper.License }));
            foreach (var artifact in artifacts)
            {
                if (!artifact.IsConfigured) throw new InvalidDataException("Artefacto ASR inválido.");
                var stream = new FileStream(artifact.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan); session.locks.Add(stream);
                var hash = await SHA256.HashDataAsync(stream, token).ConfigureAwait(false);
                if (!CryptographicOperations.FixedTimeEquals(hash, Convert.FromHexString(artifact.Sha256))) throw new InvalidDataException("Huella ASR incompatible.");
            }
            return session;
        }
        catch { await session.DisposeAsync(); throw; }
    }
    public async Task<MediaText> TranscribeAsync(byte[] wave, double start, double duration, CancellationToken token)
    {
        if (wave.Length is < 44 or > 20_000_000 || !double.IsFinite(start) || start < 0 || duration <= 0 || duration > 600) throw new ArgumentException("Ventana ASR inválida.");
        await ResourceGovernor.Process.WaitAsync(token).ConfigureAwait(false);
        string directory = Path.Combine(Path.GetTempPath(), "Scout-asr-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromSeconds(options.TimeoutSeconds));
        try
        {
            string input = Path.Combine(directory, "audio.wav"), prefix = Path.Combine(directory, "transcript");
            await File.WriteAllBytesAsync(input, wave, deadline.Token).ConfigureAwait(false);
            var info = new ProcessStartInfo(options.Whisper.Path) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(options.Whisper.Path)!, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (string arg in new[] { "-m", options.WhisperModel.Path, "-f", input, "-l", options.AsrLanguage, "-t", ResourceGovernor.Process.Policy.BatchSize == 1 ? "2" : "4", "-ng", "-oj", "-of", prefix, "-nth", "0.6" }) info.ArgumentList.Add(arg);
            using var process = Process.Start(info) ?? throw new IOException("No se pudo iniciar whisper.cpp.");
            using var job = new ProcessResourceJob(2L * 1024 * 1024 * 1024, ResourceGovernor.Process.Policy.BatchSize == 1 ? 20 : 50); job.Assign(process);
            Task stdout = Drain(process.StandardOutput), stderr = Drain(process.StandardError);
            try
            {
                await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false); await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
                if (process.ExitCode != 0) throw new IOException("Falló la transcripción local.");
                string json = prefix + ".json"; if (!File.Exists(json) || new FileInfo(json).Length > 8_000_000) throw new InvalidDataException("Salida ASR inválida.");
                var text = MediaTranscript.ParseWhisperJson(await File.ReadAllTextAsync(json, deadline.Token).ConfigureAwait(false), duration);
                return text with { Evidence = text.Evidence.Select(e => e with { StartSeconds = e.StartSeconds + start, EndSeconds = e.EndSeconds + start }).ToArray() };
            }
            finally { if (!process.HasExited) { try { process.Kill(true); } catch (InvalidOperationException) { } } await Task.WhenAll(stdout, stderr).ConfigureAwait(false); }
        }
        finally { try { Directory.Delete(directory, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }
    static async Task Drain(StreamReader reader) { char[] buffer = new char[2048]; while (await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false) > 0) { } }
    public async ValueTask DisposeAsync() { foreach (var stream in locks) await stream.DisposeAsync().ConfigureAwait(false); locks.Clear(); }
}
