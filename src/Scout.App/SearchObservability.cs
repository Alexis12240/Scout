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
    bool savingSearchTelemetry;
    int? retainedRepairCount;
    DateTime lastSearchTelemetrySave = DateTime.MinValue;
    string telemetryPersistence = "Aún sin guardar muestra";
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
        Notify(UiText.Get(UiStrings.SearchFailed));
        var report=new {CapturedUtc=DateTimeOffset.UtcNow,Type=error.GetType().FullName,Parameter=(error as ArgumentException)?.ParamName,Stack=error.StackTrace};
        _=Task.Run(()=>
        {
            try{File.WriteAllText(Path.Combine(ScoutSettings.DataDirectory,"last-search-error.json"),System.Text.Json.JsonSerializer.Serialize(report));}
            catch(Exception failure)when(failure is IOException or UnauthorizedAccessException){}
        });
    }
    void SaveSearchTelemetry(bool force = false)
    {
        if (savingSearchTelemetry || !force && DateTime.UtcNow - lastSearchTelemetrySave < TimeSpan.FromSeconds(30)) return;
        var snapshot = searchTelemetry.Snapshot();
        if (snapshot.Stages.Length == 0) return;
        savingSearchTelemetry = true; lastSearchTelemetrySave = DateTime.UtcNow;
        _ = Persist();
        async Task Persist()
        {
            try
            {
                await Task.Run(() => SearchTelemetry.SaveSnapshot(Path.Combine(ScoutSettings.DataDirectory, "search-metrics-v1.json"), snapshot));
                telemetryPersistence = "Agregados locales guardados · sin consultas, rutas ni extractos";
            }
            catch { telemetryPersistence = "No se pudieron guardar los agregados; muestra en memoria disponible"; }
            finally { savingSearchTelemetry = false; }
        }
    }
    string SearchObservabilityReport()
    {
        static string Duration(double? value) => value.HasValue ? value.Value.ToString("F1") + " ms" : UiText.Get(UiStrings.TelemetryNoSample);
        UiString Label(SearchStage stage) => stage switch
        {
            SearchStage.Names => UiStrings.TelemetryNames, SearchStage.Lexical => UiStrings.TelemetryLexical,
            SearchStage.Semantic => UiStrings.TelemetrySemantic,
            SearchStage.LexicalFirst => UiStrings.TelemetryLexicalFirst,
            SearchStage.Interactive => UiStrings.TelemetryInteractive,
            _ => UiStrings.TelemetryBackground
        };
        // Counters keep the process culture, as before.
        var lines = searchTelemetry.Snapshot().Stages.Select(s =>
            UiText.Get(UiStrings.TelemetryStage,UiText.Get(Label(s.Stage)),Duration(s.P50Milliseconds),Duration(s.P95Milliseconds),s.WindowSamples.ToString(),s.Cancelled.ToString(),s.Failed.ToString(),s.LastCandidates?.ToString() ?? "—"));
        return UiText.Get(UiStrings.TelemetryHeader) + string.Join("\n", lines) + "\n" + telemetryPersistence + "\n" + MediaCapabilitiesReport()+"\n"+ChangeJournalReport()+UiText.Get(UiStrings.TelemetryRepairs,retainedRepairCount?.ToString()??UiText.Get(UiStrings.PendingSample));
    }
}
