using System;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Threading;

namespace Scout;

/// <summary>Zero-lock, low-overhead WPF UI-thread activity tracker for diagnosing stalls (&gt;= 1.5 s).
/// Subscribes to <see cref="Dispatcher.Hooks"/> (<c>OperationStarted</c>/<c>OperationCompleted</c>) and
/// optional <c>WndProc</c> message markers so a background stall monitor can report the exact
/// operation or message active during a freeze without suspending threads or recording user data.</summary>
internal sealed class UiStallDiagnostics : IDisposable
{
    const int SlowHistoryCapacity = 8;
    const double SlowOperationThresholdMs = 50.0;

    static readonly FieldInfo? OperationMethodField =
        typeof(DispatcherOperation).GetField("_method", BindingFlags.Instance | BindingFlags.NonPublic);

    readonly Dispatcher dispatcher;
    readonly SlowEntry[] slowHistory = new SlowEntry[SlowHistoryCapacity];
    readonly object historyGate = new();
    int historyNext;
    int disposed;

    // Written exclusively on the UI thread; read lock-free by the stall monitor thread.
    string? activeOperation;
    int activePriority;
    long activeStartedTicks;
    int activeDepth;

    string? lastCompletedOperation;
    double lastCompletedDurationMs;
    long lastCompletedTicks;

    int activeWndProcMessage;
    long activeWndProcStartedTicks;

    readonly record struct SlowEntry(string Name, int Priority, double DurationMs, long EndedTicks);

    internal UiStallDiagnostics(Dispatcher dispatcher)
    {
        this.dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        this.dispatcher.Hooks.OperationStarted += OnOperationStarted;
        this.dispatcher.Hooks.OperationCompleted += OnOperationCompleted;
        this.dispatcher.Hooks.OperationAborted += OnOperationAborted;
    }

    internal void EnterWndProc(int message)
    {
        Volatile.Write(ref activeWndProcMessage, message);
        Volatile.Write(ref activeWndProcStartedTicks, Stopwatch.GetTimestamp());
    }

    internal void ExitWndProc()
    {
        Volatile.Write(ref activeWndProcMessage, 0);
        Volatile.Write(ref activeWndProcStartedTicks, 0);
    }

    void OnOperationStarted(object? sender, DispatcherHookEventArgs e)
    {
        int depth = Volatile.Read(ref activeDepth) + 1;
        Volatile.Write(ref activeDepth, depth);
        if (depth == 1)
        {
            Volatile.Write(ref activeOperation, DescribeOperation(e.Operation));
            Volatile.Write(ref activePriority, (int)e.Operation.Priority);
            Volatile.Write(ref activeStartedTicks, Stopwatch.GetTimestamp());
        }
    }

    void OnOperationCompleted(object? sender, DispatcherHookEventArgs e)
    {
        FinishOperation(e.Operation);
    }

    void OnOperationAborted(object? sender, DispatcherHookEventArgs e)
    {
        FinishOperation(e.Operation);
    }

    void FinishOperation(DispatcherOperation operation)
    {
        int depth = Math.Max(0, Volatile.Read(ref activeDepth) - 1);
        Volatile.Write(ref activeDepth, depth);
        if (depth != 0) return;

        long now = Stopwatch.GetTimestamp();
        long started = Volatile.Read(ref activeStartedTicks);
        string? name = Volatile.Read(ref activeOperation);
        int priority = Volatile.Read(ref activePriority);

        Volatile.Write(ref activeOperation, null);
        Volatile.Write(ref activeStartedTicks, 0);

        if (started > 0 && name is not null)
        {
            double ms = Stopwatch.GetElapsedTime(started, now).TotalMilliseconds;
            Volatile.Write(ref lastCompletedOperation, name);
            Volatile.Write(ref lastCompletedDurationMs, ms);
            Volatile.Write(ref lastCompletedTicks, now);

            if (ms >= SlowOperationThresholdMs)
            {
                lock (historyGate)
                {
                    slowHistory[historyNext] = new SlowEntry(name, priority, ms, now);
                    historyNext = (historyNext + 1) % SlowHistoryCapacity;
                }
            }
        }
    }

    /// <summary>Captures a compact, privacy-safe summary of what blocked the UI thread when a beat
    /// has been waiting longer than the stall threshold. Safe to call from any background thread.</summary>
    internal string CaptureStallDetail(long beatPostedTicks)
    {
        long now = Stopwatch.GetTimestamp();
        var sb = new StringBuilder(192);

        string? op = Volatile.Read(ref activeOperation);
        long opStart = Volatile.Read(ref activeStartedTicks);
        if (op is not null && opStart > 0)
        {
            double activeMs = Stopwatch.GetElapsedTime(opStart, now).TotalMilliseconds;
            sb.Append("active=").Append(op)
              .Append('[').Append((DispatcherPriority)Volatile.Read(ref activePriority)).Append("](")
              .Append((long)Math.Round(activeMs)).Append("ms)");
        }
        else
        {
            int msg = Volatile.Read(ref activeWndProcMessage);
            long msgStart = Volatile.Read(ref activeWndProcStartedTicks);
            if (msg != 0 && msgStart > 0)
            {
                double msgMs = Stopwatch.GetElapsedTime(msgStart, now).TotalMilliseconds;
                sb.Append("wndproc=0x").Append(msg.ToString("X4"))
                  .Append('(').Append((long)Math.Round(msgMs)).Append("ms)");
            }
            else
            {
                sb.Append("active=native-or-idle");
            }
        }

        string? lastOp = Volatile.Read(ref lastCompletedOperation);
        long lastTicks = Volatile.Read(ref lastCompletedTicks);
        if (lastOp is not null && lastTicks >= beatPostedTicks)
        {
            double lastMs = Volatile.Read(ref lastCompletedDurationMs);
            sb.Append(";last=").Append(lastOp).Append('(').Append((long)Math.Round(lastMs)).Append("ms)");
        }

        lock (historyGate)
        {
            int added = 0;
            for (int i = 0; i < SlowHistoryCapacity && added < 3; i++)
            {
                int idx = (historyNext - 1 - i + SlowHistoryCapacity) % SlowHistoryCapacity;
                var entry = slowHistory[idx];
                if (entry.EndedTicks >= beatPostedTicks && entry.Name is not null)
                {
                    sb.Append(added == 0 ? ";slow=" : ",");
                    sb.Append(entry.Name).Append(':').Append((long)Math.Round(entry.DurationMs)).Append("ms");
                    added++;
                }
            }
        }

        return sb.ToString();
    }

    static string DescribeOperation(DispatcherOperation operation)
    {
        try
        {
            if (OperationMethodField?.GetValue(operation) is Delegate del)
            {
                var method = del.Method;
                string? typeName = method.DeclaringType?.Name;
                return string.IsNullOrEmpty(typeName) ? method.Name : typeName + "." + method.Name;
            }
        }
        catch
        {
            // Reflection fallback only; never disrupt dispatcher execution.
        }

        return "DispatcherOp";
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        dispatcher.Hooks.OperationStarted -= OnOperationStarted;
        dispatcher.Hooks.OperationCompleted -= OnOperationCompleted;
        dispatcher.Hooks.OperationAborted -= OnOperationAborted;
    }
}
