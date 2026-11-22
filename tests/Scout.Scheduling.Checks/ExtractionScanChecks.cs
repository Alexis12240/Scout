using Microsoft.Data.Sqlite;
using Scout.Core;

/// <summary>An extraction turn over a fully read catalog must not open every file. SQLite
/// evaluated the access check (a file handle) before the version test on each row, so a
/// scan with nothing stale opened all 28,019 files of a real profile, turn after turn.</summary>
static class ExtractionScanChecks
{
    internal static async Task Run(Action<bool, string> check)
    {
        string directory = Path.Combine(Path.GetTempPath(), "Scout-extraction-scan-" + Guid.NewGuid().ToString("N"));
        string root = Path.Combine(directory, "library"); Directory.CreateDirectory(root);
        try
        {
            for (int i = 0; i < 300; i++) File.WriteAllText(Path.Combine(root, $"n{i:D3}.txt"), "scan " + i);
            var store = new IndexStore(Path.Combine(directory, "index.sqlite")); store.ConfigureAccess([root]);
            await store.IndexMetadataAsync([root], null, default);
            while (await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 512) > 0) { }
            long before = ContentAccessPolicy.EntryChecks;
            for (int i = 0; i < 3; i++) await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 64);
            long opened = ContentAccessPolicy.EntryChecks - before;
            check(opened < 30, $"three turns over a fully read catalog of 300 files open {opened} files instead of every file");
            string changed = Path.Combine(root, "n150.txt"); File.WriteAllText(changed, "scan changed"); File.SetLastWriteTimeUtc(changed, DateTime.UtcNow.AddSeconds(5));
            await store.IndexMetadataAsync([root], null, default);
            check(await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 64) == 1 && store.SearchContent("changed").Any(h => h.Path == changed),
                "a stale file in the middle of the catalog is still found and read");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(directory, true); } catch (IOException) { }
        }
    }
}
