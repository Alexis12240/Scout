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
    double[]? RecentMilliseconds = null,
    double? P99Milliseconds = null,
    double? P99_9Milliseconds = null,
    double? MaxMilliseconds = null,
    double? JitterMilliseconds = null);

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
    double? CompleteP95Ms,
    double? LauncherP99Ms = null,
    double? LauncherJitterMs = null,
    double? LocalFirstP99Ms = null,
    double? LocalFirstJitterMs = null,
    double? CompleteP99Ms = null,
    double? CompleteP99_9Ms = null,
    double? CompleteMaxMs = null,
    double? CompleteJitterMs = null);

public sealed record LatencyTailSummary(
    long TotalSamples,
    int WindowSamples,
    double? P50Ms,
    double? P95Ms,
    double? P99Ms,
    double? P99_9Ms,
    double? MaxMs,
    double? JitterMs,
    long Lag50MsCount = 0,
    long Lag250MsCount = 0,
    long Stall1500MsCount = 0,
    double[]? RecentMilliseconds = null);

public sealed record UiLatencySnapshot(
    LatencyTailSummary? DispatcherLoop = null,
    LatencyTailSummary? ShowWindow = null,
    LatencyTailSummary? ShowToPaint = null);

public sealed record SearchTelemetrySnapshot(
    int Version,
    DateTimeOffset CapturedUtc,
    SearchStageSummary[] Stages,
    SearchTimingBreakdown[]? Timings = null,
    SearchTimingSample[]? History = null,
    UiLatencySnapshot? Ui = null);

/// <summary>Bounded timings and counts only. No queries, paths, snippets or profile secrets.</summary>
public sealed class SearchTelemetry
{
    readonly object sync = new();
    readonly Dictionary<SearchStage, Bucket> stages = new();
    readonly Queue<SearchTimingSample> history = new();
    readonly UiBucket dispatcherLoop = new();
    readonly UiBucket showWindow = new();
    readonly UiBucket showToPaint = new();
    readonly int capacity;

    /// <summary>Only what was measured since this run began. The outer telemetry also carries what earlier
    /// runs saved, from other versions too, so a slow week long gone would still look like today.</summary>
    public SearchTelemetry? ThisRun { get; }

    sealed class Bucket
    {
        public long Samples, Completed, Cancelled, Failed;
        public int? LastCandidates;
        public readonly Queue<double> Successful = new();
    }

    sealed class UiBucket
    {
        public long TotalSamples, Lag50Ms, Lag250Ms, Stall1500Ms;
        public readonly Queue<double> Recent = new();
    }

    public SearchTelemetry(int windowSize = 512) : this(windowSize, separateRun: true) { }

    SearchTelemetry(int windowSize, bool separateRun)
    {
        if (windowSize is < 1 or > 4096) throw new ArgumentOutOfRangeException(nameof(windowSize));
        capacity = windowSize;
        if (separateRun) ThisRun = new(windowSize, separateRun: false);
    }

    public void Record(SearchStage stage, double milliseconds, int? candidates = null, SearchOutcome outcome = SearchOutcome.Completed)
    {
        if (!Enum.IsDefined(stage) || !Enum.IsDefined(outcome)) throw new ArgumentOutOfRangeException(nameof(stage));
        if (!double.IsFinite(milliseconds) || milliseconds < 0 || candidates < 0) throw new ArgumentOutOfRangeException(nameof(milliseconds));
        if (ThisRun is not null)
        {
            ThisRun.Record(stage, milliseconds, candidates, outcome);
            // The whole search has its own line, with all its moments.
            if (stage is not (SearchStage.Interactive or SearchStage.Background))
                PerformanceLog.Add("search-stage", stage.ToString(), milliseconds, outcome.ToString(), ("found", candidates));
        }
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

        if (ThisRun is not null)
        {
            ThisRun.RecordTiming(scope, outcome, debounceMs, launcherMs, firstMs, localFirstMs, completeMs, candidates, sample.TimestampUtc);
            PerformanceLog.Add("search", scope.ToString(), completeMs, outcome.ToString(),
                ("wait", debounceMs), ("launcher", launcherMs), ("first", firstMs), ("local", localFirstMs), ("found", candidates));
        }
        lock (sync)
        {
            history.Enqueue(sample);
            while (history.Count > capacity) history.Dequeue();
        }
    }

    /// <summary>Records a UI dispatcher responsiveness probe latency and updates micro-lag/stall counters.</summary>
    public void RecordUiBeat(double milliseconds)
    {
        ThisRun?.RecordUiBeat(milliseconds);
        RecordUiSample(dispatcherLoop, milliseconds, countHistogram: true);
    }

    /// <summary>Records synchronous <c>ShowScout</c> latency and optional time until first painted frame.</summary>
    public void RecordShowWindow(double showMs, double? paintMs = null)
    {
        ThisRun?.RecordShowWindow(showMs, paintMs);
        RecordUiSample(showWindow, showMs, countHistogram: true);
        if (paintMs is double p) RecordUiSample(showToPaint, p, countHistogram: true);
    }

