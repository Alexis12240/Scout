using Microsoft.Data.Sqlite;
using Scout.Core;

/// <summary>A catalog created before Scout set auto_vacuum=INCREMENTAL keeps every freed page:
/// background compaction can only use incremental_vacuum. The one-time conversion must shrink
/// it, keep every row, file id and full-text hit, let readers search meanwhile, never run twice,
/// and leave a database untouched when the disk lacks room.</summary>
static class StorageConversionChecks
{
    public static async Task Run(string directory)
    {
        var corpus = Path.Combine(directory, "conversion-corpus"); Directory.CreateDirectory(corpus);
        for (int i = 0; i < 400; i++) File.WriteAllText(Path.Combine(corpus, $"n{i:D3}.txt"), "informe de conversión " + i + new string('x', 4000));
        var indexPath = Path.Combine(directory, "conversion-index.sqlite");
        // A legacy catalog: created without incremental auto-vacuum.
        using (var legacy = new SqliteConnection("Data Source=" + indexPath + ";Pooling=False")) { legacy.Open(); using var c = legacy.CreateCommand(); c.CommandText = "PRAGMA auto_vacuum=NONE; PRAGMA journal_mode=WAL; CREATE TABLE legacy_marker(x)"; c.ExecuteNonQuery(); }
        var index = new IndexStore(indexPath); index.ConfigureAccess([corpus]);
        await index.IndexMetadataAsync([corpus], null, default);
        while (await index.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 512) > 0) { }
        foreach (var file in Directory.GetFiles(corpus).Take(300)) File.Delete(file);
        await index.IndexMetadataAsync([corpus], null, default);
        SqliteConnection.ClearAllPools();

        (long Rows, long Ids, long Hits, long Free) Snapshot()
        {
            using var db = new SqliteConnection("Data Source=" + indexPath + ";Pooling=False"); db.Open();
            using var c = db.CreateCommand();
            c.CommandText = "SELECT count(*), coalesce(sum(id),0),(SELECT count(*) FROM search WHERE search MATCH 'informe'), (SELECT freelist_count FROM pragma_freelist_count) FROM files";
            using var r = c.ExecuteReader(); r.Read();
            return (r.GetInt64(0), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3));
        }
        var before = Snapshot();
        long bytesBefore = new FileInfo(indexPath).Length;
        if (before.Free == 0 || !SqliteStorageConversion.Pending(indexPath)) throw new Exception("Invalid fixture: legacy catalog without free pages");

        // The root cause: the existing background pass cannot reclaim a legacy database.
        var background = DerivedRetention.CompactDatabase(indexPath, TimeSpan.FromDays(7), walThresholdBytes: 0);
        if (background.ReclaimedPages != 0 || Snapshot().Free != before.Free) throw new Exception("Fixture: background compaction already reclaims a legacy database");
        // After the conversion it does (checked below with a later deletion).
        var full = SqliteStorageConversion.Convert(indexPath, _ => 0);
        if (full.Outcome != StorageConversionOutcome.SkippedDiskSpace || !SqliteStorageConversion.Pending(indexPath) || new FileInfo(indexPath).Length != bytesBefore)
            throw new Exception("Conversion without disk room changed the database: " + full);

        // A reader searches while the conversion runs.
        int searches = 0; var stop = new CancellationTokenSource();
        var reader = Task.Run(() =>
        {
            using var db = new SqliteConnection("Data Source=" + indexPath + ";Mode=ReadOnly;Pooling=False"); db.Open();
            while (!stop.IsCancellationRequested)
            {
                using var c = db.CreateCommand(); c.CommandText = "SELECT count(*) FROM search WHERE search MATCH 'informe'";
                if (Convert.ToInt64(c.ExecuteScalar()) == before.Hits) searches++;
            }
        });
        var converted = SqliteStorageConversion.Convert(indexPath);
        stop.Cancel(); await reader;
        var after = Snapshot();
        if (converted.Outcome != StorageConversionOutcome.Converted || converted.BytesAfter >= converted.BytesBefore || after.Free != 0
            || (after.Rows, after.Ids, after.Hits) != (before.Rows, before.Ids, before.Hits) || searches == 0)
            throw new Exception($"Conversion did not shrink while preserving rows, ids and hits: {converted} {before} -> {after}, {searches} searches");
        if (SqliteStorageConversion.Pending(indexPath) || SqliteStorageConversion.Convert(indexPath).Outcome != StorageConversionOutcome.AlreadyIncremental)
            throw new Exception("A converted database is converted again");
        foreach (var file in Directory.GetFiles(corpus)) File.Delete(file);
        await index.IndexMetadataAsync([corpus], null, default);
        SqliteConnection.ClearAllPools();
        long freed = Snapshot().Free;
        var reclaimed = DerivedRetention.CompactDatabase(indexPath, TimeSpan.FromDays(7), walThresholdBytes: 0, maxVacuumPages: 1_000_000);
        if (freed == 0 || reclaimed.ReclaimedPages != freed || Snapshot().Free != 0)
            throw new Exception($"Background compaction does not reclaim a converted database ({freed} free, {reclaimed.ReclaimedPages} reclaimed)");
        Console.WriteLine($"PASS legacy catalog converts once to incremental auto-vacuum ({converted.BytesBefore / 1024} KB -> {converted.BytesAfter / 1024} KB), keeps rows, ids and full-text hits, readers search meanwhile ({searches}), and a full disk leaves it untouched");
    }
}
