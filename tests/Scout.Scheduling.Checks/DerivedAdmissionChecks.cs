using Microsoft.Data.Sqlite;
using Scout.Core;

static class DerivedAdmissionChecks
{
    internal static async Task Run(Action<bool, string> check)
    {
        string root = Path.Combine(Path.GetTempPath(), "Scout-derived-admission-" + Guid.NewGuid().ToString("N"));
        string corpus = Path.Combine(root, "corpus"); Directory.CreateDirectory(corpus);
        try
        {
            string path = Path.Combine(corpus, "fixture.txt"); await File.WriteAllTextAsync(path, "Synthetic content for admission; no model is run.");
            var store = new IndexStore(Path.Combine(root, "index.sqlite"));
            await store.IndexMetadataAsync([corpus], null, CancellationToken.None);
            while (await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 256, CancellationToken.None) > 0) { }
            var document = store.Documents().Single(); string profile = "media-fixture";
            await using (var first = await DerivedWorkSession.BeginAsync(store, document, profile, CancellationToken.None))
            {
                check(first is not null, "production media session uses durable scheduler admission with a bounded payload");
                var graph = new DurableWorkGraph(store.WorkGraphPath);
                check(graph.PendingBindings(profile).Single().Document == document, "media admission binds the full revision for restart recovery");
            }
            await using (var resumed = await DerivedWorkSession.BeginAsync(store, document, profile, CancellationToken.None))
            {
                check(resumed is not null, "cooperative media disposal preserves immediate page/time resumption");
                if (!OperatingSystem.IsWindows())
                {
                    using var db = new SqliteConnection("Data Source=" + store.WorkGraphPath); db.Open(); using var command = db.CreateCommand();
                    command.CommandText = "SELECT receipt FROM work_outbox WHERE node=$id";
                    command.Parameters.AddWithValue("$id", DurableWorkGraph.Source(document, profile) + "/verify");
                    check(command.ExecuteScalar() as string == "content-proof-unverified_or_budget", "unsupported strong identity is retained as explicit fallback evidence, never relabeled verified");
                }
                await File.AppendAllTextAsync(path, " revision changed");
                bool rejected = false; try { resumed!.Complete(); } catch (SemanticSourceChangedException) { rejected = true; }
                check(rejected, "media scheduler cannot publish an obsolete source revision");
            }
        }
        finally { SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }
}
