namespace Scout.Core;

public enum HealthLevel { Ok, Working, Attention }

/// <summary>One area of Scout in plain words, with an optional one-click action.</summary>
public sealed record HealthRow(string Area, HealthLevel Level, string Text, string? Action = null);

/// <summary>What the status page knows, gathered by the app.</summary>
public sealed record HealthFacts(
    bool IndexReady, long Files, long FilesPending,
    bool SemanticEnabled, bool SemanticRunning, bool SemanticFailed, int? MeaningCurrent, int? MeaningTotal,
    int PendingUnits, int DoneLastHour,
    string? EngineDevice, bool EngineOnGpu,
    bool SpeechEnabled, string? SpeechModel, bool SpeechOnGpu, CatalogModel? SpeechRecommended, long? SpeechDownloadDone,
    IReadOnlyList<(string Origin, int Count)> FailuresLastHour, IReadOnlyList<UiStall> StallsLastHour,
    int? NamesPending = null);

public static class ScoutHealth
{
    public const string DownloadSpeechModel = "download-speech-model";

    /// <summary>The verdict and one row per area. Attention means the user should look; Working
    /// means progress is being made; Ok means nothing is pending in that area.</summary>
    public static (HealthLevel Overall, string Headline, IReadOnlyList<HealthRow> Rows) Evaluate(HealthFacts f, string? language)
    {
        string T(UiString text, params object[] args) => ScoutLocalization.Get(text, language, args);
        var rows = new List<HealthRow>();

        rows.Add(!f.IndexReady
            ? new(T(UiStrings.HealthFiles), HealthLevel.Working, T(UiStrings.HealthFilesPreparing))
            : f.FilesPending > 0
                ? new(T(UiStrings.HealthFiles), HealthLevel.Working, T(UiStrings.HealthFilesReading, f.Files.ToString("N0"), f.FilesPending.ToString("N0")))
                : new(T(UiStrings.HealthFiles), HealthLevel.Ok, T(UiStrings.HealthFilesReady, f.Files.ToString("N0"))));

        if (!f.SemanticEnabled)
            rows.Add(new(T(UiStrings.HealthMeaning), HealthLevel.Attention, T(UiStrings.HealthMeaningOff)));
        else if (f.SemanticFailed && !f.SemanticRunning)
            rows.Add(new(T(UiStrings.HealthMeaning), HealthLevel.Attention, T(UiStrings.HealthMeaningFailed)));
        else if (f.PendingUnits > 0)
        {
            string pace = f.DoneLastHour > 0
                ? T(UiStrings.HealthPace, f.DoneLastHour.ToString("N0"), Personalization.Duration(f.PendingUnits / (double)f.DoneLastHour * 3600))
                : T(f.SemanticRunning ? UiStrings.HealthPaceStarting : UiStrings.HealthPaceWaiting);
            rows.Add(new(T(UiStrings.HealthMeaning), f.SemanticRunning || f.DoneLastHour > 0 ? HealthLevel.Working : HealthLevel.Attention,
                T(UiStrings.HealthMeaningPending, f.PendingUnits.ToString("N0")) + " " + pace));
        }
        else if (f.NamesPending > 0)
            rows.Add(new(T(UiStrings.HealthMeaning), HealthLevel.Working, T(UiStrings.HealthMeaningNames, f.NamesPending.Value.ToString("N0"))));
        else rows.Add(new(T(UiStrings.HealthMeaning), HealthLevel.Ok, T(f.NamesPending is 0 ? UiStrings.HealthMeaningAllReady : UiStrings.HealthMeaningReady)));

        rows.Add(f.EngineDevice is null
            ? new(T(UiStrings.HealthEngine), f.SemanticEnabled ? HealthLevel.Working : HealthLevel.Ok, T(UiStrings.HealthEngineIdle))
            : new(T(UiStrings.HealthEngine), HealthLevel.Ok, T(f.EngineOnGpu ? UiStrings.HealthEngineGpu : UiStrings.HealthEngineCpu, f.EngineDevice)));

        if (f.SpeechEnabled)
        {
            string model = f.SpeechModel ?? "—";
            if (f.SpeechDownloadDone is long done && f.SpeechRecommended is { } downloading)
                rows.Add(new(T(UiStrings.HealthSpeech), HealthLevel.Working, T(UiStrings.HealthSpeechDownloading, downloading.Name, Percent(done, downloading.Bytes))));
            else if (f.SpeechRecommended is { } better)
                rows.Add(new(T(UiStrings.HealthSpeech), HealthLevel.Attention,
                    T(UiStrings.HealthSpeechBetter, model, better.Name, (better.Bytes / 1048576d).ToString("N0")), DownloadSpeechModel));
            else rows.Add(new(T(UiStrings.HealthSpeech), HealthLevel.Ok, T(f.SpeechOnGpu ? UiStrings.HealthSpeechGpu : UiStrings.HealthSpeechCpu, model)));
        }

        int failures = f.FailuresLastHour.Sum(x => x.Count);
        if (failures > 0)
            rows.Add(new(T(UiStrings.HealthProblems), HealthLevel.Attention,
                T(UiStrings.HealthFailures, failures, string.Join(", ", f.FailuresLastHour.OrderByDescending(x => x.Count).Select(x => x.Origin).Take(3)))));
        if (f.StallsLastHour.Count > 0)
        {
            var worst = f.StallsLastHour.MaxBy(s => s.Duration)!;
            rows.Add(new(T(UiStrings.HealthResponsiveness), HealthLevel.Attention,
                T(UiStrings.HealthStalls, f.StallsLastHour.Count, worst.Duration.TotalSeconds.ToString("F1"), worst.StartedLocal.ToString("t"))));
        }
        else rows.Add(new(T(UiStrings.HealthResponsiveness), HealthLevel.Ok, T(UiStrings.HealthNoStalls)));

        var overall = rows.Any(r => r.Level == HealthLevel.Attention) ? HealthLevel.Attention
            : rows.Any(r => r.Level == HealthLevel.Working) ? HealthLevel.Working : HealthLevel.Ok;
        string headline = T(overall switch { HealthLevel.Attention => UiStrings.HealthAttention, HealthLevel.Working => UiStrings.HealthWorking, _ => UiStrings.HealthOk });
        return (overall, headline, rows);
    }

