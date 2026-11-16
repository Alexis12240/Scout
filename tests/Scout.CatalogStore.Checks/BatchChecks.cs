using System.Diagnostics;
using Scout.Core;

// Grouped metadata writes of the discovery sweep (IndexStore.MetadataBatch).
static class BatchChecks
{
    const int Files = 600;

    public static async Task RunAsync(Action<bool, string> check)
    {
        await FailingRowAsync(check, "RAISE(ABORT,'poison')", "statement abort");
        await FailingRowAsync(check, "RAISE(ROLLBACK,'poison')", "transaction rollback");
        await CancellationAsync(check);
        await ConcurrentWriterAsync(check);
        await EpochAsync(check);
    }

    // One file whose catalogue write fails must not discard the other rows of
    // its batch, must leave no partial identity rows, and must defer pruning.
    static async Task FailingRowAsync(Action<bool, string> check, string raise, string mode)
    {
        using var fixture = new Fixture();
        for (int i = 0; i < Files; i++) fixture.Write($"d{i % 3}/file_{i:D4}.txt");
        fixture.Write("d1/poison.txt");
        var store = new IndexStore(fixture.Database);
        store.ConfigureAccess([fixture.Root]);
        // A stale row that a complete sweep would prune.
        string ghost = Path.Combine(fixture.Root, "d0", "ghost.txt");
        fixture.Write("d0/ghost.txt");
        await store.UpdatePathsAsync([ghost], [fixture.Root]);
        File.Delete(ghost);
        fixture.Execute($"CREATE TRIGGER test_poison BEFORE INSERT ON files WHEN new.name='poison.txt' BEGIN SELECT {raise}; END;");

        var last = new IndexProgress(0, 0, 0, "");
        await store.IndexMetadataAsync([fixture.Root], new Inline(p => last = p), default);

        check(fixture.Scalar("SELECT count(*) FROM files WHERE name LIKE 'file_%'") == Files,
            $"Batch ({mode}): every other file of the failing batch is committed");
        check(fixture.Scalar("SELECT count(*) FROM files WHERE name='poison.txt'") == 0
            && fixture.Scalar("SELECT count(*) FROM catalog_location WHERE path LIKE '%poison.txt'") == 0,
            $"Batch ({mode}): the failing row leaves no partial identity rows");
        check(fixture.Scalar("SELECT count(*) FROM files f LEFT JOIN catalog_location l ON l.path=f.path WHERE l.path IS NULL") == 0,
            $"Batch ({mode}): every committed file row has its catalogue location");
        check(last.Errors >= 1 && File.ReadAllText(store.IssueReportPath).Contains("poison.txt"),
            $"Batch ({mode}): the failing file is reported as a metadata error");
        check(fixture.Scalar("SELECT count(*) FROM files WHERE name='ghost.txt'") == 1
            && fixture.Scalar("SELECT count(*) FROM catalog_scan WHERE state='incomplete'") == 1,
            $"Batch ({mode}): a metadata error defers pruning of unseen rows");

        fixture.Execute("DROP TRIGGER test_poison");
        await store.IndexMetadataAsync([fixture.Root], new Inline(p => last = p), default);
        check(fixture.Scalar("SELECT count(*) FROM files WHERE name='poison.txt'") == 1
            && fixture.Scalar("SELECT count(*) FROM files WHERE name='ghost.txt'") == 0,
            $"Batch ({mode}): the next complete sweep writes the file and prunes");
    }

    // Cancellation lands between batches: what was committed is a consistent
    // set of complete per-file writes, the writer is free and a later sweep
    // completes the catalogue.
    static async Task CancellationAsync(Action<bool, string> check)
    {
        using var fixture = new Fixture();
        for (int i = 0; i < Files; i++) fixture.Write($"d{i % 4}/file_{i:D4}.txt");
        var store = new IndexStore(fixture.Database);
        store.ConfigureAccess([fixture.Root]);
        using var cancel = new CancellationTokenSource();
        bool canceled = false;
        try
        {
            await store.IndexMetadataAsync([fixture.Root], new Inline(p =>
            {
                if (p.Current == "Comprobando cambios" && p.Scanned >= 200) cancel.Cancel();
            }), cancel.Token);
        }
        catch (OperationCanceledException) { canceled = true; }
        long rows = fixture.Scalar("SELECT count(*) FROM files");
        check(canceled && rows > 0 && rows < Files, "Batch: cancellation stops the sweep after committed batches");
        check(fixture.Scalar("SELECT count(*) FROM files f LEFT JOIN catalog_location l ON l.path=f.path WHERE l.path IS NULL") == 0
            && fixture.Scalar("SELECT count(*) FROM catalog_location l LEFT JOIN files f ON f.path=l.path WHERE f.path IS NULL AND l.availability='available'") == 0,
            "Batch: canceled sweep leaves file rows and identities consistent");
        string arrival = fixture.Write("arrival.txt");
        await store.UpdatePathsAsync([arrival], [fixture.Root]).WaitAsync(TimeSpan.FromSeconds(10));
        check(store.SearchNames("arrival").Count == 1, "Batch: the writer is released after cancellation");
        await store.IndexMetadataAsync([fixture.Root], null, default);
        check(fixture.Scalar("SELECT count(*) FROM files") == Files + 1, "Batch: a later sweep completes the catalogue");
    }

