using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Scout.Core;

namespace Scout;

/// <summary>
/// Bounded local record of unexpected failures in the launcher process.
/// It keeps exception classes, HRESULTs and stack frames only. Exception
/// messages are never stored: they can carry queries, document paths or text.
/// </summary>
internal static class FailureLog
{
    internal const string FileName = "app-failures-v1.jsonl";
    internal const string PreviousFileName = "app-failures-v1.previous.jsonl";
    internal const long MaxFileBytes = 256 * 1024;
    internal const int MaxStackCharacters = 8 * 1024;
    internal const int MaxInnerExceptions = 4;
    internal const int MaxRecordsPerSession = 200;
    internal const int DefaultDiagnosticRecentCount = 8;

    static readonly object gate = new();
    static readonly object writeGate = new();
    internal static string Version => version;
    static readonly string version = typeof(FailureLog).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
    static Task<bool> tail = Task.FromResult(true);
    static int sessionRecords;

    internal sealed record Entry(
        DateTimeOffset CapturedUtc,
        string Origin,
        bool Fatal,
        string Type,
        int HResult,
        string[] InnerTypes,
        string? Stack,
        string Version,
        int ProcessId,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Component = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? StateTransition = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? ElapsedMs = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Count = null);

    /// <summary>Queues a record on the thread pool; the caller never waits for IO.</summary>
    internal static Task<bool> Record(Exception error, string origin, bool fatal = false)
    {
        return Record(error, origin, fatal, DefaultDirectory);
    }

    internal static Task<bool> Record(
        Exception error,
        string origin,
        string component,
        string stateTransition,
        long? elapsedMs = null,
        int? count = null,
        bool fatal = false,
        string? stackOverride = null)
    {
        var eventEntry = DiagnosticEventLog.Create(
            origin,
            component,
            stateTransition,
            error: error,
            elapsedMs: elapsedMs,
            processedCount: count);
        _ = DiagnosticEventLog.Record(eventEntry, DefaultDirectory);
        var entry = Describe(error, origin, fatal, component, stateTransition, elapsedMs, count, stackOverride);
        return RecordEntry(entry, DefaultDirectory);
    }

    internal static Task<bool> Record(Exception error, string origin, bool fatal, Func<string?> directory)
    {
        var entry = Describe(error, origin, fatal);
        return RecordEntry(entry, directory);
    }

    static Task<bool> RecordEntry(Entry entry, Func<string?> directory)
    {
        Measure(entry);
        // A failing timer can repeat every tick; keep disk use bounded per run.
        if (Interlocked.Increment(ref sessionRecords) > MaxRecordsPerSession)
        {
            return Task.FromResult(false);
        }
        lock (gate)
        {
            // Serialize writers so rotation and append never interleave.
            var next = tail.ContinueWith(
                _ => AppendTo(directory, entry),
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default);
            tail = next;
            return next;
        }
    }

    /// <summary>
    /// For failures the caller deliberately tolerates. Disk and permission
    /// errors are expected there (locked or full profile) and are not recorded.
    /// </summary>
    internal static void RecordTolerated(Exception error, string origin)
    {
        if (error is IOException or UnauthorizedAccessException)
        {
            return;
        }
        Record(error, origin);
    }

    /// <summary>
    /// Writes on the calling thread. Only for a terminating process, where a
    /// queued write would never run.
    /// </summary>
    internal static bool RecordNow(Exception error, string origin, bool fatal)
    {
        var entry = Describe(error, origin, fatal);
        bool kept = AppendTo(DefaultDirectory, entry);
        Measure(entry);
        PerformanceLog.Flush();
        return kept;
    }

    /// <summary>Among the measures goes only which failure it was: with what came before and after it, that is enough.</summary>
    static void Measure(Entry entry)
    {
        if (entry.Origin != "ui-stall")
            PerformanceLog.Add("failure", entry.Origin, entry.ElapsedMs, entry.Type.Split('.')[^1], ("fatal", entry.Fatal ? 1 : null), ("code", entry.HResult));
    }

    internal static Entry Describe(Exception error, string origin, bool fatal)
        => Describe(error, origin, fatal, component: null, stateTransition: null, elapsedMs: null, count: null);

    internal static Entry Describe(
        Exception error,
        string origin,
        bool fatal,
        string? component,
        string? stateTransition,
        long? elapsedMs = null,
        int? count = null,
        string? stackOverride = null)
    {
        var related = Related(error);
        var innerTypes = new List<string>();
        var stack = new StringBuilder(string.IsNullOrEmpty(error.StackTrace) ? (stackOverride ?? "") : error.StackTrace);
        foreach (var inner in related)
        {
            string name = TypeName(inner);
            innerTypes.Add(name);
            if (inner.StackTrace is { Length: > 0 } frames)
            {
                stack.Append("\n--- ").Append(name).Append(" ---\n").Append(frames);
            }
        }
        return new Entry(
            DateTimeOffset.UtcNow,
            DiagnosticEventLog.SanitizeToken(origin),
            fatal,
            TypeName(error),
            error.HResult,
            innerTypes.ToArray(),
            Trim(stack.ToString()),
            version,
            Environment.ProcessId,
            DiagnosticEventLog.SanitizeOptionalToken(component),
            DiagnosticEventLog.SanitizeOptionalToken(stateTransition),
            elapsedMs,
            count);
    }

