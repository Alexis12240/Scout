using Microsoft.Data.Sqlite;
using Scout.Core;

/// <summary>Microsoft.Data.Sqlite's BeginTransaction() is BEGIN IMMEDIATE: it takes the
/// writer lock even when the transaction only reads. The change-journal snapshot and the
/// catalog reconciliation evidence opened their consistent reads that way, so each waited
/// for (and then blocked) every writer of its database; captured live, both waited 7-8 s
/// behind catalog compaction and journal persistence, near the 10 s busy timeout. A read
/// snapshot must proceed while another connection holds the writer.</summary>
static class ReadSnapshotChecks
{
    public static async Task Run(string directory, Action<bool, string> check)
    {
        string root = Path.Combine(directory, "snapshot-library");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "a.txt"), "a");

        string journalPath = Path.Combine(directory, "snapshot-changes.sqlite");
        await using (var journal = new ChangeJournal(journalPath))
        {
            journal.TryRecord(root, Path.Combine(root, "a.txt"));
            await journal.FlushAsync();
            var elapsed = await WhileWriterHolds(journalPath, () => journal.SnapshotAsync());
            check(elapsed < 1000, $"a change-journal snapshot reads while another connection holds the writer ({elapsed} ms)");
        }

        string catalogPath = Path.Combine(directory, "snapshot-catalog.sqlite");
        var store = new IndexStore(catalogPath);
        store.ConfigureAccess([root]);
        await using (var catalog = new CatalogCoordinator(store)) await catalog.ScanAsync([root], null);
        var evidence = await WhileWriterHolds(catalogPath, () => store.ReconciliationEvidenceAsync([root]));
        check(evidence < 1000, $"catalog reconciliation evidence reads while another connection holds the writer ({evidence} ms)");
    }

    static async Task<long> WhileWriterHolds<T>(string path, Func<Task<T>> read)
    {
        using var writer = new SqliteConnection("Data Source=" + path + ";Pooling=False");
        writer.Open();
        using var tx = writer.BeginTransaction();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var reading = read();
        // A read that waits for the writer either finishes after the release below or
        // fails with "database is locked"; either way it took at least this long.
        var finished = await Task.WhenAny(reading, Task.Delay(3000));
        long elapsed = watch.ElapsedMilliseconds;
        tx.Rollback();
        try { await reading; } catch (SqliteException) { }
        return finished == reading ? elapsed : Math.Max(elapsed, 3000);
    }
}
