using System.Text.Json;

namespace Scout.Core;

public enum SearchStage { Names, Lexical, Semantic, Interactive, Background, LexicalFirst }
public enum SearchOutcome { Completed, Cancelled, Failed }
public enum SearchTimingScope { Typed, Internal, Background }

public sealed record SearchStageSummary(
    SearchStage Stage,
    long Samples,
    long Completed,
    long Cancelled,
    long Failed,
    int WindowSamples,
    double? P50Milliseconds,
    double? P95Milliseconds,
    int? LastCandidates,
    double[]? RecentMilliseconds = null);

public sealed record SearchTimingSample(
    DateTimeOffset TimestampUtc,
    SearchTimingScope Scope,
    SearchOutcome Outcome,
    double DebounceMs,
    double? LauncherMs,
    double? FirstMs,
    double? LocalFirstMs,
    double? CompleteMs,
    int? Candidates = null);

public sealed record SearchTimingBreakdown(
    SearchTimingScope? Scope,
    int Samples,
    int Completed,
    int Cancelled,
    int Failed,
    double? DebounceP50Ms,
    double? DebounceP95Ms,
    double? LauncherP50Ms,
    double? LauncherP95Ms,
    double? FirstP50Ms,
    double? FirstP95Ms,
    double? LocalFirstP50Ms,
    double? LocalFirstP95Ms,
    double? CompleteP50Ms,
    double? CompleteP95Ms);

public sealed record SearchTelemetrySnapshot(
    int Version,
    DateTimeOffset CapturedUtc,
    SearchStageSummary[] Stages,
    SearchTimingBreakdown[]? Timings = null,
    SearchTimingSample[]? History = null);

