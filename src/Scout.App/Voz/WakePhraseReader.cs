using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Scout.Core;

namespace Scout;

/// <summary>Writes the two seconds in which «Hey Scout» was suspected, in a process of its own that leaves when it is not used.
/// Who asks may stop waiting, but the engine is not closed for that: loading it again would make the next call late too.</summary>
internal sealed class WakePhraseReader(Func<DictationWorkerInit?> assets, string scout) : IDisposable
{
    static readonly TimeSpan LoadLimit = TimeSpan.FromSeconds(30), ReadLimit = TimeSpan.FromSeconds(15);
    readonly SemaphoreSlim gate = new(1, 1);
    Process? worker;
    ProcessResourceJob? job;
    volatile bool disposed;

    internal int? ProcessId
    {
        get
        {
            try { return worker is { HasExited: false } running ? running.Id : null; }
            catch (InvalidOperationException) { return null; }
        }
    }

    /// <summary>With the first suspicion, before the phrase has ended: so it is there when it has to be read.</summary>
    internal void Prepare() => Task.Run(async () =>
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try { await EnsureLockedAsync().ConfigureAwait(false); }
        finally { gate.Release(); }
    }).Observe("wakeword-prepare");

    /// <summary>What it heard, or null when it could not be read. The samples are copied before it returns.</summary>
    /// <exception cref="OperationCanceledException">It was not there in time.</exception>
    internal Task<string?> ReadAsync(float[] pcm16k, string language, CancellationToken token)
    {
        if (disposed || pcm16k.Length == 0 || !PcmAudioResampler.HasSpeechActivity(pcm16k))
        {
            return Task.FromResult<string?>(null);
        }

        byte[] request = DictationFraming.EncodeTranscribe(language, pcm16k);
        var reading = Task.Run(() => ReadAsync(request, token), CancellationToken.None);
        reading.Observe("wakeword-read");
        return reading.WaitAsync(token);
    }

    async Task<string?> ReadAsync(byte[] request, CancellationToken token)
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (token.IsCancellationRequested || await EnsureLockedAsync().ConfigureAwait(false) is not { } running || token.IsCancellationRequested)
            {
                return null;
            }

            WorkerPriority.Attend(running);
            try
            {
                using var limit = new CancellationTokenSource(ReadLimit);
                await DictationFraming.WriteFrameAsync(running.StandardInput.BaseStream, DictationMessageKind.Transcribe, request,
                    DictationFraming.MaxTranscribeFrameBytes, limit.Token).ConfigureAwait(false);
                var answer = await DictationFraming.ReadFrameAsync(running.StandardOutput.BaseStream,
                    DictationFraming.MaxResponseFrameBytes, limit.Token).ConfigureAwait(false);
                if (answer is null)
                {
                    StopLocked();
                    return null;
                }

                return answer.Value.Kind == DictationMessageKind.Transcript ? DictationFraming.DecodeTranscript(answer.Value.Body) : null;
            }
            catch (Exception error) when (error is OperationCanceledException or IOException or ObjectDisposedException or InvalidOperationException or InvalidDataException)
            {
                StopLocked();
                return null;
            }
            finally
            {
                WorkerPriority.Yield(running);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(request);
            gate.Release();
        }
    }

    async Task<Process?> EnsureLockedAsync()
    {
        if (disposed)
        {
            return null;
        }

        if (worker is { HasExited: false })
        {
            return worker;
        }

        StopLocked();
        if (assets() is not { } init)
        {
            return null;
        }

        var start = new ProcessStartInfo(scout)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(scout) ?? AppContext.BaseDirectory
        };
        start.ArgumentList.Add("--dictation-worker");
        if (Process.Start(start) is not { } started)
        {
            return null;
        }

        worker = started;
        try
        {
            job = new ProcessResourceJob(2L * 1024 * 1024 * 1024, 60);
            job.Assign(started);
            DrainAsync(started.StandardError).Observe("wakeword-worker");
            using var limit = new CancellationTokenSource(LoadLimit);
            await DictationFraming.WriteFrameAsync(started.StandardInput.BaseStream, DictationMessageKind.Init, DictationFraming.EncodeInit(init),
                DictationFraming.MaxControlFrameBytes, limit.Token).ConfigureAwait(false);
            var ready = await DictationFraming.ReadFrameAsync(started.StandardOutput.BaseStream, DictationFraming.MaxResponseFrameBytes, limit.Token).ConfigureAwait(false);
            if (ready?.Kind == DictationMessageKind.Ready && !disposed)
            {
                WorkerPriority.Yield(started); // It listens for a phrase that is hardly ever said: the windows go first.
                return started;
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // Without it, no call is taken for one.
        }

        StopLocked();
        return null;
    }

    static async Task DrainAsync(StreamReader reader)
    {
        char[] ignored = new char[512];
        try { while (await reader.ReadAsync(ignored.AsMemory()).ConfigureAwait(false) > 0) { } }
        catch (Exception error) when (error is IOException or ObjectDisposedException or InvalidOperationException) { }
    }

    void StopLocked()
    {
        if (Interlocked.Exchange(ref worker, null) is { } ended)
        {
            try { if (!ended.HasExited) ended.Kill(entireProcessTree: true); }
            catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
            ended.Dispose();
        }

        Interlocked.Exchange(ref job, null)?.Dispose();
    }

    public void Dispose()
    {
        disposed = true;
        // Whoever reads holds the gate, and ends when its process does.
        bool entered = gate.Wait(250);
        StopLocked();
        if (entered)
        {
            gate.Release();
        }
    }
}
