using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Scout.Core;

namespace Scout;

internal static class MediaWorkerFraming
{
    internal const int MaxRequestBytes = 128 * 1024;
    internal const int MaxResponseBytes = 32 * 1024 * 1024;
    internal const int MaxErrorDiagnosticBytes = 2048;

    internal static async Task WriteFrameAsync(Stream stream, ReadOnlyMemory<byte> payload, int maxBytes, CancellationToken token)
    {
        if (payload.Length < 1 || payload.Length > maxBytes)
        {
            throw new InvalidDataException("Tamaño de mensaje IPC fuera de límite.");
        }

        byte[] header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, payload.Length);
        await stream.WriteAsync(header, token).ConfigureAwait(false);
        await stream.WriteAsync(payload, token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
    }

    internal static async Task<byte[]?> ReadFrameAsync(Stream stream, int maxBytes, CancellationToken token)
    {
        byte[] header = new byte[4];
        int first = await stream.ReadAsync(header.AsMemory(0, 1), token).ConfigureAwait(false);
        if (first == 0)
        {
            return null;
        }

        await stream.ReadExactlyAsync(header.AsMemory(1, 3), token).ConfigureAwait(false);
        int length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length < 1 || length > maxBytes)
        {
            throw new InvalidDataException("Longitud de mensaje IPC inválida.");
        }

        byte[] payload = new byte[length];
        await stream.ReadExactlyAsync(payload, token).ConfigureAwait(false);
        return payload;
    }

    internal static byte[] EncodeReplyEnvelope(byte status, ReadOnlySpan<byte> primary, ReadOnlySpan<byte> secondary = default)
    {
        int total = checked(1 + 4 + primary.Length + 4 + secondary.Length);
        if (total > MaxResponseBytes)
        {
            throw new InvalidDataException("Respuesta IPC excede el límite permitido.");
        }

        byte[] frame = new byte[total];
        frame[0] = status;
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(1, 4), primary.Length);
        primary.CopyTo(frame.AsSpan(5));
        int secondaryOffset = 5 + primary.Length;
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(secondaryOffset, 4), secondary.Length);
        secondary.CopyTo(frame.AsSpan(secondaryOffset + 4));
        return frame;
    }

    internal static byte[] EncodeErrorEnvelope(byte status, string? diagnostic)
    {
        string text = diagnostic ?? string.Empty;
        byte[] utf8 = Encoding.UTF8.GetBytes(text);
        if (utf8.Length > MaxErrorDiagnosticBytes)
        {
            utf8 = utf8[..MaxErrorDiagnosticBytes];
        }

        return EncodeReplyEnvelope(status, utf8);
    }

    internal static (byte Status, byte[] Primary, byte[] Secondary) DecodeReplyEnvelope(byte[] frame)
    {
        if (frame.Length < 9)
        {
            throw new InvalidDataException("Sobre IPC incompleto.");
        }

        byte status = frame[0];
        int primaryLength = BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(1, 4));
        if (primaryLength < 0 || primaryLength > frame.Length - 9)
        {
            throw new InvalidDataException("Longitud primaria IPC inválida.");
        }

        int secondaryOffset = 5 + primaryLength;
        int secondaryLength = BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(secondaryOffset, 4));
        if (secondaryLength < 0 || secondaryLength != frame.Length - (secondaryOffset + 4))
        {
            throw new InvalidDataException("Longitud secundaria IPC inválida.");
        }

        byte[] primary = primaryLength == 0 ? [] : frame.AsSpan(5, primaryLength).ToArray();
        byte[] secondary = secondaryLength == 0 ? [] : frame.AsSpan(secondaryOffset + 4, secondaryLength).ToArray();
        return (status, primary, secondary);
    }
}

/// <summary>Maintains one bounded persistent child worker over stdin/stdout pipes,
/// respawning once on unexpected crash and physically draining on cancel/timeout/dispose.</summary>
internal sealed class PersistentMediaWorkerClient : IDisposable, IAsyncDisposable
{
    readonly string executable;
    readonly string[] arguments;
    readonly string workingDirectory;
    readonly long memoryLimitBytes;
    readonly int cpuPercent;
    readonly TimeSpan requestTimeout;
    readonly TimeSpan? idleTimeout;
    readonly SemaphoreSlim gate = new(1, 1);
    readonly CancellationTokenSource lifetime = new();
    readonly TimeSpan crashCooldown;

    Process? process;
    ProcessResourceJob? job;
    Task? stderrDrain;
    System.Threading.Timer? idleTimer;
    long activeGeneration;
    long lastCompletedTick;
    int consecutiveCrashFailures;
    long crashCooldownUntilTick;
    bool disposed;

    internal PersistentMediaWorkerClient(
        string executable,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        long memoryLimitBytes,
        int cpuPercent,
        TimeSpan requestTimeout,
        TimeSpan? idleTimeout = null,
        TimeSpan? crashCooldown = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executable);
        ArgumentNullException.ThrowIfNull(arguments);
        if (arguments.Count == 0)
        {
            throw new ArgumentException("Se requieren argumentos para iniciar el worker.", nameof(arguments));
        }

