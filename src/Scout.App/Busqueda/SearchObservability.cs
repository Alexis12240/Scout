using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using Scout.Core;

namespace Scout;

public partial class MainWindow
{
    readonly SearchTelemetry searchTelemetry = new();
    Task? activeSearchTelemetrySave;
    Task? searchTelemetryLoadTask;
    bool savingSearchTelemetry;
    int? retainedRepairCount;
    DateTime lastSearchTelemetrySave = DateTime.MinValue;
    StatusText telemetryPersistence = UiStrings.TelemetryNoSampleSaved;

    static string SearchTelemetryPath => Path.Combine(ScoutSettings.DataDirectory, "search-metrics-v1.json");

    Task LoadSearchTelemetryAsync() => searchTelemetryLoadTask ??= LoadSearchTelemetryCoreAsync();

    async Task LoadSearchTelemetryCoreAsync()
    {
        try
        {
            bool loaded = await Task.Run(() => searchTelemetry.LoadSnapshot(SearchTelemetryPath));
            if (loaded) telemetryPersistence = UiStrings.TelemetryLocalSaved;
        }
        catch { /* Keep in-memory telemetry even if historical file cannot be read. */ }
    }

    async Task<List<T>> MeasureSearch<T>(SearchStage stage, Func<Task<List<T>>> run)
    {
        var timer = Stopwatch.StartNew();
        try { var results = await run(); searchTelemetry.Record(stage, timer.Elapsed.TotalMilliseconds, results.Count); return results; }
        catch (OperationCanceledException) { searchTelemetry.Record(stage, timer.Elapsed.TotalMilliseconds, outcome: SearchOutcome.Cancelled); throw; }
        catch { searchTelemetry.Record(stage, timer.Elapsed.TotalMilliseconds, outcome: SearchOutcome.Failed); throw; }
    }

    void ReportSearchFailure(Exception error)
    {
        // Do not expose CLR exception prose in the launcher or store the query.
        NotifyFailure(UiText.Get(UiStrings.SearchFailed));
        var report=new {CapturedUtc=DateTimeOffset.UtcNow,Type=error.GetType().FullName,Parameter=(error as ArgumentException)?.ParamName,Stack=error.StackTrace};
        _=Task.Run(()=>
        {
            try{File.WriteAllText(Path.Combine(ScoutSettings.DataDirectory,"last-search-error.json"),System.Text.Json.JsonSerializer.Serialize(report));}
            catch(Exception failure)when(failure is IOException or UnauthorizedAccessException){}
        });
    }

    void SaveSearchTelemetry(bool force = false) => _ = SaveSearchTelemetryAsync(force);

    async Task SaveSearchTelemetryAsync(bool force = false)
    {
        if (savingSearchTelemetry || (!force && DateTime.UtcNow - lastSearchTelemetrySave < TimeSpan.FromSeconds(30))) return;
        await LoadSearchTelemetryAsync();
        if (savingSearchTelemetry) return;
        savingSearchTelemetry = true;
        lastSearchTelemetrySave = DateTime.UtcNow;
        var save = PersistAsync();
        activeSearchTelemetrySave = save;
        await save;

        async Task PersistAsync()
        {
            try
            {
                // Percentiles and serialization stay off the interface thread: this runs right
                // after a search is published, while its rows are still appearing.
                bool saved = await Task.Run(() =>
                {
                    var current = searchTelemetry.Snapshot();
                    if (current.Stages.Length == 0 && (current.History?.Length ?? 0) == 0) return false;
                    SearchTelemetry.SaveSnapshot(SearchTelemetryPath, current);
                    return true;
                });
                if (saved) telemetryPersistence = UiStrings.TelemetryLocalSaved;
            }
            catch { telemetryPersistence = UiStrings.TelemetryLocalSaveFailed; }
            finally { savingSearchTelemetry = false; }
        }
    }

    async Task SaveSearchTelemetryOnExitAsync()
    {
        if (activeSearchTelemetrySave is { } pending)
        {
            try { await pending; } catch { }
        }
        await SaveSearchTelemetryAsync(force: true);
    }