/// <summary>Bounded timings and counts only. No queries, paths, snippets or profile secrets.</summary>
public sealed class SearchTelemetry
{
    readonly object sync = new();
    readonly Dictionary<SearchStage, Bucket> stages = new();
    readonly Queue<SearchTimingSample> history = new();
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
                    bucket.Completed++;
                    bucket.Successful.Enqueue(milliseconds);
                    while (bucket.Successful.Count > capacity) bucket.Successful.Dequeue();
                    bucket.LastCandidates = candidates;
                    break;
                case SearchOutcome.Cancelled: bucket.Cancelled++; break;
                case SearchOutcome.Failed: bucket.Failed++; break;
            }
        }
    }

    public void RecordTiming(
        SearchTimingScope scope,
        SearchOutcome outcome,
        double debounceMs,
        double? launcherMs = null,
        double? firstMs = null,
        double? localFirstMs = null,
        double? completeMs = null,
        int? candidates = null,
        DateTimeOffset? timestampUtc = null)
    {
        if (!Enum.IsDefined(scope)) throw new ArgumentOutOfRangeException(nameof(scope));
        if (!Enum.IsDefined(outcome)) throw new ArgumentOutOfRangeException(nameof(outcome));
        if (!IsValidDuration(debounceMs)) throw new ArgumentOutOfRangeException(nameof(debounceMs));
        if (launcherMs is double l && !IsValidDuration(l)) throw new ArgumentOutOfRangeException(nameof(launcherMs));
        if (firstMs is double f && !IsValidDuration(f)) throw new ArgumentOutOfRangeException(nameof(firstMs));
        if (localFirstMs is double lf && !IsValidDuration(lf)) throw new ArgumentOutOfRangeException(nameof(localFirstMs));
        if (completeMs is double c && !IsValidDuration(c)) throw new ArgumentOutOfRangeException(nameof(completeMs));
        if (candidates < 0) throw new ArgumentOutOfRangeException(nameof(candidates));

        var sample = new SearchTimingSample(
            timestampUtc ?? DateTimeOffset.UtcNow,
            scope,
            outcome,
            debounceMs,
            launcherMs,
            firstMs,
            localFirstMs,
            completeMs,
            candidates);

        lock (sync)
        {
            history.Enqueue(sample);
            while (history.Count > capacity) history.Dequeue();
        }
    }

    public bool LoadSnapshot(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string full = Path.GetFullPath(path);
        if (!File.Exists(full)) return false;

        SearchTelemetrySnapshot? loaded;
        try
        {
            loaded = JsonSerializer.Deserialize<SearchTelemetrySnapshot>(
                File.ReadAllText(full),
                new JsonSerializerOptions { MaxDepth = 32 });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return false;
        }
        if (loaded is null || loaded.Version < 1) return false;

        lock (sync)
        {
            if (loaded.Stages is not null)
            {
                foreach (var stage in loaded.Stages)
                {
                    if (!Enum.IsDefined(stage.Stage) || stage.Samples < 0 || stage.Completed < 0 || stage.Cancelled < 0 || stage.Failed < 0)
                        continue;
                    if (!stages.TryGetValue(stage.Stage, out var bucket))
                        stages.Add(stage.Stage, bucket = new());

                    bucket.Samples = checked(bucket.Samples + stage.Samples);
                    bucket.Completed = checked(bucket.Completed + stage.Completed);
                    bucket.Cancelled = checked(bucket.Cancelled + stage.Cancelled);
                    bucket.Failed = checked(bucket.Failed + stage.Failed);
                    if (bucket.LastCandidates is null && stage.LastCandidates is >= 0)
                        bucket.LastCandidates = stage.LastCandidates;

                    if (stage.RecentMilliseconds is { Length: > 0 } prior)
                    {
                        var current = bucket.Successful.ToArray();
                        bucket.Successful.Clear();
                        var combined = prior.Where(IsValidDuration).Concat(current).ToArray();
                        int skip = Math.Max(0, combined.Length - capacity);
                        for (int i = skip; i < combined.Length; i++)
                            bucket.Successful.Enqueue(combined[i]);
                    }
                }
            }

            if (loaded.History is { Length: > 0 } loadedHistory)
            {
                var currentHistory = history.ToArray();
                history.Clear();
                var validPrior = loadedHistory.Where(IsValidSample);
                var combined = validPrior.Concat(currentHistory).ToArray();
                int skip = Math.Max(0, combined.Length - capacity);
                for (int i = skip; i < combined.Length; i++)
                    history.Enqueue(combined[i]);
            }
        }
        return true;
    }

    public static SearchTelemetry LoadOrCreate(string path, int windowSize = 128)
    {
        var telemetry = new SearchTelemetry(windowSize);
        telemetry.LoadSnapshot(path);
        return telemetry;
    }

    public SearchTelemetrySnapshot Snapshot()
    {
        lock (sync)
        {
            var stageSummaries = stages.OrderBy(p => p.Key).Select(p =>
            {
                var b = p.Value;
                var recent = b.Successful.ToArray();
                var sorted = recent.Order().ToArray();
                return new SearchStageSummary(
                    p.Key,
                    b.Samples,
                    b.Completed,
                    b.Cancelled,
                    b.Failed,
                    sorted.Length,
                    Percentile(sorted, .5),
                    Percentile(sorted, .95),
                    b.LastCandidates,
                    recent);
            }).ToArray();

            var historyArray = history.ToArray();
            var breakdowns = BuildBreakdowns(historyArray);

            return new(1, DateTimeOffset.UtcNow, stageSummaries, breakdowns, historyArray);
        }
    }

    static SearchTimingBreakdown[] BuildBreakdowns(SearchTimingSample[] samples)
    {
        if (samples.Length == 0) return Array.Empty<SearchTimingBreakdown>();
        var list = new List<SearchTimingBreakdown>(4)
        {
            SummarizeScope(null, samples)
        };
        foreach (SearchTimingScope scope in new[] { SearchTimingScope.Typed, SearchTimingScope.Internal, SearchTimingScope.Background })
        {
            var scoped = samples.Where(s => s.Scope == scope).ToArray();
            if (scoped.Length > 0)
                list.Add(SummarizeScope(scope, scoped));
        }
        return list.ToArray();
    }

    static SearchTimingBreakdown SummarizeScope(SearchTimingScope? scope, SearchTimingSample[] samples)
    {
        int completed = 0, cancelled = 0, failed = 0;
        var debounce = new List<double>(samples.Length);
        var launcher = new List<double>(samples.Length);
        var first = new List<double>(samples.Length);
        var localFirst = new List<double>(samples.Length);
        var complete = new List<double>(samples.Length);

        foreach (var sample in samples)
        {
            switch (sample.Outcome)
            {
                case SearchOutcome.Completed: completed++; break;
                case SearchOutcome.Cancelled: cancelled++; break;
                case SearchOutcome.Failed: failed++; break;
            }
            if (sample.Outcome == SearchOutcome.Failed) continue;
            debounce.Add(sample.DebounceMs);
            if (sample.LauncherMs is double l) launcher.Add(l);
            if (sample.FirstMs is double f) first.Add(f);
            if (sample.LocalFirstMs is double lf) localFirst.Add(lf);
            if (sample.CompleteMs is double c) complete.Add(c);
        }

        var (d50, d95) = Percentiles(debounce);
        var (l50, l95) = Percentiles(launcher);
        var (f50, f95) = Percentiles(first);
        var (lf50, lf95) = Percentiles(localFirst);
        var (c50, c95) = Percentiles(complete);

        return new(scope, samples.Length, completed, cancelled, failed,
            d50, d95, l50, l95, f50, f95, lf50, lf95, c50, c95);
    }

    static (double? P50, double? P95) Percentiles(List<double> values)
    {
        if (values.Count == 0) return (null, null);
        values.Sort();
        var sorted = values.ToArray();
        return (Percentile(sorted, .5), Percentile(sorted, .95));
    }

    static double? Percentile(double[] sorted, double q) =>
        sorted.Length == 0 ? null : sorted[Math.Clamp((int)Math.Ceiling(q * sorted.Length) - 1, 0, sorted.Length - 1)];

    static bool IsValidDuration(double value) => double.IsFinite(value) && value >= 0;

    static bool IsValidSample(SearchTimingSample? sample) =>
        sample is not null
        && Enum.IsDefined(sample.Scope)
        && Enum.IsDefined(sample.Outcome)
        && IsValidDuration(sample.DebounceMs)
        && (sample.LauncherMs is null || IsValidDuration(sample.LauncherMs.Value))
        && (sample.FirstMs is null || IsValidDuration(sample.FirstMs.Value))
        && (sample.LocalFirstMs is null || IsValidDuration(sample.LocalFirstMs.Value))
        && (sample.CompleteMs is null || IsValidDuration(sample.CompleteMs.Value))
        && (sample.Candidates is null || sample.Candidates >= 0);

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
