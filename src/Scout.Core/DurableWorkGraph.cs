using Microsoft.Data.Sqlite;
using System.Collections.Concurrent;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace Scout.Core;

public sealed record WorkLease(string Id, string Owner, long Fence);
public sealed record WorkBinding(string Source, IndexedDocument Document, string Profile);

/// <summary>Durable dependency admission and a replayable publication receipt. Side effects
/// remain idempotent in their owning store; no distributed transaction is implied.</summary>
public sealed partial class DurableWorkGraph
{
    public const int MaxFailedAttempts = 8;
    readonly string connection;
    public string DatabasePath { get; }
    readonly string owner = Guid.NewGuid().ToString("N");
    readonly TimeProvider clock;
    readonly ConcurrentDictionary<string, byte> rearmedBuilds = new(StringComparer.Ordinal);
    public static string CurrentBuildStamp { get; } = ResolveCurrentBuildStamp();
    static string ResolveCurrentBuildStamp()
    {
        var entry = Assembly.GetEntryAssembly();
        string version = entry?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? typeof(DurableWorkGraph).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? entry?.GetName().Version?.ToString()
            ?? typeof(DurableWorkGraph).Assembly.GetName().Version?.ToString()
            ?? "dev";
        return $"{version}|{typeof(DurableWorkGraph).Module.ModuleVersionId:N}";
    }
    static readonly Lazy<(int Pid,long Started)> processIdentity=new(()=>
    {
        using var process=System.Diagnostics.Process.GetCurrentProcess();
        return (process.Id,process.StartTime.ToUniversalTime().Ticks);
    });
    long Now => clock.GetUtcNow().ToUnixTimeMilliseconds();
    internal static bool IsTransientBusy(Exception error) => error is SqliteException sqlite && sqlite.SqliteErrorCode is 5 or 6;
    internal static T RetryBusy<T>(Func<T> operation, CancellationToken token = default)
    {
        for (int attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try { return operation(); }
            catch (Exception error) when (attempt < 2 && IsTransientBusy(error)) { Thread.Sleep(50 * (attempt + 1)); }
        }
    }
    internal static void RetryBusy(Action operation, CancellationToken token = default) => RetryBusy(() => { operation(); return 0; }, token);
    // Opening a graph repeats schema checks, a write transaction, owner pruning and the
    // abandoned-lease scan; a store reuses one instance (IndexStore.WorkGraph).
    static long constructions;
    internal static long Constructions => Interlocked.Read(ref constructions);
    public DurableWorkGraph(string path, TimeProvider? timeProvider = null)
    {
        DatabasePath=Path.GetFullPath(path);
        Interlocked.Increment(ref constructions);
        clock = timeProvider ?? TimeProvider.System;
        connection = new SqliteConnectionStringBuilder { DataSource = DatabasePath, DefaultTimeout = 10 }.ToString();
        using var db = Open();
        DerivedRetention.EnableIncrementalAutoVacuumOnFreshDatabase(db);
        EnsureJournalModeWal(db);
        Execute(db, """
            CREATE TABLE IF NOT EXISTS work_node(id TEXT PRIMARY KEY,source TEXT NOT NULL,stage TEXT NOT NULL,
              state TEXT NOT NULL DEFAULT 'ready',owner TEXT,fence INTEGER NOT NULL DEFAULT 0,
              lease_until INTEGER NOT NULL DEFAULT 0,retry_at INTEGER NOT NULL DEFAULT 0,
              attempts INTEGER NOT NULL DEFAULT 0,checkpoint INTEGER NOT NULL DEFAULT 0,error TEXT,
              updated_ms INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE IF NOT EXISTS work_edge(node TEXT NOT NULL,dependency TEXT NOT NULL,PRIMARY KEY(node,dependency));
            CREATE TABLE IF NOT EXISTS work_outbox(node TEXT PRIMARY KEY,receipt TEXT NOT NULL,confirmed INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS work_owner(owner TEXT PRIMARY KEY,pid INTEGER NOT NULL,started INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS work_source(source TEXT PRIMARY KEY,path TEXT,title TEXT,root TEXT,stamp INTEGER,bytes INTEGER,epoch INTEGER,profile TEXT,document TEXT NOT NULL DEFAULT '',
              content_version INTEGER NOT NULL DEFAULT 0,characters INTEGER NOT NULL DEFAULT 0,created_ms INTEGER NOT NULL DEFAULT 0,updated_ms INTEGER NOT NULL DEFAULT 0,input_plan_json TEXT);
            CREATE INDEX IF NOT EXISTS work_ready ON work_node(state,retry_at);
            CREATE INDEX IF NOT EXISTS work_node_publish_active ON work_node(source) WHERE stage='publish' AND state IN ('ready','retry','running');
            CREATE INDEX IF NOT EXISTS work_node_owner_state ON work_node(owner,state);
            CREATE INDEX IF NOT EXISTS work_edge_dependency ON work_edge(dependency);
            CREATE INDEX IF NOT EXISTS work_source_path_profile ON work_source(path,profile);
            CREATE INDEX IF NOT EXISTS work_source_path_nocase_profile ON work_source(path COLLATE NOCASE,profile);
            CREATE INDEX IF NOT EXISTS work_source_profile_order ON work_source(profile,epoch DESC,updated_ms DESC,created_ms DESC,source);
            """);
        EnsureColumn(db, "work_source", "document", "TEXT NOT NULL DEFAULT ''");
        EnsureColumn(db, "work_source", "content_version", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn(db, "work_source", "characters", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn(db, "work_source", "created_ms", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn(db, "work_source", "updated_ms", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn(db, "work_source", "input_plan_json", "TEXT");
        EnsureColumn(db, "work_node", "updated_ms", "INTEGER NOT NULL DEFAULT 0");
        InitializeScheduling(db);
        InitializeRecovery(db);
        InitializeRetirement(db);
        InitializeUnified(db);
        PruneUnusedOwners(db);
        var abandoned = new List<string>();
        using (var command = db.CreateCommand())
        {
            command.CommandText = "SELECT DISTINCT o.owner,o.pid,o.started FROM work_owner o JOIN work_node n ON n.owner=o.owner WHERE n.state='running'";
            using var rows = command.ExecuteReader();
            while (rows.Read())
            {
                bool alive;
                try { using var candidate = System.Diagnostics.Process.GetProcessById(rows.GetInt32(1)); alive = candidate.StartTime.ToUniversalTime().Ticks == rows.GetInt64(2); }
                catch (ArgumentException) { alive = false; }
                catch (InvalidOperationException) { alive = false; }
                catch (System.ComponentModel.Win32Exception) { alive = true; }
                if (!alive) abandoned.Add(rows.GetString(0));
            }
        }
        foreach (string previous in abandoned) Execute(db, "UPDATE work_node SET lease_until=0 WHERE owner=$owner AND state='running'", ("$owner", previous));
        if (abandoned.Count > 0) Changes.TouchAll();
    }
    // Constructor/observation does not create ownership. Claims register process
    // identity in the same write transaction as the lease; released instances can
    // claim again safely even after a different instance prunes their old row.
    static void PruneUnusedOwners(SqliteConnection db)=>Execute(db,"""
        DELETE FROM work_owner WHERE owner IN (
          SELECT o.owner FROM work_owner o
          WHERE NOT EXISTS(SELECT 1 FROM work_node n WHERE n.owner=o.owner AND n.state='running')
          LIMIT 128);
        """);
    static void ReleaseUnusedOwner(SqliteConnection db,string released)=>Execute(db,"""
        DELETE FROM work_owner WHERE owner=$owner
          AND NOT EXISTS(SELECT 1 FROM work_node WHERE owner=$owner AND state='running');
        """,("$owner",released));
    SqliteConnection Open()
    {
        var db = new SqliteConnection(connection);
        db.Open();
        Execute(db, "PRAGMA synchronous=NORMAL; PRAGMA mmap_size=268435456; PRAGMA temp_store=MEMORY;");
        SqlitePlannerStatistics.RefreshDue(db);
        return db;
    }

    /// <summary>Refresh planner statistics now, e.g. right after a pass planned its work, so
    /// selection seeks that pass's sources among hundreds of thousands of ready nodes.
    /// Periodic refreshes ride on <see cref="Open"/> (see <see cref="SqlitePlannerStatistics"/>).</summary>
    internal void RefreshPlannerStatistics() { using var db = new SqliteConnection(connection); db.Open(); SqlitePlannerStatistics.Refresh(db, 10); }
    static int Execute(SqliteConnection db, string sql, params (string Name, object? Value)[] values)
    { using var command = db.CreateCommand(); command.CommandText = sql; foreach (var value in values) command.Parameters.AddWithValue(value.Name, value.Value ?? DBNull.Value); return command.ExecuteNonQuery(); }
    public static string Source(IndexedDocument document, string profile) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        System.Text.Json.JsonSerializer.Serialize(new object[] { document.Path.ToUpperInvariant(), document.Stamp, document.Bytes, document.RevisionEpoch, profile }))));
    public void Bind(string source, IndexedDocument document, string profile)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source); ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(profile);
        RetryBusy(() =>
        {
            using var db = Open(); using var tx = db.BeginTransaction();
            BindCore(db, source, document, profile);
            tx.Commit();
        });
        Changes.Touch(source);
    }
    static void EnsureJournalModeWal(SqliteConnection db)
    {
        using var check = db.CreateCommand();
        check.CommandText = "PRAGMA journal_mode;";
        if (!string.Equals(check.ExecuteScalar() as string, "wal", StringComparison.OrdinalIgnoreCase))
            Execute(db, "PRAGMA journal_mode=WAL;");
    }
    static void EnsureColumn(SqliteConnection db, string table, string column, string definition)
    {
        using var columns = db.CreateCommand();
        columns.CommandText = $"PRAGMA table_info({table})";
        using var rows = columns.ExecuteReader();
        while (rows.Read())
            if (string.Equals(rows.GetString(1), column, StringComparison.OrdinalIgnoreCase))
                return;
        Execute(db, $"ALTER TABLE {table} ADD COLUMN {column} {definition}");
    }
    void BindCore(SqliteConnection db, string source, IndexedDocument document, string profile)
    {
        bool exists;
        using (var previous = db.CreateCommand())
        {
            previous.CommandText = "SELECT path,stamp,bytes,epoch,profile FROM work_source WHERE source=$source";
            previous.Parameters.AddWithValue("$source", source); using var rows = previous.ExecuteReader(); exists = rows.Read();
            if (exists && (!string.Equals(rows.GetString(0), document.Path, StringComparison.OrdinalIgnoreCase)
                || rows.GetInt64(1) != document.Stamp || rows.GetInt64(2) != document.Bytes
                || rows.GetInt32(3) != document.RevisionEpoch || rows.GetString(4) != profile))
                throw new ArgumentException("La identidad de una fuente durable no se puede reasignar.", nameof(source));
        }
        long now = Now;
        if (!exists)
            Execute(db, """
                INSERT INTO work_source(source,path,title,root,stamp,bytes,epoch,profile,document,content_version,characters,created_ms,updated_ms)
                VALUES($source,$path,$title,$root,$stamp,$bytes,$epoch,$profile,'',$cv,$chars,$now,$now)
                """,
                ("$source", source), ("$path", document.Path), ("$title", document.Title), ("$root", document.Root),
                ("$stamp", document.Stamp), ("$bytes", document.Bytes), ("$epoch", document.RevisionEpoch),
                ("$profile", profile), ("$cv", document.ContentVersion), ("$chars", document.Characters), ("$now", now));
        else
            // An extractor version may change while identical input retains the same
            // durable source ID. Refresh recovery metadata only after the live owner
            // has yielded/expired; never mutate another owner's expected revision.
            Execute(db, """
                UPDATE work_source SET content_version=$cv,characters=$chars,updated_ms=$now,document=''
                WHERE source=$source AND (content_version!=$cv OR characters!=$chars OR document!='')
                  AND NOT EXISTS(SELECT 1 FROM work_node n WHERE n.source=$source AND n.state='running' AND n.lease_until>=$now)
                """, ("$source", source), ("$cv", document.ContentVersion), ("$chars", document.Characters), ("$now", now));
    }
    internal static IndexedDocument ReadBoundDocument(SqliteDataReader rows, int pathCol, int titleCol, int rootCol, int stampCol, int bytesCol, int epochCol, int docJsonCol, int contentVersionCol, int charactersCol)
    {
        if (!rows.IsDBNull(docJsonCol))
        {
            string json = rows.GetString(docJsonCol);
            if (json.Length > 0)
                return System.Text.Json.JsonSerializer.Deserialize<IndexedDocument>(json)!;
        }
        int cv = rows.IsDBNull(contentVersionCol) ? 0 : rows.GetInt32(contentVersionCol);
        int chars = rows.IsDBNull(charactersCol) ? 0 : rows.GetInt32(charactersCol);
        return new(rows.GetString(pathCol), rows.GetString(titleCol), rows.GetString(rootCol), rows.GetInt64(stampCol), rows.GetInt64(bytesCol), chars, cv, rows.GetInt32(epochCol));
    }
    public IReadOnlyList<WorkBinding> PendingBindings(string profile)
    {
        using var db = Open(); using var c = db.CreateCommand();
        c.CommandText = "SELECT s.source,s.path,s.title,s.root,s.stamp,s.bytes,s.epoch,s.document,s.content_version,s.characters FROM work_source s JOIN work_node n ON n.source=s.source AND n.stage='publish' WHERE s.profile=$profile AND n.state IN ('ready','retry','running') ORDER BY s.epoch DESC,s.updated_ms DESC,s.created_ms DESC,s.rowid DESC";
        c.Parameters.AddWithValue("$profile", profile); using var rows = c.ExecuteReader(); var bindings = new List<WorkBinding>();
        while (rows.Read()) bindings.Add(new(rows.GetString(0), ReadBoundDocument(rows, 1, 2, 3, 4, 5, 6, 7, 8, 9), profile));
        return bindings;
    }
    /// <summary>Sources among <paramref name="sources"/> whose publication stage exists
    /// and is still runnable/in-flight: their durable plan can still run without re-planning.</summary>
    internal IReadOnlySet<string> UnfinishedPublications(IReadOnlyCollection<string> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        var result = new HashSet<string>(StringComparer.Ordinal);
        if (sources.Count == 0) return result;
        using var db = Open(); using var c = db.CreateCommand();
        c.CommandText = "SELECT DISTINCT source FROM work_node WHERE stage='publish' AND state IN ('ready','retry','running') AND source IN (SELECT value FROM json_each($sources))";
        c.Parameters.AddWithValue("$sources", System.Text.Json.JsonSerializer.Serialize(sources));
        using var rows = c.ExecuteReader();
        while (rows.Read()) result.Add(rows.GetString(0));
        return result;
    }
    public string Enqueue(string source, string stage, params string[] dependencies)
    {
        string id = source + "/" + stage;
        if (dependencies.Contains(id) || dependencies.Any(d => !d.StartsWith(source + "/", StringComparison.Ordinal))) throw new ArgumentException("Dependencias inválidas.");
        RetryBusy(() =>
        {
            using var db = Open(); using var tx = db.BeginTransaction();
            EnqueueCore(db, source, stage, dependencies);
            tx.Commit();
        });
        Changes.Touch(source); return id;
    }
    string EnqueueCore(SqliteConnection db, string source, string stage, string[] dependencies)
    {
        string id = source + "/" + stage;
        if (dependencies.Contains(id) || dependencies.Any(d => !d.StartsWith(source + "/", StringComparison.Ordinal)))
            throw new ArgumentException("Dependencias inválidas.");
        Execute(db, "INSERT OR IGNORE INTO work_node(id,source,stage) VALUES($id,$source,$stage)", ("$id", id), ("$source", source), ("$stage", stage));
        foreach (string dependency in dependencies)
        {
            using var check = db.CreateCommand(); check.CommandText = "WITH RECURSIVE parents(id) AS (SELECT $d UNION SELECT e.dependency FROM work_edge e JOIN parents p ON e.node=p.id) SELECT count(*) FROM parents WHERE id=$id";
            check.Parameters.AddWithValue("$d", dependency); check.Parameters.AddWithValue("$id", id);
            if (Convert.ToInt32(check.ExecuteScalar()) != 0) throw new ArgumentException("Ciclo en el grafo de trabajo.");
            Execute(db, "INSERT OR IGNORE INTO work_edge VALUES($id,$d)", ("$id", id), ("$d", dependency));
        }
        Execute(db, "INSERT OR IGNORE INTO work_schedule(node,family,queued_at) VALUES($id,$stage,$now)", ("$id", id), ("$stage", stage), ("$now", Now));
        return id;
    }
    internal void RegisterPlan(string source, IndexedDocument document, string profile,
        IReadOnlyList<(string Stage, string[] Dependencies, WorkScheduleOptions Options)> stages)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(profile);
        ArgumentNullException.ThrowIfNull(stages);
        foreach (var stage in stages)
            ValidateScheduleOptions(stage.Options);
        RetryBusy(() =>
        {
            using var db = Open();
            using var tx = db.BeginTransaction();
            BindCore(db, source, document, profile);
            long now = Now;
            foreach (var stage in stages)
            {
                string id = EnqueueCore(db, source, stage.Stage, stage.Dependencies);
                ScheduleCore(db, now, id, stage.Options);
            }
            tx.Commit();
        });
        Changes.Touch(source);
    }

    internal void RegisterAndObserveExtraction(
        string source,
        IndexedDocument document,
        string profile,
        IReadOnlyList<(string Stage, string[] Dependencies, WorkScheduleOptions Options)> stages,
        bool materialized,
        string observeId,
        string extractId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(profile);
        ArgumentNullException.ThrowIfNull(stages);
        foreach (var stage in stages)
            ValidateScheduleOptions(stage.Options);
        RetryBusy(() =>
        {
            using var db = Open();
            using var tx = db.BeginTransaction();
            BindCore(db, source, document, profile);
            long now = Now;
            foreach (var stage in stages)
            {
                string id = EnqueueCore(db, source, stage.Stage, stage.Dependencies);
                ScheduleCore(db, now, id, stage.Options);
            }
            Execute(db, """
                INSERT INTO work_outbox VALUES($obs,'catalog-revision-observed',$now)
                ON CONFLICT(node) DO UPDATE SET receipt=excluded.receipt,confirmed=excluded.confirmed;
                UPDATE work_node SET state='completed',owner=NULL,lease_until=0,error=NULL,updated_ms=$now
                WHERE id=$obs AND state!='completed';
                """, ("$obs", observeId), ("$now", now));
            if (!materialized)
            {
                using var checkRunning = db.CreateCommand();
                checkRunning.CommandText = "WITH RECURSIVE affected(id) AS (SELECT $id UNION SELECT e.node FROM work_edge e JOIN affected a ON e.dependency=a.id) SELECT count(*) FROM work_node WHERE id IN affected AND state='running' AND lease_until>=$now";
                checkRunning.Parameters.AddWithValue("$id", extractId);
                checkRunning.Parameters.AddWithValue("$now", now);
                if (Convert.ToInt32(checkRunning.ExecuteScalar()) == 0)
                {
                    int changed = Execute(db, """
                        WITH RECURSIVE affected(id) AS (SELECT $id UNION SELECT e.node FROM work_edge e JOIN affected a ON e.dependency=a.id)
                        UPDATE work_node SET state='ready',owner=NULL,retry_at=0,attempts=0 WHERE id IN affected AND state='completed';
                        """, ("$id", extractId));
                    if (changed > 0)
                    {
                        Execute(db, """
                            WITH RECURSIVE affected(id) AS (SELECT $id UNION SELECT e.node FROM work_edge e JOIN affected a ON e.dependency=a.id)
                            UPDATE work_schedule SET queued_at=$now WHERE node IN affected;
                            WITH RECURSIVE affected(id) AS (SELECT $id UNION SELECT e.node FROM work_edge e JOIN affected a ON e.dependency=a.id)
                            DELETE FROM work_outbox WHERE node IN affected;
                            """, ("$id", extractId), ("$now", now));
                    }
                }
            }
            tx.Commit();
        });
        Changes.Touch(source);
    }

    internal void CompleteAndPublish(WorkLease lease, string publishNodeId, string receipt, Func<bool> current)
    {
        RetryBusy(() =>
        {
            using var db = Open();
            using var tx = db.BeginTransaction();
            Fence(db, lease);
            long now = Now;
            if (!current())
            {
                Execute(db, "UPDATE work_node SET state='obsolete',owner=NULL,lease_until=0,updated_ms=$now WHERE id=$id", ("$id", lease.Id), ("$now", now));
                ReleaseUnusedOwner(db, lease.Owner);
                tx.Commit();
                Changes.Touch(lease.Id);
                throw new SemanticSourceChangedException("Revisión obsoleta al confirmar trabajo.");
            }
            Execute(db, """
                INSERT INTO work_outbox VALUES($id,$receipt,$now) ON CONFLICT(node) DO UPDATE SET receipt=excluded.receipt,confirmed=excluded.confirmed;
                UPDATE work_node SET state='completed',owner=NULL,lease_until=0,error=NULL,updated_ms=$now WHERE id=$id;
                INSERT INTO work_outbox VALUES($pub,$receipt,$now) ON CONFLICT(node) DO UPDATE SET receipt=excluded.receipt,confirmed=excluded.confirmed;
                UPDATE work_node SET state='completed',owner=NULL,lease_until=0,error=NULL,updated_ms=$now WHERE id=$pub;
                """, ("$id", lease.Id), ("$pub", publishNodeId), ("$receipt", receipt), ("$now", now));
            ReleaseUnusedOwner(db, lease.Owner);
            tx.Commit();
        });
        Changes.Touch(lease.Id);
        MaybeRunPeriodicMaintenance();
    }
    public WorkLease? Claim(string id)
    {
        var lease = RetryBusy(() =>
        {
            using var db = Open(); using var tx = db.BeginTransaction();
            var claimed = ClaimCore(db, id); tx.Commit();
            return claimed;
        });
        if (lease is not null) Changes.Touch(id); return lease;
    }
    WorkLease? ClaimCore(SqliteConnection db, string id)
    {
        int changed = Execute(db, """
            UPDATE work_node SET state='running',owner=$owner,fence=fence+1,lease_until=$until,attempts=attempts+1,error=NULL
            WHERE id=$id AND attempts < $maxAttempts
              AND ((state IN ('ready','retry') AND retry_at<=$now) OR (state='running' AND lease_until<$now))
              AND NOT EXISTS(SELECT 1 FROM work_edge e LEFT JOIN work_node d ON d.id=e.dependency
                WHERE e.node=$id AND (d.state IS NULL OR d.state!='completed'))
            """, ("$owner", owner), ("$until", Now + 600_000), ("$id", id), ("$now", Now), ("$maxAttempts", MaxFailedAttempts));
        if (changed != 1) return null;
        var identity=processIdentity.Value;
        Execute(db,"INSERT OR IGNORE INTO work_owner VALUES($owner,$pid,$started)",
            ("$owner",owner),("$pid",identity.Pid),("$started",identity.Started));
        PruneUnusedOwners(db);
        using var command = db.CreateCommand(); command.CommandText = "SELECT fence FROM work_node WHERE id=$id AND owner=$owner AND state='running'";
        command.Parameters.AddWithValue("$id", id); command.Parameters.AddWithValue("$owner", owner);
        return command.ExecuteScalar() is long fence ? new(id, owner, fence) : null;
    }
    public bool Completed(string id)
    { using var db = Open(); using var c = db.CreateCommand(); c.CommandText = "SELECT state='completed' FROM work_node WHERE id=$id"; c.Parameters.AddWithValue("$id", id); return c.ExecuteScalar() is long value && value == 1; }
    public void InvalidateMaterialization(string id)
    {
        TryInvalidateMaterialization(id);
    }

    public void Checkpoint(WorkLease lease, int completed)
    {
        using var db = Open(); using var tx = db.BeginTransaction(); Fence(db, lease);
        long now = Now;
        Execute(db, "UPDATE work_node SET checkpoint=MAX(checkpoint,$n),lease_until=$until,updated_ms=$now WHERE id=$id", ("$n", completed), ("$until", now + 600_000), ("$now", now), ("$id", lease.Id)); tx.Commit();
    }
    public void Complete(WorkLease lease, string receipt, Func<bool> current)
    {
        RetryBusy(() =>
        {
            using var db = Open(); using var tx = db.BeginTransaction(); Fence(db, lease);
            long now = Now;
            if (!current()) { Execute(db, "UPDATE work_node SET state='obsolete',owner=NULL,lease_until=0,updated_ms=$now WHERE id=$id", ("$id", lease.Id), ("$now", now)); ReleaseUnusedOwner(db,lease.Owner);tx.Commit(); Changes.Touch(lease.Id); throw new SemanticSourceChangedException("Revisión obsoleta al confirmar trabajo."); }
            Execute(db, "INSERT INTO work_outbox VALUES($id,$receipt,$now) ON CONFLICT(node) DO UPDATE SET receipt=excluded.receipt,confirmed=excluded.confirmed", ("$id", lease.Id), ("$receipt", receipt), ("$now", now));
            Execute(db, "UPDATE work_node SET state='completed',owner=NULL,lease_until=0,error=NULL,updated_ms=$now WHERE id=$id", ("$id", lease.Id), ("$now", now));
            ReleaseUnusedOwner(db, lease.Owner);
            tx.Commit();
        });
        Changes.Touch(lease.Id);
        MaybeRunPeriodicMaintenance();
    }

    /// <summary>Marks every stage of each source in <paramref name="sources"/> as completed
    /// in a single transaction, used by epoch batch commits for small documents.</summary>
    internal void CompleteSourceBatch(IReadOnlyList<(string Source, string Receipt)> sources, CancellationToken token = default)
        => CompleteSourceBatch(sources.Select(static s => (s.Source, s.Receipt, 0)).ToArray(), token);

    internal void CompleteSourceBatch(IReadOnlyList<(string Source, string Receipt, int CompletedChunks)> sources, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(sources);
        if (sources.Count == 0) return;
        token.ThrowIfCancellationRequested();
        long now = Now;
        using var db = Open();
        using var tx = db.BeginTransaction(deferred: false);

        using var outbox = db.CreateCommand();
        outbox.Transaction = tx;
        outbox.CommandText = """
            INSERT INTO work_outbox(node,receipt,confirmed)
            SELECT id,$receipt,$now FROM work_node WHERE source=$source
            ON CONFLICT(node) DO UPDATE SET receipt=excluded.receipt,confirmed=excluded.confirmed
            """;
        outbox.Parameters.Add("$source", SqliteType.Text);
        outbox.Parameters.Add("$receipt", SqliteType.Text);
        outbox.Parameters.Add("$now", SqliteType.Integer);
        outbox.Parameters["$now"].Value = now;
        outbox.Prepare();

        using var complete = db.CreateCommand();
        complete.Transaction = tx;
        complete.CommandText = """
            UPDATE work_node
            SET state='completed',
                owner=NULL,
                lease_until=0,
                error=NULL,
                updated_ms=$now,
                checkpoint=CASE WHEN stage IN ('embedding','media') THEN MAX(checkpoint,$chunks) ELSE checkpoint END
            WHERE source=$source
            """;
        complete.Parameters.Add("$source", SqliteType.Text);
        complete.Parameters.Add("$chunks", SqliteType.Integer);
        complete.Parameters.Add("$now", SqliteType.Integer);
        complete.Parameters["$now"].Value = now;
        complete.Prepare();

        using var touchSource = db.CreateCommand();
        touchSource.Transaction = tx;
        touchSource.CommandText = "UPDATE work_source SET updated_ms=$now WHERE source=$source";
        touchSource.Parameters.Add("$source", SqliteType.Text);
        touchSource.Parameters.Add("$now", SqliteType.Integer);
        touchSource.Parameters["$now"].Value = now;
        touchSource.Prepare();

        foreach (var (source, receipt, completedChunks) in sources)
        {
            token.ThrowIfCancellationRequested();
            outbox.Parameters["$source"].Value = source;
            outbox.Parameters["$receipt"].Value = receipt;
            outbox.ExecuteNonQuery();
            complete.Parameters["$source"].Value = source;
            complete.Parameters["$chunks"].Value = Math.Max(0, completedChunks);
            complete.ExecuteNonQuery();
            touchSource.Parameters["$source"].Value = source;
            touchSource.ExecuteNonQuery();
        }
        tx.Commit();
        foreach (var (source, _, _) in sources) Changes.Touch(source);
        MaybeRunPeriodicMaintenance(sources.Count);
    }
    public void Yield(WorkLease lease, string? reason, TimeSpan? retryAfter = null)
    {
        var delay = retryAfter ?? TimeSpan.FromSeconds(5);
        if (delay < TimeSpan.Zero || delay > TimeSpan.FromDays(30)) throw new ArgumentOutOfRangeException(nameof(retryAfter));
        RetryBusy(() =>
        {
            using var db = Open(); using var tx = db.BeginTransaction(); Fence(db, lease);
            long now = Now;
            if (delay == TimeSpan.Zero)
            {
                // Cooperative quantum yields are normal progress, never failed attempts.
                Execute(db, """
                    UPDATE work_node
                    SET state='retry',owner=NULL,lease_until=0,retry_at=$at,attempts=MAX(0,attempts-1),error=$error,updated_ms=$now
                    WHERE id=$id
                    """, ("$at", now), ("$error", reason), ("$now", now), ("$id", lease.Id));
            }
            else
            {
                Execute(db, """
                    UPDATE work_node
                    SET state=CASE WHEN attempts>=$maxAttempts THEN 'dead_letter' ELSE 'retry' END,
                        owner=NULL,lease_until=0,
                        retry_at=CASE WHEN attempts>=$maxAttempts THEN 0 ELSE $at END,
                        error=$error,
                        updated_ms=$now
                    WHERE id=$id
                    """, ("$at", checked(now + (long)Math.Ceiling(delay.TotalMilliseconds))), ("$error", reason), ("$now", now), ("$id", lease.Id), ("$maxAttempts", MaxFailedAttempts));
            }
            ReleaseUnusedOwner(db, lease.Owner);
            tx.Commit();
        });
        Changes.Touch(lease.Id);
    }

    /// <summary>Once per Scout build/version stamp (recorded in <c>work_scheduler_meta</c>),
    /// re-arms recoverable <c>dead_letter</c> nodes caused by transient/fixed batch, repair,
    /// or media unit failures so upgraded builds finish previously stranded work while
    /// leaving unrecoverable IO or access faults untouched.</summary>
    public int RearmRecoverableDeadLetters(string buildStamp, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(buildStamp);
        if (buildStamp.Length > 256) throw new ArgumentOutOfRangeException(nameof(buildStamp));
        token.ThrowIfCancellationRequested();
        string metaKey = "dead-letter-rearm:" + buildStamp;
        if (rearmedBuilds.ContainsKey(metaKey)) return 0;

        using var db = Open();
        using (var check = db.CreateCommand())
        {
            check.CommandText = "SELECT 1 FROM work_scheduler_meta WHERE key=$key";
            check.Parameters.AddWithValue("$key", metaKey);
            using var reg = token.Register(check.Cancel);
            if (check.ExecuteScalar() is not null)
            {
                rearmedBuilds.TryAdd(metaKey, 0);
                return 0;
            }
        }

        int rearmed = 0;
        using (var tx = db.BeginTransaction())
        {
            int inserted = Execute(db, "INSERT OR IGNORE INTO work_scheduler_meta(key,value) VALUES($key,$now)",
                ("$key", metaKey), ("$now", Now));
            if (inserted == 1)
            {
                rearmed = Execute(db, """
                    UPDATE work_node
                    SET state='ready', owner=NULL, lease_until=0, retry_at=0, attempts=0, error=NULL
                    WHERE state='dead_letter'
                      AND (
                        (stage IN ('embedding', 'media') AND error IN ('resume-at-checkpoint', 'repair-failed', 'media-unit-failed'))
                        OR (stage = 'extract' AND error = 'repair-failed')
                      )
                    """);
            }
            tx.Commit();
        }

        rearmedBuilds.TryAdd(metaKey, 0);
        if (rearmed > 0) Changes.TouchAll();
        return rearmed;
    }

    /// <summary>Re-arms an <c>extract</c> node left in <c>dead_letter</c> by an older
    /// build when the current reader skips opening the source stream (for example
    /// unsupported formats), so metadata verification can commit cleanly.</summary>
    internal bool RearmUnsupportedDeadLetter(string source)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        using var db = Open();
        int changed = Execute(db, """
            UPDATE work_node
            SET state='ready', owner=NULL, lease_until=0, retry_at=0, attempts=0, error=NULL, updated_ms=$now
            WHERE id=$id AND state='dead_letter'
            """, ("$id", source + "/extract"), ("$now", Now));
        if (changed > 0) Changes.Touch(source + "/extract");
        return changed > 0;
    }

    void Fence(SqliteConnection db, WorkLease lease)
    {
        using var c = db.CreateCommand(); c.CommandText = "SELECT count(*) FROM work_node WHERE id=$id AND owner=$owner AND fence=$fence AND state='running' AND lease_until>=$now";
        c.Parameters.AddWithValue("$id", lease.Id); c.Parameters.AddWithValue("$owner", lease.Owner); c.Parameters.AddWithValue("$fence", lease.Fence); c.Parameters.AddWithValue("$now", Now);
        if (Convert.ToInt32(c.ExecuteScalar()) != 1) throw new SemanticSourceChangedException("Lease del grafo vencido o reemplazado.");
    }
}
