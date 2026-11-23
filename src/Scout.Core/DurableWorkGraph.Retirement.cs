using Microsoft.Data.Sqlite;

namespace Scout.Core;

/// <summary>
/// Retirement of plans that can never run. Rows of unstarted stages are deleted rather than
/// marked obsolete: an obsolete publish stage still counts as an unfinished publication,
/// which would stop a later pass from re-planning the document. With the rows gone, a plan
/// that becomes current again is re-planned under the same content-addressed source.
/// A source is left untouched while any stage is running or holds an unconfirmed outbox
/// receipt. Completed stages stay for terminal compaction.
/// </summary>
public sealed partial class DurableWorkGraph
{
    /// <summary>Removes the unstarted stages of text plans bound to another embedding
    /// profile. A text pass only registers sources of its own profile, so those stages
    /// can never run, yet each one stays in every global query of the graph (a real
    /// profile kept ~150k such nodes after two profile changes).</summary>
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
        using var retire = new SourceRetirement(db, tx);
        using var otherProfile = db.CreateCommand();
        otherProfile.Transaction = tx;
        otherProfile.CommandText = "SELECT EXISTS(SELECT 1 FROM work_source WHERE source=$source AND profile IS NOT $profile)";
        var candidate = otherProfile.Parameters.Add("$source", SqliteType.Text);
        otherProfile.Parameters.AddWithValue("$profile", profile);
        int retired = 0;
        foreach (string source in sources)
        {
            token.ThrowIfCancellationRequested();
            candidate.Value = source;
            if (Convert.ToInt64(otherProfile.ExecuteScalar()) == 0) continue;
            if (retire.TryRetire(source)) retired++;
        }
        tx.Commit();
        return retired;
    }

    /// <summary>
    /// Retires the plans of earlier revisions of documents whose current revision the
    /// caller has just verified against the catalog. A plan is keyed by one revision
    /// (path, stamp, bytes, epoch, profile); the dispatcher only runs sources a planning
    /// pass registers, and a pass registers only the current revision, so a plan of any
    /// other revision of the same path and profile can never run again.
    /// </summary>
    /// <param name="current">Documents verified current by the caller, each with the work
    /// profile its plan is registered under.</param>
    /// <param name="maxSources">Most sources retired by this call. Each costs about 1 ms of
    /// scattered index writes; a later pass retires what remains, since every pass plans
    /// every current document again.</param>
    /// <returns>Sources whose unstarted stages were removed.</returns>
    internal int RetireSupersededRevisions(IReadOnlyCollection<(IndexedDocument Document, string Profile)> current, int maxSources, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxSources, 1);
        if (current.Count == 0) return 0;
        token.ThrowIfCancellationRequested();
        using var db = Open();
        var superseded = new List<string>();
        // Selection reads outside the write transaction; each source is re-checked under it.
        using (var select = db.CreateCommand())
        {
            select.CommandText = """
                SELECT s.source FROM work_source s
                WHERE s.path=$path AND s.profile=$profile AND s.source!=$current
                  AND EXISTS(SELECT 1 FROM work_node n WHERE n.source=s.source AND n.state IN ('ready','retry'))
                """;
            var path = select.Parameters.Add("$path", SqliteType.Text);
            var profile = select.Parameters.Add("$profile", SqliteType.Text);
            var currentSource = select.Parameters.Add("$current", SqliteType.Text);
            foreach (var (document, workProfile) in current)
            {
                token.ThrowIfCancellationRequested();
                ArgumentNullException.ThrowIfNull(document);
                ArgumentException.ThrowIfNullOrWhiteSpace(workProfile);
                path.Value = document.Path;
                profile.Value = workProfile;
                currentSource.Value = Source(document, workProfile);
                using var rows = select.ExecuteReader();
                while (rows.Read() && superseded.Count < maxSources) superseded.Add(rows.GetString(0));
                if (superseded.Count >= maxSources) break;
            }
        }
        int retired = 0;
        // Short write transactions: a backlog of many revisions per file never holds the
        // graph writer for seconds (64 sources measured at most ~0.7 s on a real graph).
        foreach (var batch in superseded.Chunk(RetirementBatch))
        {
            token.ThrowIfCancellationRequested();
            using var tx = db.BeginTransaction();
            using var retire = new SourceRetirement(db, tx);
            foreach (string source in batch)
                if (retire.TryRetire(source)) retired++;
            tx.Commit();
        }
        return retired;
    }

    internal const int RetirementBatch = 64;

    /// <summary>Deletes the unstarted stages of one source inside the caller's write
    /// transaction, unless a stage is running or holds an unconfirmed outbox receipt.</summary>
    sealed class SourceRetirement : IDisposable
    {
        readonly SqliteCommand busy, delete;
        readonly SqliteParameter busySource, deleteSource;

        public SourceRetirement(SqliteConnection db, SqliteTransaction tx)
        {
            busy = db.CreateCommand();
            busy.Transaction = tx;
            busy.CommandText = """
                SELECT EXISTS(SELECT 1 FROM work_node n WHERE n.source=$source AND n.state='running')
                    OR EXISTS(SELECT 1 FROM work_node n JOIN work_outbox o ON o.node=n.id WHERE n.source=$source AND o.confirmed=0)
                """;
            busySource = busy.Parameters.Add("$source", SqliteType.Text);
            delete = db.CreateCommand();
            delete.Transaction = tx;
            delete.CommandText = """
                DELETE FROM work_edge WHERE node IN (SELECT id FROM work_node WHERE source=$source AND state IN ('ready','retry'));
                DELETE FROM work_schedule WHERE node IN (SELECT id FROM work_node WHERE source=$source AND state IN ('ready','retry'));
                DELETE FROM work_node WHERE source=$source AND state IN ('ready','retry');
                DELETE FROM work_dispatch_order WHERE source=$source;
                DELETE FROM work_source WHERE source=$source AND NOT EXISTS(SELECT 1 FROM work_node WHERE source=$source);
                """;
            deleteSource = delete.Parameters.Add("$source", SqliteType.Text);
        }

        public bool TryRetire(string source)
        {
            busySource.Value = source;
            if (Convert.ToInt64(busy.ExecuteScalar()) != 0) return false;
            deleteSource.Value = source;
            delete.ExecuteNonQuery();
            return true;
        }

        public void Dispose()
        {
            busy.Dispose();
            delete.Dispose();
        }
    }

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> retiredProfiles = new(StringComparer.OrdinalIgnoreCase);
}