    string SearchObservabilityReport()
    {
        static string Duration(double? value) => value.HasValue ? value.Value.ToString("F1") + " ms" : UiText.Get(UiStrings.TelemetryNoSample);
        static string Pair(double? p50, double? p95) => p50.HasValue || p95.HasValue ? $"{Duration(p50)}/{Duration(p95)}" : UiText.Get(UiStrings.TelemetryNoSample);
        UiString Label(SearchStage stage) => stage switch
        {
            SearchStage.Names => UiStrings.TelemetryNames, SearchStage.Lexical => UiStrings.TelemetryLexical,
            SearchStage.Semantic => UiStrings.TelemetrySemantic,
            SearchStage.LexicalFirst => UiStrings.TelemetryLexicalFirst,
            SearchStage.Interactive => UiStrings.TelemetryInteractive,
            _ => UiStrings.TelemetryBackground
        };
        UiString ScopeLabel(SearchTimingScope? scope) => scope switch
        {
            SearchTimingScope.Typed => UiStrings.TelemetryScopeTyped,
            SearchTimingScope.Internal => UiStrings.TelemetryScopeInternal,
            SearchTimingScope.Background => UiStrings.TelemetryScopeBackground,
            _ => UiStrings.TelemetryScopeAll
        };

        // Counters keep the process culture, as before.
        var snapshot = searchTelemetry.ThisRun!.Snapshot();
        var saved = searchTelemetry.Snapshot();
        IEnumerable<string> Lines(SearchTelemetrySnapshot measured) => measured.Stages.Select(s =>
            UiText.Get(UiStrings.TelemetryStage,UiText.Get(Label(s.Stage)),Duration(s.P50Milliseconds),Duration(s.P95Milliseconds),s.WindowSamples.ToString(),s.Cancelled.ToString(),s.Failed.ToString(),s.LastCandidates?.ToString() ?? "—")
            + $" · p99/p99.9/max/jitter={Duration(s.P99Milliseconds)}/{Duration(s.P99_9Milliseconds)}/{Duration(s.MaxMilliseconds)}/{Duration(s.JitterMilliseconds)}");
        string breakdown = "";
        if (snapshot.Timings is { Length: > 0 } timings)
        {
            var rows = timings.Select(t => UiText.Get(
                UiStrings.TelemetryTimingRow,
                UiText.Get(ScopeLabel(t.Scope)),
                t.Samples.ToString(),
                t.Completed.ToString(),
                t.Cancelled.ToString(),
                Pair(t.DebounceP50Ms, t.DebounceP95Ms),
                Pair(t.LauncherP50Ms, t.LauncherP95Ms),
                Pair(t.FirstP50Ms, t.FirstP95Ms),
                Pair(t.LocalFirstP50Ms, t.LocalFirstP95Ms),
                Pair(t.CompleteP50Ms, t.CompleteP95Ms))
                + $" · complete p99/p99.9/max/jitter={Duration(t.CompleteP99Ms)}/{Duration(t.CompleteP99_9Ms)}/{Duration(t.CompleteMaxMs)}/{Duration(t.CompleteJitterMs)}");
            breakdown = UiText.Get(UiStrings.TelemetryTimingHeader) + string.Join("\n", rows);
        }
        string uiSummary = "";
        if (snapshot.Ui is { } ui)
        {
            string FormatBucket(string name, LatencyTailSummary? b) => b is null ? "" :
                $"\nUI {name} ({b.WindowSamples} muestras): p50={Duration(b.P50Ms)} · p95={Duration(b.P95Ms)} · p99={Duration(b.P99Ms)} · p99.9={Duration(b.P99_9Ms)} · max={Duration(b.MaxMs)} · jitter={Duration(b.JitterMs)} · picos >=50/250/1500ms={b.Lag50MsCount}/{b.Lag250MsCount}/{b.Stall1500MsCount}";
            uiSummary = FormatBucket("loop", ui.DispatcherLoop) + FormatBucket("show", ui.ShowWindow) + FormatBucket("paint", ui.ShowToPaint);
        }
        return UiText.Get(UiStrings.TelemetryHeader) + (snapshot.Stages.Length == 0 ? UiText.Get(UiStrings.TelemetryNoSample) : string.Join("\n", Lines(snapshot))) + breakdown + uiSummary
            + (saved.Stages.Length == 0 ? "" : "\n" + UiText.Get(UiStrings.TelemetrySavedHeader) + string.Join("\n", Lines(saved))) + "\n" + telemetryPersistence.Show() + "\n" + MediaCapabilitiesReport()+"\n"+ChangeJournalReport()+UiText.Get(UiStrings.TelemetryRepairs,retainedRepairCount?.ToString()??UiText.Get(UiStrings.PendingSample));
    }
}