        if (requestTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(requestTimeout));
        }

        this.executable = executable;
        this.arguments = [.. arguments];
        this.workingDirectory = workingDirectory;
        this.memoryLimitBytes = memoryLimitBytes;
        this.cpuPercent = cpuPercent;
        this.requestTimeout = requestTimeout;
        this.idleTimeout = idleTimeout;
        this.crashCooldown = crashCooldown ?? TimeSpan.FromSeconds(15);
    }

    internal int SpawnCount { get; private set; }
    internal int RespawnCount { get; private set; }
    internal int ConsecutiveCrashFailures => Volatile.Read(ref consecutiveCrashFailures);
    internal bool CrashCooldownActive
    {
        get
        {
            long until = Volatile.Read(ref crashCooldownUntilTick);
            return until != 0 && Environment.TickCount64 < until;
        }
    }
    internal int? ProcessId => process is { HasExited: false } active ? active.Id : null;
    internal bool IsRunning => process is { HasExited: false };

    internal async Task<byte[]> RequestAsync(byte[] requestFrame, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(requestFrame);
        token.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(disposed || lifetime.IsCancellationRequested, this);

        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            token.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(disposed || lifetime.IsCancellationRequested, this);

            if (CrashCooldownActive)
            {
                throw new IOException("El worker multimedia está en pausa de recuperación tras fallos repetidos.");
            }

            DisarmIdleTimer();
            long generation = ++activeGeneration;

            for (int attempt = 0; attempt < 2; attempt++)
            {
                token.ThrowIfCancellationRequested();
                EnsureStarted();

                Process active = process!;
                using var timeout = new CancellationTokenSource(requestTimeout);
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token, timeout.Token);

                try
                {
                    using var killOnCancel = linked.Token.Register(() => TryKill(active));

                    await MediaWorkerFraming.WriteFrameAsync(
                        active.StandardInput.BaseStream,
                        requestFrame,
                        MediaWorkerFraming.MaxRequestBytes,
                        linked.Token).ConfigureAwait(false);

                    byte[]? reply = await MediaWorkerFraming.ReadFrameAsync(
                        active.StandardOutput.BaseStream,
                        MediaWorkerFraming.MaxResponseBytes,
                        linked.Token).ConfigureAwait(false);

                    if (reply is null)
                    {
                        throw new EndOfStreamException("El worker multimedia cerró stdout inesperadamente.");
                    }

                    Volatile.Write(ref consecutiveCrashFailures, 0);
                    Volatile.Write(ref crashCooldownUntilTick, 0);
                    ArmIdleTimer(generation);
                    return reply;
                }
                catch (Exception ex) when (token.IsCancellationRequested && ex is OperationCanceledException or EndOfStreamException or IOException or InvalidDataException or ObjectDisposedException)
                {
                    await StopAndDrainAsync().ConfigureAwait(false);
                    throw new OperationCanceledException(token);
                }
                catch (Exception ex) when (lifetime.IsCancellationRequested && ex is OperationCanceledException or EndOfStreamException or IOException or InvalidDataException or ObjectDisposedException)
                {
                    await StopAndDrainAsync().ConfigureAwait(false);
                    throw new OperationCanceledException(lifetime.Token);
                }
                catch (Exception ex) when (ex is OperationCanceledException || (timeout.IsCancellationRequested && ex is EndOfStreamException or IOException or InvalidDataException or ObjectDisposedException))
                {
                    await StopAndDrainAsync().ConfigureAwait(false);
                    throw new TimeoutException($"El worker multimedia superó {requestTimeout.TotalSeconds:0} segundos.");
                }
                catch (Exception ex) when (ex is EndOfStreamException or IOException or InvalidDataException)
                {
                    int? exitedCode = TryReadExitCode(active);
                    await StopAndDrainAsync().ConfigureAwait(false);

                    bool nativeFatalCrash = IsNativeFatalExitCode(exitedCode);
                    if (attempt == 0 && !nativeFatalCrash && !token.IsCancellationRequested && !lifetime.IsCancellationRequested && !disposed)
                    {
                        RespawnCount++;
                        continue;
                    }

                    RecordCrashFailure(exitedCode);
                    throw new IOException(
                        exitedCode is int code
                            ? $"El worker multimedia falló inesperadamente (0x{(uint)code:X8})."
                            : "El worker multimedia falló tras reintentar la sesión.",
                        ex);
                }
            }

            throw new IOException("El worker multimedia no pudo completar la solicitud.");
        }
        finally
        {
            gate.Release();
        }
    }

    internal static Action<int?, string>? OnUnexpectedWorkerExit { get; set; }

    static int? TryReadExitCode(Process target)
    {
        try
        {
            return target.HasExited ? target.ExitCode : null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return null;
        }
    }

    static bool IsNativeFatalExitCode(int? exitCode) => exitCode is int code && unchecked((uint)code) switch
    {
        0xC0000005u => true, // STATUS_ACCESS_VIOLATION
        0xC0000409u => true, // STATUS_STACK_BUFFER_OVERRUN
        0xC00000FDu => true, // STATUS_STACK_OVERFLOW
        0xC000001Du => true, // STATUS_ILLEGAL_INSTRUCTION
        _ => false
    };

    void RecordCrashFailure(int? exitCode)
    {
        int failures = Interlocked.Increment(ref consecutiveCrashFailures);
        if (exitCode is int code && code != 0)
        {
            try { OnUnexpectedWorkerExit?.Invoke(code, "media-worker-crash"); } catch { }
        }
        if (failures >= 2 && crashCooldown > TimeSpan.Zero)
        {
            long until = Environment.TickCount64 + Math.Max(1L, (long)crashCooldown.TotalMilliseconds);
            Volatile.Write(ref crashCooldownUntilTick, until);
        }
    }

    internal async Task DrainAsync()
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            DisarmIdleTimer();
            activeGeneration++;
            await StopAndDrainAsync().ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (disposed)
        {
            return;
        }

        lifetime.Cancel();
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            DisarmIdleTimer();
            idleTimer?.Dispose();
            idleTimer = null;
            await StopAndDrainAsync().ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
            lifetime.Dispose();
        }
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    void EnsureStarted()
    {
        if (process is { HasExited: false })
        {
            return;
        }

        StopAndDrainSync();

        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = Directory.Exists(workingDirectory) ? workingDirectory : Path.GetTempPath(),
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (string arg in arguments)
        {
            info.ArgumentList.Add(arg);
        }

        Process? started = null;
        ProcessResourceJob? startedJob = null;
        try
        {
            // Owned Scout worker: Scout.exe in media-worker mode, job-limited below and
            // stopped with this session; not a user program, so it bypasses Launcher.
            started = Process.Start(info) ?? throw new IOException("No inició el worker multimedia.");
            if (OperatingSystem.IsWindows())
            {
                startedJob = new ProcessResourceJob(memoryLimitBytes, cpuPercent);
                startedJob.Assign(started);
            }

            process = started;
            job = startedJob;
            stderrDrain = DrainDiagnosticAsync(started.StandardError);
            SpawnCount++;
        }
        catch
        {
            if (started is not null)
            {
                TryKill(started);
                try { started.WaitForExit(2000); } catch { }
                started.Dispose();
            }

            startedJob?.Dispose();
            process = null;
            job = null;
            stderrDrain = null;
            throw;
        }
    }

    void ArmIdleTimer(long generation)
    {
        if (idleTimeout is not TimeSpan delay || disposed || lifetime.IsCancellationRequested)
        {
            return;
        }

        Volatile.Write(ref lastCompletedTick, Environment.TickCount64);
        idleTimer ??= new System.Threading.Timer(OnIdleTimer, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        try
        {
            idleTimer.Change(delay, Timeout.InfiniteTimeSpan);
        }
        catch (ObjectDisposedException)
        {
        }
        _ = generation;
    }

    void DisarmIdleTimer()
    {
        Volatile.Write(ref lastCompletedTick, 0);
        try
        {
            idleTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
        catch (ObjectDisposedException)
        {
        }
    }

    void OnIdleTimer(object? state)
    {
        if (disposed || lifetime.IsCancellationRequested || idleTimeout is not TimeSpan delay)
        {
            return;
        }

        if (!gate.Wait(0))
        {
            return;
        }

        try
        {
            long completedAt = Volatile.Read(ref lastCompletedTick);
            if (!disposed && !lifetime.IsCancellationRequested && process is not null && completedAt != 0
                && Environment.TickCount64 - completedAt >= Math.Max(0, (long)delay.TotalMilliseconds - 20))
            {
                StopAndDrainAsync().GetAwaiter().GetResult();
            }
        }
        catch
        {
        }
        finally
        {
            gate.Release();
        }
    }

    async Task StopAndDrainAsync()
    {
        Process? current = process;
        ProcessResourceJob? currentJob = job;
        Task? currentDrain = stderrDrain;
        process = null;
        job = null;
        stderrDrain = null;

        if (current is not null)
        {
            try
            {
                try { current.StandardInput.Close(); } catch { }
                if (!current.HasExited)
                {
                    try
                    {
                        await current.WaitForExitAsync().WaitAsync(TimeSpan.FromMilliseconds(1500)).ConfigureAwait(false);
                    }
                    catch (TimeoutException)
                    {
                        TryKill(current);
                    }
                }

                if (!current.HasExited)
                {
                    await current.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or TimeoutException)
            {
            }
            finally
            {
                current.Dispose();
            }
        }

        if (currentDrain is not null)
        {
            try
            {
                await currentDrain.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch
            {
            }
        }

        currentJob?.Dispose();
    }

    void StopAndDrainSync() => StopAndDrainAsync().GetAwaiter().GetResult();

    static void TryKill(Process target)
    {
        try
        {
            if (!target.HasExited)
            {
                target.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or ObjectDisposedException)
        {
        }
    }

    static async Task DrainDiagnosticAsync(StreamReader reader)
    {
        char[] buffer = new char[1024];
        try
        {
            while (await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false) > 0)
            {
            }
        }
        catch (IOException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }
}