    void RecordUiSample(UiBucket bucket, double milliseconds, bool countHistogram)
    {
        if (!IsValidDuration(milliseconds)) return;
        lock (sync)
        {
            bucket.TotalSamples++;
            if (countHistogram)
            {
                if (milliseconds >= 50) bucket.Lag50Ms++;
                if (milliseconds >= 250) bucket.Lag250Ms++;
                if (milliseconds >= 1500) bucket.Stall1500Ms++;
            }
            bucket.Recent.Enqueue(milliseconds);
            while (bucket.Recent.Count > capacity) bucket.Recent.Dequeue();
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

            MergeUiBucket(dispatcherLoop, loaded.Ui?.DispatcherLoop);
            MergeUiBucket(showWindow, loaded.Ui?.ShowWindow);
            MergeUiBucket(showToPaint, loaded.Ui?.ShowToPaint);
        }
        return true;
    }

    void MergeUiBucket(UiBucket bucket, LatencyTailSummary? loaded)
    {
        if (loaded is null || loaded.TotalSamples < 0) return;
        bucket.TotalSamples = checked(bucket.TotalSamples + loaded.TotalSamples);
        bucket.Lag50Ms = checked(bucket.Lag50Ms + Math.Max(0, loaded.Lag50MsCount));
        bucket.Lag250Ms = checked(bucket.Lag250Ms + Math.Max(0, loaded.Lag250MsCount));
        bucket.Stall1500Ms = checked(bucket.Stall1500Ms + Math.Max(0, loaded.Stall1500MsCount));
        if (loaded.RecentMilliseconds is { Length: > 0 } prior)
        {
            var current = bucket.Recent.ToArray();
            bucket.Recent.Clear();
            var combined = prior.Where(IsValidDuration).Concat(current).ToArray();
            int skip = Math.Max(0, combined.Length - capacity);
            for (int i = skip; i < combined.Length; i++)
                bucket.Recent.Enqueue(combined[i]);
        }
    }

    public static SearchTelemetry LoadOrCreate(string path, int windowSize = 512)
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
                var stats = SummarizeTail(recent);
                return new SearchStageSummary(
                    p.Key,
                    b.Samples,
                    b.Completed,
                    b.Cancelled,
                    b.Failed,
                    recent.Length,
                    stats.P50,
                    stats.P95,
                    b.LastCandidates,
                    recent,
                    stats.P99,
                    stats.P99_9,
                    stats.Max,
                    stats.Jitter);
            }).ToArray();

            var historyArray = history.ToArray();
            var breakdowns = BuildBreakdowns(historyArray);
            var ui = BuildUiSnapshot();

            return new(1, DateTimeOffset.UtcNow, stageSummaries, breakdowns, historyArray, ui);
        }
    }

    UiLatencySnapshot? BuildUiSnapshot()
    {
        if (dispatcherLoop.TotalSamples == 0 && showWindow.TotalSamples == 0 && showToPaint.TotalSamples == 0)
            return null;
        return new(
            SummarizeUiBucket(dispatcherLoop),
            SummarizeUiBucket(showWindow),
            SummarizeUiBucket(showToPaint));
    }

    static LatencyTailSummary? SummarizeUiBucket(UiBucket bucket)
    {
        if (bucket.TotalSamples == 0 && bucket.Recent.Count == 0) return null;
        var recent = bucket.Recent.ToArray();
        var stats = SummarizeTail(recent);
        return new(
            bucket.TotalSamples,
            recent.Length,
            stats.P50,
            stats.P95,
            stats.P99,
            stats.P99_9,
            stats.Max,
            stats.Jitter,
            bucket.Lag50Ms,
            bucket.Lag250Ms,
            bucket.Stall1500Ms,
            recent);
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

        var ds = SummarizeTail(debounce);
        var ls = SummarizeTail(launcher);
        var fs = SummarizeTail(first);
        var lfs = SummarizeTail(localFirst);
        var cs = SummarizeTail(complete);

        return new(scope, samples.Length, completed, cancelled, failed,
            ds.P50, ds.P95, ls.P50, ls.P95, fs.P50, fs.P95, lfs.P50, lfs.P95, cs.P50, cs.P95,
            ls.P99, ls.Jitter, lfs.P99, lfs.Jitter, cs.P99, cs.P99_9, cs.Max, cs.Jitter);
    }

    static (double? P50, double? P95, double? P99, double? P99_9, double? Max, double? Jitter) SummarizeTail(IReadOnlyList<double> arrivalOrder)
    {
        if (arrivalOrder.Count == 0) return (null, null, null, null, null, null);
        double[] sorted = [.. arrivalOrder];
        Array.Sort(sorted);
        double jitterSum = 0;
        for (int i = 1; i < arrivalOrder.Count; i++)
            jitterSum += Math.Abs(arrivalOrder[i] - arrivalOrder[i - 1]);
        double jitter = arrivalOrder.Count > 1 ? jitterSum / (arrivalOrder.Count - 1) : 0;
        return (
            Percentile(sorted, .5),
            Percentile(sorted, .95),
            Percentile(sorted, .99),
            Percentile(sorted, .999),
            sorted[^1],
            jitter);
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
