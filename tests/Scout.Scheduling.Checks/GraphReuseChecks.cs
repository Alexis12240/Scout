using Microsoft.Data.Sqlite;
using Scout.Core;

/// <summary>Opening a work graph checks the schema, runs a write transaction, prunes owners
/// and scans for abandoned leases. Metadata updates, extraction turns and recovery of one
/// store share its graph instead of opening a new one per call.</summary>
static class GraphReuseChecks
{
    internal static async Task Run(Action<bool, string> check)
    {
        string directory = Path.Combine(Path.GetTempPath(), "Scout-graph-reuse-" + Guid.NewGuid().ToString("N"));
        string root = Path.Combine(directory, "library"); Directory.CreateDirectory(root);
        try
        {
            for (int i = 0; i < 4; i++) File.WriteAllText(Path.Combine(root, $"note-{i}.txt"), "graph reuse " + i);
            var store = new IndexStore(Path.Combine(directory, "index.sqlite")); store.ConfigureAccess([root]);
            await store.IndexMetadataAsync([root], null, default);
            await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 8);
            long before = DurableWorkGraph.Constructions;
            for (int i = 0; i < 10; i++)
            {
                string path = Path.Combine(root, $"new-{i}.txt"); File.WriteAllText(path, "fresh " + i);
                await store.UpdatePathsAsync([path], [root]);
                await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 8);
            }
            long opened = DurableWorkGraph.Constructions - before;
            check(opened == 0, $"ten metadata updates and extraction turns reuse the store's work graph ({opened} graphs opened)");
            // The diagnostics view reports both: graph query time and files read per minute.
            var queries = WorkThroughputMetrics.GraphQueriesFor(store.WorkGraphPath);
            var reading = WorkThroughputMetrics.ExtractionFor(store.DatabasePath);
            check(queries is { Queries: > 0, AverageMilliseconds: >= 0 } && queries.MaxMilliseconds >= queries.AverageMilliseconds
                  && reading is { Files: 14 } && reading.FilesPerMinute > 0,
                $"diagnostics measure graph candidate queries ({queries?.Queries} at {queries?.AverageMilliseconds:F1} ms) and files read per minute ({reading?.Files} files, {reading?.FilesPerMinute:F0}/min)");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(directory, true); } catch (IOException) { }
        }
    }
}
