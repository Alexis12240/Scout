using System.Diagnostics;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Scout.Core;

// Reproducible metadata-catalogue benchmark. It only creates a synthetic tree and
// a new database under a fresh temporary folder; it never opens a user index.
static class CatalogBenchmark
{
    public static async Task RunAsync(int files, string? output)
    {
        string temporary = Path.Combine(Path.GetTempPath(), "scout-catalog-bench-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporary);
        try
        {
            string corpus = Path.Combine(temporary, "corpus");
            var paths = CreateTree(corpus, files);
            string database = Path.Combine(temporary, "index.sqlite");
            var store = new IndexStore(database);
            store.ConfigureAccess([corpus]);

            var first = await MeasureAsync(() => store.IndexMetadataAsync([corpus], null, CancellationToken.None));
            if (store.Count() != files) throw new Exception($"Benchmark completeness failed: {store.Count()} of {files}.");
            var unchanged = await MeasureAsync(() => store.IndexMetadataAsync([corpus], null, CancellationToken.None));

            // Touch one percent of the files so the third sweep pays real writes.
            var touched = paths.Where((_, index) => index % 100 == 0).ToArray();
            foreach (var path in touched) File.AppendAllText(path, "+");
            var changed = await MeasureAsync(() => store.IndexMetadataAsync([corpus], null, CancellationToken.None));

            var sample = paths.Where((_, index) => index % Math.Max(1, files / 2000) == 0).Take(2000).ToArray();
            var access = await MeasureAsync(() => Task.Run(() =>
            {
                foreach (var path in sample)
                    if (!store.CanAccessPath(path)) throw new Exception("Access check rejected a catalogued file.");
            }));

            var result = new
            {
                files,
                firstIndex = first,
                unchangedSweep = unchanged,
                onePercentChangedSweep = changed,
                canAccessPath = new { calls = sample.Length, access.ElapsedMs, access.CpuMs, perCallUs = access.ElapsedMs * 1000 / sample.Length, cpuPerCallUs = access.CpuMs * 1000 / sample.Length },
                runtime = Environment.Version.ToString(),
                os = Environment.OSVersion.VersionString
            };
            string json = JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true });
            Console.WriteLine(json);
            if (output is not null) File.WriteAllText(output, json);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(temporary, true); } catch (IOException) { }
        }
    }

    // 1 + 30 + 300 directories; files spread evenly over the leaf directories.
    static List<string> CreateTree(string corpus, int files)
    {
        var leaves = new List<string>();
        for (int top = 0; top < 30; top++)
            for (int sub = 0; sub < 10; sub++)
            {
                string leaf = Path.Combine(corpus, $"area_{top:D2}", $"carpeta_{sub:D2}");
                Directory.CreateDirectory(leaf);
                leaves.Add(leaf);
            }
        var paths = new List<string>(files);
        for (int i = 0; i < files; i++)
        {
            string path = Path.Combine(leaves[i % leaves.Count], $"documento_{i:D6}.txt");
            File.WriteAllText(path, "x");
            paths.Add(path);
        }
        return paths;
    }

    // CpuMs is process CPU time. Wall time also includes the background admission
    // delay of ResourceGovernor (0/40/150 ms per discovery turn depending on user
    // activity and machine load), so CPU time is the comparable cost figure.
    public sealed record Measurement(double ElapsedMs, double CpuMs, long PeakManagedBytes, long AllocatedBytes, string GovernorPolicy);

    // Peak managed heap is sampled concurrently; the baseline is subtracted so the
    // figure reflects what the measured operation retained at its worst point.
    static async Task<Measurement> MeasureAsync(Func<Task> action)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        long baseline = GC.GetTotalMemory(false);
        long peak = baseline;
        using var stop = new CancellationTokenSource();
        var sampler = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                long current = GC.GetTotalMemory(false);
                if (current > Volatile.Read(ref peak)) Volatile.Write(ref peak, current);
                try { await Task.Delay(2, stop.Token); } catch (OperationCanceledException) { }
            }
        });
        long allocated = GC.GetTotalAllocatedBytes(true);
        string policy = ResourceGovernor.Process.Policy.Reason;
        var cpu = Process.GetCurrentProcess().TotalProcessorTime;
        var watch = Stopwatch.StartNew();
        await action();
        watch.Stop();
        cpu = Process.GetCurrentProcess().TotalProcessorTime - cpu;
        stop.Cancel();
        await sampler;
        policy += " -> " + ResourceGovernor.Process.Policy.Reason;
        return new(watch.Elapsed.TotalMilliseconds, cpu.TotalMilliseconds, Math.Max(0, peak - baseline), GC.GetTotalAllocatedBytes(true) - allocated, policy);
    }
}
