using System.Text.Json;

namespace Scout.Core;

public enum SearchStage { Names, Lexical, Semantic, Interactive, Background, LexicalFirst }
public enum SearchOutcome { Completed, Cancelled, Failed }
public sealed record SearchStageSummary(SearchStage Stage, long Samples, long Completed, long Cancelled,
    long Failed, int WindowSamples, double? P50Milliseconds, double? P95Milliseconds, int? LastCandidates);
public sealed record SearchTelemetrySnapshot(int Version, DateTimeOffset CapturedUtc, SearchStageSummary[] Stages);

/// <summary>Bounded timings and counts only. No queries, paths, snippets or profile secrets.</summary>
public sealed class SearchTelemetry
{
    readonly object sync = new();
    readonly Dictionary<SearchStage, Bucket> stages = new();
    readonly int capacity;
    sealed class Bucket
    {
        public long Samples, Completed, Cancelled, Failed;
        public int? LastCandidates;
        public readonly Queue<double> Successful = new();
    }
    public SearchTelemetry(int windowSize = 128)
    {
        if (windowSize is < 1 or > 4096) throw new ArgumentOutOfRangeException(nameof(windowSize));
        capacity = windowSize;
    }
    public void Record(SearchStage stage, double milliseconds, int? candidates = null, SearchOutcome outcome = SearchOutcome.Completed)
    {
        if (!Enum.IsDefined(stage) || !Enum.IsDefined(outcome)) throw new ArgumentOutOfRangeException(nameof(stage));
        if (!double.IsFinite(milliseconds) || milliseconds < 0 || candidates < 0) throw new ArgumentOutOfRangeException(nameof(milliseconds));
        lock (sync)
        {
            if (!stages.TryGetValue(stage, out var bucket)) stages.Add(stage, bucket = new());
            bucket.Samples++;
            switch (outcome)
            {
                case SearchOutcome.Completed:
                    bucket.Completed++; bucket.Successful.Enqueue(milliseconds);
                    while (bucket.Successful.Count > capacity) bucket.Successful.Dequeue();
                    bucket.LastCandidates = candidates; break;
                case SearchOutcome.Cancelled: bucket.Cancelled++; break;
                case SearchOutcome.Failed: bucket.Failed++; break;
            }
        }
    }
    public SearchTelemetrySnapshot Snapshot()
    {
        lock (sync)
        {
            return new(1, DateTimeOffset.UtcNow, stages.OrderBy(p => p.Key).Select(p =>
            {
                var b = p.Value; var values = b.Successful.Order().ToArray();
                double? Percentile(double q) => values.Length == 0 ? null : values[Math.Clamp((int)Math.Ceiling(q * values.Length) - 1, 0, values.Length - 1)];
                return new SearchStageSummary(p.Key, b.Samples, b.Completed, b.Cancelled, b.Failed, values.Length, Percentile(.5), Percentile(.95), b.LastCandidates);
            }).ToArray());
        }
    }
    public static void SaveSnapshot(string path, SearchTelemetrySnapshot snapshot)
    {
        var target = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, target, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
