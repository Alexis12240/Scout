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

            // Absent-path sweep: pages after a durable cursor and wraps at the end.
            var docs = Enumerable.Range(0, 5).Select(i => current with { Path = Path.Combine(directory, $"p{i}.pdf") }).ToArray();
            foreach (var doc in docs) Plan(doc);
            var cataloged = new HashSet<string>([current.Path, docs[0].Path, docs[2].Path, docs[4].Path], StringComparer.Ordinal);
            IReadOnlySet<string> Cataloged(IReadOnlyCollection<string> paths) => paths.Where(cataloged.Contains).ToHashSet(StringComparer.Ordinal);
            var sweeps = Enumerable.Range(0, 4).Select(_ => graph.RetireAbsentPaths(Cataloged, 2, 8)).ToArray();
            // A page stops early at its plan bound and the next call resumes after the last
            // fully retired path: with one plan per call, p1 and p3 take separate calls.
            foreach (var doc in docs) Plan(doc);
            var bounded = Enumerable.Range(0, 6).Select(_ => graph.RetireAbsentPaths(Cataloged, 4, 1)).ToArray();
            using var remaining = db.CreateCommand();
            remaining.CommandText = "SELECT group_concat(path,'|') FROM (SELECT DISTINCT path FROM work_source ORDER BY path)";
            string left = (string)remaining.ExecuteScalar()!;
            check(sweeps.Sum(s => s.Retired) == 2 && !sweeps[0].Complete && sweeps.Any(s => s.Complete)
                  && !left.Contains("p1.pdf") && !left.Contains("p3.pdf") && left.Contains("p4.pdf"),
                $"absent-path sweep pages after its cursor, retires plans of uncataloged paths and wraps: {string.Join(" ", sweeps)}");
            check(bounded.Sum(s => s.Retired) == 2 && bounded.All(s => s.Retired <= 1) && bounded.Count(s => s.Retired == 1) == 2,
                $"absent-path sweep honours its per-call plan bound and resumes without skipping a path: {string.Join(" ", bounded)}");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(directory, true); } catch (IOException) { }
        }
        return Task.CompletedTask;
    }
}
