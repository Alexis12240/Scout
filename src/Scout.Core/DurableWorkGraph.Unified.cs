using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace Scout.Core;

public sealed partial class DurableWorkGraph
{
    void InitializeUnified(SqliteConnection db)
    {
        Execute(db, """
            CREATE INDEX IF NOT EXISTS work_node_stage_state_updated ON work_node(stage, state, updated_ms DESC);
            CREATE INDEX IF NOT EXISTS work_source_profile_path ON work_source(profile, path COLLATE NOCASE);
            CREATE TABLE IF NOT EXISTS work_profile_cursor(profile TEXT PRIMARY KEY, path TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS work_session(id TEXT PRIMARY KEY, started_ms INTEGER NOT NULL, last_ms INTEGER NOT NULL, state TEXT NOT NULL, snapshot_json TEXT NOT NULL);
            INSERT OR IGNORE INTO work_scheduler_meta(key, value) VALUES('paused', 0);
            """);
    }

    public bool Paused
    {
        get
        {
            using var db = Open();
            using var c = db.CreateCommand();
            c.CommandText = "SELECT value FROM work_scheduler_meta WHERE key='paused'";
            return c.ExecuteScalar() is long v && v != 0;
        }
        set
        {
            using var db = Open();
            Execute(db, "INSERT INTO work_scheduler_meta(key,value) VALUES('paused',$p) ON CONFLICT(key) DO UPDATE SET value=excluded.value",
                ("$p", value ? 1 : 0));
        }
    }

