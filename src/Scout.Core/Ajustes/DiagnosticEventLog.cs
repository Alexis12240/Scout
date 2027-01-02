using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Scout.Core;

public sealed record DiagnosticEventEntry(
    DateTimeOffset CapturedUtc,
    string Origin,
    string Component,
    string Transition,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ReasonCode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ExceptionType = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? HResult = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? ElapsedMs = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? ProcessedCount = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? PendingCount = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? RetainedCount = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? BlockedCount = null,
    string Version = "",
    int ProcessId = 0);

/// <summary>
/// Bounded, privacy-safe local JSONL diagnostic log for state transitions,
/// terminal skips, stalls, and failures across Core and App.
/// Never records document paths, queries, user text, or raw exception messages.
/// </summary>
public static class DiagnosticEventLog
{
    public const string FileName = "diagnostic-events-v1.jsonl";
    public const string PreviousFileName = "diagnostic-events-v1.previous.jsonl";
    public const long MaxFileBytes = 256 * 1024;
    public const int MaxRecordsPerSession = 1000;
    public const int MaxTokenLength = 64;
    public const int MaxExceptionTypeLength = 128;
    public const int DefaultRecentCount = 16;

    static readonly object gate = new();
    static readonly object writeGate = new();
    static readonly string version = typeof(DiagnosticEventLog).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
    static Task<bool> tail = Task.FromResult(true);
    static int sessionRecords;

