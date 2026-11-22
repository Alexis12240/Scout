using Microsoft.Data.Sqlite;

namespace Scout.Core;

public sealed partial class DurableWorkGraph
{
    /// <summary>Removes the unstarted stages of text plans bound to another embedding
    /// profile. A text pass only registers sources of its own profile, so those stages
    /// can never run, yet each one stays in every global query of the graph (a real
    /// profile kept ~150k such nodes after two profile changes).
    /// <para>Rows are deleted rather than marked obsolete: an obsolete publish stage
    /// still counts as an unfinished publication, which would stop a later pass of that
    /// profile from re-planning the document. With the rows gone, a return to the
    /// profile re-plans the document under the same content-addressed source.</para>
    /// <para>A source is left untouched while any stage is running or holds an
    /// unconfirmed outbox receipt. Completed stages stay for terminal compaction.</para></summary>
    /// <returns>Sources whose unfinished stages were removed.</returns>
    internal int RetireOtherTextProfiles(string profile, int maxSources, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profile);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxSources, 1);
        token.ThrowIfCancellationRequested();
        // Once a scan finds nothing for this profile, later passes of the process skip it:
        // nothing plans text for another profile while this one is active.
        if (retiredProfiles.TryGetValue(DatabasePath, out string? settled) && settled == profile) return 0;
        using var db = Open();
        var sources = new List<string>();
        // The scan runs outside the write transaction (WAL readers never block the
        // writer); each source is re-checked under the writer before anything is removed.
        using (var select = db.CreateCommand())
        {
            // A text plan is the only plan with an embedding stage; the stage id is the
            // primary key, so each source costs one seek.
            select.CommandText = """
                SELECT s.source FROM work_source s
                WHERE s.profile IS NOT $profile
                  AND EXISTS(SELECT 1 FROM work_node e WHERE e.id=s.source||'/embedding')
                  AND EXISTS(SELECT 1 FROM work_node n WHERE n.source=s.source AND n.state IN ('ready','retry'))
                  AND NOT EXISTS(SELECT 1 FROM work_node n WHERE n.source=s.source AND n.state='running')
                  AND NOT EXISTS(SELECT 1 FROM work_node n JOIN work_outbox o ON o.node=n.id WHERE n.source=s.source AND o.confirmed=0)
                LIMIT $limit
                """;
            select.Parameters.AddWithValue("$profile", profile);
            select.Parameters.AddWithValue("$limit", maxSources);
            using var registration = token.Register(select.Cancel);
            using var rows = select.ExecuteReader();
            while (rows.Read()) sources.Add(rows.GetString(0));
        }
        if (sources.Count == 0)
        {
            retiredProfiles[DatabasePath] = profile;
            return 0;
        }
        using var tx = db.BeginTransaction();
        using var busy = db.CreateCommand();
        busy.Transaction = tx;
        busy.CommandText = """
            SELECT EXISTS(SELECT 1 FROM work_node n WHERE n.source=$source AND n.state='running')
                OR EXISTS(SELECT 1 FROM work_node n JOIN work_outbox o ON o.node=n.id WHERE n.source=$source AND o.confirmed=0)
                OR NOT EXISTS(SELECT 1 FROM work_source s WHERE s.source=$source AND s.profile IS NOT $profile)
            """;
        var busySource = busy.Parameters.Add("$source", SqliteType.Text);
        busy.Parameters.AddWithValue("$profile", profile);
        using var delete = db.CreateCommand();
        delete.Transaction = tx;
        delete.CommandText = """
            DELETE FROM work_edge WHERE node IN (SELECT id FROM work_node WHERE source=$source AND state IN ('ready','retry'));
            DELETE FROM work_schedule WHERE node IN (SELECT id FROM work_node WHERE source=$source AND state IN ('ready','retry'));
            DELETE FROM work_node WHERE source=$source AND state IN ('ready','retry');
            DELETE FROM work_dispatch_order WHERE source=$source;
            DELETE FROM work_source WHERE source=$source AND NOT EXISTS(SELECT 1 FROM work_node WHERE source=$source);
            """;
        var parameter = delete.Parameters.Add("$source", SqliteType.Text);
        int retired = 0;
        foreach (string source in sources)
        {
            token.ThrowIfCancellationRequested();
            busySource.Value = source;
            if (Convert.ToInt64(busy.ExecuteScalar()) != 0) continue;
            parameter.Value = source;
            delete.ExecuteNonQuery();
            retired++;
        }
        tx.Commit();
        return retired;
    }

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> retiredProfiles = new(StringComparer.OrdinalIgnoreCase);
}
