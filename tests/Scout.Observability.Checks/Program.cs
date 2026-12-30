using Scout.Core;
using System.Text.Json;

PerformanceLogChecks.Run();

var telemetry = new SearchTelemetry(3);
foreach(var time in new[]{10,20,30,40}) telemetry.Record(SearchStage.Lexical, time, 7);
telemetry.Record(SearchStage.Lexical, 1000, outcome:SearchOutcome.Cancelled);
telemetry.Record(SearchStage.Lexical, 2000, outcome:SearchOutcome.Failed);
var s=telemetry.Snapshot().Stages.Single();
if(s.WindowSamples!=3 || s.P50Milliseconds!=30 || s.P95Milliseconds!=40 || s.P99Milliseconds!=40 || s.P99_9Milliseconds!=40 || s.MaxMilliseconds!=40 || s.JitterMilliseconds!=10 || s.Samples!=6 || s.Cancelled!=1 || s.Failed!=1 || s.LastCandidates!=7)
    throw new Exception("Bounded percentiles and outcome accounting failed");

Parallel.For(0,1000,_=>telemetry.Record(SearchStage.Names,1));
if(telemetry.Snapshot().Stages.Single(x=>x.Stage==SearchStage.Names).Completed!=1000) throw new Exception("Concurrent counters lost");

// Separate DebounceMs, LauncherMs, FirstMs, LocalFirstMs and CompleteMs across scopes & outcomes.
telemetry.RecordTiming(SearchTimingScope.Typed, SearchOutcome.Cancelled, debounceMs: 120, launcherMs: 2, firstMs: 2, localFirstMs: null, completeMs: null, candidates: null);
telemetry.RecordTiming(SearchTimingScope.Typed, SearchOutcome.Completed, debounceMs: 100, launcherMs: 3, firstMs: 3, localFirstMs: 14, completeMs: 85, candidates: 9);
telemetry.RecordTiming(SearchTimingScope.Internal, SearchOutcome.Completed, debounceMs: 0, launcherMs: 1, firstMs: 1, localFirstMs: 9, completeMs: 40, candidates: 4);
telemetry.RecordTiming(SearchTimingScope.Typed, SearchOutcome.Completed, debounceMs: 80, launcherMs: 4, firstMs: 4, localFirstMs: 22, completeMs: 110, candidates: 12);
telemetry.RecordUiBeat(5);
telemetry.RecordUiBeat(65);
telemetry.RecordUiBeat(300);
telemetry.RecordUiBeat(1600);
telemetry.RecordShowWindow(12, 35);

var snap = telemetry.Snapshot();
if (snap.History is not { Length: 3 })
    throw new Exception("Timing history should stay bounded to windowSize=3");
var typed = snap.Timings?.SingleOrDefault(t => t.Scope == SearchTimingScope.Typed)
    ?? throw new Exception("Typed breakdown missing");
if (typed.Samples != 2 || typed.Completed != 2 || typed.DebounceP50Ms != 80 || typed.DebounceP95Ms != 100
    || typed.LauncherP50Ms != 3 || typed.LocalFirstP50Ms != 14 || typed.CompleteP50Ms != 85 || typed.CompleteP95Ms != 110
    || typed.CompleteP99Ms != 110 || typed.CompleteP99_9Ms != 110 || typed.CompleteMaxMs != 110 || typed.CompleteJitterMs != 25)
    throw new Exception("Separate stage percentiles failed");
if (snap.Ui?.DispatcherLoop is not { TotalSamples: 4, Lag50MsCount: 3, Lag250MsCount: 2, Stall1500MsCount: 1, MaxMs: 1600 }
    || snap.Ui.DispatcherLoop.JitterMs is not > 0
    || snap.Ui.ShowWindow is not { MaxMs: 12 } || snap.Ui.ShowToPaint is not { MaxMs: 35 })
    throw new Exception("UI responsiveness and show-window jitter/lag metrics failed");

var path=Path.Combine(Path.GetTempPath(),"scout-telemetry-"+Guid.NewGuid().ToString("N"),"metrics.json");
try
{
    SearchTelemetry.SaveSnapshot(path, snap);
    string json = File.ReadAllText(path);
    using var document=JsonDocument.Parse(json);
    if(document.RootElement.GetProperty("Version").GetInt32()!=1 || document.RootElement.GetProperty("Stages").GetArrayLength()!=2) throw new Exception("Persistence contract failed");
    if(Directory.GetFiles(Path.GetDirectoryName(path)!,"*.tmp").Length!=0) throw new Exception("Temporary output leaked");

    // Reload across restart and merge with new in-session samples without exceeding windowSize.
    var restarted = SearchTelemetry.LoadOrCreate(path, windowSize: 3);
    restarted.Record(SearchStage.Lexical, 50, 11);
    restarted.RecordTiming(SearchTimingScope.Background, SearchOutcome.Completed, debounceMs: 0, launcherMs: null, firstMs: 7, localFirstMs: 7, completeMs: 25, candidates: 3);
    var merged = restarted.Snapshot();
    var mergedLexical = merged.Stages.Single(x => x.Stage == SearchStage.Lexical);
    if (mergedLexical.Samples != 7 || mergedLexical.Completed != 5 || mergedLexical.WindowSamples != 3 || mergedLexical.P50Milliseconds != 40 || mergedLexical.P95Milliseconds != 50)
        throw new Exception("Cross-restart stage merge failed");
    if (merged.History is not { Length: 3 } || merged.History[^1].Scope != SearchTimingScope.Background || merged.History[^1].CompleteMs != 25)
        throw new Exception("Cross-restart timing history merge failed");
    if (merged.Ui?.DispatcherLoop is not { TotalSamples: 4, Lag50MsCount: 3, Lag250MsCount: 2, Stall1500MsCount: 1 } || merged.Ui.ShowToPaint is not { TotalSamples: 1 })
        throw new Exception("Cross-restart UI latency merge failed");

    // What earlier runs saved must not look like this run.
    var today = restarted.ThisRun!.Snapshot();
    if (today.Stages.Single() is not { Stage: SearchStage.Lexical, Samples: 1, P50Milliseconds: 50 } || today.History is not { Length: 1 } || today.Ui is not null)
        throw new Exception("Saved history leaked into this run's measurements");
    if (SearchTelemetry.LoadOrCreate(path, windowSize: 3).ThisRun!.Snapshot().Stages.Length != 0)
        throw new Exception("A run without searches must not report any");

    // Corrupt file must fail safe without throwing.
    File.WriteAllText(path, "{broken json");
    if (new SearchTelemetry(3).LoadSnapshot(path))
        throw new Exception("Corrupt telemetry snapshot should return false");
}
finally { if(Directory.Exists(Path.GetDirectoryName(path))) Directory.Delete(Path.GetDirectoryName(path)!,true); }
Console.WriteLine("PASS bounded percentiles, cancellation/error separation, concurrent counters, separate stage timings and cross-restart persistence");
