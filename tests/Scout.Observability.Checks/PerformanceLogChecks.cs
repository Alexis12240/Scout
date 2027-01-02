using System.IO.Compression;
using System.Text.Json;
using Scout.Core;

/// <summary>The log of measures that the user hands over: complete, bounded and without anything private.</summary>
static class PerformanceLogChecks
{
    static void Check(bool ok, string what) { if (!ok) throw new Exception("PerformanceLog: " + what); }

    public static void Run()
    {
        string data = Path.Combine(Path.GetTempPath(), "scout-measures-" + Guid.NewGuid().ToString("N"));
        string folder = Path.Combine(data, PerformanceLog.FolderName);
        try
        {
            PerformanceLog.Add("search", "Typed", 12);
            PerformanceLog.Flush();
            Check(!Directory.Exists(folder), "nothing is written until the launcher starts it");

            PerformanceLog.Start(data);
            new SearchTelemetry().RecordTiming(SearchTimingScope.Typed, SearchOutcome.Completed, 80, launcherMs: 4, firstMs: 5, completeMs: 110, candidates: 12);
            _ = DiagnosticEventLog.Record(DiagnosticEventLog.Create("microphone-users", "Discord.exe", "music-down"), () => null);
            _ = DiagnosticEventLog.Record(DiagnosticEventLog.Create("dictation", "dictation", "final-text", "3.9s-level-0.1015-es", elapsedMs: 895), () => null);
            PerformanceLog.Add("window-memory", "hidden", null, null, ("private", 200), ("none", null), ("broken", double.NaN));
            PerformanceLog.Add("window-memory", "hidden", null, null, ("private", 640));
            PerformanceLog.Add("page", @"C:\Users\alice\nómina.pdf", 5, "mis cosas privadas");
            PerformanceLog.Add("end", "closed");
            PerformanceLog.Flush();

            var events = PerformanceLog.Events(data);
            var search = events.Single(one => one.What == "search");
            Check(search is { Kind: "Typed", Ms: 110, Detail: "Completed" } && search.Numbers["wait"] == 80 && search.Numbers["found"] == 12, "a search keeps all its moments, once");
            Check(events.Any(one => one is { What: "dictation", Kind: "final-text", Ms: 895, Detail: "3.9s-level-0.1015-es" }), "the dictation reaches it by itself");
            Check(events.Count(one => one.What == "window-memory") == 2 && !events.First(one => one.What == "window-memory").Numbers.ContainsKey("broken"), "only real numbers");
            string raw = string.Concat(Directory.GetFiles(folder).Select(File.ReadAllText));
            foreach (string secret in new[] { "alice", "mina", "privadas", "Discord" }) Check(!raw.Contains(secret, StringComparison.OrdinalIgnoreCase), "never what is private: " + secret);

            for (int i = 0; i < PerformanceLog.MaxPerHour + 500; i++) PerformanceLog.Add("loop", "same");
            PerformanceLog.Add("after", "loop");
            PerformanceLog.Flush();
            events = PerformanceLog.Events(data);
            // The hour may change in the middle, and then it starts counting again.
            Check(events.Count(one => one.What == "loop") <= PerformanceLog.MaxPerHour + 500 && events.Any(one => one.What == "after"), "what repeats does not push out the rest");
            Check(events.Count(one => one.What == "loop") >= PerformanceLog.MaxPerHour, "and it is kept up to its limit");

            // The computer sleeps in the middle of one measure. What it slept is nobody's wait.
            using (PerformanceLog.Time("order", "Hibernate"))
            {
                PerformanceLog.Sleep(begins: true);
                PerformanceLog.Sleep(begins: true);
                Thread.Sleep(1500);
                PerformanceLog.Sleep(begins: false);
                PerformanceLog.Sleep(begins: false);
                using (PerformanceLog.Time("order", "Later")) Thread.Sleep(60);
            }
            PerformanceLog.Flush();
            events = PerformanceLog.Events(data);
            var across = events.Single(one => one is { What: "order", Kind: "Hibernate" });
            var later = events.Single(one => one is { What: "order", Kind: "Later" });
            Check(across.Ms is >= 55 and < 1000 && across.Numbers["asleep"] >= 1490, $"the time asleep is taken away: {across.Ms}");
            Check(later.Ms >= 55 && !later.Numbers.ContainsKey("asleep"), "what began after waking up is whole");
            Check(string.Join(" ", events.Where(one => one.What == "sleep").Select(one => one.Kind)) == "begins ends", "each sleep is told once");
            Check(PerformanceLog.Slept(0) == 0 && PerformanceLog.Slept(double.NaN) == 0, "nothing slept in no time");

            string summary = PerformanceLog.Summary(events);
            Check(summary.Contains("search Typed: 1, 110, 110, 110") && summary.Contains("ventana-hidden: 2, 200, 640, 640"), "the summary says times and memory");

            // The records of failures go with it, without the folders nor the programs.
            File.WriteAllText(Path.Combine(data, "app-failures-v1.jsonl"), """{"Origin":"careful-stop","Stack":"   at Scout.A.B() in C:\\Users\\alice\\Scout\\src\\Voz\\CarefulHearing.cs:line 231\n   at Scout.C.D() in C:\\Users\\alice\\Scout\\src\\Voz\\Other.cs:line 7"}""" + "\n");
            File.WriteAllText(Path.Combine(data, DiagnosticEventLog.FileName), JsonSerializer.Serialize(DiagnosticEventLog.Create("microphone-users", "Discord.exe", "music-down")) + "\n");
            string zip = Path.Combine(data, "registro.zip");
            PerformanceLog.Export(data, zip, summary);
            using (var archive = ZipFile.OpenRead(zip))
            {
                string all = string.Concat(archive.Entries.Select(entry => { using var reader = new StreamReader(entry.Open()); return reader.ReadToEnd(); }));
                Check(archive.GetEntry("resumen.txt") is not null && archive.Entries.Any(entry => entry.FullName.StartsWith(PerformanceLog.FolderName + "/")), "one file with everything");
                Check(all.Contains("CarefulHearing.cs:line 231") && all.Contains("Other.cs:line 7") && all.Contains("Scout.C.D()"), "the failure still says where it was");
                Check(!all.Contains("alice") && !all.Contains("Discord"), "without folders nor names of programs");
            }
            Check(!File.Exists(zip + ".part"), "nothing is left half way");
            PerformanceLog.Stop();
            Check(!PerformanceLog.On, "it stops");
        }
        finally { PerformanceLog.Stop(); try { Directory.Delete(data, true); } catch (IOException) { } }

        // The size of the whole folder, over many days.
        string many = Path.Combine(Path.GetTempPath(), "scout-measures-" + Guid.NewGuid().ToString("N"));
        try
        {
            string[] big = [new string('x', (int)PerformanceLog.MaxFileBytes / 2 + 1)];
            var day = new DateTime(2026, 12, 1, 9, 0, 0);
            for (int i = 0; i < 15; i++) PerformanceLog.Write(many, big, day.AddHours(i));
            var files = Directory.GetFiles(many).Select(Path.GetFileName).Order().ToArray();
            Check(files.Length == PerformanceLog.MaxFiles && files[^1] == "2026-12-01-015.jsonl", "only the last files are kept: " + string.Join(", ", files));
            PerformanceLog.Write(many, ["{}"], day.AddDays(40));
            Check(Directory.GetFiles(many).Length == 1, "and only the last days");
        }
        finally { Directory.Delete(many, true); }
        Console.WriteLine("Performance log checks passed");
    }
}
