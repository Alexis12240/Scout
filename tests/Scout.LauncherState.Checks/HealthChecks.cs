using Scout.Core;

/// <summary>The status page answers "is everything all right?" in one sentence and one row
/// per area, and offers a one-click action where something can be improved.</summary>
static class HealthChecks
{
    static HealthFacts Healthy() => new(
        IndexReady: true, Files: 62217, FilesPending: 0,
        SemanticEnabled: true, SemanticRunning: false, SemanticFailed: false, MeaningCurrent: 100, MeaningTotal: 100,
        PendingUnits: 0, DoneLastHour: 0,
        EngineDevice: "NVIDIA GeForce RTX 3060 Laptop GPU", EngineOnGpu: true,
        SpeechEnabled: true, SpeechModel: "Whisper large v3 turbo", SpeechOnGpu: true, SpeechRecommended: null, SpeechDownloadDone: null,
        FailuresLastHour: [], StallsLastHour: []);

    public static void Run(Action<bool, string> check)
    {
        var ok = ScoutHealth.Evaluate(Healthy(), "es-MX");
        check(ok.Overall == HealthLevel.Ok && ok.Headline == "Todo funciona y está al día." && ok.Rows.All(r => r.Level == HealthLevel.Ok && r.Action is null),
            "with nothing pending and nothing failing the verdict says everything is up to date");

        var indexing = ScoutHealth.Evaluate(Healthy() with { SemanticRunning = true, PendingUnits = 53566, DoneLastHour = 353 }, "es-MX");
        var meaning = indexing.Rows.Single(r => r.Area == "Búsqueda por significado");
        check(indexing.Overall == HealthLevel.Working && (meaning.Text.Contains("53,566") || meaning.Text.Contains("53.566")),
            "a large backlog being processed reads as working, with the pending count");
        check(meaning.Text.Contains("353") && meaning.Text.Contains("restantes"), "the backlog row states the last hour's pace and the time left at that pace");

        var stalled = ScoutHealth.Evaluate(Healthy() with { PendingUnits = 400, DoneLastHour = 0, SemanticRunning = false }, "es-MX");
        check(stalled.Overall == HealthLevel.Attention, "pending work with no progress in the last hour asks for attention");

        var better = ModelCatalog.Find("whisper-large-v3-turbo-q5_0")!;
        var upgrade = ScoutHealth.Evaluate(Healthy() with { SpeechModel = "Whisper base", SpeechOnGpu = false, SpeechRecommended = better }, "es-MX");
        var speech = upgrade.Rows.Single(r => r.Area == "Transcripción de audio y vídeo");
        check(speech.Action == ScoutHealth.DownloadSpeechModel && speech.Text.Contains("Whisper large v3 turbo") && speech.Text.Contains("547"),
            "a better speech model for this computer is offered as a one-click download with its size");
        var downloading = ScoutHealth.Evaluate(Healthy() with { SpeechRecommended = better, SpeechDownloadDone = better.Bytes / 2 }, "es-MX");
        check(downloading.Rows.Single(r => r.Area == "Transcripción de audio y vídeo") is { Level: HealthLevel.Working, Action: null } row && row.Text.Contains("50"),
            "while it downloads the row shows its progress instead of the button");

        var problems = ScoutHealth.Evaluate(Healthy() with
        {
            FailuresLastHour = [("semantic-unit", 3)],
            StallsLastHour = [new UiStall(new DateTime(2026, 11, 28, 2, 44, 0), TimeSpan.FromSeconds(4.2))]
        }, "en-US");
        check(problems.Overall == HealthLevel.Attention && problems.Headline == "Something is worth a look."
            && problems.Rows.Any(r => r.Area == "Recent errors" && r.Text.StartsWith("3 in the last hour"))
            && problems.Rows.Any(r => r.Area == "Window responsiveness" && r.Text.Contains("4.2 s")),
            "recent errors and window freezes are named with their counts, the longest freeze and its time");

        var monitor = new UiStallMonitor(TimeSpan.FromSeconds(1.5), capacity: 2);
        var start = new DateTime(2026, 11, 28, 3, 0, 0);
        check(monitor.Observe(start, start.AddMilliseconds(80)) is null, "a beat run on time is not a freeze");
        check(monitor.Observe(start, start.AddSeconds(3)) is { Duration.TotalSeconds: 3 }, "a beat three seconds late is recorded as a freeze");
        monitor.Observe(start.AddMinutes(1), start.AddMinutes(1).AddSeconds(2)); monitor.Observe(start.AddMinutes(2), start.AddMinutes(2).AddSeconds(2));
        check(monitor.Since(start).Count == 2 && monitor.Since(start.AddMinutes(2)).Count == 1, "freezes are kept bounded and can be asked for since a time");
    }
}
