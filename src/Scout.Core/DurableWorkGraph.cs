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
        Execute(db, """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS work_node(id TEXT PRIMARY KEY,source TEXT NOT NULL,stage TEXT NOT NULL,
              state TEXT NOT NULL DEFAULT 'ready',owner TEXT,fence INTEGER NOT NULL DEFAULT 0,
              lease_until INTEGER NOT NULL DEFAULT 0,retry_at INTEGER NOT NULL DEFAULT 0,
              attempts INTEGER NOT NULL DEFAULT 0,checkpoint INTEGER NOT NULL DEFAULT 0,error TEXT);
            CREATE TABLE IF NOT EXISTS work_edge(node TEXT NOT NULL,dependency TEXT NOT NULL,PRIMARY KEY(node,dependency));
            CREATE TABLE IF NOT EXISTS work_outbox(node TEXT PRIMARY KEY,receipt TEXT NOT NULL,confirmed INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS work_owner(owner TEXT PRIMARY KEY,pid INTEGER NOT NULL,started INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS work_source(source TEXT PRIMARY KEY,path TEXT,title TEXT,root TEXT,stamp INTEGER,bytes INTEGER,epoch INTEGER,profile TEXT,document TEXT NOT NULL DEFAULT '');
            CREATE INDEX IF NOT EXISTS work_ready ON work_node(state,retry_at);
            CREATE INDEX IF NOT EXISTS work_node_owner_state ON work_node(owner,state);
            CREATE INDEX IF NOT EXISTS work_edge_dependency ON work_edge(dependency);
            CREATE INDEX IF NOT EXISTS work_source_path_profile ON work_source(path,profile);
            """);
        bool hasDocument = false;
        using (var columns = db.CreateCommand()) { columns.CommandText = "PRAGMA table_info(work_source)"; using var rows = columns.ExecuteReader(); while (rows.Read()) hasDocument |= rows.GetString(1) == "document"; }
        if (!hasDocument) Execute(db, "ALTER TABLE work_source ADD COLUMN document TEXT NOT NULL DEFAULT ''");
        InitializeScheduling(db);
        InitializeRecovery(db);
        InitializeRetirement(db);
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
        Execute(db, "PRAGMA synchronous=NORMAL;");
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
        using var db = Open(); using var tx = db.BeginTransaction();
        BindCore(db, source, document, profile);
        tx.Commit();
        Changes.Touch(source);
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
        string serialized = System.Text.Json.JsonSerializer.Serialize(document);
        if (!exists)
            Execute(db, "INSERT INTO work_source VALUES($source,$path,$title,$root,$stamp,$bytes,$epoch,$profile,$document)",
                ("$source", source), ("$path", document.Path), ("$title", document.Title), ("$root", document.Root),
                ("$stamp", document.Stamp), ("$bytes", document.Bytes), ("$epoch", document.RevisionEpoch),
                ("$profile", profile), ("$document", serialized));
        else
            // An extractor version may change while identical input retains the same
            // durable source ID. Refresh recovery metadata only after the live owner
            // has yielded/expired; never mutate another owner's expected revision.
            Execute(db, """
                UPDATE work_source SET document=$document WHERE source=$source AND document!=$document
                  AND NOT EXISTS(SELECT 1 FROM work_node n WHERE n.source=$source AND n.state='running' AND n.lease_until>=$now)
                """, ("$source", source), ("$document", serialized), ("$now", Now));
    }
    public IReadOnlyList<WorkBinding> PendingBindings(string profile)
    {
        using var db = Open(); using var c = db.CreateCommand(); c.CommandText = "SELECT s.source,s.path,s.title,s.root,s.stamp,s.bytes,s.epoch,s.document FROM work_source s JOIN work_node n ON n.source=s.source AND n.stage='publish' WHERE s.profile=$profile AND n.state!='completed'";
        c.Parameters.AddWithValue("$profile", profile); using var rows = c.ExecuteReader(); var bindings = new List<WorkBinding>();
        while (rows.Read()) bindings.Add(new(rows.GetString(0), rows.GetString(7).Length > 0 ? System.Text.Json.JsonSerializer.Deserialize<IndexedDocument>(rows.GetString(7))! : new(rows.GetString(1), rows.GetString(2), rows.GetString(3), rows.GetInt64(4), rows.GetInt64(5), RevisionEpoch: rows.GetInt32(6)), profile)); return bindings;
    }
    /// <summary>Sources among <paramref name="sources"/> whose publication stage exists
    /// and is not completed: their durable plan can still run without re-planning.</summary>
    internal IReadOnlySet<string> UnfinishedPublications(IReadOnlyCollection<string> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        var result = new HashSet<string>(StringComparer.Ordinal);
        if (sources.Count == 0) return result;
        using var db = Open(); using var c = db.CreateCommand();
        c.CommandText = "SELECT DISTINCT source FROM work_node WHERE stage='publish' AND state!='completed' AND source IN (SELECT value FROM json_each($sources))";
        c.Parameters.AddWithValue("$sources", System.Text.Json.JsonSerializer.Serialize(sources));
        using var rows = c.ExecuteReader();
        while (rows.Read()) result.Add(rows.GetString(0));
        return result;
    }
    public string Enqueue(string source, string stage, params string[] dependencies)
    {
        string id = source + "/" + stage;
        if (dependencies.Contains(id) || dependencies.Any(d => !d.StartsWith(source + "/", StringComparison.Ordinal))) throw new ArgumentException("Dependencias inválidas.");
        using var db = Open(); using var tx = db.BeginTransaction();
        EnqueueCore(db, source, stage, dependencies);
        tx.Commit(); Changes.Touch(source); return id;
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
        Changes.Touch(source);
    }
    public WorkLease? Claim(string id)
    {
        using var db = Open(); using var tx = db.BeginTransaction();
        var lease = ClaimCore(db, id); tx.Commit(); if (lease is not null) Changes.Touch(id); return lease;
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
        Execute(db, "UPDATE work_node SET checkpoint=MAX(checkpoint,$n),lease_until=$until WHERE id=$id", ("$n", completed), ("$until", Now + 600_000), ("$id", lease.Id)); tx.Commit();
    }
    public void Complete(WorkLease lease, string receipt, Func<bool> current)
    {
        using var db = Open(); using var tx = db.BeginTransaction(); Fence(db, lease);
        if (!current()) { Execute(db, "UPDATE work_node SET state='obsolete',owner=NULL,lease_until=0 WHERE id=$id", ("$id", lease.Id)); ReleaseUnusedOwner(db,lease.Owner);tx.Commit(); Changes.Touch(lease.Id); throw new SemanticSourceChangedException("Revisión obsoleta al confirmar trabajo."); }
        Execute(db, "INSERT INTO work_outbox VALUES($id,$receipt,$now) ON CONFLICT(node) DO UPDATE SET receipt=excluded.receipt,confirmed=excluded.confirmed", ("$id", lease.Id), ("$receipt", receipt), ("$now", Now));
        Execute(db, "UPDATE work_node SET state='completed',owner=NULL,lease_until=0 WHERE id=$id", ("$id", lease.Id));
        ReleaseUnusedOwner(db, lease.Owner);
        tx.Commit();
        Changes.Touch(lease.Id);
        MaybeRunPeriodicMaintenance();
    }

    /// <summary>Marks every stage of each source in <paramref name="sources"/> as completed
    /// in a single transaction, used by epoch batch commits for small documents.</summary>
    internal void CompleteSourceBatch(IReadOnlyList<(string Source, string Receipt)> sources, CancellationToken token = default)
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
        complete.CommandText = "UPDATE work_node SET state='completed',owner=NULL,lease_until=0 WHERE source=$source AND state!='completed'";
        complete.Parameters.Add("$source", SqliteType.Text);
        complete.Prepare();

        foreach (var (source, receipt) in sources)
        {
            token.ThrowIfCancellationRequested();
            outbox.Parameters["$source"].Value = source;
            outbox.Parameters["$receipt"].Value = receipt;
            outbox.ExecuteNonQuery();
            complete.Parameters["$source"].Value = source;
            complete.ExecuteNonQuery();
        }
        tx.Commit();
        foreach (var (source, _) in sources) Changes.Touch(source);
        if (Interlocked.Add(ref completionCounter, sources.Count) >= PeriodicMaintenanceEveryCompletions)
        {
            Interlocked.Exchange(ref completionCounter, 0);
            MaybeRunPeriodicMaintenance();
        }
    }
    public void Yield(WorkLease lease, string reason, TimeSpan? retryAfter = null)
    {
        var delay = retryAfter ?? TimeSpan.FromSeconds(5);
        if (delay < TimeSpan.Zero || delay > TimeSpan.FromDays(30)) throw new ArgumentOutOfRangeException(nameof(retryAfter));
        using var db = Open(); using var tx = db.BeginTransaction(); Fence(db, lease);
        if (delay == TimeSpan.Zero)
        {
            // Cooperative quantum yields are normal progress, never failed attempts.
            Execute(db, """
                UPDATE work_node
                SET state='retry',owner=NULL,lease_until=0,retry_at=$at,attempts=MAX(0,attempts-1),error=$error
                WHERE id=$id
                """, ("$at", Now), ("$error", reason), ("$id", lease.Id));
        }
        else
        {
            Execute(db, """
                UPDATE work_node
                SET state=CASE WHEN attempts>=$maxAttempts THEN 'dead_letter' ELSE 'retry' END,
                    owner=NULL,lease_until=0,
                    retry_at=CASE WHEN attempts>=$maxAttempts THEN 0 ELSE $at END,
                    error=$error
                WHERE id=$id
                """, ("$at", checked(Now + (long)Math.Ceiling(delay.TotalMilliseconds))), ("$error", reason), ("$id", lease.Id), ("$maxAttempts", MaxFailedAttempts));
        }
        ReleaseUnusedOwner(db, lease.Owner);
        tx.Commit();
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

    void Fence(SqliteConnection db, WorkLease lease)
    {
        using var c = db.CreateCommand(); c.CommandText = "SELECT count(*) FROM work_node WHERE id=$id AND owner=$owner AND fence=$fence AND state='running' AND lease_until>=$now";
        c.Parameters.AddWithValue("$id", lease.Id); c.Parameters.AddWithValue("$owner", lease.Owner); c.Parameters.AddWithValue("$fence", lease.Fence); c.Parameters.AddWithValue("$now", Now);
        if (Convert.ToInt32(c.ExecuteScalar()) != 1) throw new SemanticSourceChangedException("Lease del grafo vencido o reemplazado.");
    }
}
