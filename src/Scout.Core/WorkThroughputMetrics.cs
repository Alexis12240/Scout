using System.Collections.Concurrent;
using System.Diagnostics;

namespace Scout.Core;

/// <summary>Durations of the work graph's candidate queries (dispatch, named claims, source
/// lookups) for the diagnostics view: a regression from seeking to scanning shows up here
/// as milliseconds per query long before it is felt as stalled extraction or inference.</summary>
public sealed record WorkGraphQuerySnapshot(long Queries, double AverageMilliseconds, double RecentMilliseconds, double MaxMilliseconds);

/// <summary>Files read by the content extraction backlog over the last ten minutes.</summary>
public sealed record ExtractionThroughputSnapshot(long Files, double FilesPerMinute);

public static class WorkThroughputMetrics
{
    sealed class QueryStats
    {
        public long Count, Ticks, MaxTicks;
        public double RecentTicks;
    }
    static readonly ConcurrentDictionary<string, QueryStats> queries = new(StringComparer.OrdinalIgnoreCase);
    static readonly ConcurrentDictionary<string, Queue<long>> extracted = new(StringComparer.OrdinalIgnoreCase);
    static readonly ConcurrentDictionary<string, long> extractedTotal = new(StringComparer.OrdinalIgnoreCase);
    static readonly long Window = Stopwatch.Frequency * 600;

    internal static void ObserveGraphQuery(string database, long started)
    {
        long elapsed = Stopwatch.GetTimestamp() - started;
        var stats = queries.GetOrAdd(database, _ => new());
        lock (stats)
        {
            stats.Count++; stats.Ticks += elapsed; stats.MaxTicks = Math.Max(stats.MaxTicks, elapsed);
            // Exponential average over roughly the last 20 queries.
            stats.RecentTicks = stats.Count == 1 ? elapsed : stats.RecentTicks * 0.95 + elapsed * 0.05;
        }
    }

    public static WorkGraphQuerySnapshot? GraphQueriesFor(string database)
    {
        if (!queries.TryGetValue(Path.GetFullPath(database), out var stats)) return null;
        lock (stats)
        {
            double ms = 1000.0 / Stopwatch.Frequency;
            return new(stats.Count, stats.Count == 0 ? 0 : stats.Ticks * ms / stats.Count, stats.RecentTicks * ms, stats.MaxTicks * ms);
        }
    }

    internal static void ObserveExtractedFile(string database)
    {
        long now = Stopwatch.GetTimestamp();
        var recent = extracted.GetOrAdd(database, _ => new());
        lock (recent)
        {
            recent.Enqueue(now);
            while (recent.Count > 0 && now - recent.Peek() > Window) recent.Dequeue();
        }
        extractedTotal.AddOrUpdate(database, 1, (_, total) => total + 1);
    }

    public static ExtractionThroughputSnapshot? ExtractionFor(string database)
    {
        string key = Path.GetFullPath(database);
        if (!extracted.TryGetValue(key, out var recent)) return null;
        long now = Stopwatch.GetTimestamp();
        lock (recent)
        {
            while (recent.Count > 0 && now - recent.Peek() > Window) recent.Dequeue();
            if (recent.Count == 0) return new(extractedTotal.GetValueOrDefault(key), 0);
            // Rate over the observed span inside the window, at least one minute, so a
            // single burst right after startup does not read as thousands per minute.
            double minutes = Math.Max(1, (now - recent.Peek()) / (double)Stopwatch.Frequency / 60);
            return new(extractedTotal.GetValueOrDefault(key), recent.Count / minutes);
        }
    }
}
