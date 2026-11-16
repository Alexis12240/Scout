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
        Notify(UiText.Get("Search.Failed"));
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
        static string Duration(double? value) => value.HasValue ? value.Value.ToString("F1") + " ms" : "sin muestra";
        string Label(SearchStage stage) => stage switch
        {
            SearchStage.Names => "Nombres (ejecución)", SearchStage.Lexical => "Texto (ejecución del lector)",
            SearchStage.Semantic => "Significado (preparación + inferencia + recuperación)",
            SearchStage.LexicalFirst => "Frase exacta disponible (sin esperar texto amplio)",
            SearchStage.Interactive => "Interactiva completa (incluye debounce y espera híbrida)",
            _ => "Actualización en segundo plano"
        };
        var lines = searchTelemetry.Snapshot().Stages.Select(s =>
            $"{Label(s.Stage)}: p50 {Duration(s.P50Milliseconds)} · p95 {Duration(s.P95Milliseconds)} · ventana {s.WindowSamples} completadas · canceladas {s.Cancelled} · fallidas {s.Failed} · candidatos última {s.LastCandidates?.ToString() ?? "—"}");
        return "Medición de esta sesión (ventana máxima 128 por vía; no certifica objetivos):\n" + string.Join("\n", lines) + "\n" + telemetryPersistence + "\n" + MediaCapabilitiesReport()+"\n"+ChangeJournalReport()+"\nReparaciones sin texto nuevo: "+(retainedRepairCount?.ToString()??UiText.TranslateLabel("Pendiente de muestreo"))+" · texto anterior conservado; se reintenta al cambiar archivo o extractor.";
    }
}
