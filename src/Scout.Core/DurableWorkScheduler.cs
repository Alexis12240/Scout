using Microsoft.Data.Sqlite;

namespace Scout.Core;

/// <summary>Predicted cost of a bounded work unit. Byte fields reserve Scout payload/I/O
/// admission quanta, not physical disk traffic or model process memory.</summary>
public sealed record WorkCostEstimate(double Milliseconds = 0, long MemoryBytes = 0, long VramBytes = 0,
    long ReadBytes = 0, long WriteBytes = 0);
public sealed record WorkBudget(int MaxConcurrent, long MemoryBytes, long VramBytes, long ReadBytes,
    long WriteBytes, double EstimatedMilliseconds = double.MaxValue);
internal sealed record WindowCandidate(ScheduledWork Work, long Turn);
public sealed record WorkScheduleOptions(string Family, int Priority = 0, WorkCostEstimate? Estimate = null);
public sealed record ScheduledWork(string Id, string Source, string Stage, string Family, int Priority,
    long QueuedAt, WorkCostEstimate Estimate, WorkBinding? Binding = null);
public sealed record WorkGraphCompactionResult(
    int DeletedNodes,
    int DeletedEdges,
    int DeletedOutbox,
    int DeletedSchedules,
    int DeletedSources,
    int DeletedOwners,
    bool WalCheckpointed,
    bool WalTruncated,
    long WalBytesBefore,
    long WalBytesAfter,
    long ReclaimedPages);

/// <summary>Defers heavy background maintenance during a startup grace window after
/// hidden Windows boot (--background) and cancels immediately on user interaction.</summary>
public sealed class BackgroundBootGracePolicy(TimeProvider? timeProvider = null, TimeSpan? graceDuration = null)
{
    public static readonly TimeSpan DefaultGraceDuration = TimeSpan.FromSeconds(45);
    readonly object gate = new();
    readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    readonly TimeSpan duration = graceDuration is { } d && d >= TimeSpan.Zero ? d : DefaultGraceDuration;
    DateTimeOffset graceUntil = DateTimeOffset.MinValue;

    public void Arm()
    {
        lock (gate)
        {
            graceUntil = clock.GetUtcNow() + duration;
        }
    }

    public void Cancel()
    {
        lock (gate)
        {
            graceUntil = DateTimeOffset.MinValue;
        }
    }

    public bool IsActive
    {
        get
        {
            lock (gate)
            {
                return clock.GetUtcNow() < graceUntil;
            }
        }
    }
}

/// <summary>Tracks system suspend/resume state and grants a short grace window after
/// resume so heavy maintenance, app scanning, and automatic indexing defer cleanly
/// while interactive search and UI wake settle.</summary>
public sealed class SystemResumeGracePolicy(TimeProvider? timeProvider = null, TimeSpan? graceDuration = null)
{
    public static readonly TimeSpan DefaultGraceDuration = TimeSpan.FromSeconds(15);
    readonly object gate = new();
    readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    readonly TimeSpan duration = graceDuration is { } d && d >= TimeSpan.Zero ? d : DefaultGraceDuration;
    DateTimeOffset graceUntil = DateTimeOffset.MinValue;
    bool suspended;
    long epoch;

    public bool IsSuspended { get { lock (gate) return suspended; } }

    public bool IsGraceActive
    {
        get
        {
            lock (gate)
            {
                return !suspended && clock.GetUtcNow() < graceUntil;
            }
        }
    }

    public bool ShouldDeferBackgroundWork
    {
        get
        {
            lock (gate)
            {
                return suspended || clock.GetUtcNow() < graceUntil;
            }
        }
    }

    public long Epoch { get { lock (gate) return epoch; } }

    public long OnSuspend()
    {
        lock (gate)
        {
            suspended = true;
            graceUntil = DateTimeOffset.MinValue;
            return ++epoch;
        }
    }

    public long OnResume()
    {
        lock (gate)
        {
            suspended = false;
            graceUntil = clock.GetUtcNow() + duration;
            return ++epoch;
        }
    }

    public void CancelGrace()
    {
        lock (gate)
        {
            suspended = false;
            graceUntil = DateTimeOffset.MinValue;
        }
    }

    /// <summary>Returns false if the process suspended or resumed while the UI probe beat was in flight.</summary>
    public bool ShouldObserveBeat(long startedEpoch)
    {
        lock (gate)
        {
            return !suspended && epoch == startedEpoch;
        }
    }
}

/// <summary>Persisted priority, aging, cost learning and aggregate reservation admission.
/// Side-store commits still belong to their owning stores and existing work fences.</summary>
public sealed partial class DurableWorkGraph
{
    const long AgingMilliseconds = 5000;
    const int PeriodicMaintenanceEveryCompletions = 256;
    const long PeriodicWalCheckpointBytes = 8L * 1024 * 1024;
    long completionCounter;
    long periodicMaintenanceRuns;
    long scopedCandidateQueries;
    internal long PeriodicMaintenanceRuns => Interlocked.Read(ref periodicMaintenanceRuns);
    /// <summary>Ordered candidate queries over a whole pass scope: the expensive
    /// selection that sorts every ready stage of the pass's sources.</summary>
    internal long ScopedCandidateQueries => Interlocked.Read(ref scopedCandidateQueries);

    void InitializeScheduling(SqliteConnection db)
    {
        using var tx = db.BeginTransaction();
        Execute(db, """
            CREATE TABLE IF NOT EXISTS work_schedule(
              node TEXT PRIMARY KEY,family TEXT NOT NULL,priority INTEGER NOT NULL DEFAULT 0,
              queued_at INTEGER NOT NULL,estimated_ms REAL NOT NULL DEFAULT 0,
              memory_bytes INTEGER NOT NULL DEFAULT 0,vram_bytes INTEGER NOT NULL DEFAULT 0,
              read_bytes INTEGER NOT NULL DEFAULT 0,write_bytes INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE IF NOT EXISTS work_cost_sample(
              family TEXT PRIMARY KEY,milliseconds REAL NOT NULL,memory_bytes INTEGER NOT NULL,
              vram_bytes INTEGER NOT NULL,read_bytes INTEGER NOT NULL,write_bytes INTEGER NOT NULL,samples INTEGER NOT NULL);
            CREATE INDEX IF NOT EXISTS work_schedule_family ON work_schedule(family);
            CREATE INDEX IF NOT EXISTS work_source_state ON work_node(source,state);
            CREATE INDEX IF NOT EXISTS work_node_ready_retry ON work_node(state,retry_at,source,id,stage,attempts) WHERE state IN ('ready','retry');
            CREATE INDEX IF NOT EXISTS work_node_running_lease ON work_node(state,lease_until,source,id,stage,attempts) WHERE state='running';
            CREATE INDEX IF NOT EXISTS work_node_source_ready ON work_node(source,state,retry_at,id,stage,attempts) WHERE state IN ('ready','retry');
            CREATE TABLE IF NOT EXISTS work_scheduler_meta(key TEXT PRIMARY KEY,value INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS work_dispatch_order(source TEXT PRIMARY KEY,turn INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS work_dispatch_lane(id INTEGER PRIMARY KEY CHECK(id=1),route INTEGER NOT NULL,burst INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS work_inference_lane(id INTEGER PRIMARY KEY CHECK(id=1),route INTEGER NOT NULL,burst INTEGER NOT NULL);
            """);
        // Graphs are opened for individual documents. Scan legacy nodes only once,
        // under the migration write transaction; Enqueue maintains subsequent rows.
        if (Execute(db, "INSERT OR IGNORE INTO work_scheduler_meta VALUES('schedule-schema',1)") == 1)
            Execute(db, "INSERT OR IGNORE INTO work_schedule(node,family,queued_at) SELECT id,stage,$now FROM work_node", ("$now", Now));
        tx.Commit();
    }

