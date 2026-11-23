using Microsoft.Data.Sqlite;
using Scout.Core;

/// <summary>Every Scout database keeps sqlite_stat1, not only the work graph. Before this,
/// index.sqlite, the semantic stores, semantic-jobs, changes and semantic-multimodal of a
/// real profile had no planner statistics at all.</summary>
static class PlannerStatisticsChecks
{
    internal static async Task Run(Action<bool, string> check)
    {
        string directory = Path.Combine(Path.GetTempPath(), "Scout-planner-stats-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string Db(string name) => Path.Combine(directory, name);
            var index = new IndexStore(Db("index.sqlite"));
            var vectors = new SemanticStore(Db("semantic-native.sqlite"));
            using var jobs = new SemanticJobStore(Db("semantic-jobs.sqlite"));
            var changes = new ChangeJournal(Db("changes.sqlite"));
            var media = new MultimodalStore(Db("semantic-multimodal.sqlite"));
            var opens = new (string Name, Action Open)[]
            {
                ("index.sqlite", () => index.State()),
                ("semantic-native.sqlite", () => vectors.State()),
                ("semantic-jobs.sqlite", () => jobs.Report()),
                ("changes.sqlite", () => changes.SnapshotAsync(1).GetAwaiter().GetResult()),
                ("semantic-multimodal.sqlite", () => media.State()),
            };
            foreach (var (name, open) in opens)
            {
                // A table that grew after the store opened, as a real catalog does.
                using (var db = new SqliteConnection($"Data Source={Db(name)};Pooling=False"))
                {
                    db.Open(); using var tx = db.BeginTransaction(); using var c = db.CreateCommand(); c.Transaction = tx;
                    c.CommandText = "CREATE TABLE fixture(a INTEGER, b TEXT); CREATE INDEX fixture_b ON fixture(b);"; c.ExecuteNonQuery();
                    c.CommandText = "WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<5000) INSERT INTO fixture SELECT i, 'v'||(i%7) FROM n"; c.ExecuteNonQuery();
                    tx.Commit();
                }
                SqlitePlannerStatistics.Forget(Db(name));
                open();
                using var read = new SqliteConnection($"Data Source={Db(name)};Mode=ReadOnly;Pooling=False"); read.Open();
                using var stat = read.CreateCommand();
                stat.CommandText = "SELECT count(*) FROM sqlite_master WHERE name='sqlite_stat1'";
                bool exists = Convert.ToInt64(stat.ExecuteScalar()) == 1;
                long rows = 0;
                if (exists) { stat.CommandText = "SELECT count(*) FROM sqlite_stat1 WHERE tbl='fixture'"; rows = Convert.ToInt64(stat.ExecuteScalar()); }
                check(rows > 0, $"{name} refreshes its planner statistics when a store opens it");
            }
            await changes.DisposeAsync();
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(directory, true); } catch (IOException) { }
        }
    }
}