    public static string SanitizeToken(string? value, string fallback = "unknown")
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }
        string trimmed = value.Trim();
        if (trimmed.Length > MaxTokenLength)
        {
            return "redacted";
        }
        foreach (char ch in trimmed)
        {
            bool allowed = char.IsAsciiLetterOrDigit(ch) || ch is '.' or '_' or '-';
            if (!allowed)
            {
                return "redacted";
            }
        }
        return trimmed;
    }

    public static string? SanitizeOptionalToken(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : SanitizeToken(value, "redacted");

    public static string? SanitizeExceptionType(Exception? error)
    {
        if (error is null)
        {
            return null;
        }
        string raw = error.GetType().FullName ?? error.GetType().Name;
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > MaxExceptionTypeLength)
        {
            return error.GetType().Name;
        }
        foreach (char ch in raw)
        {
            bool allowed = char.IsAsciiLetterOrDigit(ch) || ch is '.' or '_' or '+' or '`';
            if (!allowed)
            {
                return error.GetType().Name;
            }
        }
        return raw;
    }

    public static DiagnosticEventEntry Create(
        string origin,
        string component,
        string transition,
        string? reasonCode = null,
        Exception? error = null,
        long? elapsedMs = null,
        int? processedCount = null,
        int? pendingCount = null,
        int? retainedCount = null,
        int? blockedCount = null)
        => new(
            DateTimeOffset.UtcNow,
            SanitizeToken(origin),
            SanitizeToken(component),
            SanitizeToken(transition),
            SanitizeOptionalToken(reasonCode),
            SanitizeExceptionType(error),
            error?.HResult,
            elapsedMs,
            processedCount,
            pendingCount,
            retainedCount,
            blockedCount,
            version,
            Environment.ProcessId);

    public static Task<bool> Record(DiagnosticEventEntry entry)
        => Record(entry, DefaultDirectory);

    public static Task<bool> Record(DiagnosticEventEntry entry, Func<string?> directory)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(directory);
        // Freezes are measured where they are seen, the short ones too. The component goes unsaid: it may be the
        // program that was using the microphone.
        if (entry.Origin != "ui-stall")
            PerformanceLog.Add(entry.Origin, entry.Transition, entry.ElapsedMs, entry.ReasonCode,
                ("processed", entry.ProcessedCount), ("pending", entry.PendingCount), ("retained", entry.RetainedCount), ("blocked", entry.BlockedCount));
        if (Interlocked.Increment(ref sessionRecords) > MaxRecordsPerSession)
        {
            return Task.FromResult(false);
        }
        var sanitized = SanitizeEntry(entry);
        lock (gate)
        {
            var next = tail.ContinueWith(
                _ => AppendTo(directory, sanitized),
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default);
            tail = next;
            return next;
        }
    }

    public static bool Append(string directory, DiagnosticEventEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        try
        {
            if (string.IsNullOrWhiteSpace(directory))
            {
                return false;
            }
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, FileName);
            byte[] line = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(SanitizeEntry(entry)) + "\n");
            lock (writeGate)
            {
                RotateIfFull(directory, path, line.Length);
                using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
                stream.Write(line);
            }
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static IReadOnlyList<DiagnosticEventEntry> Recent(int count = DefaultRecentCount)
        => ScoutSettings.DataDirectory is { Length: > 0 } directory ? Recent(directory, count) : Array.Empty<DiagnosticEventEntry>();

    public static IReadOnlyList<DiagnosticEventEntry> Recent(string directory, int count = DefaultRecentCount)
    {
        if (string.IsNullOrWhiteSpace(directory) || count <= 0)
        {
            return Array.Empty<DiagnosticEventEntry>();
        }
        var entries = new List<DiagnosticEventEntry>();
        foreach (string name in new[] { PreviousFileName, FileName })
        {
            string[] lines;
            try
            {
                string path = Path.Combine(directory, name);
                if (!File.Exists(path))
                {
                    continue;
                }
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
                    if (JsonSerializer.Deserialize<DiagnosticEventEntry>(line) is { } entry)
                    {
                        entries.Add(entry);
                    }
                }
                catch (JsonException)
                {
                }
            }
        }
        return entries.OrderByDescending(entry => entry.CapturedUtc).Take(count).ToArray();
    }

    public static string Summarize(DiagnosticEventEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var parts = new List<string>
        {
            entry.CapturedUtc.ToLocalTime().ToString("dd/MM HH:mm:ss"),
            $"{entry.Origin}/{entry.Component}",
            entry.Transition
        };
        if (entry.ReasonCode is { Length: > 0 } reason)
        {
            parts.Add(reason);
        }
        if (entry.ExceptionType is { Length: > 0 } exType)
        {
            parts.Add(entry.HResult is int hr ? $"{exType} (0x{hr:X8})" : exType);
        }
        if (entry.ElapsedMs is long ms)
        {
            parts.Add($"{ms} ms");
        }
        if (entry.ProcessedCount is int processed)
        {
            parts.Add($"processed={processed}");
        }
        if (entry.PendingCount is int pending)
        {
            parts.Add($"pending={pending}");
        }
        if (entry.RetainedCount is int retained && retained > 0)
        {
            parts.Add($"retained={retained}");
        }
        if (entry.BlockedCount is int blocked && blocked > 0)
        {
            parts.Add($"blocked={blocked}");
        }
        return string.Join(" · ", parts);
    }

    static DiagnosticEventEntry SanitizeEntry(DiagnosticEventEntry entry)
        => entry with
        {
            Origin = SanitizeToken(entry.Origin),
            Component = SanitizeToken(entry.Component),
            Transition = SanitizeToken(entry.Transition),
            ReasonCode = SanitizeOptionalToken(entry.ReasonCode),
            Version = string.IsNullOrWhiteSpace(entry.Version) ? version : entry.Version,
            ProcessId = entry.ProcessId == 0 ? Environment.ProcessId : entry.ProcessId
        };

    static bool AppendTo(Func<string?> directory, DiagnosticEventEntry entry)
    {
        string? target;
        try
        {
            target = directory();
        }
        catch (Exception)
        {
            return false;
        }
        return !string.IsNullOrEmpty(target) && Append(target, entry);
    }

    static string? DefaultDirectory() => ScoutSettings.DataDirectory;

    static void RotateIfFull(string directory, string path, int incoming)
    {
        var current = new FileInfo(path);
        if (!current.Exists || current.Length + incoming <= MaxFileBytes)
        {
            return;
        }
        File.Move(path, Path.Combine(directory, PreviousFileName), overwrite: true);
    }
}