    public string Cursor(string profile)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profile);
        using var db = Open();
        using var c = db.CreateCommand();
        c.CommandText = "SELECT path FROM work_profile_cursor WHERE profile=$p";
        c.Parameters.AddWithValue("$p", profile);
        return c.ExecuteScalar() as string ?? "";
    }

    public void Cursor(string profile, string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profile);
        ArgumentNullException.ThrowIfNull(path);
        RetryBusy(() =>
        {
            using var db = Open();
            Execute(db, "INSERT INTO work_profile_cursor(profile,path) VALUES($p,$path) ON CONFLICT(profile) DO UPDATE SET path=excluded.path",
                ("$p", profile), ("$path", path));
        });
    }

    public void SaveSession(SemanticSessionSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        RetryBusy(() =>
        {
            using var db = Open();
            Execute(db, """
                INSERT INTO work_session(id,started_ms,last_ms,state,snapshot_json) VALUES($i,$s,$l,$t,$j)
                ON CONFLICT(id) DO UPDATE SET last_ms=excluded.last_ms,state=excluded.state,snapshot_json=excluded.snapshot_json
                """,
                ("$i", snapshot.Id), ("$s", snapshot.StartedMs), ("$l", snapshot.LastWallMs),
                ("$t", snapshot.State), ("$j", JsonSerializer.Serialize(snapshot)));
        });
    }

    public IReadOnlyList<SemanticSessionSnapshot> Sessions()
    {
        using var db = Open();
        using var c = db.CreateCommand();
        c.CommandText = "SELECT snapshot_json FROM work_session ORDER BY started_ms DESC LIMIT 100";
        using var r = c.ExecuteReader();
        var result = new List<SemanticSessionSnapshot>();
        while (r.Read())
        {
            result.Add(JsonSerializer.Deserialize<SemanticSessionSnapshot>(r.GetString(0))!);
        }
        return result;
    }

    public SemanticSessionClock StartSession(TimeProvider? time = null, Action<SemanticSessionSnapshot>? save = null)
    {
        foreach (var old in Sessions().Where(s => s.State is not ("Ended" or "Interrupted")))
        {
            SaveSession(SemanticSessionClock.Interrupted(old, (time ?? TimeProvider.System).GetUtcNow().ToUnixTimeMilliseconds()));
        }
        return new SemanticSessionClock(save ?? SaveSession, time);
    }

    public void BindInputPlan(WorkLease lease, SemanticInputPlan plan, Func<bool> current)
    {
        ArgumentNullException.ThrowIfNull(lease);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(current);
        if (plan.Version != 1 || plan.Inputs < 1 || string.IsNullOrWhiteSpace(plan.Transform)
            || plan.InputDigest.Length != 64 || !plan.InputDigest.All(Uri.IsHexDigit))
        {
            throw new ArgumentException("Invalid prepared input plan.", nameof(plan));
        }

        string source = SourceOfNodeId(lease.Id);
        string json = JsonSerializer.Serialize(plan);
        using var db = Open();
        using var tx = db.BeginTransaction();
        Fence(db, lease);
        if (!current())
        {
            long nowObsolete = Now;
            Execute(db, "UPDATE work_node SET state='obsolete',owner=NULL,lease_until=0,updated_ms=$now WHERE id=$id",
                ("$id", lease.Id), ("$now", nowObsolete));
            ReleaseUnusedOwner(db, lease.Owner);
            tx.Commit();
            Changes.Touch(lease.Id);
            throw new SemanticSourceChangedException("La revisión cambió antes de preparar sus entradas.");
        }

        string? previous;
        using (var read = db.CreateCommand())
        {
            read.Transaction = tx;
            read.CommandText = "SELECT input_plan_json FROM work_source WHERE source=$s";
            read.Parameters.AddWithValue("$s", source);
            previous = read.ExecuteScalar() as string;
        }
        long now = Now;
        if (previous is not null && !string.Equals(previous, json, StringComparison.Ordinal))
        {
            Execute(db, "UPDATE work_node SET checkpoint=0,updated_ms=$now WHERE id=$id",
                ("$id", lease.Id), ("$now", now));
        }
        Execute(db, "UPDATE work_source SET input_plan_json=$json,updated_ms=$now WHERE source=$s",
            ("$json", json), ("$now", now), ("$s", source));
        tx.Commit();
    }

    public SemanticInputPlan? InputPlan(string source)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        using var db = Open();
        using var c = db.CreateCommand();
        c.CommandText = "SELECT input_plan_json FROM work_source WHERE source=$s";
        c.Parameters.AddWithValue("$s", source);
        return c.ExecuteScalar() is string json && json.Length > 0
            ? JsonSerializer.Deserialize<SemanticInputPlan>(json)
            : null;
    }

    public void Checkpoint(WorkLease lease, int completed, Func<bool> current, Action save, bool commit = false)
    {
        ArgumentNullException.ThrowIfNull(lease);
        ArgumentOutOfRangeException.ThrowIfNegative(completed);
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(save);

        using (var db = Open())
        {
            Fence(db, lease);
            if (!current())
            {
                using var txObsolete = db.BeginTransaction();
                Fence(db, lease);
                Execute(db, "UPDATE work_node SET state='obsolete',owner=NULL,lease_until=0,updated_ms=$now WHERE id=$id",
                    ("$id", lease.Id), ("$now", Now));
                ReleaseUnusedOwner(db, lease.Owner);
                txObsolete.Commit();
                Changes.Touch(lease.Id);
                throw new SemanticSourceChangedException("La revisión del documento cambió durante el trabajo.");
            }
        }

        // Durable vector/media write first. Crash here replays idempotently.
        save();

        using (var db = Open())
        {
            using var tx = db.BeginTransaction();
            Fence(db, lease);
            long now = Now;
            if (!current())
            {
                Execute(db, "UPDATE work_node SET state='obsolete',owner=NULL,lease_until=0,updated_ms=$now WHERE id=$id",
                    ("$id", lease.Id), ("$now", now));
                ReleaseUnusedOwner(db, lease.Owner);
                tx.Commit();
                Changes.Touch(lease.Id);
                throw new SemanticSourceChangedException("La revisión cambió al publicar; el buscador la excluirá por firma.");
            }

            if (commit)
            {
                Execute(db, "INSERT INTO work_outbox VALUES($id,$receipt,$now) ON CONFLICT(node) DO UPDATE SET receipt=excluded.receipt,confirmed=excluded.confirmed",
                    ("$id", lease.Id), ("$receipt", "vectors-committed"), ("$now", now));
                Execute(db, "UPDATE work_node SET checkpoint=MAX(checkpoint,$c),state='completed',owner=NULL,lease_until=0,error=NULL,updated_ms=$now WHERE id=$id",
                    ("$c", completed), ("$now", now), ("$id", lease.Id));
                Execute(db, "UPDATE work_source SET updated_ms=$now WHERE source=$s",
                    ("$now", now), ("$s", SourceOfNodeId(lease.Id)));
                ReleaseUnusedOwner(db, lease.Owner);
            }
            else
            {
                Execute(db, "UPDATE work_node SET checkpoint=MAX(checkpoint,$c),lease_until=$until,updated_ms=$now WHERE id=$id",
                    ("$c", completed), ("$until", now + 600_000), ("$now", now), ("$id", lease.Id));
            }
            tx.Commit();
        }
        if (commit)
        {
            Changes.Touch(lease.Id);
            MaybeRunPeriodicMaintenance();
        }
    }

    public bool ExcludeEmpty(IndexedDocument document, string profile, Func<bool> current)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(profile);
        ArgumentNullException.ThrowIfNull(current);
        if (document.Bytes != 0) throw new ArgumentException("Solo se excluyen por vacío los archivos de cero bytes.");
        if (!current()) return false;

        string source = Source(document, profile);
        string stage = profile.Contains("|media-v1|", StringComparison.Ordinal) ? "media" : "embedding";
        string nodeId = source + "/" + stage;
        string publishId = source + "/publish";
        long now = Now;

        using var db = Open();
        using var tx = db.BeginTransaction();
        BindCore(db, source, document, profile);
        EnqueueCore(db, source, stage, Array.Empty<string>());
        EnqueueCore(db, source, "publish", [nodeId]);
        if (!current()) { tx.Rollback(); return false; }

        int changed = Execute(db, """
            UPDATE work_node
            SET state='empty', error=NULL, retry_at=0, owner=NULL, lease_until=0, updated_ms=$now
            WHERE id IN ($nodeId, $publishId)
              AND (state IN ('ready','retry','empty','completed') OR (state='running' AND lease_until<=$now))
            """, ("$now", now), ("$nodeId", nodeId), ("$publishId", publishId));
        tx.Commit();
        if (changed > 0) Changes.Touch(source);
        return changed > 0;
    }

    public int RearmImageDimensionRetries(string profile)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profile);
        using var db = Open();
        using var c = db.CreateCommand();
        c.CommandText = """
            UPDATE work_node
            SET state='retry', retry_at=0, attempts=CASE WHEN state='dead_letter' THEN 0 ELSE attempts END, updated_ms=$n
            WHERE stage='media'
              AND state IN ('retry','dead_letter')
              AND retry_at>0
              AND (error LIKE 'media-exit:6:%' OR error LIKE '%lector multimedia terminó con error 6')
              AND source IN (
                SELECT source FROM work_source
                WHERE (profile=$p OR substr(profile, 1, length($p) + 1) = $p || '|')
                  AND (lower(path) LIKE '%.jpg' OR lower(path) LIKE '%.jpeg' OR lower(path) LIKE '%.png' OR lower(path) LIKE '%.tif' OR lower(path) LIKE '%.tiff' OR lower(path) LIKE '%.bmp' OR lower(path) LIKE '%.webp')
              )
            """;
        c.Parameters.AddWithValue("$p", profile);
        c.Parameters.AddWithValue("$n", Now);
        int updated = c.ExecuteNonQuery();
        if (updated > 0) Changes.TouchAll();
        return updated;
    }

    public (int Pending, int Done) ActivitySummary(DateTimeOffset since, string? activeProfilePrefix = null)
    {
        string? prefix = string.IsNullOrWhiteSpace(activeProfilePrefix) ? null : activeProfilePrefix;
        using var db = Open();
        using var c = db.CreateCommand();
        c.CommandText = """
            SELECT
                (SELECT count(*)
                 FROM work_node n
                 JOIN work_source s ON s.source = n.source
                 WHERE n.stage IN ('embedding', 'media')
                   AND n.state IN ('ready', 'retry', 'running')
                   AND ($prefix IS NULL OR substr(s.profile, 1, length($prefix)) = $prefix)
                   AND NOT EXISTS (
                     SELECT 1 FROM work_source newer
                     JOIN work_node nn ON nn.source = newer.source AND nn.stage = n.stage
                     WHERE newer.path COLLATE NOCASE = s.path COLLATE NOCASE
                       AND newer.profile = s.profile
                       AND newer.source <> s.source
                       AND nn.state IN ('ready', 'retry', 'running', 'completed', 'empty')
                       AND (
                           newer.created_ms > s.created_ms
                           OR (newer.created_ms = s.created_ms AND newer.rowid > s.rowid)
                       )
                   )),
                (SELECT count(*)
                 FROM work_node n
                 JOIN work_source s ON s.source = n.source
                 WHERE n.stage IN ('embedding', 'media')
                   AND n.state = 'completed'
                   AND n.updated_ms >= $since
                   AND ($prefix IS NULL OR substr(s.profile, 1, length($prefix)) = $prefix))
            """;
        c.Parameters.AddWithValue("$since", since.ToUnixTimeMilliseconds());
        c.Parameters.AddWithValue("$prefix", prefix ?? (object)DBNull.Value);
        using var r = c.ExecuteReader();
        r.Read();
        return (r.GetInt32(0), r.GetInt32(1));
    }

    public (int Pending, int Done) ActivitySummary(DateTimeOffset since, IReadOnlyList<string> activeProfiles)
    {
        ArgumentNullException.ThrowIfNull(activeProfiles);
        var exact = activeProfiles
            .Where(static p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (exact.Length == 0)
        {
            return ActivitySummary(since, activeProfilePrefix: null);
        }

        string placeholders = string.Join(", ", Enumerable.Range(0, exact.Length).Select(static i => $"$p{i}"));
        using var db = Open();
        using var c = db.CreateCommand();
        c.CommandText = $"""
            SELECT
                (SELECT count(*)
                 FROM work_node n
                 JOIN work_source s ON s.source = n.source
                 WHERE n.stage IN ('embedding', 'media')
                   AND s.profile IN ({placeholders})
                   AND n.state IN ('ready', 'retry', 'running')
                   AND NOT EXISTS (
                     SELECT 1 FROM work_source newer
                     JOIN work_node nn ON nn.source = newer.source AND nn.stage = n.stage
                     WHERE newer.path COLLATE NOCASE = s.path COLLATE NOCASE
                       AND newer.profile = s.profile
                       AND newer.source <> s.source
                       AND nn.state IN ('ready', 'retry', 'running', 'completed', 'empty')
                       AND (
                           newer.created_ms > s.created_ms
                           OR (newer.created_ms = s.created_ms AND newer.rowid > s.rowid)
                       )
                   )),
                (SELECT count(*)
                 FROM work_node n
                 JOIN work_source s ON s.source = n.source
                 WHERE n.stage IN ('embedding', 'media')
                   AND s.profile IN ({placeholders})
                   AND n.state = 'completed'
                   AND n.updated_ms >= $since)
            """;
        c.Parameters.AddWithValue("$since", since.ToUnixTimeMilliseconds());
        for (int i = 0; i < exact.Length; i++)
        {
            c.Parameters.AddWithValue($"$p{i}", exact[i]);
        }
        using var r = c.ExecuteReader();
        r.Read();
        return (r.GetInt32(0), r.GetInt32(1));
    }

    public string PendingIssues(IEnumerable<IndexedDocument>? current = null)
    {
        var revisions = current?
            .GroupBy(d => d.Path, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(d => (d.Stamp, d.Bytes, d.RevisionEpoch)).ToHashSet(), StringComparer.OrdinalIgnoreCase);

        using var db = Open();
        using var c = db.CreateCommand();
        c.CommandText = """
            SELECT s.path, n.error, n.retry_at, s.stamp, s.bytes, s.epoch
            FROM work_node n
            JOIN work_source s ON s.source = n.source
            WHERE n.stage IN ('embedding', 'media')
              AND n.state IN ('retry', 'dead_letter')
              AND n.error IS NOT NULL
              AND n.error NOT IN ('', 'resume-at-checkpoint', 'superseded_revision', 'superseded_profile')
            ORDER BY n.updated_ms DESC
            """;
        using var rows = c.ExecuteReader();
        var lines = new List<string>();
        long now = Now;
        while (rows.Read())
        {
            string path = rows.GetString(0);
            if (revisions is not null && (!revisions.TryGetValue(path, out var signatures)
                || !signatures.Contains((rows.GetInt64(3), rows.GetInt64(4), rows.GetInt32(5)))))
            {
                continue;
            }
            string reason = rows.GetString(1);
            if (reason == "body-unavailable")
            {
                reason = "El texto de esta revisión todavía no está disponible; se comprobará en otra pasada.";
            }
            else if (reason.StartsWith("media-exit:6:", StringComparison.Ordinal) || reason.EndsWith("lector multimedia terminó con error 6", StringComparison.Ordinal))
            {
                reason = "La imagen excedía el límite anterior de dimensiones. Pendiente de procesar con reducción.";
            }
            long retry = rows.GetInt64(2);
            string when = retry <= now
                ? "Disponible para reintentar automáticamente"
                : "Reintento a partir de: " + DateTimeOffset.FromUnixTimeMilliseconds(retry).ToLocalTime().ToString("g");
            lines.Add(path + "\n" + reason + "\n" + when);
        }
        return string.Join("\n\n", lines);
    }

    public string Report()
    {
        using var db = Open();
        using var c = db.CreateCommand();
        c.CommandText = "SELECT state, COUNT(*), COALESCE(SUM(checkpoint), 0) FROM work_node WHERE stage IN ('embedding', 'media') GROUP BY state ORDER BY state";
        using var r = c.ExecuteReader();
        var parts = new List<string>();
        while (r.Read())
        {
            parts.Add($"{r.GetString(0)}: {r.GetInt64(1)} ({r.GetInt64(2)} fragmentos confirmados)");
        }
        return string.Join(" · ", parts);
    }

    public int RetireSupersededPending(int batchLimit = 2000, CancellationToken token = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(batchLimit, 1);
        token.ThrowIfCancellationRequested();
        long now = Now;
        var sources = new List<string>();
        using var db = Open();
        using (var select = db.CreateCommand())
        {
            select.CommandText = """
                SELECT s.source
                FROM work_source s
                JOIN work_node n ON n.source = s.source AND n.stage IN ('embedding', 'media')
                WHERE (n.state IN ('ready', 'retry') OR (n.state = 'running' AND n.lease_until <= $now))
                  AND EXISTS (
                    SELECT 1 FROM work_source newer
                    JOIN work_node nn ON nn.source = newer.source AND nn.stage = n.stage
                    WHERE newer.path COLLATE NOCASE = s.path COLLATE NOCASE
                      AND newer.profile = s.profile
                      AND newer.source <> s.source
                      AND nn.state IN ('ready', 'retry', 'running', 'completed', 'empty')
                      AND (
                          newer.epoch > s.epoch
                          OR (newer.epoch = s.epoch AND newer.updated_ms > s.updated_ms)
                          OR (newer.epoch = s.epoch AND newer.updated_ms = s.updated_ms AND newer.created_ms > s.created_ms)
                          OR (newer.epoch = s.epoch AND newer.updated_ms = s.updated_ms AND newer.created_ms = s.created_ms AND newer.rowid > s.rowid)
                      )
                  )
                LIMIT $limit
                """;
            select.Parameters.AddWithValue("$now", now);
            select.Parameters.AddWithValue("$limit", batchLimit);
            using var reg = token.Register(select.Cancel);
            using var rows = select.ExecuteReader();
            while (rows.Read())
            {
                token.ThrowIfCancellationRequested();
                sources.Add(rows.GetString(0));
            }
        }
        if (sources.Count == 0) return 0;
        int retired = 0;
        foreach (string[] batch in sources.Chunk(RetirementBatch))
        {
            token.ThrowIfCancellationRequested();
            using var tx = db.BeginTransaction();
            using var retire = new SourceRetirement(db, tx);
            long expireNow = Now;
            foreach (string source in batch)
            {
                Execute(db, "UPDATE work_node SET state='retry',owner=NULL,lease_until=0,updated_ms=$now WHERE source=$s AND state='running' AND lease_until<=$now",
                    ("$s", source), ("$now", expireNow));
                if (retire.TryRetire(source)) retired++;
            }
            tx.Commit();
        }
        if (retired > 0) Changes.TouchAll();
        return retired;
    }

    public int RetireInactiveProfilePending(IReadOnlyList<string> activeProfiles, int batchLimit = 2000, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(activeProfiles);
        ArgumentOutOfRangeException.ThrowIfLessThan(batchLimit, 1);
        token.ThrowIfCancellationRequested();
        var exact = activeProfiles
            .Where(static p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (exact.Length == 0) return 0;

        string placeholders = string.Join(", ", Enumerable.Range(0, exact.Length).Select(static i => $"$p{i}"));
        long now = Now;
        var sources = new List<string>();
        using var db = Open();
        using (var select = db.CreateCommand())
        {
            select.CommandText = $"""
                SELECT s.source
                FROM work_source s
                JOIN work_node n ON n.source = s.source AND n.stage IN ('embedding', 'media')
                WHERE s.profile NOT IN ({placeholders})
                  AND (n.state IN ('ready', 'retry') OR (n.state = 'running' AND n.lease_until <= $now))
                  AND NOT EXISTS(SELECT 1 FROM work_node r WHERE r.source = s.source AND r.state = 'running' AND r.lease_until > $now)
                  AND NOT EXISTS(SELECT 1 FROM work_node r JOIN work_outbox o ON o.node = r.id WHERE r.source = s.source AND o.confirmed = 0)
                LIMIT $limit
                """;
            select.Parameters.AddWithValue("$now", now);
            select.Parameters.AddWithValue("$limit", batchLimit);
            for (int i = 0; i < exact.Length; i++)
            {
                select.Parameters.AddWithValue($"$p{i}", exact[i]);
            }
            using var reg = token.Register(select.Cancel);
            using var rows = select.ExecuteReader();
            while (rows.Read())
            {
                token.ThrowIfCancellationRequested();
                sources.Add(rows.GetString(0));
            }
        }
        if (sources.Count == 0) return 0;
        int retired = 0;
        foreach (string[] batch in sources.Chunk(RetirementBatch))
        {
            token.ThrowIfCancellationRequested();
            using var tx = db.BeginTransaction();
            using var retire = new SourceRetirement(db, tx);
            long expireNow = Now;
            foreach (string source in batch)
            {
                Execute(db, "UPDATE work_node SET state='retry',owner=NULL,lease_until=0,updated_ms=$now WHERE source=$s AND state='running' AND lease_until<=$now",
                    ("$s", source), ("$now", expireNow));
                if (retire.TryRetire(source)) retired++;
            }
            tx.Commit();
        }
        if (retired > 0) Changes.TouchAll();
        return retired;
    }

    public int RemoveDocumentLinks(IReadOnlyList<string> paths, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (paths.Count == 0) return 0;
        token.ThrowIfCancellationRequested();
        var sources = new List<string>();
        using var db = Open();
        using (var find = db.CreateCommand())
        {
            find.CommandText = "SELECT source FROM work_source WHERE path IN (SELECT value FROM json_each($paths))";
            find.Parameters.AddWithValue("$paths", JsonSerializer.Serialize(paths));
            using var reg = token.Register(find.Cancel);
            using var rows = find.ExecuteReader();
            while (rows.Read())
            {
                token.ThrowIfCancellationRequested();
                sources.Add(rows.GetString(0));
            }
        }
        if (sources.Count == 0) return 0;
        int removed = 0;
        foreach (string[] batch in sources.Chunk(RetirementBatch))
        {
            token.ThrowIfCancellationRequested();
            using var tx = db.BeginTransaction();
            foreach (string source in batch)
            {
                Execute(db, """
                    DELETE FROM work_edge WHERE node IN (SELECT id FROM work_node WHERE source=$s);
                    DELETE FROM work_schedule WHERE node IN (SELECT id FROM work_node WHERE source=$s);
                    DELETE FROM work_outbox WHERE node IN (SELECT id FROM work_node WHERE source=$s);
                    DELETE FROM work_node WHERE source=$s;
                    DELETE FROM work_dispatch_order WHERE source=$s;
                    DELETE FROM work_source WHERE source=$s;
                    """, ("$s", source));
                removed++;
            }
            tx.Commit();
        }
        if (removed > 0) Changes.TouchAll();
        return removed;
    }

    static string SourceOfNodeId(string nodeId)
    {
        int slash = nodeId.LastIndexOf('/');
        return slash > 0 ? nodeId[..slash] : nodeId;
    }
}