    // Another writer (the watcher lane) is never blocked for long by a sweep
    // that is writing a whole new catalogue.
    static async Task ConcurrentWriterAsync(Action<bool, string> check)
    {
        using var fixture = new Fixture();
        for (int i = 0; i < 3000; i++) fixture.Write($"d{i % 30}/file_{i:D5}.txt");
        var store = new IndexStore(fixture.Database);
        store.ConfigureAccess([fixture.Root]);
        var sweep = store.IndexMetadataAsync([fixture.Root], null, default);
        var latencies = new List<double>();
        for (int i = 0; i < 20 && !sweep.IsCompleted; i++)
        {
            string arrival = fixture.Write($"arrivals/new_{i}.txt");
            var watch = Stopwatch.StartNew();
            await store.UpdatePathsAsync([arrival], [fixture.Root]).WaitAsync(TimeSpan.FromSeconds(30));
            latencies.Add(watch.Elapsed.TotalMilliseconds);
            await Task.Delay(20);
        }
        await sweep;
        latencies.Sort();
        double worst = latencies.Count == 0 ? 0 : latencies[^1];
        Console.WriteLine($"MEASURE watcher-lane write during first sweep: n={latencies.Count} median={(latencies.Count == 0 ? 0 : latencies[latencies.Count / 2]):F1} ms worst={worst:F1} ms");
        check(latencies.Count > 0 && worst < 2000, "Batch: watcher-lane writes proceed while a first sweep is writing");
    }

    // content_epoch: a file replaced by a new instance increments it once;
    // an in-place modification does not; an unchanged sweep changes nothing.
    static async Task EpochAsync(Action<bool, string> check)
    {
        using var fixture = new Fixture();
        string same = fixture.Write("same.txt", "one");
        string modified = fixture.Write("modified.txt", "one");
        string replaced = fixture.Write("replaced.txt", "one");
        var store = new IndexStore(fixture.Database);
        store.ConfigureAccess([fixture.Root]);
        await store.IndexMetadataAsync([fixture.Root], null, default);
        long Epoch(string path) => fixture.Scalar($"SELECT content_epoch FROM files WHERE path='{path.Replace("'", "''")}'");
        string Instance(string path)
        {
            using var db = fixture.Raw();
            using var c = db.CreateCommand();
            c.CommandText = "SELECT file_id FROM catalog_location WHERE path=$p";
            c.Parameters.AddWithValue("$p", path);
            return (string)c.ExecuteScalar()!;
        }
        long sameEpoch = Epoch(same), modifiedEpoch = Epoch(modified), replacedEpoch = Epoch(replaced);
        string replacedInstance = Instance(replaced);
        File.AppendAllText(modified, " two");
        File.SetLastWriteTimeUtc(modified, DateTime.UtcNow.AddMinutes(1));
        File.Delete(replaced);
        File.WriteAllText(replaced, "other");
        await store.IndexMetadataAsync([fixture.Root], null, default);
        bool nativeIdentity = Instance(replaced) != replacedInstance;
        check(Epoch(same) == sameEpoch && Epoch(modified) == modifiedEpoch,
            "Batch: unchanged and in-place modified files keep their content epoch");
        check(!nativeIdentity || Epoch(replaced) == replacedEpoch + 1,
            "Batch: a replaced instance increments content_epoch exactly once" + (nativeIdentity ? "" : " (no native identity on this platform)"));
        check(fixture.Scalar($"SELECT body_stamp FROM files WHERE path='{modified.Replace("'", "''")}'") == -1,
            "Batch: a metadata change invalidates the body snapshot");
    }
}
