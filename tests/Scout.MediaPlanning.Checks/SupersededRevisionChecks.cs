using Scout.Core;
using Microsoft.Data.Sqlite;

/// <summary>A media plan is keyed by one catalog revision (path, stamp, bytes, epoch). The
/// dispatcher only runs the sources a planning pass registers, and a pass registers only the
/// current revision, so the plan of an earlier revision can never run again. Planning the
/// current revision retires the unstarted stages of the earlier ones (a real profile held
/// 41 revisions of one unchanged PDF and ~96k such media nodes).</summary>
static class SupersededRevisionChecks
{
    public static async Task Run(string temporary, Action<bool, string> check)
    {
        using var fixture = await Fixture.Create(temporary, "superseded", 1);
        var definition = new MediaPlanDefinition("text", "media", new() { MaxPages = 4 }, 10, false);
        var current = fixture.Pdf;
        string profile = definition.WorkProfile(current);
        // Earlier revisions of the same file: two older epochs and an older stamp.
        IndexedDocument[] older =
        [
            current with { RevisionEpoch = current.RevisionEpoch - 1 },
            current with { RevisionEpoch = current.RevisionEpoch - 2 },
            current with { Stamp = current.Stamp - 1 },
        ];
        var olderSources = older.Select(doc => DerivedWorkSession.Prepare(fixture.Store, doc, profile, graph: fixture.Graph)).ToArray();
        // An earlier revision whose stage is running keeps it: its owner finishes or yields.
        var runningDoc = current with { RevisionEpoch = current.RevisionEpoch - 3 };
        string runningSource = DerivedWorkSession.Prepare(fixture.Store, runningDoc, profile, graph: fixture.Graph);
        var lease = fixture.Graph.Claim(runningSource + "/observe");
        // The same revision under another profile belongs to another plan.
        string otherProfile = DerivedWorkSession.Prepare(fixture.Store, older[0], profile + "|other", graph: fixture.Graph);

        var plan = await fixture.Planner().PrepareAsync(definition, new DurableWorkDispatcher(fixture.Graph));
        string currentSource = DurableWorkGraph.Source(current, profile);

        int Unstarted(string source)
        {
            using var db = new SqliteConnection("Data Source=" + fixture.Store.WorkGraphPath + ";Pooling=False"); db.Open();
            using var c = db.CreateCommand();
            c.CommandText = "SELECT count(*) FROM work_node WHERE source=$s AND state IN ('ready','retry')";
            c.Parameters.AddWithValue("$s", source);
            return Convert.ToInt32(c.ExecuteScalar());
        }
        check(plan.Scheduled >= 1 && Unstarted(currentSource) == 4,
            "planning keeps the four stages of the current revision");
        check(olderSources.All(s => Unstarted(s) == 0),
            "planning the current revision retires the unstarted stages of earlier epochs and stamps: "
            + string.Join(",", olderSources.Select(Unstarted)));
        check(lease is not null && Unstarted(runningSource) == 3,
            "an earlier revision with a running stage is left to its owner");
        check(Unstarted(otherProfile) == 4,
            "a revision planned under another profile is not touched");
    }
}