    static string Percent(long done, long total) => (total <= 0 ? 0 : Math.Min(100d, Math.Round(done * 100d / total))).ToString("N0");
}

/// <summary>A period in which the window could not process input or paint.</summary>
public sealed record UiStall(DateTime StartedLocal, TimeSpan Duration);

/// <summary>
/// Measures how late the window's message loop runs a posted no-op. A late beat longer than
/// <see cref="Threshold"/> is a stall the user saw as a frozen window; the last ones are kept
/// in memory for the status page. Pure: the app supplies the probe times.
/// </summary>
public sealed class UiStallMonitor(TimeSpan? threshold = null, int capacity = 64)
{
    readonly object gate = new();
    readonly Queue<UiStall> stalls = new();
    public TimeSpan Threshold { get; } = threshold ?? TimeSpan.FromSeconds(1.5);

    /// <summary>Records a beat posted at <paramref name="posted"/> that ran at <paramref name="ran"/>.
    /// Returns the stall when it was one.</summary>
    public UiStall? Observe(DateTime posted, DateTime ran)
    {
        var late = ran - posted;
        if (late < Threshold) return null;
        var stall = new UiStall(posted, late);
        lock (gate) { stalls.Enqueue(stall); while (stalls.Count > capacity) stalls.Dequeue(); }
        return stall;
    }

    public IReadOnlyList<UiStall> Since(DateTime local) { lock (gate) return stalls.Where(s => s.StartedLocal >= local).ToArray(); }
}

/// <summary>One instruction-pointer sample captured while the UI message loop was stalled.</summary>
public readonly record struct UiStallSample(long ElapsedMs, string? ModulePath, ulong Offset);

/// <summary>
/// Formats UI stall thread samples into a bounded, privacy-safe stack summary.
/// Strips directory paths down to bare module filenames so local paths never reach logs.
/// </summary>
public static class UiStallSampleFormatter
{
    public const int MaxSamples = 8;

    public static string SanitizeModuleName(string? modulePath)
    {
        if (string.IsNullOrWhiteSpace(modulePath)) return "unmapped";
        int lastSlash = modulePath.LastIndexOfAny(['\\', '/']);
        string raw = lastSlash >= 0 ? modulePath[(lastSlash + 1)..] : modulePath;
        if (raw.Length == 0) return "unmapped";
        Span<char> clean = stackalloc char[Math.Min(raw.Length, 64)];
        int length = 0;
        foreach (char c in raw)
        {
            if (length == clean.Length) break;
            if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c is '.' or '_' or '-')
                clean[length++] = c;
        }
        return length == 0 ? "unmapped" : new string(clean[..length]);
    }

    public static string? Format(uint osThreadId, IReadOnlyList<UiStallSample> samples)
    {
        if (samples.Count == 0) return null;
        int count = Math.Min(samples.Count, MaxSamples);
        var builder = new System.Text.StringBuilder(count * 40 + 48);
        builder.Append("ui-stall samples (os-tid=").Append(osThreadId).Append("):");
        for (int i = 0; i < count; i++)
        {
            var sample = samples[i];
            string module = SanitizeModuleName(sample.ModulePath);
            builder.Append('\n')
                .Append('+')
                .Append(Math.Max(0L, sample.ElapsedMs))
                .Append("ms ip=")
                .Append(module)
                .Append("+0x")
                .Append(sample.Offset.ToString("X"));
        }
        return builder.ToString();
    }
}

