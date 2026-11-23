using Microsoft.Data.Sqlite;
using Scout.Core;

/// <summary>Retiring the plans of earlier revisions is bounded per call, so a backlog of
/// many revisions of one file never holds a planning page or the graph writer for long;
/// the next call continues where this one stopped.</summary>
static class RevisionRetirementChecks
{
    internal static Task Run(Action<bool, string> check)
    {
        string directory = Path.Combine(Path.GetTempPath(), "Scout-revision-retirement-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var graph = new DurableWorkGraph(Path.Combine(directory, "graph.sqlite"));
            const string profile = "media-profile";
            var current = new IndexedDocument(Path.Combine(directory, "a.pdf"), "a.pdf", directory, 100, 10, RevisionEpoch: 9);
            void Plan(IndexedDocument doc) => graph.RegisterPlan(DurableWorkGraph.Source(doc, profile), doc, profile,
                [("observe", [], new WorkScheduleOptions("media.observe", 10)), ("media", [DurableWorkGraph.Source(doc, profile) + "/observe"], new WorkScheduleOptions("media.unit", 10))]);
            for (int epoch = 0; epoch < 9; epoch++) Plan(current with { RevisionEpoch = epoch });
            Plan(current);
            int first = graph.RetireSupersededRevisions([(current, profile)], 5);
            int second = graph.RetireSupersededRevisions([(current, profile)], 5);
            int third = graph.RetireSupersededRevisions([(current, profile)], 5);
            using var db = new SqliteConnection($"Data Source={graph.DatabasePath};Pooling=False"); db.Open();
            using var count = db.CreateCommand();
            count.CommandText = "SELECT count(*) FROM work_source";
            long sources = (long)count.ExecuteScalar()!;
            check(first == 5 && second == 4 && third == 0 && sources == 1,
                $"retirement of nine earlier revisions is bounded per call and resumes on the next ({first}, {second}, {third}; {sources} source left)");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(directory, true); } catch (IOException) { }
        }
        return Task.CompletedTask;
    }
}