    static void ValidateScheduleOptions(WorkScheduleOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.Family);
        if (options.Family.Length > 256 || options.Priority is < -1000 or > 1000)
            throw new ArgumentOutOfRangeException(nameof(options));
        Validate(options.Estimate ?? new());
    }

    static void ScheduleCore(SqliteConnection db, long now, string id, WorkScheduleOptions options)
    {
        var estimate = options.Estimate ?? new();
        int changed = Execute(db, """
            INSERT INTO work_schedule(node,family,priority,queued_at,estimated_ms,memory_bytes,vram_bytes,read_bytes,write_bytes)
            SELECT id,$family,$priority,$now,$ms,$memory,$vram,$read,$write FROM work_node WHERE id=$id
            ON CONFLICT(node) DO UPDATE SET family=excluded.family,priority=excluded.priority,
              estimated_ms=excluded.estimated_ms,memory_bytes=excluded.memory_bytes,vram_bytes=excluded.vram_bytes,
              read_bytes=excluded.read_bytes,write_bytes=excluded.write_bytes
            WHERE EXISTS(SELECT 1 FROM work_node n WHERE n.id=$id AND n.state!='running');
            """, ("$id", id), ("$family", options.Family), ("$priority", options.Priority), ("$now", now),
            ("$ms", estimate.Milliseconds), ("$memory", estimate.MemoryBytes), ("$vram", estimate.VramBytes),
            ("$read", estimate.ReadBytes), ("$write", estimate.WriteBytes));
        if (changed == 0)
        {
            using var exists = db.CreateCommand();
            exists.CommandText = "SELECT 1 FROM work_node WHERE id=$id";
            exists.Parameters.AddWithValue("$id", id);
            if (exists.ExecuteScalar() is null)
                throw new ArgumentException("El nodo de trabajo no existe.", nameof(id));
        }
    }

    public void Schedule(string id, WorkScheduleOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ValidateScheduleOptions(options);
        using var db = Open();
        using var tx = db.BeginTransaction();
        ScheduleCore(db, Now, id, options);
        tx.Commit();
        Changes.Touch(id);
    }

    /// <summary>Read-only eligibility snapshot. ClaimScheduled/ClaimNext repeat admission
    /// inside the SQLite write transaction, so this snapshot is not a reservation.</summary>
    public IReadOnlyList<ScheduledWork> ReadyWork(WorkBudget budget, int limit = 100, CancellationToken token = default)
        => ReadyWork(budget, null, limit, token);

    /// <summary>Filter supported routes before taking the requested number of results.
    /// The predicate must be read-only; this method is still an advisory snapshot.</summary>
    public IReadOnlyList<ScheduledWork> ReadyWork(WorkBudget budget, Func<ScheduledWork, bool>? eligible,
        int limit = 100, CancellationToken token = default)
        => ReadyWork(budget, null, eligible, limit, token);

    internal IReadOnlyList<ScheduledWork> ReadyWork(WorkBudget budget, Func<string, int, bool, bool>? prefilter,
        Func<ScheduledWork, bool>? eligible, int limit = 100, CancellationToken token = default, string? sourcesJson = null,
        bool requireBinding = false, int? minPriority = null, int? sqlLimit = null)
    {
        Validate(budget);
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        token.ThrowIfCancellationRequested();
        if (limit == 0)
            return [];
        using var db = Open();
        var active = ActiveReservation(db, token);
        return Candidates(db, token, budgetFilter: budget, activeReservation: active, prefilter: prefilter, onlySourcesJson: sourcesJson,
                requireBinding: requireBinding, minPriority: minPriority, sqlLimit: sqlLimit)
            .Where(work => eligible is null || eligible(work))
            .Take(limit)
            .ToArray();
    }

    /// <summary>Eligibility for the shared ordering queue, including work waiting
    /// behind another domain's live reservation. Checks affordability of one unit;
    /// ClaimScheduled remains the atomic aggregate admission authority.</summary>
    public IReadOnlyList<ScheduledWork> DispatchCandidates(WorkBudget budget, Func<ScheduledWork, bool>? eligible = null, int limit = 100, CancellationToken token = default)
        => DispatchCandidates(budget, null, eligible, limit, token);

    internal IReadOnlyList<ScheduledWork> DispatchCandidates(WorkBudget budget, Func<string, int, bool, bool>? prefilter,
        Func<ScheduledWork, bool>? eligible = null, int limit = 100, CancellationToken token = default, string? sourcesJson = null,
        bool requireBinding = false, int? minPriority = null, int? sqlLimit = null)
    {
        Validate(budget);
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        token.ThrowIfCancellationRequested();
        if (limit == 0)
            return [];
        using var db = Open();
        var empty = (Count: 0, Cost: new WorkCostEstimate());
        return Candidates(db, token, budgetFilter: budget, activeReservation: empty, prefilter: prefilter, onlySourcesJson: sourcesJson,
                requireBinding: requireBinding, minPriority: minPriority, sqlLimit: sqlLimit)
            .Where(work => eligible is null || eligible(work))
            .Take(limit)
            .ToArray();
    }

    /// <summary>The dispatch-ordered candidates of one source: the same result as
    /// filtering <see cref="DispatchCandidates(WorkBudget, Func{ScheduledWork, bool}?, int, CancellationToken)"/>
    /// by source, without ordering the rest of the graph.</summary>
    public IReadOnlyList<ScheduledWork> SourceCandidates(WorkBudget budget, string source, int limit = 100, CancellationToken token = default)
    {
        Validate(budget);
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        token.ThrowIfCancellationRequested();
        if (limit == 0)
            return [];
        using var db = Open();
        var empty = (Count: 0, Cost: new WorkCostEstimate());
        return Candidates(db, token, budgetFilter: budget, activeReservation: empty, onlySource: source).Take(limit).ToArray();
    }

    // Called only after a coordinator has released its claims. It rotates the
    // remaining source units via dispatch-turn without resetting queued_at (which
    // would erase accumulated aging and starve multi-part documents), priorities,
    // retry deadlines, checkpoints or live reservations.
    internal bool RequeueSource(string source)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var check = db.CreateCommand();
        check.Transaction = tx;
        check.CommandText = """
            SELECT EXISTS(
              SELECT 1 FROM work_node n JOIN work_schedule s ON s.node=n.id
              WHERE n.source=$source AND n.state IN('ready','retry')
                AND NOT EXISTS(SELECT 1 FROM work_node r WHERE r.source=$source AND r.state='running' AND r.lease_until>=$now)
            );
            """;
        check.Parameters.AddWithValue("$source", source);
        check.Parameters.AddWithValue("$now", Now);
        bool exists = Convert.ToInt64(check.ExecuteScalar()) == 1;
        if (exists)
        {
            Execute(db, """
                INSERT INTO work_scheduler_meta(key,value) VALUES('dispatch-turn',1)
                ON CONFLICT(key) DO UPDATE SET value=value+1;
                INSERT INTO work_dispatch_order(source,turn)
                SELECT $source,value FROM work_scheduler_meta WHERE key='dispatch-turn'
                ON CONFLICT(source) DO UPDATE SET turn=excluded.turn;
                """, ("$source", source));
        }
        tx.Commit();
        if (exists) Changes.Touch(source);
        return exists;
    }

    internal (WorkDispatchRoute Route, int Burst)? DispatchLane() => Lane("work_dispatch_lane");

    /// <summary>Burst history of text and media only. The cross-domain lane also sees
    /// catalog, metadata and extraction releases several times a second, which would
    /// reset any text/media burst before it reaches two units.</summary>
    internal (WorkDispatchRoute Route, int Burst)? InferenceLane() => Lane("work_inference_lane");

    (WorkDispatchRoute Route, int Burst)? Lane(string table)
    {
        using var db = Open(); using var command = db.CreateCommand();
        command.CommandText = $"SELECT route,burst FROM {table} WHERE id=1";
        using var rows = command.ExecuteReader();
        if (!rows.Read()) return null;
        var route = (WorkDispatchRoute)rows.GetInt32(0);
        return Enum.IsDefined(route) ? (route, rows.GetInt32(1)) : null;
    }

    /// <summary>A lane already at its longest burst stays as it is: the change pump alone
    /// releases a turn every five seconds, all day, and an equal row is still a disk write.</summary>
    internal void RecordDispatchRoute(WorkDispatchRoute route)
    {
        using var db = Open();
        Execute(db, """
            INSERT INTO work_dispatch_lane(id,route,burst) VALUES(1,$route,1)
            ON CONFLICT(id) DO UPDATE SET
              burst=CASE WHEN route=excluded.route THEN MIN(2,burst+1) ELSE 1 END,
              route=excluded.route
            WHERE route<>excluded.route OR burst<>2;
            """ + (route is WorkDispatchRoute.Text or WorkDispatchRoute.Media ? """
            INSERT INTO work_inference_lane(id,route,burst) VALUES(1,$route,1)
            ON CONFLICT(id) DO UPDATE SET
              burst=CASE WHEN route=excluded.route THEN MIN(2,burst+1) ELSE 1 END,
              route=excluded.route
            WHERE route<>excluded.route OR burst<>2;
            """ : ""), ("$route", (int)route));
    }

    public WorkLease? ClaimNext(WorkBudget budget, CancellationToken token = default)
    {
        Validate(budget); token.ThrowIfCancellationRequested();
        using var db = Open(); using var tx = db.BeginTransaction();
        var active = ActiveReservation(db, token);
        var candidate = Candidates(db, token, budgetFilter: budget, activeReservation: active).FirstOrDefault();
        token.ThrowIfCancellationRequested();
        var lease = candidate is null ? null : ClaimCore(db, candidate.Id);
        if (lease is not null) ReserveCost(db, lease.Id, candidate!.Estimate);
        tx.Commit(); if (lease is not null) Changes.Touch(lease.Id); return lease;
    }

    public WorkLease? ClaimScheduled(string id, WorkBudget budget, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id); Validate(budget); token.ThrowIfCancellationRequested();
        using var db = Open(); using var tx = db.BeginTransaction();
        var active = ActiveReservation(db, token);
        var candidate = Candidates(db, token, id).SingleOrDefault();
        token.ThrowIfCancellationRequested();
        var lease = candidate is not null && Fits(budget, active, candidate.Estimate) ? ClaimCore(db, id) : null;
        if (lease is not null) ReserveCost(db, lease.Id, candidate!.Estimate);
        tx.Commit(); if (lease is not null) Changes.Touch(lease.Id); return lease;
    }

    static void ReserveCost(SqliteConnection db, string id, WorkCostEstimate estimate)
    {
        // Freeze the admitted prediction while this lease runs. Later family samples
        // cannot shrink or enlarge a live reservation behind another claimant's back.
        Execute(db, """
            UPDATE work_schedule SET estimated_ms=$ms,memory_bytes=$memory,vram_bytes=$vram,read_bytes=$read,write_bytes=$write WHERE node=$id
            """, ("$id", id), ("$ms", estimate.Milliseconds), ("$memory", estimate.MemoryBytes),
            ("$vram", estimate.VramBytes), ("$read", estimate.ReadBytes), ("$write", estimate.WriteBytes));
    }

    public WorkCostEstimate? CostEstimate(string family)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(family);
        using var db = Open(); using var command = db.CreateCommand();
        command.CommandText = "SELECT milliseconds,memory_bytes,vram_bytes,read_bytes,write_bytes FROM work_cost_sample WHERE family=$family";
        command.Parameters.AddWithValue("$family", family); using var rows = command.ExecuteReader();
        return rows.Read() ? new(rows.GetDouble(0), rows.GetInt64(1), rows.GetInt64(2), rows.GetInt64(3), rows.GetInt64(4)) : null;
    }

    /// <summary>Update measured completed-unit costs. Time uses EWMA; byte predictions keep
    /// the observed high-water mark, so a cheap sample cannot shrink another unit's quota.</summary>
    public void RecordCost(string family, WorkCostEstimate observed, double alpha = .25)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(family); Validate(observed);
        if (family.Length > 256 || !double.IsFinite(alpha) || alpha is <= 0 or > 1) throw new ArgumentOutOfRangeException(nameof(alpha));
        using var db = Open(); Execute(db, """
            INSERT INTO work_cost_sample VALUES($family,$ms,$memory,$vram,$read,$write,1)
            ON CONFLICT(family) DO UPDATE SET milliseconds=$alpha*excluded.milliseconds+(1-$alpha)*milliseconds,
              memory_bytes=MAX(memory_bytes,excluded.memory_bytes),vram_bytes=MAX(vram_bytes,excluded.vram_bytes),
              read_bytes=MAX(read_bytes,excluded.read_bytes),write_bytes=MAX(write_bytes,excluded.write_bytes),samples=samples+1;
            """, ("$family", family), ("$ms", observed.Milliseconds), ("$memory", observed.MemoryBytes), ("$vram", observed.VramBytes),
            ("$read", observed.ReadBytes), ("$write", observed.WriteBytes), ("$alpha", alpha));
    }

    IEnumerable<ScheduledWork> Candidates(SqliteConnection db, CancellationToken token, string? id = null,
        WorkBudget? budgetFilter = null, (int Count, WorkCostEstimate Cost)? activeReservation = null,
        Func<string, int, bool, bool>? prefilter = null, string? onlySource = null, string? onlySourcesJson = null,
        bool requireBinding = false, int? minPriority = null, int? sqlLimit = null)
        => CandidateRows(db, token, id, budgetFilter, activeReservation, prefilter, onlySource, onlySourcesJson, requireBinding, minPriority, sqlLimit).Select(row => row.Work);

    /// <summary>Ordered candidates of a whole pass scope with their dispatch turn, without
    /// budget filtering (the window applies the current budget when it serves a unit).</summary>
    internal (IReadOnlyList<WindowCandidate> Candidates, long? Wake) DispatchWindow(string sourcesJson, Func<string, int, bool, bool> prefilter, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcesJson); ArgumentNullException.ThrowIfNull(prefilter);
        token.ThrowIfCancellationRequested();
        using var db = Open();
        var rows = CandidateRows(db, token, prefilter: prefilter, onlySourcesJson: sourcesJson).ToArray();
        return (rows, Wake(db, "source IN (SELECT value FROM json_each($scope))", sourcesJson));
    }

    /// <summary>The candidates of one source, and the instant its next waiting stage
    /// becomes runnable by time alone (a retry deadline or an expiring lease).</summary>
    internal (IReadOnlyList<WindowCandidate> Candidates, long? Wake) SourceWindow(string source, Func<string, int, bool, bool> prefilter, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source); ArgumentNullException.ThrowIfNull(prefilter);
        token.ThrowIfCancellationRequested();
        using var db = Open();
        var rows = CandidateRows(db, token, prefilter: prefilter, onlySource: source).ToArray();
        return (rows, Wake(db, "source=$scope", source));
    }

    /// <summary>The first instant a stage in scope becomes runnable by time alone:
    /// a retry deadline passing or a live lease expiring.</summary>
    long? Wake(SqliteConnection db, string scope, string value)
    {
        using var command = db.CreateCommand();
        // 'ready' nodes always have retry_at=0; split retry and running into separate partial-index
        // branches so SQLite seeks work_node_ready_retry and work_node_running_lease without scanning ready rows.
        command.CommandText = $"""
            SELECT MIN(wake) FROM (
              SELECT MIN(retry_at) AS wake FROM work_node
              WHERE {scope} AND state='retry' AND retry_at>$now AND attempts<$maxAttempts
              UNION ALL
              SELECT MIN(lease_until+1) AS wake FROM work_node
              WHERE {scope} AND state='running' AND lease_until>=$now AND attempts<$maxAttempts
            )
            """;
        command.Parameters.AddWithValue("$scope", value);
        command.Parameters.AddWithValue("$now", Now);
        command.Parameters.AddWithValue("$maxAttempts", MaxFailedAttempts);
        return command.ExecuteScalar() is long wake ? wake : null;
    }

    internal long NowMilliseconds => Now;

    /// <summary>The persisted dispatch order, evaluated in memory at <paramref name="now"/>:
    /// priority plus aging, then dispatch turn, queue time and id, as in <see cref="CandidateRows"/>.</summary>
    internal static int CompareDispatchOrder(WindowCandidate left, WindowCandidate right, long now)
    {
        static long Rank(ScheduledWork work, long now) => work.Priority + Math.Max(0, (now - work.QueuedAt) / AgingMilliseconds);
        int order = Rank(right.Work, now).CompareTo(Rank(left.Work, now));
        if (order == 0) order = left.Turn.CompareTo(right.Turn);
        if (order == 0) order = left.Work.QueuedAt.CompareTo(right.Work.QueuedAt);
        return order != 0 ? order : string.CompareOrdinal(left.Work.Id, right.Work.Id);
    }

    internal const long DispatchWindowMilliseconds = AgingMilliseconds;

    IEnumerable<WindowCandidate> CandidateRows(SqliteConnection db, CancellationToken token, string? id = null,
        WorkBudget? budgetFilter = null, (int Count, WorkCostEstimate Cost)? activeReservation = null,
        Func<string, int, bool, bool>? prefilter = null, string? onlySource = null, string? onlySourcesJson = null,
        bool requireBinding = false, int? minPriority = null, int? sqlLimit = null)
    {
        double maxMs = double.MaxValue;
        long maxMem = long.MaxValue, maxVram = long.MaxValue, maxRead = long.MaxValue, maxWrite = long.MaxValue;
        bool hasBudgetFilter = budgetFilter is not null && activeReservation is not null;
        if (hasBudgetFilter)
        {
            if (activeReservation!.Value.Count >= budgetFilter!.MaxConcurrent) yield break;
            maxMs = budgetFilter.EstimatedMilliseconds - activeReservation.Value.Cost.Milliseconds;
            maxMem = budgetFilter.MemoryBytes - activeReservation.Value.Cost.MemoryBytes;
            maxVram = budgetFilter.VramBytes - activeReservation.Value.Cost.VramBytes;
            maxRead = budgetFilter.ReadBytes - activeReservation.Value.Cost.ReadBytes;
            maxWrite = budgetFilter.WriteBytes - activeReservation.Value.Cost.WriteBytes;
            if (maxMs < 0 || maxMem < 0 || maxVram < 0 || maxRead < 0 || maxWrite < 0) yield break;
        }
        using var command = db.CreateCommand();
        // The node/source restriction is spelled as a plain equality, never "$x IS NULL OR",
        // so SQLite seeks the primary key or work_source_state instead of evaluating and
        // sorting every ready node in the graph. Filtering before ORDER BY keeps the same
        // relative order among the remaining nodes.
        // A dispatcher pass restricts the scan to its own registered sources (a JSON array),
        // so stale plans of other profiles or passes are never evaluated or sorted.
        // Plain predicates only: with planner statistics (DurableWorkGraph keeps them fresh)
        // SQLite seeks the primary key or work_source_state for each of them by itself.
        string scope = id is not null ? "n.id=$id" : onlySource is not null ? "n.source=$source"
            : onlySourcesJson is not null ? "n.source IN (SELECT value FROM json_each($sources))" : "1";
        string sourceJoin = requireBinding ? "JOIN work_source b ON b.source=n.source" : "LEFT JOIN work_source b ON b.source=n.source";
        string bindingClause = requireBinding ? "AND b.path IS NOT NULL" : "";
        string priorityClause = minPriority.HasValue ? "AND s.priority>=$minPriority" : "";
        var budgetClauses = new System.Text.StringBuilder();
        if (hasBudgetFilter)
        {
            if (maxMem < long.MaxValue) { budgetClauses.Append(" AND MAX(s.memory_bytes,COALESCE(c.memory_bytes,0))<=$maxMem"); command.Parameters.AddWithValue("$maxMem", maxMem); }
            if (maxVram < long.MaxValue) { budgetClauses.Append(" AND MAX(s.vram_bytes,COALESCE(c.vram_bytes,0))<=$maxVram"); command.Parameters.AddWithValue("$maxVram", maxVram); }
            if (maxRead < long.MaxValue) { budgetClauses.Append(" AND MAX(s.read_bytes,COALESCE(c.read_bytes,0))<=$maxRead"); command.Parameters.AddWithValue("$maxRead", maxRead); }
            if (maxWrite < long.MaxValue) { budgetClauses.Append(" AND MAX(s.write_bytes,COALESCE(c.write_bytes,0))<=$maxWrite"); command.Parameters.AddWithValue("$maxWrite", maxWrite); }
            if (double.IsFinite(maxMs) && maxMs < 1e300) { budgetClauses.Append(" AND COALESCE(c.milliseconds,s.estimated_ms)<=$maxMs"); command.Parameters.AddWithValue("$maxMs", maxMs); }
        }
        string limitClause = sqlLimit.HasValue ? " LIMIT $sqlLimit" : "";
        command.CommandText = $"""
            WITH runnable(id,source,stage) AS (
              SELECT n.id,n.source,n.stage FROM work_node n
              WHERE {scope} AND n.state IN ('ready','retry') AND n.retry_at<=$now AND n.attempts<$maxAttempts
              UNION ALL
              SELECT n.id,n.source,n.stage FROM work_node n
              WHERE {scope} AND n.state='running' AND n.lease_until<$now AND n.attempts<$maxAttempts
            )
            SELECT n.id,n.source,n.stage,s.family,s.priority,s.queued_at,
              COALESCE(c.milliseconds,s.estimated_ms),MAX(s.memory_bytes,COALESCE(c.memory_bytes,0)),
              MAX(s.vram_bytes,COALESCE(c.vram_bytes,0)),MAX(s.read_bytes,COALESCE(c.read_bytes,0)),MAX(s.write_bytes,COALESCE(c.write_bytes,0)),
              b.path,b.title,b.root,b.stamp,b.bytes,b.epoch,b.profile,b.document,COALESCE(o.turn,0),b.content_version,b.characters
            FROM runnable n JOIN work_schedule s ON s.node=n.id
            LEFT JOIN work_cost_sample c ON c.family=s.family {sourceJoin}
            LEFT JOIN work_dispatch_order o ON o.source=n.source
            WHERE 1=1
              {bindingClause}
              {priorityClause}
              {budgetClauses}
              AND NOT EXISTS(SELECT 1 FROM work_edge e LEFT JOIN work_node d ON d.id=e.dependency
                WHERE e.node=n.id AND (d.state IS NULL OR d.state!='completed'))
            ORDER BY s.priority + MAX(0,($now-s.queued_at)/$aging) DESC,COALESCE(o.turn,0),s.queued_at,n.id{limitClause};
            """;
        if (id is not null) command.Parameters.AddWithValue("$id", id);
        else if (onlySource is not null) command.Parameters.AddWithValue("$source", onlySource);
        else if (onlySourcesJson is not null) command.Parameters.AddWithValue("$sources", onlySourcesJson);
        if (minPriority.HasValue) command.Parameters.AddWithValue("$minPriority", minPriority.Value);
        if (sqlLimit.HasValue) command.Parameters.AddWithValue("$sqlLimit", sqlLimit.Value);
        command.Parameters.AddWithValue("$now", Now);
        command.Parameters.AddWithValue("$aging", AgingMilliseconds);
        command.Parameters.AddWithValue("$maxAttempts", MaxFailedAttempts);
        if (onlySourcesJson is not null) Interlocked.Increment(ref scopedCandidateQueries);
        using var registration = token.Register(command.Cancel);
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
        using var rows = command.ExecuteReader();
        while (rows.Read())
        {
            token.ThrowIfCancellationRequested();
            double estMs = rows.GetDouble(6);
            long estMem = rows.GetInt64(7), estVram = rows.GetInt64(8), estRead = rows.GetInt64(9), estWrite = rows.GetInt64(10);
            if (hasBudgetFilter && (estMs > maxMs || estMem > maxMem || estVram > maxVram || estRead > maxRead || estWrite > maxWrite))
                continue;
            string source = rows.GetString(1);
            int priority = rows.GetInt32(4);
            bool hasBinding = !rows.IsDBNull(11);
            // Filter out deferred/other-route candidates before paying JSON deserialization for IndexedDocument.
            if (prefilter is not null && !prefilter(source, priority, hasBinding))
                continue;
            var estimate = new WorkCostEstimate(estMs, estMem, estVram, estRead, estWrite);
            WorkBinding? binding = null;
            if (hasBinding)
            {
                var document = ReadBoundDocument(rows, 11, 12, 13, 14, 15, 16, 18, 20, 21);
                binding = new(source, document, rows.GetString(17));
            }
            yield return new(new(rows.GetString(0), source, rows.GetString(2), rows.GetString(3), priority, rows.GetInt64(5), estimate, binding), rows.GetInt64(19));
        }
        }
        finally { WorkThroughputMetrics.ObserveGraphQuery(DatabasePath, started); }
    }

    (int Count, WorkCostEstimate Cost) ActiveReservation(SqliteConnection db, CancellationToken token)
    {
        using var command = db.CreateCommand();
        command.CommandText = """
            SELECT s.estimated_ms,s.memory_bytes,s.vram_bytes,s.read_bytes,s.write_bytes
            FROM work_node n JOIN work_schedule s ON s.node=n.id WHERE n.state='running' AND n.lease_until>=$now
            """;
        command.Parameters.AddWithValue("$now", Now);
        using var registration = token.Register(command.Cancel); using var rows = command.ExecuteReader();
        int count = 0; double milliseconds = 0; long memory = 0, vram = 0, read = 0, write = 0;
        while (rows.Read())
        {
            token.ThrowIfCancellationRequested(); count++;
            milliseconds = Math.Min(double.MaxValue, milliseconds + rows.GetDouble(0));
            memory = Add(memory, rows.GetInt64(1)); vram = Add(vram, rows.GetInt64(2));
            read = Add(read, rows.GetInt64(3)); write = Add(write, rows.GetInt64(4));
        }
        return (count, new(milliseconds, memory, vram, read, write));
    }

    static long Add(long left, long right) => left > long.MaxValue - right ? long.MaxValue : left + right;
    internal static bool FitsAlone(WorkBudget budget, WorkCostEstimate estimate) => Fits(budget, (0, new()), estimate);
    static bool Fits(WorkBudget budget, (int Count, WorkCostEstimate Cost) active, WorkCostEstimate estimate)
        => active.Count < budget.MaxConcurrent && estimate.Milliseconds <= budget.EstimatedMilliseconds - active.Cost.Milliseconds
        && estimate.MemoryBytes <= budget.MemoryBytes - active.Cost.MemoryBytes && estimate.VramBytes <= budget.VramBytes - active.Cost.VramBytes
        && estimate.ReadBytes <= budget.ReadBytes - active.Cost.ReadBytes && estimate.WriteBytes <= budget.WriteBytes - active.Cost.WriteBytes;
    internal static void Validate(WorkCostEstimate estimate)
    {
        ArgumentNullException.ThrowIfNull(estimate);
        if (!double.IsFinite(estimate.Milliseconds) || estimate.Milliseconds < 0 || estimate.MemoryBytes < 0 || estimate.VramBytes < 0
            || estimate.ReadBytes < 0 || estimate.WriteBytes < 0) throw new ArgumentOutOfRangeException(nameof(estimate));
    }
    internal static void Validate(WorkBudget budget)
    {
        ArgumentNullException.ThrowIfNull(budget);
        if (budget.MaxConcurrent < 0 || !double.IsFinite(budget.EstimatedMilliseconds) || budget.EstimatedMilliseconds < 0
            || budget.MemoryBytes < 0 || budget.VramBytes < 0 || budget.ReadBytes < 0 || budget.WriteBytes < 0)
            throw new ArgumentOutOfRangeException(nameof(budget));
    }

    internal readonly record struct WorkGraphPruneCounts(
        int DeletedNodes,
        int DeletedEdges,
        int DeletedOutbox,
        int DeletedSchedules,
        int DeletedSources,
        int DeletedOwners)
    {
        public int TotalDeleted => DeletedNodes + DeletedEdges + DeletedOutbox + DeletedSchedules + DeletedSources + DeletedOwners;
    }

    /// <summary>Boundedly prunes old terminal work nodes, confirmed outbox receipts, and
    /// unreferenced sources while preserving all pending/running/failed nodes, unconfirmed
    /// outbox rows (confirmed=0), active leases, and dependency invariants, then checkpoints WAL.</summary>
    public WorkGraphCompactionResult CompactTerminalWork(
        TimeSpan? minAge = null,
        int maxNodes = 512,
        long walCheckpointThresholdBytes = PeriodicWalCheckpointBytes,
        int maxVacuumPages = 256,
        CancellationToken token = default,
        bool truncateWal = true)
    {
        var age = minAge ?? TimeSpan.FromDays(7);
        if (age < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(minAge));
        }
        ArgumentOutOfRangeException.ThrowIfLessThan(maxNodes, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(walCheckpointThresholdBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(maxVacuumPages);
        token.ThrowIfCancellationRequested();
        long cutoffMs = checked(Now - (long)Math.Ceiling(age.TotalMilliseconds));
        using var db = Open();
        var counts = CompactTerminalWorkCore(db, cutoffMs, maxNodes, requireTimestamp: age > TimeSpan.Zero, token);
        var wal = DerivedRetention.CompactWalAndPages(
            db,
            DatabasePath,
            walCheckpointThresholdBytes,
            maxVacuumPages,
            allowFullVacuum: false,
            forceCheckpoint: counts.TotalDeleted > 0,
            token,
            truncate: truncateWal);
        return new(
            counts.DeletedNodes,
            counts.DeletedEdges,
            counts.DeletedOutbox,
            counts.DeletedSchedules,
            counts.DeletedSources,
            counts.DeletedOwners,
            wal.Checkpointed,
            wal.Truncated,
            wal.WalBytesBefore,
            wal.WalBytesAfter,
            wal.ReclaimedPages);
    }

    /// <summary>Aggressively prunes bloated confirmed <c>work_outbox</c> receipts (preserving
    /// unconfirmed <c>confirmed=0</c> rows and <c>work_schedule</c> timestamps for terminal node
    /// retention), compacts old terminal nodes in larger bounded bursts, and checkpoints/truncates WAL.</summary>
    public WorkGraphCompactionResult CompactBloatedWorkGraph(
        TimeSpan? nodeMinAge = null,
        TimeSpan? outboxMinAge = null,
        int maxNodes = 4096,
        int maxOutboxRows = 16384,
        long walThresholdBytes = PeriodicWalCheckpointBytes,
        int maxVacuumPages = 16384,
        CancellationToken token = default)
    {
        var nodeAge = nodeMinAge ?? TimeSpan.FromDays(7);
        var outboxAge = outboxMinAge ?? TimeSpan.FromHours(1);
        if (nodeAge < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(nodeMinAge));
        if (outboxAge < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(outboxMinAge));
        ArgumentOutOfRangeException.ThrowIfLessThan(maxNodes, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxOutboxRows, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(walThresholdBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(maxVacuumPages);
        token.ThrowIfCancellationRequested();

        long nowMs = Now;
        long nodeCutoffMs = checked(nowMs - (long)Math.Ceiling(nodeAge.TotalMilliseconds));
        long outboxCutoffMs = checked(nowMs - (long)Math.Ceiling(outboxAge.TotalMilliseconds));
        using var db = Open();
        int prunedOutbox = PruneConfirmedOutboxCore(db, outboxCutoffMs, maxOutboxRows, token);
        var counts = CompactTerminalWorkCore(db, nodeCutoffMs, maxNodes, requireTimestamp: nodeAge > TimeSpan.Zero, token);
        var wal = DerivedRetention.CompactWalAndPages(
            db,
            DatabasePath,
            walThresholdBytes,
            maxVacuumPages,
            allowFullVacuum: false,
            forceCheckpoint: prunedOutbox > 0 || counts.TotalDeleted > 0,
            token,
            truncate: true);
        return new(
            counts.DeletedNodes,
            counts.DeletedEdges,
            counts.DeletedOutbox + prunedOutbox,
            counts.DeletedSchedules,
            counts.DeletedSources,
            counts.DeletedOwners,
            wal.Checkpointed,
            wal.Truncated,
            wal.WalBytesBefore,
            wal.WalBytesAfter,
            wal.ReclaimedPages);
    }

    void MaybeRunPeriodicMaintenance(int completedCount = 1)
    {
        if (completedCount <= 0)
        {
            return;
        }
        long current = Interlocked.Add(ref completionCounter, completedCount);
        long previous = current - completedCount;
        if (current / PeriodicMaintenanceEveryCompletions <= previous / PeriodicMaintenanceEveryCompletions)
        {
            return;
        }
        string walPath = DatabasePath + "-wal";
        long walBytes = File.Exists(walPath) ? new FileInfo(walPath).Length : 0;
        long dbBytes = File.Exists(DatabasePath) ? new FileInfo(DatabasePath).Length : 0;
        bool bloated = walBytes >= PeriodicWalCheckpointBytes || dbBytes >= 32L * 1024 * 1024;
        if (!bloated)
        {
            return;
        }
        // One pass per database at a time, off the completion path: the work was already
        // committed, so neither its latency nor a maintenance failure may reach the caller.
        string key = Path.GetFullPath(DatabasePath);
        lock (PeriodicPasses)
        {
            if (!PeriodicPasses.Add(key))
            {
                return;
            }
        }
        _ = Task.Run(() =>
        {
            try
            {
                Interlocked.Increment(ref periodicMaintenanceRuns);
                CompactBloatedWorkGraph(
                    nodeMinAge: TimeSpan.FromDays(7),
                    outboxMinAge: TimeSpan.FromHours(1),
                    maxNodes: 2048,
                    maxOutboxRows: 4096,
                    walThresholdBytes: PeriodicWalCheckpointBytes,
                    maxVacuumPages: 512,
                    token: CancellationToken.None);
            }
            catch
            {
                // Background upkeep is best effort; the next pass retries.
            }
            finally
            {
                lock (PeriodicPasses)
                {
                    PeriodicPasses.Remove(key);
                }
            }
        });
    }

    static readonly HashSet<string> PeriodicPasses = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Bounded upkeep of one graph database. Searching for prunable rows scans
    /// every terminal stage (seconds on a large graph), so it runs as plain WAL reads that
    /// never block a writer. Each batch is then deleted in its own short write transaction
    /// that re-checks every row by key, so work that changed in between is never removed.
    /// Holding the writer lock across the search stalled every graph writer past the
    /// busy timeout ("database is locked") and stopped the running pass.</summary>
    internal static WorkGraphPruneCounts CompactTerminalWorkCore(
        SqliteConnection db,
        long cutoffMs,
        int maxNodes,
        bool requireTimestamp,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxNodes, 1);
        token.ThrowIfCancellationRequested();
        var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in Read(db, "SELECT name FROM sqlite_master WHERE type='table'", [], token))
            tables.Add(row);
        if (!tables.Contains("work_node"))
        {
            return default;
        }
        bool hasEdge = tables.Contains("work_edge");
        bool hasOutbox = tables.Contains("work_outbox");
        bool hasSchedule = tables.Contains("work_schedule");
        bool hasSource = tables.Contains("work_source");
        bool hasOwner = tables.Contains("work_owner");
        bool hasDispatchOrder = tables.Contains("work_dispatch_order");
        (string, object)[] cutoff = [("$cutoff", cutoffMs)];

        int deletedNodes = 0;
        int deletedEdges = 0;
        int deletedOutbox = 0;
        int deletedSchedules = 0;
        if (hasEdge)
        {
            // An edge key is "node\ndependency"; ids never contain a line break.
            var orphans = Read(db, """
                SELECT e.node || char(10) || e.dependency FROM work_edge e
                WHERE NOT EXISTS(SELECT 1 FROM work_node n WHERE n.id = e.node)
                LIMIT $limit
                """, [("$limit", maxNodes)], token);
            deletedEdges += Delete(db, orphans, """
                DELETE FROM work_edge WHERE node = $a AND dependency = $b
                  AND NOT EXISTS(SELECT 1 FROM work_node n WHERE n.id = $a)
                """, [], token, pairs: true);
        }

        string outboxJoin = hasOutbox ? "LEFT JOIN work_outbox o ON o.node = n.id" : "";
        string scheduleJoin = hasSchedule ? "LEFT JOIN work_schedule s ON s.node = n.id" : "";
        string outboxPredicate = hasOutbox ? "AND (o.node IS NULL OR (o.confirmed > 0 AND o.confirmed <= $cutoff))" : "";
        string schedulePredicate = hasSchedule ? "AND (s.node IS NULL OR s.queued_at <= $cutoff)" : "";
        string timestampPresencePredicate = !requireTimestamp
            ? ""
            : hasOutbox && hasSchedule
                ? "AND (o.node IS NOT NULL OR s.node IS NOT NULL)"
                : hasOutbox
                    ? "AND o.node IS NOT NULL"
                    : hasSchedule
                        ? "AND s.node IS NOT NULL"
                        : "AND 0=1";
        string dependencyPredicate = hasEdge
            ? """
              AND NOT EXISTS(
                  SELECT 1 FROM work_edge e
                  JOIN work_node d ON d.id = e.dependency
                  WHERE e.node = n.id
                    AND d.state NOT IN ('completed', 'obsolete', 'dead_letter')
              )
              AND NOT EXISTS(
                  SELECT 1 FROM work_edge e
                  JOIN work_node child ON child.id = e.node
                  WHERE e.dependency = n.id
              )
              """
            : "";
        string orderBy = hasOutbox && hasSchedule
            ? "ORDER BY COALESCE(o.confirmed, s.queued_at, 0) ASC, n.id ASC"
            : hasOutbox
                ? "ORDER BY COALESCE(o.confirmed, 0) ASC, n.id ASC"
                : hasSchedule
                    ? "ORDER BY COALESCE(s.queued_at, 0) ASC, n.id ASC"
                    : "ORDER BY n.id ASC";
        string terminal = $"""
            FROM work_node n
            {outboxJoin}
            {scheduleJoin}
            WHERE n.state IN ('completed', 'obsolete', 'dead_letter')
              AND n.lease_until <= 0
              {timestampPresencePredicate}
              {outboxPredicate}
              {schedulePredicate}
              {dependencyPredicate}
            """;

        const int DeleteChunkSize = 64;

        // Leaves go first; deleting them makes their completed prerequisites leaves.
        while (deletedNodes < maxNodes)
        {
            token.ThrowIfCancellationRequested();
            var batch = Read(db, $"SELECT n.id {terminal} {orderBy} LIMIT $limit",
                [.. cutoff, ("$limit", maxNodes - deletedNodes)], token);
            if (batch.Count == 0)
            {
                break;
            }
            int deleted = 0;
            foreach (string[] chunk in batch.Chunk(DeleteChunkSize))
            {
                token.ThrowIfCancellationRequested();
                using var tx = db.BeginTransaction(deferred: false);
                using var recheck = Command(db, tx, $"SELECT count(*) {terminal} AND n.id = $id", cutoff);
                using var deleteEdges = Command(db, tx, "DELETE FROM work_edge WHERE node = $id", []);
                using var deleteSchedule = Command(db, tx, "DELETE FROM work_schedule WHERE node = $id", []);
                using var deleteOutbox = Command(db, tx, "DELETE FROM work_outbox WHERE node = $id AND confirmed > 0 AND confirmed <= $cutoff", cutoff);
                using var deleteNode = Command(db, tx, "DELETE FROM work_node WHERE id = $id", []);
                foreach (string id in chunk)
                {
                    token.ThrowIfCancellationRequested();
                    recheck.Parameters["$id"].Value = id;
                    if (Convert.ToInt64(recheck.ExecuteScalar()) != 1) continue;
                    if (hasEdge) { deleteEdges.Parameters["$id"].Value = id; deletedEdges += deleteEdges.ExecuteNonQuery(); }
                    if (hasSchedule) { deleteSchedule.Parameters["$id"].Value = id; deletedSchedules += deleteSchedule.ExecuteNonQuery(); }
                    if (hasOutbox) { deleteOutbox.Parameters["$id"].Value = id; deletedOutbox += deleteOutbox.ExecuteNonQuery(); }
                    deleteNode.Parameters["$id"].Value = id; deleted += deleteNode.ExecuteNonQuery();
                }
                tx.Commit();
            }
            deletedNodes += deleted;
            if (!hasEdge || deleted == 0)
            {
                break;
            }
        }

        if (hasOutbox)
        {
            int orphanOutboxLimit = Math.Max(maxNodes, 2048);
            var orphans = Read(db, """
                SELECT o.node FROM work_outbox o
                WHERE o.confirmed > 0 AND o.confirmed <= $cutoff
                  AND NOT EXISTS(SELECT 1 FROM work_node n WHERE n.id = o.node)
                LIMIT $limit
                """, [.. cutoff, ("$limit", orphanOutboxLimit)], token);
            deletedOutbox += Delete(db, orphans, """
                DELETE FROM work_outbox WHERE node = $a AND confirmed > 0 AND confirmed <= $cutoff
                  AND NOT EXISTS(SELECT 1 FROM work_node n WHERE n.id = $a)
                """, cutoff, token);
        }
        if (hasSchedule)
        {
            var orphans = Read(db, """
                SELECT s.node FROM work_schedule s
                WHERE NOT EXISTS(SELECT 1 FROM work_node n WHERE n.id = s.node)
                LIMIT $limit
                """, [("$limit", maxNodes)], token);
            deletedSchedules += Delete(db, orphans,
                "DELETE FROM work_schedule WHERE node = $a AND NOT EXISTS(SELECT 1 FROM work_node n WHERE n.id = $a)", [], token);
        }
        int deletedSources = 0;
        if (hasSource)
        {
            var orphans = Read(db, """
                SELECT s.source FROM work_source s
                WHERE NOT EXISTS(SELECT 1 FROM work_node n WHERE n.source = s.source)
                LIMIT $limit
                """, [("$limit", maxNodes)], token);
            deletedSources = Delete(db, orphans,
                "DELETE FROM work_source WHERE source = $a AND NOT EXISTS(SELECT 1 FROM work_node n WHERE n.source = $a)", [], token);
        }
        if (hasDispatchOrder)
        {
            var orphans = Read(db, """
                SELECT o.source FROM work_dispatch_order o
                WHERE NOT EXISTS(SELECT 1 FROM work_node n WHERE n.source = o.source)
                LIMIT $limit
                """, [("$limit", maxNodes)], token);
            Delete(db, orphans,
                "DELETE FROM work_dispatch_order WHERE source = $a AND NOT EXISTS(SELECT 1 FROM work_node n WHERE n.source = $a)", [], token);
        }
        int deletedOwners = 0;
        if (hasOwner)
        {
            var orphans = Read(db, """
                SELECT o.owner FROM work_owner o
                WHERE NOT EXISTS(SELECT 1 FROM work_node n WHERE n.owner = o.owner AND n.state = 'running')
                LIMIT $limit
                """, [("$limit", maxNodes)], token);
            deletedOwners = Delete(db, orphans,
                "DELETE FROM work_owner WHERE owner = $a AND NOT EXISTS(SELECT 1 FROM work_node n WHERE n.owner = $a AND n.state = 'running')", [], token);
        }
        return new(deletedNodes, deletedEdges, deletedOutbox, deletedSchedules, deletedSources, deletedOwners);
    }

    /// <summary>A read outside any transaction: under WAL it never blocks a writer.</summary>
    static List<string> Read(SqliteConnection db, string sql, (string Name, object Value)[] values, CancellationToken token)
    {
        using var command = Command(db, null, sql, values);
        using var registration = token.Register(command.Cancel);
        using var rows = command.ExecuteReader();
        var keys = new List<string>();
        while (rows.Read())
        {
            token.ThrowIfCancellationRequested();
            keys.Add(rows.GetString(0));
        }
        return keys;
    }

    /// <summary>Prunes confirmed <c>work_outbox</c> receipts older than <paramref name="confirmedCutoffMs"/>
    /// for terminal nodes that still retain their <c>work_schedule</c> timestamp for node retention.</summary>
    internal static int PruneConfirmedOutboxCore(SqliteConnection db, long confirmedCutoffMs, int maxRows, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxRows, 1);
        token.ThrowIfCancellationRequested();
        var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in Read(db, "SELECT name FROM sqlite_master WHERE type='table'", [], token))
            tables.Add(row);
        if (!tables.Contains("work_outbox") || !tables.Contains("work_node") || !tables.Contains("work_schedule"))
        {
            return 0;
        }
        (string, object)[] cutoff = [("$cutoff", confirmedCutoffMs)];
        var stale = Read(db, """
            SELECT o.node FROM work_outbox o
            JOIN work_node n ON n.id = o.node
            JOIN work_schedule s ON s.node = o.node
            WHERE o.confirmed > 0
              AND o.confirmed <= $cutoff
              AND n.state IN ('completed', 'obsolete', 'dead_letter')
            ORDER BY o.confirmed ASC
            LIMIT $limit
            """, [.. cutoff, ("$limit", maxRows)], token);
        return Delete(db, stale, """
            DELETE FROM work_outbox
            WHERE node = $a
              AND confirmed > 0
              AND confirmed <= $cutoff
              AND EXISTS(SELECT 1 FROM work_node n WHERE n.id = $a AND n.state IN ('completed', 'obsolete', 'dead_letter'))
              AND EXISTS(SELECT 1 FROM work_schedule s WHERE s.node = $a)
            """, cutoff, token);
    }

    /// <summary>Delete found keys in short chunked write transactions; each statement re-checks
    /// its own condition by key, so a row that changed since the search is kept.</summary>
    static int Delete(SqliteConnection db, List<string> keys, string sql, (string Name, object Value)[] values, CancellationToken token, bool pairs = false)
    {
        if (keys.Count == 0) return 0;
        int deleted = 0;
        foreach (string[] chunk in keys.Chunk(64))
        {
            token.ThrowIfCancellationRequested();
            using var tx = db.BeginTransaction(deferred: false);
            using var command = Command(db, tx, sql, values);
            foreach (string key in chunk)
            {
                token.ThrowIfCancellationRequested();
                if (pairs)
                {
                    int split = key.IndexOf('\n');
                    command.Parameters["$a"].Value = key[..split];
                    command.Parameters["$b"].Value = key[(split + 1)..];
                }
                else command.Parameters["$a"].Value = key;
                deleted += command.ExecuteNonQuery();
            }
            tx.Commit();
        }
        return deleted;
    }

    static SqliteCommand Command(SqliteConnection db, SqliteTransaction? tx, string sql, (string Name, object Value)[] values)
    {
        var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = sql;
        foreach (var (name, value) in values) command.Parameters.AddWithValue(name, value);
        foreach (string name in new[] { "$id", "$a", "$b" })
            if (sql.Contains(name, StringComparison.Ordinal) && !command.Parameters.Contains(name))
                command.Parameters.Add(name, SqliteType.Text);
        return command;
    }
}
