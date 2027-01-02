using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Scout.Observability.Checks")]

namespace Scout.Core;

/// <summary>
/// What Scout measures of itself while it is used, one line per event, kept on this computer until the user hands it over.
/// It is private by its shape: a name and at most two fixed words chosen in the code, and everything else is a number. Never
/// what was written, said, opened or found. Off until the launcher turns it on, so helper processes and tests write nothing.
/// </summary>
public static class PerformanceLog
{
    public const string FolderName = "rendimiento";
    public const long MaxFileBytes = 4 * 1024 * 1024;
    /// <summary>With <see cref="MaxFileBytes"/>, the most it can take on the disk.</summary>
    public const int MaxFiles = 10;
    public const int DaysKept = 14;
    /// <summary>Something that repeats without end must not push the rest of the day out.</summary>
    public const int MaxPerHour = 1200;
    static readonly TimeSpan WriteEvery = TimeSpan.FromSeconds(10);
    const int WriteAt = 200;

    static readonly object gate = new(), files = new();
    static readonly Dictionary<string, (long Hour, int Seen)> counts = new(StringComparer.Ordinal);
    static readonly string run = Guid.NewGuid().ToString("N")[..8];
    static List<string> waiting = [];
    static Timer? timer;
    static string? directory;
    /// <summary>When the computer slept, by the clock of the measures. The last one has no end while it sleeps.</summary>
    static readonly List<(long Began, long Ended)> sleeps = [];
    const int SleepsKept = 64;

    public static bool On { get { lock (gate) return directory is not null; } }

    /// <summary>From now on, what is measured is kept under this profile.</summary>
    public static void Start(string dataDirectory)
    {
        lock (gate)
        {
            directory = Path.Combine(dataDirectory, FolderName);
            timer ??= new Timer(static _ => Flush(), null, Timeout.Infinite, Timeout.Infinite);
        }
    }

    /// <summary>Writes what was waiting and stops.</summary>
    public static void Stop()
    {
        Flush();
        lock (gate)
        {
            directory = null;
            timer?.Dispose();
            timer = null;
            waiting = [];
            counts.Clear();
            sleeps.Clear();
        }
    }

    /// <summary>The computer goes to sleep, or wakes up. What was being measured goes on counting meanwhile, and those
    /// hours are nobody's wait: <see cref="Add"/> takes them away. Windows may say the same twice.</summary>
    public static void Sleep(bool begins)
    {
        lock (gate)
        {
            bool asleep = sleeps.Count > 0 && sleeps[^1].Ended == long.MaxValue;
            if (begins == asleep) return;
            long now = Stopwatch.GetTimestamp();
            if (!begins) sleeps[^1] = (sleeps[^1].Began, now);
            else
            {
                if (sleeps.Count == SleepsKept) sleeps.RemoveAt(0);
                sleeps.Add((now, long.MaxValue));
            }
        }
        Add("sleep", begins ? "begins" : "ends");
    }

    /// <summary>How much of the last milliseconds the computer was asleep.</summary>
    public static double Slept(double ms)
    {
        if (!(ms > 0) || !double.IsFinite(ms)) return 0;
        long now = Stopwatch.GetTimestamp();
        double since = now - ms * Stopwatch.Frequency / 1000, slept = 0;
        lock (gate)
            foreach (var (began, ended) in sleeps) slept += Math.Max(0, Math.Min(ended, now) - Math.Max(began, since));
        return Math.Min(ms, slept * 1000 / Stopwatch.Frequency);
    }