    internal static bool Append(string directory, Entry entry)
    {
        try
        {
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, FileName);
            byte[] line = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(entry) + "\n");
            RotateIfFull(directory, path, line.Length);
            using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
            stream.Write(line);
            return true;
        }
        catch (Exception)
        {
            // Last-resort logger: it runs inside crash handlers and must never
            // raise a second failure (full disk, locked profile, bad path).
            return false;
        }
    }

    static bool AppendTo(Func<string?> directory, Entry entry)
    {
        string? target;
        try
        {
            target = directory();
        }
        catch (Exception)
        {
            // The profile may be unavailable this early or this late in the
            // process lifetime; losing one record is preferable to a new fault.
            return false;
        }
        if (string.IsNullOrEmpty(target))
        {
            return false;
        }
        // Queued writes and a terminating handler share one file.
        lock (writeGate)
        {
            return Append(target, entry);
        }
    }

    static string? DefaultDirectory() => Scout.Core.ScoutSettings.DataDirectory;

    /// <summary>The latest records of both log files, newest first. Damaged lines and an
    /// unreadable profile are skipped: diagnostics must never fail because of them.</summary>
    internal static IReadOnlyList<Entry> Recent(int count) =>
        DefaultDirectory() is { Length: > 0 } directory ? Recent(directory, count) : Array.Empty<Entry>();

    // The technical details ask every second, on the window's thread, and both files together
    // reach half a megabyte: they are read again only when one of them changed.
    static (string Directory, int Count, string Stamp, IReadOnlyList<Entry> Entries)? recent;

    internal static IReadOnlyList<Entry> Recent(string directory, int count)
    {
        string stamp = string.Join('|', new[] { PreviousFileName, FileName }.Select(name =>
        {
            var file = new FileInfo(Path.Combine(directory, name));
            try { return file.Exists ? file.Length + ":" + file.LastWriteTimeUtc.Ticks : "-"; }
            catch (Exception) { return "?"; }
        }));
        lock (gate)
        {
            if (recent is { } kept && kept.Directory == directory && kept.Count == count && kept.Stamp == stamp)
                return kept.Entries;
        }
        // The stamp is taken before reading: a record added meanwhile is found next time.
        var entries = ReadRecent(directory, count);
        lock (gate) recent = (directory, count, stamp, entries);
        return entries;
    }

    static IReadOnlyList<Entry> ReadRecent(string directory, int count)
    {
        var entries = new List<Entry>();
        foreach (string name in new[] { PreviousFileName, FileName })
        {
            string[] lines;
            try
            {
                string path = Path.Combine(directory, name);
                if (!File.Exists(path)) continue;
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                lines = reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
            }
            catch (Exception)
            {
                continue;
            }
            foreach (string line in lines)
            {
                try
                {
                    if (JsonSerializer.Deserialize<Entry>(line) is { } entry) entries.Add(entry);
                }
                catch (JsonException)
                {
                }
            }
        }
        return entries.OrderByDescending(entry => entry.CapturedUtc).Take(Math.Max(0, count)).ToArray();
    }

    /// <summary>One line for the diagnostics report: local time, origin, exception class
    /// and its first frame. Like the record itself, it never carries a message.</summary>
    internal static string Summarize(Entry entry)
    {
        string? frame = entry.Stack?.Split('\n').Select(line => line.Trim()).FirstOrDefault(line => line.StartsWith("at ", StringComparison.Ordinal));
        string inner = entry.InnerTypes.Length > 0 ? " ← " + string.Join(", ", entry.InnerTypes) : "";
        string context = entry.StateTransition is { Length: > 0 } transition
            ? $" · {(entry.Component is { Length: > 0 } component ? component + "/" : "")}{transition}"
            : "";
        string timing = entry.ElapsedMs is long ms ? $" ({ms} ms)" : "";
        return $"{entry.CapturedUtc.ToLocalTime():dd/MM HH:mm:ss} · {entry.Origin}{context} · {entry.Type}{inner}{timing}{(frame is null ? "" : " · " + frame)}";
    }

    static void RotateIfFull(string directory, string path, int incoming)
    {
        var current = new FileInfo(path);
        if (!current.Exists || current.Length + incoming <= MaxFileBytes)
        {
            return;
        }
        File.Move(path, Path.Combine(directory, PreviousFileName), overwrite: true);
    }

    static List<Exception> Related(Exception error)
    {
        var found = new List<Exception>();
        var pending = new Queue<Exception>();
        Enqueue(pending, error);
        while (pending.Count > 0 && found.Count < MaxInnerExceptions)
        {
            var next = pending.Dequeue();
            found.Add(next);
            Enqueue(pending, next);
        }
        return found;
    }

    static void Enqueue(Queue<Exception> pending, Exception error)
    {
        if (error is AggregateException aggregate)
        {
            foreach (var inner in aggregate.InnerExceptions)
            {
                pending.Enqueue(inner);
            }
        }
        else if (error.InnerException is { } inner)
        {
            pending.Enqueue(inner);
        }
    }

    static string TypeName(Exception error) => error.GetType().FullName ?? error.GetType().Name;

    static string? Trim(string stack)
    {
        if (stack.Length == 0)
        {
            return null;
        }
        return stack.Length <= MaxStackCharacters ? stack : stack[..MaxStackCharacters];
    }
}

/// <summary>Observes fire-and-forget tasks so their faults reach the failure log.</summary>
internal static class TaskObservation
{
    /// <summary>
    /// Records a fault of <paramref name="task"/> under <paramref name="origin"/>.
    /// The task has already started; this only attaches a continuation, so the
    /// caller's execution order is unchanged.
    /// </summary>
    internal static void Observe(this Task task, string origin)
    {
        if (task.IsCompletedSuccessfully)
        {
            return;
        }
        task.ContinueWith(
            completed => FailureLog.Record(Unwrap(completed.Exception!), origin),
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    // A faulted task wraps its exception; record the original class when unique.
    static Exception Unwrap(AggregateException error)
    {
        return error.InnerExceptions.Count == 1 ? error.InnerExceptions[0] : error;
    }
}
