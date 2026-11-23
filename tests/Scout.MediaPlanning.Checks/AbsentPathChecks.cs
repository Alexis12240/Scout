using Scout.Core;
using Microsoft.Data.Sqlite;

/// <summary>Files leave the catalog through several paths (deletion, exclusion, root
/// removal, folder loss). A plan whose path is no longer cataloged can never be registered
/// again, so planning reconciles the graph against the catalog and retires those plans
/// (a real profile held 16,375 such sources).</summary>
static class AbsentPathChecks
{
    public static async Task Run(string temporary, Action<bool, string> check)
    {
        using var fixture = await Fixture.Create(temporary, "absent", 1);
        var definition = new MediaPlanDefinition("text", "media", new() { MaxPages = 4 }, 10, false);
        string profile = definition.WorkProfile(fixture.Pdf);
        var gone = fixture.Pdf with { Path = Path.Combine(fixture.Root, "deleted.pdf"), Title = "deleted.pdf" };
        string goneSource = DerivedWorkSession.Prepare(fixture.Store, gone, profile, graph: fixture.Graph);
        var busy = fixture.Pdf with { Path = Path.Combine(fixture.Root, "deleted-running.pdf"), Title = "deleted-running.pdf" };
        string busySource = DerivedWorkSession.Prepare(fixture.Store, busy, profile, graph: fixture.Graph);
        var lease = fixture.Graph.Claim(busySource + "/observe");

        await fixture.Planner().PrepareAsync(definition, new DurableWorkDispatcher(fixture.Graph));

        int Unstarted(string source)
        {
            using var db = new SqliteConnection("Data Source=" + fixture.Store.WorkGraphPath + ";Pooling=False"); db.Open();
            using var c = db.CreateCommand();
            c.CommandText = "SELECT count(*) FROM work_node WHERE source=$s AND state IN ('ready','retry')";
            c.Parameters.AddWithValue("$s", source);
            return Convert.ToInt32(c.ExecuteScalar());
        }
        check(Unstarted(goneSource) == 0, "planning retires the plan of a path no longer in the catalog");
        check(lease is not null && Unstarted(busySource) == 3, "a plan of an absent path with a running stage is left to its owner");
        check(Unstarted(DurableWorkGraph.Source(fixture.Pdf, profile)) == 4, "plans of cataloged paths are kept");
    }
}