    /// <param name="what">What happened, a fixed word.</param>
    /// <param name="kind">Which one, a fixed word: never something the user wrote or a name of theirs.</param>
    /// <param name="ms">How long it took until now. The time the computer slept meanwhile is taken away and told apart.</param>
    /// <param name="detail">Another fixed word.</param>
    public static void Add(string what, string? kind = null, double? ms = null, string? detail = null, params ReadOnlySpan<(string Name, double? Value)> numbers)
    {
        if (!On) return;
        double slept = ms is { } whole ? Slept(whole) : 0;
        if (slept > 0)
        {
            ms -= slept;
            numbers = new (string, double?)[] { ("asleep", slept) }.Concat(numbers.ToArray()).ToArray();
        }
        var now = DateTimeOffset.Now;
        lock (gate)
        {
            if (directory is null) return;
            long hour = now.ToUnixTimeSeconds() / 3600;
            var (since, seen) = counts.GetValueOrDefault(what);
            if (since != hour)
            {
                if (seen > MaxPerHour) waiting.Add(Line(now, "left-out", what, null, null, [("count", seen - MaxPerHour)]));
                (since, seen) = (hour, 0);
            }
            counts[what] = (since, ++seen);
            if (seen > MaxPerHour) return;
            bool first = waiting.Count == 0;
            waiting.Add(Line(now, what, kind, ms, detail, numbers));
            if (waiting.Count >= WriteAt) timer?.Change(TimeSpan.Zero, Timeout.InfiniteTimeSpan);
            // Only once something waits: with Scout at rest nothing wakes the disk.
            else if (first) timer?.Change(WriteEvery, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>Tells how long it took when it is let go.</summary>
    public static Timing Time(string what, string kind, string? detail = null) => new(what, kind, detail);

    public readonly struct Timing(string what, string kind, string? detail) : IDisposable
    {
        readonly long since = Stopwatch.GetTimestamp();
        public void Dispose() => Add(what, kind, Stopwatch.GetElapsedTime(since).TotalMilliseconds, detail);
    }

    static string Line(DateTimeOffset at, string what, string? kind, double? ms, string? detail, ReadOnlySpan<(string Name, double? Value)> numbers)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("t", at.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz", CultureInfo.InvariantCulture));
            json.WriteString("run", run);
            json.WriteString("what", DiagnosticEventLog.SanitizeToken(what));
            if (kind is not null) json.WriteString("kind", DiagnosticEventLog.SanitizeToken(kind));
            if (detail is not null) json.WriteString("detail", DiagnosticEventLog.SanitizeToken(detail));
            if (ms is { } took && double.IsFinite(took)) json.WriteNumber("ms", Math.Round(took, 1));
            foreach (var (name, value) in numbers)
                if (value is { } number && double.IsFinite(number)) json.WriteNumber(name, Math.Round(number, 3));
            json.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    /// <summary>Writes now what was waiting. Safe while closing or failing: it never raises.</summary>
    public static void Flush()
    {
        // Taken in order: two writers must not swap their lines.
        lock (files)
        {
            List<string> lines;
            string target;
            lock (gate)
            {
                if (directory is null || waiting.Count == 0) return;
                (lines, waiting, target) = (waiting, [], directory);
            }
            try { Write(target, lines, DateTime.Now); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException) { }
        }
    }

    internal static void Write(string folder, IReadOnlyList<string> lines, DateTime now)
    {
        Directory.CreateDirectory(folder);
        byte[] bytes = Encoding.UTF8.GetBytes(string.Join('\n', lines) + "\n");
        string day = now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        int part = 1;
        foreach (var file in Files(folder))
            if (file.Name.StartsWith(day, StringComparison.Ordinal) && Part(file.Name) is var found && found >= part)
                part = file.Length + bytes.Length > MaxFileBytes ? found + 1 : found;
        string path = Path.Combine(folder, $"{day}-{part:000}.jsonl");
        bool added = !File.Exists(path);
        using (var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) stream.Write(bytes);
        if (added) Clean(folder, now);
    }

    static int Part(string name) => name.Length >= 14 && int.TryParse(name.AsSpan(11, 3), NumberStyles.None, CultureInfo.InvariantCulture, out int part) ? part : 0;

    static FileInfo[] Files(string folder) => Directory.Exists(folder)
        ? [.. new DirectoryInfo(folder).GetFiles("????-??-??-???.jsonl").OrderBy(file => file.Name, StringComparer.Ordinal)] : [];

    static void Clean(string folder, DateTime now)
    {
        var all = Files(folder);
        string oldest = now.AddDays(-DaysKept).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        for (int i = 0; i < all.Length; i++)
            if (i < all.Length - MaxFiles || string.CompareOrdinal(all[i].Name, oldest) < 0) all[i].Delete();
    }

    /// <summary>Everything measured, in one file to hand over. Next to it go the two records of failures Scout already kept,
    /// without folders or names of programs.</summary>
    public static void Export(string dataDirectory, string zip, string summary)
    {
        Flush();
        string half = zip + ".part";
        try
        {
            using (var archive = new ZipArchive(File.Create(half), ZipArchiveMode.Create))
            {
                Put(archive, "resumen.txt", summary);
                foreach (var file in Files(Path.Combine(dataDirectory, FolderName))) Put(archive, FolderName + "/" + file.Name, Read(file.FullName));
                foreach (string name in new[] { DiagnosticEventLog.PreviousFileName, DiagnosticEventLog.FileName, "app-failures-v1.previous.jsonl", "app-failures-v1.jsonl", "search-metrics-v1.json" })
                    if (Path.Combine(dataDirectory, name) is var path && File.Exists(path)) Put(archive, name, WithoutNames(Read(path)));
            }
            File.Move(half, zip, overwrite: true);
        }
        finally { File.Delete(half); }
    }

    static void Put(ZipArchive archive, string name, string text)
    {
        using var writer = new StreamWriter(archive.CreateEntry(name, CompressionLevel.Optimal).Open(), new UTF8Encoding(false));
        writer.Write(text);
    }

    static string Read(string path)
    {
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>A stack says «in C:\…\file.cs:line 12»: only the file and its line are of use. Neither is it which program
    /// was using the microphone.</summary>
    internal static string WithoutNames(string text) => Regex.Replace(Regex.Replace(text,
        @"(?<= in )(?:[A-Za-z]:|\\\\|/)[^""\r\n]*?([^\\/:""\r\n]+)(?=:line \d+)", "$1"),
        "(?<=\"Origin\":\"microphone-users\",\"Component\":\")(?!none\")[^\"]*", "in-use");

    /// <summary>One measured event, read back.</summary>
    public sealed record Event(DateTimeOffset At, string Run, string What, string Kind, string Detail, double? Ms, IReadOnlyDictionary<string, double> Numbers);

    public static IReadOnlyList<Event> Events(string dataDirectory)
    {
        var events = new List<Event>();
        foreach (var file in Files(Path.Combine(dataDirectory, FolderName)))
        {
            string text;
            try { text = Read(file.FullName); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { continue; }
            foreach (string line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                try
                {
                    using var json = JsonDocument.Parse(line);
                    var root = json.RootElement;
                    string Word(string name) => root.TryGetProperty(name, out var word) ? word.GetString() ?? "" : "";
                    var numbers = root.EnumerateObject().Where(one => one.Value.ValueKind == JsonValueKind.Number).ToDictionary(one => one.Name, one => one.Value.GetDouble());
                    events.Add(new(root.GetProperty("t").GetDateTimeOffset(), Word("run"), Word("what"), Word("kind"), Word("detail"), numbers.TryGetValue("ms", out double ms) ? ms : null, numbers));
                }
                // Cut in half by an abrupt end.
                catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or ArgumentException) { }
        }
        return events;
    }

    /// <summary>The first look at what was measured: how long each thing takes, and where the memory began and ended.</summary>
    public static string Summary(IReadOnlyList<Event> events)
    {
        if (events.Count == 0) return "Todavía no hay nada medido.\n";
        static string Number(double value, string format = "0") => value.ToString(format, CultureInfo.InvariantCulture);
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"Scout, registro de rendimiento\nDe {events[0].At:yyyy-MM-dd HH:mm} a {events[^1].At:yyyy-MM-dd HH:mm}, {events.Select(one => one.Run).Distinct().Count()} arranques, {events.Count} sucesos.\n");
        var ended = events.Where(one => one.What == "end").Select(one => one.Run).ToHashSet();
        // The last one may still be running.
        int cut = events.Select(one => one.Run).Distinct().Count(one => !ended.Contains(one) && one != events[^1].Run);
        text.Append(CultureInfo.InvariantCulture, $"Arranques que no terminaron con un cierre normal: {cut}.\n");
        text.Append("\nCuánto tardó cada cosa, en milisegundos (veces, la mitad en menos de, 95 de 100 en menos de, lo peor):\n");
        foreach (var group in events.Where(one => one.Ms is not null).GroupBy(one => (one.What + " " + one.Kind).Trim()).OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            var times = group.Select(one => one.Ms!.Value).Order().ToArray();
            text.Append(CultureInfo.InvariantCulture, $"  {group.Key}: {times.Length}, {Number(times[times.Length / 2])}, {Number(times[(int)((times.Length - 1) * .95)])}, {Number(times[^1])}\n");
        }
        text.Append("\nMemoria propia de cada proceso, en MB (muestras, al principio, al final, lo más alto); los del mismo tipo van sumados:\n");
        foreach (var arranque in events.Where(one => one.What is "window-memory" or "helper" && one.Numbers.ContainsKey("private")).GroupBy(one => one.Run))
        {
            text.Append(CultureInfo.InvariantCulture, $"  Arranque de {arranque.First().At:yyyy-MM-dd HH:mm}\n");
            foreach (var process in arranque.GroupBy(one => one.What == "helper" ? one.Kind : "ventana-" + one.Kind).OrderBy(group => group.Key, StringComparer.Ordinal))
            {
                var sizes = process.Select(one => one.Numbers["private"]).ToArray();
                text.Append(CultureInfo.InvariantCulture, $"    {process.Key}: {sizes.Length}, {Number(sizes[0])}, {Number(sizes[^1])}, {Number(sizes.Max())}\n");
            }
        }
        var failures = events.Where(one => one.What == "failure").GroupBy(one => one.Kind + " " + one.Detail).OrderByDescending(group => group.Count()).ToArray();
        text.Append(failures.Length == 0 ? "\nSin fallos anotados.\n" : "\nFallos anotados:\n");
        foreach (var failure in failures.Take(30)) text.Append(CultureInfo.InvariantCulture, $"  {failure.Key}: {failure.Count()}\n");
        return text.ToString();
    }
}
