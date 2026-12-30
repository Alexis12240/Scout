using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
namespace Scout.Core;

public sealed record SemanticJobLease(string Key,string Token,string Revision);

/// <summary>Single-coordinator durable document queue. Vector commits are replayable;
/// this database never claims an atomic transaction across the vector database.</summary>
public sealed partial class SemanticJobStore : IDisposable
{
    readonly FileStream coordinator;
    readonly string databasePath,connectionString,owner=Guid.NewGuid().ToString("N");
    readonly object gate=new();
    readonly Func<DateTimeOffset> clock;
    readonly TimeSpan duration;
    bool disposed;
    public SemanticJobStore(string path,Func<DateTimeOffset>? clock=null,TimeSpan? leaseDuration=null)
    {
        databasePath=Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);
        // OS releases the handle after a crash. A new epoch alone cannot bypass this lock.
        coordinator=new FileStream(path+".coordinator",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        this.clock=clock??(()=>DateTimeOffset.UtcNow);duration=leaseDuration??TimeSpan.FromMinutes(10);
        if(duration<=TimeSpan.Zero){coordinator.Dispose();throw new ArgumentOutOfRangeException(nameof(leaseDuration));}
        connectionString=new SqliteConnectionStringBuilder{DataSource=path,DefaultTimeout=10}.ToString();
        try
        {
            using var db = Open();
            DerivedRetention.EnableIncrementalAutoVacuumOnFreshDatabase(db);
            Exec(db, """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS semantic_job(key TEXT PRIMARY KEY,path TEXT NOT NULL,profile TEXT NOT NULL,revision TEXT NOT NULL,
              state TEXT NOT NULL,owner TEXT,token TEXT,until_ms INTEGER NOT NULL DEFAULT 0,retry_ms INTEGER NOT NULL DEFAULT 0,
              checkpoint INTEGER NOT NULL DEFAULT 0,attempts INTEGER NOT NULL DEFAULT 0,error TEXT,created_ms INTEGER NOT NULL,updated_ms INTEGER NOT NULL);
            CREATE INDEX IF NOT EXISTS semantic_job_state_updated ON semantic_job(state, updated_ms DESC);
            CREATE INDEX IF NOT EXISTS semantic_job_profile_state ON semantic_job(profile, state);
            CREATE INDEX IF NOT EXISTS semantic_job_path ON semantic_job(path COLLATE NOCASE);
            CREATE INDEX IF NOT EXISTS semantic_job_state_checkpoint ON semantic_job(state, checkpoint);
            CREATE TABLE IF NOT EXISTS semantic_scheduler(id INTEGER PRIMARY KEY CHECK(id=1),paused INTEGER NOT NULL DEFAULT 0);
            INSERT OR IGNORE INTO semantic_scheduler VALUES(1,0);
            CREATE TABLE IF NOT EXISTS semantic_cursor(profile TEXT PRIMARY KEY,path TEXT);
            CREATE TABLE IF NOT EXISTS semantic_session(id TEXT PRIMARY KEY,started_ms INTEGER NOT NULL,last_ms INTEGER NOT NULL,state TEXT NOT NULL,snapshot_json TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS semantic_work_contract(job_key TEXT PRIMARY KEY,version INTEGER NOT NULL,parent TEXT NOT NULL,stage TEXT NOT NULL,contract_json TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS semantic_work_parent ON semantic_work_contract(parent,stage);
            CREATE TABLE IF NOT EXISTS semantic_work_stage(job_key TEXT NOT NULL,stage TEXT NOT NULL,dependency TEXT,
              state TEXT NOT NULL,checkpoint INTEGER NOT NULL DEFAULT 0,error TEXT,updated_ms INTEGER NOT NULL,
              PRIMARY KEY(job_key,stage));
            CREATE TABLE IF NOT EXISTS semantic_input_plan(job_key TEXT PRIMARY KEY,plan_json TEXT NOT NULL);
            """);}catch{coordinator.Dispose();throw;}
    }
    SqliteConnection Open()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var db = new SqliteConnection(connectionString);
        try
        {
            db.Open();
            Exec(db, "PRAGMA synchronous=NORMAL;");
            SqlitePlannerStatistics.RefreshDue(db);
            return db;
        }
        catch
        {
            db.Dispose();
            throw;
        }
    }
    long Now=>clock().ToUnixTimeMilliseconds();
    static int Exec(SqliteConnection db,string sql,params (string,object?)[] args)
    {using var c=db.CreateCommand();c.CommandText=sql;foreach(var(k,v)in args)c.Parameters.AddWithValue(k,v??DBNull.Value);return c.ExecuteNonQuery();}
    public bool Paused
    {
        get{lock(gate){using var db=Open();using var c=db.CreateCommand();c.CommandText="SELECT paused FROM semantic_scheduler WHERE id=1";return Convert.ToInt64(c.ExecuteScalar())!=0;}}
        set{lock(gate){using var db=Open();Exec(db,"UPDATE semantic_scheduler SET paused=$p WHERE id=1",("$p",value?1:0));}}
    }
    public static string Revision(IndexedDocument d)=>JsonSerializer.Serialize(new{d.Stamp,d.Bytes,d.Title,d.Root,d.ContentVersion,d.Characters,d.RevisionEpoch});
    static string JobKey(IndexedDocument doc,string profile,string revision)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new[]{"embed-text-v1",doc.Path.ToUpperInvariant(),revision,profile}))));
    public string Enqueue(IndexedDocument doc,string profile,bool rebuildMissing=false)
    {
        var revision=Revision(doc);var key=JobKey(doc,profile,revision);
        var contract=SemanticWorkContract.For(doc,profile);string json=JsonSerializer.Serialize(contract);
        lock(gate)
        {
            using var db=Open();using var tx=db.BeginTransaction();using var c=db.CreateCommand();c.Transaction=tx;
            c.CommandText="""
                INSERT OR IGNORE INTO semantic_job(key,path,profile,revision,state,created_ms,updated_ms) VALUES($k,$p,$f,$r,'pending',$n,$n);
                INSERT OR IGNORE INTO semantic_work_contract VALUES($k,1,$parent,$stage,$json);
                SELECT contract_json FROM semantic_work_contract WHERE job_key=$k;
                """;
            foreach(var (name,value) in new (string,object)[]{("$k",key),("$p",doc.Path),("$f",profile),("$r",revision),("$n",Now),("$parent",contract.Parent),("$stage",contract.Stage),("$json",json)})c.Parameters.AddWithValue(name,value);
            if(c.ExecuteScalar() as string!=json)throw new InvalidOperationException("The durable work contract changed; existing checkpoints are preserved.");
            EnsureStages(db,key);
            if (rebuildMissing && Exec(db, "UPDATE semantic_job SET state='pending' WHERE key=$k AND state='committed'", ("$k", key)) == 1)
                ResetStages(db, key);
            tx.Commit();
        }
        return key;
    }
    public SemanticWorkContract? Contract(string key)
    {
        lock(gate){using var db=Open();using var c=db.CreateCommand();c.CommandText="SELECT contract_json FROM semantic_work_contract WHERE job_key=$k";c.Parameters.AddWithValue("$k",key);return c.ExecuteScalar() is string json?JsonSerializer.Deserialize<SemanticWorkContract>(json):null;}
    }
    public SemanticJobLease? Claim(string key)
    {
        lock(gate)
        {
            using var db=Open();using var tx=db.BeginTransaction();
            using var c=db.CreateCommand();c.Transaction=tx;
            c.CommandText="""
                UPDATE semantic_job SET state='running',owner=$o,token=$t,until_ms=$u,attempts=attempts+1,updated_ms=$n
                WHERE key=$k AND (SELECT paused FROM semantic_scheduler WHERE id=1)=0
                  AND (state='pending' OR (state='retry_wait' AND retry_ms<=$n) OR (state='running' AND until_ms<=$n))
                RETURNING revision;
                """;
            var token=Guid.NewGuid().ToString("N");c.Parameters.AddWithValue("$o",owner);c.Parameters.AddWithValue("$t",token);c.Parameters.AddWithValue("$u",Now+(long)duration.TotalMilliseconds);c.Parameters.AddWithValue("$n",Now);c.Parameters.AddWithValue("$k",key);
            var revision=c.ExecuteScalar() as string;
            if(revision is not null){EnsureStages(db,key);ResetStages(db,key);Exec(db,"UPDATE semantic_work_stage SET state='running' WHERE job_key=$k AND stage='validate'",("$k",key));}
            tx.Commit();return revision is null?null:new(key,token,revision);
        }
    }
    void Fence(SqliteConnection db,SemanticJobLease lease)
    {
        if(Exec(db,"UPDATE semantic_job SET until_ms=$u,updated_ms=$n WHERE key=$k AND owner=$o AND token=$t AND revision=$r AND state='running' AND until_ms>$n",
            ("$u",Now+(long)duration.TotalMilliseconds),("$n",Now),("$k",lease.Key),("$o",owner),("$t",lease.Token),("$r",lease.Revision))!=1)
            throw new InvalidOperationException("El lease del trabajo semántico venció o fue reemplazado; se conserva el checkpoint anterior.");
    }
    public void Renew(SemanticJobLease lease){lock(gate){using var db=Open();Fence(db,lease);}}
    public void Checkpoint(SemanticJobLease lease,int completed,Func<bool> current,Action save,bool commit=false)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(completed);
        lock(gate)
        {
            using var db=Open();Fence(db,lease);
            if(!current()){FinishCore(db,lease,"superseded",null,0);throw new SemanticSourceChangedException("La revisión del documento cambió durante el trabajo.");}
            BeginStageSave(db,lease,completed,commit);
            save(); // Durable vector operation first. Crash here safely replays an idempotent Put/SavePending.
            Fence(db,lease);
            if(!current()){FinishCore(db,lease,"superseded",null,0);throw new SemanticSourceChangedException("La revisión cambió al publicar; el buscador la excluirá por firma.");}
            using var tx=db.BeginTransaction();
            Exec(db,"UPDATE semantic_job SET checkpoint=MAX(checkpoint,$c),state=$s,error=CASE WHEN $s='committed' THEN NULL ELSE error END,updated_ms=$n WHERE key=$k AND token=$t",("$c",completed),("$s",commit?"committed":"running"),("$n",Now),("$k",lease.Key),("$t",lease.Token));
            CompleteStageSave(db,lease,completed,commit);tx.Commit();
        }
    }
    void FinishCore(SqliteConnection db,SemanticJobLease lease,string state,string? error,long retry)
    {
        using var tx=db.BeginTransaction();
        if(Exec(db,"UPDATE semantic_job SET state=$s,error=$e,retry_ms=$r,token=NULL,owner=NULL,until_ms=0,updated_ms=$n WHERE key=$k AND token=$t AND owner=$o AND state='running'",("$s",state),("$e",error),("$r",retry),("$n",Now),("$k",lease.Key),("$t",lease.Token),("$o",owner))==1)
            Exec(db,"UPDATE semantic_work_stage SET state=$s,error=$e,updated_ms=$n WHERE job_key=$k AND state NOT IN ('completed','skipped')",("$s",state=="superseded"?"superseded":"pending"),("$e",error),("$n",Now),("$k",lease.Key));
        tx.Commit();
    }
    public void Retry(SemanticJobLease lease,string? error=null,TimeSpan? delay=null)
    {lock(gate){using var db=Open();FinishCore(db,lease,"retry_wait",error,Now+(long)(delay??TimeSpan.Zero).TotalMilliseconds);}}
    public void Yield(SemanticJobLease lease){lock(gate){using var db=Open();FinishCore(db,lease,"pending",null,0);}}

    /// <summary>Marks a batch of documents as committed inside one SQLite transaction,
    /// avoiding per-document Enqueue/Claim/Checkpoint roundtrips during bulk catch-up.</summary>
    public void MarkCommittedBatch(IReadOnlyList<(IndexedDocument Document, string Profile, int CompletedChunks)> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0) return;
        lock (gate)
        {
            long now = Now;
            using var db = Open();
            using var tx = db.BeginTransaction(deferred: false);

            using var upsertJob = db.CreateCommand();
            upsertJob.Transaction = tx;
            upsertJob.CommandText = """
                INSERT INTO semantic_job(key,path,profile,revision,state,checkpoint,attempts,created_ms,updated_ms)
                VALUES($k,$p,$f,$r,'committed',$c,1,$n,$n)
                ON CONFLICT(key) DO UPDATE SET
                  state='committed',
                  checkpoint=MAX(checkpoint,excluded.checkpoint),
                  owner=NULL,
                  token=NULL,
                  until_ms=0,
                  retry_ms=0,
                  error=NULL,
                  updated_ms=excluded.updated_ms;
                """;
            upsertJob.Parameters.Add("$k", SqliteType.Text);
            upsertJob.Parameters.Add("$p", SqliteType.Text);
            upsertJob.Parameters.Add("$f", SqliteType.Text);
            upsertJob.Parameters.Add("$r", SqliteType.Text);
            upsertJob.Parameters.Add("$c", SqliteType.Integer);
            upsertJob.Parameters.Add("$n", SqliteType.Integer);
            upsertJob.Parameters["$n"].Value = now;
            upsertJob.Prepare();

            using var upsertContract = db.CreateCommand();
            upsertContract.Transaction = tx;
            upsertContract.CommandText = "INSERT OR IGNORE INTO semantic_work_contract VALUES($k,1,$parent,$stage,$json)";
            upsertContract.Parameters.Add("$k", SqliteType.Text);
            upsertContract.Parameters.Add("$parent", SqliteType.Text);
            upsertContract.Parameters.Add("$stage", SqliteType.Text);
            upsertContract.Parameters.Add("$json", SqliteType.Text);
            upsertContract.Prepare();

            using var completeStages = db.CreateCommand();
            completeStages.Transaction = tx;
            completeStages.CommandText = "UPDATE semantic_work_stage SET state='completed',error=NULL,updated_ms=$n WHERE job_key=$k AND state<>'completed'";
            completeStages.Parameters.Add("$k", SqliteType.Text);
            completeStages.Parameters.Add("$n", SqliteType.Integer);
            completeStages.Parameters["$n"].Value = now;
            completeStages.Prepare();

            foreach (var (doc, profile, completedChunks) in items)
            {
                string revision = Revision(doc);
                string key = JobKey(doc, profile, revision);
                var contract = SemanticWorkContract.For(doc, profile);

                upsertJob.Parameters["$k"].Value = key;
                upsertJob.Parameters["$p"].Value = doc.Path;
                upsertJob.Parameters["$f"].Value = profile;
                upsertJob.Parameters["$r"].Value = revision;
                upsertJob.Parameters["$c"].Value = Math.Max(0, completedChunks);
                upsertJob.ExecuteNonQuery();

                upsertContract.Parameters["$k"].Value = key;
                upsertContract.Parameters["$parent"].Value = contract.Parent;
                upsertContract.Parameters["$stage"].Value = contract.Stage;
                upsertContract.Parameters["$json"].Value = JsonSerializer.Serialize(contract);
                upsertContract.ExecuteNonQuery();

                completeStages.Parameters["$k"].Value = key;
                completeStages.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }
    public string Cursor(string profile){lock(gate){using var db=Open();using var c=db.CreateCommand();c.CommandText="SELECT path FROM semantic_cursor WHERE profile=$p";c.Parameters.AddWithValue("$p",profile);return c.ExecuteScalar() as string??"";}}
    public void Cursor(string profile,string path){lock(gate){using var db=Open();Exec(db,"INSERT INTO semantic_cursor VALUES($p,$path) ON CONFLICT(profile) DO UPDATE SET path=excluded.path",("$p",profile),("$path",path));}}
    public bool ExcludeEmpty(IndexedDocument document,string profile,Func<bool> current)
    {
        if(document.Bytes!=0)throw new ArgumentException("Solo se excluyen por vacío los archivos de cero bytes.");
        if(!current())return false;
        string key=Enqueue(document,profile);
        lock(gate)
        {
            using var db=Open();using var tx=db.BeginTransaction();using var c=db.CreateCommand();c.Transaction=tx;
            c.CommandText="SELECT state FROM semantic_job WHERE key=$k";c.Parameters.AddWithValue("$k",key);
            if(c.ExecuteScalar() as string=="empty"){tx.Commit();return true;}c.Parameters.Clear();
            c.CommandText="UPDATE semantic_job SET state='empty',error=NULL,retry_ms=0,owner=NULL,token=NULL,until_ms=0,updated_ms=$n WHERE key=$k AND (state IN ('pending','retry_wait','empty','committed') OR (state='running' AND until_ms<=$n))";
            c.Parameters.AddWithValue("$k",key);c.Parameters.AddWithValue("$n",Now);int changed=c.ExecuteNonQuery();
            if(changed==0||!current()){tx.Rollback();return false;}
            Exec(db,"UPDATE semantic_work_stage SET state='skipped',error=NULL,updated_ms=$n WHERE job_key=$k",("$n",Now),("$k",key));tx.Commit();return true;
        }
    }
    public int RearmImageDimensionRetries(string profile)
    {
        lock(gate)
        {
            using var db=Open();using var c=db.CreateCommand();
            c.CommandText="UPDATE semantic_job SET retry_ms=0,updated_ms=$n WHERE profile=$p AND state='retry_wait' AND retry_ms>0 AND (error LIKE 'media-exit:6:%' OR error LIKE '%lector multimedia terminó con error 6') AND (lower(path) LIKE '%.jpg' OR lower(path) LIKE '%.jpeg' OR lower(path) LIKE '%.png' OR lower(path) LIKE '%.tif' OR lower(path) LIKE '%.tiff' OR lower(path) LIKE '%.bmp' OR lower(path) LIKE '%.webp')";
            c.Parameters.AddWithValue("$p",profile);c.Parameters.AddWithValue("$n",Now);return c.ExecuteNonQuery();
        }
    }
    /// <summary>Work still to do (pending, waiting to retry or running) and units finished
    /// since <paramref name="since"/>; both read the (state, updated_ms) index.</summary>
    public (int Pending,int Done) Activity(DateTimeOffset since)
    {
        using var db=Open();using var c=db.CreateCommand();
        c.CommandText="SELECT (SELECT count(*) FROM semantic_job WHERE state IN ('pending','retry_wait','running')),(SELECT count(*) FROM semantic_job WHERE state='committed' AND updated_ms>=$since)";
        c.Parameters.AddWithValue("$since",since.ToUnixTimeMilliseconds());
        using var r=c.ExecuteReader();r.Read();return(r.GetInt32(0),r.GetInt32(1));
    }

    /// <summary>Deduplicated work still to do (counting only the latest active revision per
    /// path and profile when no newer revision is already committed or empty) and units
    /// finished since <paramref name="since"/>, optionally scoped by
    /// <paramref name="activeProfilePrefix"/>.</summary>
    public (int Pending, int Done) ActivitySummary(DateTimeOffset since, string? activeProfilePrefix = null)
    {
        string? prefix = string.IsNullOrWhiteSpace(activeProfilePrefix) ? null : activeProfilePrefix;
        using var db = Open();
        using var c = db.CreateCommand();
        c.CommandText = """
            SELECT
                (SELECT count(*)
                 FROM semantic_job j
                 WHERE j.state IN ('pending', 'retry_wait', 'running')
                   AND ($prefix IS NULL OR substr(j.profile, 1, length($prefix)) = $prefix)
                   AND NOT EXISTS (
                     SELECT 1 FROM semantic_job newer
                     WHERE newer.path COLLATE NOCASE = j.path COLLATE NOCASE
                       AND newer.profile = j.profile
                       AND newer.key <> j.key
                       AND newer.state IN ('pending', 'retry_wait', 'running', 'committed', 'empty')
                       AND (
                           newer.created_ms > j.created_ms
                           OR (newer.created_ms = j.created_ms AND newer.rowid > j.rowid)
                       )
                   )),
                (SELECT count(*)
                 FROM semantic_job j
                 WHERE j.state = 'committed'
                   AND j.updated_ms >= $since
                   AND ($prefix IS NULL OR substr(j.profile, 1, length($prefix)) = $prefix))
            """;
        c.Parameters.AddWithValue("$since", since.ToUnixTimeMilliseconds());
        c.Parameters.AddWithValue("$prefix", prefix ?? (object)DBNull.Value);
        using var r = c.ExecuteReader();
        r.Read();
        return (r.GetInt32(0), r.GetInt32(1));
    }

    /// <summary>Deduplicated work still to do and units finished since <paramref name="since"/>,
    /// scoped strictly to the exact active profiles (e.g. active text and media profiles) so
    /// retired historical profiles sharing a common prefix never inflate live counts or ETA.</summary>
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
                 FROM semantic_job j
                 WHERE j.profile IN ({placeholders})
                   AND j.state IN ('pending', 'retry_wait', 'running')
                   AND NOT EXISTS (
                     SELECT 1 FROM semantic_job newer
                     WHERE newer.path COLLATE NOCASE = j.path COLLATE NOCASE
                       AND newer.profile = j.profile
                       AND newer.key <> j.key
                       AND newer.state IN ('pending', 'retry_wait', 'running', 'committed', 'empty')
                       AND (
                           newer.created_ms > j.created_ms
                           OR (newer.created_ms = j.created_ms AND newer.rowid > j.rowid)
                       )
                   )),
                (SELECT count(*)
                 FROM semantic_job j
                 WHERE j.profile IN ({placeholders})
                   AND j.state = 'committed'
                   AND j.updated_ms >= $since)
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
    public string PendingIssues(IEnumerable<IndexedDocument>? current=null)
    {
        var revisions=current?.GroupBy(d=>d.Path,StringComparer.OrdinalIgnoreCase).ToDictionary(g=>g.Key,g=>g.Select(Revision).ToHashSet(),StringComparer.OrdinalIgnoreCase);
        lock(gate)
        {
            using var db=Open();using var c=db.CreateCommand();
            c.CommandText="SELECT path,error,retry_ms,revision FROM semantic_job WHERE state='retry_wait' ORDER BY updated_ms DESC";
            using var rows=c.ExecuteReader();var lines=new List<string>();
            while(rows.Read())
            {
                string path=rows.GetString(0);
                if(revisions is not null&&(!revisions.TryGetValue(path,out var signatures)||!signatures.Contains(rows.GetString(3))))continue;
                string reason=rows.IsDBNull(1)?"Pendiente":rows.GetString(1);
                if(reason=="body-unavailable")reason="El texto de esta revisión todavía no está disponible; se comprobará en otra pasada.";
                else if(reason.StartsWith("media-exit:6:",StringComparison.Ordinal)||reason.EndsWith("lector multimedia terminó con error 6",StringComparison.Ordinal))reason="La imagen excedía el límite anterior de dimensiones. Pendiente de procesar con reducción.";
                long retry=rows.GetInt64(2);string when=retry<=Now?"Disponible para reintentar automáticamente":"Reintento a partir de: "+DateTimeOffset.FromUnixTimeMilliseconds(retry).ToLocalTime().ToString("g");
                lines.Add(path+"\n"+reason+"\n"+when);
            }
            return string.Join("\n\n",lines);
        }
    }
    // The pass refreshes this report after every unit. Grouped from the covering
    // (state, checkpoint) index it reads no table rows: 202 ms became 15 ms on a real
    // profile with 107k jobs.
    public string Report()
    {
        lock(gate){using var db=Open();using var c=db.CreateCommand();c.CommandText="SELECT state,COUNT(*),SUM(checkpoint) FROM semantic_job GROUP BY state ORDER BY state";using var r=c.ExecuteReader();var parts=new List<string>();while(r.Read())parts.Add($"{r.GetString(0)}: {r.GetInt64(1)} ({r.GetInt64(2)} fragmentos confirmados)");return string.Join(" · ",parts);}
    }
    public void SaveSession(SemanticSessionSnapshot snapshot)
    {
        lock(gate){using var db=Open();Exec(db,"INSERT INTO semantic_session VALUES($i,$s,$l,$t,$j) ON CONFLICT(id) DO UPDATE SET last_ms=excluded.last_ms,state=excluded.state,snapshot_json=excluded.snapshot_json",
            ("$i",snapshot.Id),("$s",snapshot.StartedMs),("$l",snapshot.LastWallMs),("$t",snapshot.State),("$j",JsonSerializer.Serialize(snapshot)));}
    }
    public IReadOnlyList<SemanticSessionSnapshot> Sessions()
    {
        lock(gate){using var db=Open();using var c=db.CreateCommand();c.CommandText="SELECT snapshot_json FROM semantic_session ORDER BY started_ms DESC LIMIT 100";
            using var r=c.ExecuteReader();var result=new List<SemanticSessionSnapshot>();while(r.Read())result.Add(JsonSerializer.Deserialize<SemanticSessionSnapshot>(r.GetString(0))!);return result;}
    }
    public SemanticSessionClock StartSession(TimeProvider? time=null,Action<SemanticSessionSnapshot>? save=null)
    {
        foreach(var old in Sessions().Where(s=>s.State is not ("Ended" or "Interrupted")))SaveSession(SemanticSessionClock.Interrupted(old,(time??TimeProvider.System).GetUtcNow().ToUnixTimeMilliseconds()));
        return new SemanticSessionClock(save??SaveSession,time);
    }
    public void Dispose(){lock(gate){if(disposed)return;disposed=true;coordinator.Dispose();}}

    /// <summary>Boundedly prunes expired terminal jobs and orphaned stage/contract/plan rows
    /// while preserving all active/pending/retry jobs, cursors, and scheduler state.</summary>
    public DatabaseCompactionResult PruneTerminalJobs(
        TimeSpan? maxAge = null,
        int maxJobs = 512,
        long walThresholdBytes = 8L * 1024 * 1024,
        int maxVacuumPages = 256,
        CancellationToken token = default)
    {
        var age = maxAge ?? TimeSpan.FromDays(7);
        if (age < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(maxAge));
        }
        ArgumentOutOfRangeException.ThrowIfLessThan(maxJobs, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(walThresholdBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(maxVacuumPages);
        token.ThrowIfCancellationRequested();
        {
            long dbBytesBefore = File.Exists(databasePath) ? new FileInfo(databasePath).Length : 0;
            long cutoffMs = checked(Now - (long)Math.Ceiling(age.TotalMilliseconds));
            using var db = Open();
            // The search runs without the store gate or the writer; each short, re-checked
            // deletion takes both.
            int pruned = PruneTerminalJobsCore(db, cutoffMs, maxJobs, token, apply => { lock (gate) apply(); });
            (bool Checkpointed, bool Truncated, long WalBytesBefore, long WalBytesAfter, long ReclaimedPages, long ReclaimedBytes, long FreeBytesAfter, bool VacuumYielded) wal;
            lock (gate)
            {
                wal = DerivedRetention.CompactWalAndPages(
                    db,
                    databasePath,
                    walThresholdBytes,
                    maxVacuumPages,
                    allowFullVacuum: false,
                    forceCheckpoint: pruned > 0,
                    token);
            }
            long dbBytesAfter = File.Exists(databasePath) ? new FileInfo(databasePath).Length : 0;
            return new(
                pruned,
                wal.Checkpointed,
                wal.Truncated,
                wal.WalBytesBefore,
                wal.WalBytesAfter,
                wal.ReclaimedPages,
                dbBytesBefore,
                dbBytesAfter,
                wal.ReclaimedBytes,
                wal.FreeBytesAfter,
                wal.VacuumYielded);
        }
    }

    /// <summary>Boundedly removes expired terminal jobs, orphan job children and old sessions.
    /// Searches run as plain WAL reads, which never block a writer; each batch is then deleted
    /// in its own short write transaction that re-checks every row by key, so a job that was
    /// re-queued since the search keeps its rows. Searching inside the write transaction held
    /// the jobs database ~8 s (297,615 stage rows) while the running pass waited to write.
    /// <paramref name="underWriter"/> runs each short transaction under the caller's gate.</summary>
    internal static int PruneTerminalJobsCore(
        SqliteConnection db,
        long cutoffMs,
        int maxJobs,
        CancellationToken token,
        Action<Action>? underWriter = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxJobs, 1);
        token.ThrowIfCancellationRequested();
        underWriter ??= apply => apply();
        var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in ReadKeys(db, "SELECT name FROM sqlite_master WHERE type='table'", cutoffMs, maxJobs, token))
            tables.Add(name);
        if (!tables.Contains("semantic_job"))
        {
            return 0;
        }
        string[] children = ["semantic_work_stage", "semantic_work_contract", "semantic_input_plan"];
        int deleted = 0;
        foreach (string child in children)
        {
            if (!tables.Contains(child)) continue;
            var orphans = ReadKeys(db, $"""
                SELECT CAST(c.rowid AS TEXT) FROM {child} c
                WHERE NOT EXISTS(SELECT 1 FROM semantic_job j WHERE j.key = c.job_key)
                LIMIT $limit
                """, cutoffMs, maxJobs, token);
            deleted += ApplyKeys(db, underWriter, orphans, null, [$"""
                DELETE FROM {child} WHERE rowid = CAST($k AS INTEGER)
                  AND NOT EXISTS(SELECT 1 FROM semantic_job j WHERE j.key = {child}.job_key)
                """], cutoffMs, token).Sum();
        }
        var expired = ReadKeys(db, """
            SELECT key FROM semantic_job
            WHERE state IN ('committed', 'empty', 'superseded')
              AND updated_ms <= $cutoff
            ORDER BY updated_ms ASC, key ASC
            LIMIT $limit
            """, cutoffMs, maxJobs, token);
        var steps = children.Where(tables.Contains).Select(child => $"DELETE FROM {child} WHERE job_key = $k").ToList();
        steps.Add("DELETE FROM semantic_job WHERE key = $k");
        deleted += ApplyKeys(db, underWriter, expired, """
            SELECT 1 FROM semantic_job WHERE key = $k AND state IN ('committed', 'empty', 'superseded') AND updated_ms <= $cutoff
            """, steps, cutoffMs, token).Sum();
        if (tables.Contains("semantic_session"))
        {
            var sessions = ReadKeys(db, """
                SELECT id FROM semantic_session
                WHERE state IN ('Ended', 'Interrupted')
                  AND last_ms <= $cutoff
                  AND id NOT IN (SELECT id FROM semantic_session ORDER BY started_ms DESC LIMIT 100)
                ORDER BY started_ms ASC
                LIMIT $limit
                """, cutoffMs, maxJobs, token);
            deleted += ApplyKeys(db, underWriter, sessions, null, ["""
                DELETE FROM semantic_session WHERE id = $k AND state IN ('Ended', 'Interrupted') AND last_ms <= $cutoff
                  AND id NOT IN (SELECT id FROM semantic_session ORDER BY started_ms DESC LIMIT 100)
                """], cutoffMs, token).Sum();
        }
        return deleted;
    }

    /// <summary>A read outside any transaction: under WAL it never blocks a writer.</summary>
    static List<string> ReadKeys(SqliteConnection db, string sql, long cutoffMs, int limit, CancellationToken token)
    {
        using var command = db.CreateCommand();
        command.CommandText = sql;
        if (sql.Contains("$cutoff", StringComparison.Ordinal)) command.Parameters.AddWithValue("$cutoff", cutoffMs);
        if (sql.Contains("$limit", StringComparison.Ordinal)) command.Parameters.AddWithValue("$limit", limit);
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

    /// <summary>One short write transaction over found keys; a key whose
    /// <paramref name="guard"/> no longer matches changed since the search and is kept.</summary>
    static int[] ApplyKeys(SqliteConnection db, Action<Action> underWriter, List<string> keys, string? guard,
        IReadOnlyList<string> statements, long cutoffMs, CancellationToken token)
    {
        var counts = new int[statements.Count];
        if (keys.Count == 0) return counts;
        underWriter(() =>
        {
            using var tx = db.BeginTransaction(deferred: false);
            SqliteCommand Prepare(string sql)
            {
                var command = db.CreateCommand();
                command.Transaction = tx;
                command.CommandText = sql;
                command.Parameters.Add("$k", SqliteType.Text);
                if (sql.Contains("$cutoff", StringComparison.Ordinal)) command.Parameters.AddWithValue("$cutoff", cutoffMs);
                return command;
            }
            using var check = guard is null ? null : Prepare(guard);
            var commands = statements.Select(Prepare).ToArray();
            try
            {
                foreach (string key in keys)
                {
                    token.ThrowIfCancellationRequested();
                    if (check is not null)
                    {
                        check.Parameters["$k"].Value = key;
                        if (check.ExecuteScalar() is null) continue;
                    }
                    for (int i = 0; i < commands.Length; i++)
                    {
                        commands[i].Parameters["$k"].Value = key;
                        counts[i] += commands[i].ExecuteNonQuery();
                    }
                }
                tx.Commit();
            }
            finally
            {
                foreach (var command in commands) command.Dispose();
            }
        });
        return counts;
    }
}
