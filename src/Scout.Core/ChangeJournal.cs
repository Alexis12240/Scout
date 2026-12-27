using Microsoft.Data.Sqlite;
using System.Collections.Concurrent;
using System.Threading.Channels;

namespace Scout.Core;

public sealed record ChangeEvent(string Root,string Path,long Generation)
{public bool ContentChanged {get;init;}}
public sealed record ChangeGap(string Root,string Reason,long Generation)
{public long IntegrityGeneration {get;init;} public bool RevisionDomainChanged {get;init;}}
public sealed record ChangeSnapshot(long Generation,IReadOnlyList<ChangeEvent> Events,IReadOnlyList<ChangeGap> Gaps)
{
    public bool Truncated {get;init;}
    public string JournalIdentity {get;init;}="";
    public IReadOnlyList<string> ContentChangedRoots {get;init;}=[];
}

/// <summary>Metadata provider journal. No content/vector ownership and no elevated filesystem access.</summary>
public sealed partial class ChangeJournal : IAsyncDisposable
{
    readonly string connectionString;
    readonly Channel<Write> writes;
    readonly ConcurrentDictionary<string, string> overflow = new(StringComparer.OrdinalIgnoreCase);
    readonly SemaphoreSlim writeGate = new(1, 1);
    readonly Task worker;
    Exception? failure;
    // Scout asks for the pending changes every two seconds even when nobody touches a file.
    // While nothing is pending and nothing was written since the last answer, that answer
    // stands and the database is not opened. One process owns this journal, so every write
    // that can change an answer passes through here and moves the version.
    long writeVersion;
    readonly ConcurrentDictionary<string,(long Version,ChangeSnapshot Answer)> quiet=new(StringComparer.Ordinal);
    ChangeSnapshot? Quiet(string key)
        =>quiet.TryGetValue(key,out var kept)&&kept.Version==Interlocked.Read(ref writeVersion)?kept.Answer:null;
    ChangeSnapshot KeepQuiet(string key,long version,ChangeSnapshot answer)
    {
        if(answer.Events.Count>0||answer.Gaps.Count>0||answer.Truncated||answer.ContentChangedRoots.Count>0){quiet.TryRemove(key,out _);return answer;}
        // Each change of the selected folders leaves one more key behind.
        if(quiet.Count>=16)quiet.Clear();
        quiet[key]=(version,answer);return answer;
    }
    void Written()=>Interlocked.Increment(ref writeVersion);
    record Write(string? Root = null, string? Path = null, string? Reason = null, TaskCompletionSource? Barrier = null, bool ContentChanged = false);

    public ChangeJournal(string database, int capacity = 2048)
    {
        if (capacity < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity));
        }
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(database))!);
        // Preserve SQLite WAL synchronous=FULL durability for authoritative USN cursors.
        connectionString = new SqliteConnectionStringBuilder { DataSource = database, Pooling = false, DefaultTimeout = 5 }.ToString();
        using(var db=Open())
        {
            DerivedRetention.EnableIncrementalAutoVacuumOnFreshDatabase(db);
            using var c=db.CreateCommand();
            c.CommandText="PRAGMA journal_mode;";
            if(!string.Equals(c.ExecuteScalar() as string,"wal",StringComparison.OrdinalIgnoreCase))
            {c.CommandText="PRAGMA journal_mode=WAL;";c.ExecuteNonQuery();}
            c.CommandText="""
                CREATE TABLE IF NOT EXISTS change_clock(id INTEGER PRIMARY KEY CHECK(id=1), generation INTEGER NOT NULL);
                INSERT OR IGNORE INTO change_clock VALUES(1,0);
                CREATE TABLE IF NOT EXISTS change_events(root TEXT COLLATE NOCASE,path TEXT COLLATE NOCASE,generation INTEGER NOT NULL,PRIMARY KEY(root,path));
                CREATE TABLE IF NOT EXISTS change_content_events(root TEXT COLLATE NOCASE,path TEXT COLLATE NOCASE,generation INTEGER NOT NULL,PRIMARY KEY(root,path));
                CREATE TABLE IF NOT EXISTS change_gaps(root TEXT PRIMARY KEY COLLATE NOCASE,reason TEXT NOT NULL,generation INTEGER NOT NULL);
                CREATE INDEX IF NOT EXISTS change_event_generation ON change_events(generation,root,path);
                CREATE INDEX IF NOT EXISTS change_event_root_generation ON change_events(root,generation,path);
                CREATE TABLE IF NOT EXISTS change_cursor(root TEXT PRIMARY KEY COLLATE NOCASE,confirmed INTEGER NOT NULL);
                CREATE TABLE IF NOT EXISTS change_integrity_gaps(root TEXT PRIMARY KEY COLLATE NOCASE,generation INTEGER NOT NULL);
                INSERT OR IGNORE INTO change_integrity_gaps(root,generation) SELECT root,generation FROM change_gaps WHERE reason NOT IN ('incremental-update-unverified','usn-namespace-change');
                CREATE TABLE IF NOT EXISTS change_identity(id INTEGER PRIMARY KEY CHECK(id=1),identity TEXT NOT NULL);
                INSERT OR IGNORE INTO change_identity VALUES(1,lower(hex(randomblob(16))));
                CREATE TABLE IF NOT EXISTS ntfs_cursor(volume TEXT PRIMARY KEY COLLATE NOCASE,journal TEXT NOT NULL,next_usn INTEGER NOT NULL);
                CREATE TABLE IF NOT EXISTS change_dispatch_cursor(scope TEXT PRIMARY KEY,generation INTEGER NOT NULL);
                """;c.ExecuteNonQuery();
            c.CommandText="PRAGMA table_info(change_integrity_gaps)";bool domain=false;using(var r=c.ExecuteReader())while(r.Read())domain|=r.GetString(1)=="revision_domain_changed";
            if(!domain){c.CommandText="ALTER TABLE change_integrity_gaps ADD COLUMN revision_domain_changed INTEGER NOT NULL DEFAULT 0";c.ExecuteNonQuery();}
        }
        writes=Channel.CreateBounded<Write>(new BoundedChannelOptions(capacity){SingleReader=true,FullMode=BoundedChannelFullMode.Wait});
        worker=Task.Run(Consume);
    }
    SqliteConnection Open(){var db=new SqliteConnection(connectionString);db.Open();SqlitePlannerStatistics.RefreshDue(db);return db;}
    // Watcher callbacks must never wait for SQLite or a full queue. Startup gap repairs an
    // abrupt exit before a queued event/overflow marker reaches WAL.
    public bool TryRecord(string root,string path,bool contentChanged=false)=>Enqueue(new(root,path,ContentChanged:contentChanged));
    public bool TryGap(string root,string reason)=>Enqueue(new(root,Reason:reason));
    bool Enqueue(Write write)
    {
        if(writes.Writer.TryWrite(write))return true;
        overflow[write.Root!]="bounded-queue-overflow";return false;
    }
    async Task Consume()
    {
        var batch=new List<Write>(256);
        try
        {
            using var db=Open();
            while(await writes.Reader.WaitToReadAsync())
            {
                batch.Clear();
                while(batch.Count<256&&writes.Reader.TryRead(out var write))
                {batch.Add(write);if(write.Barrier is not null)break;}
                foreach(var root in overflow.Keys)
                    if(overflow.TryRemove(root,out var reason))batch.Add(new(root,Reason:reason));
                for (int attempt = 0; ; attempt++)
                {
                    try
                    {
                        await writeGate.WaitAsync().ConfigureAwait(false);
                        try
                        {
                            Persist(db, batch);
                        }
                        finally
                        {
                            writeGate.Release();
                        }
                        break;
                    }
                    catch (SqliteException error) when ((error.SqliteErrorCode is 5 or 6) && attempt < 4)
                    {
                        await Task.Delay(25 * (1 << attempt)).ConfigureAwait(false);
                    }
                }
                foreach (var write in batch)
                {
                    write.Barrier?.TrySetResult();
                }
            }
        }
        catch (Exception ex)
        {
            failure = ex;
            writes.Writer.TryComplete(ex);
            foreach (var write in batch)
            {
                write.Barrier?.TrySetException(ex);
            }
            while (writes.Reader.TryRead(out var queued))
            {
                queued.Barrier?.TrySetException(ex);
            }
            throw;
        }
    }

    void Persist(SqliteConnection db, IReadOnlyList<Write> batch)
    {
        // A flush barrier alone has nothing to write: earlier batches already committed
        // everything before it. Opening a write transaction for it made every snapshot
        // wait for the writer lock held by any other connection.
        if (batch.All(write => write.Barrier is not null))
        {
            return;
        }
        using var tx = db.BeginTransaction();
        using var bumpClock = db.CreateCommand();
        bumpClock.Transaction = tx;
        bumpClock.CommandText = "UPDATE change_clock SET generation=generation+1 WHERE id=1";

        using var upsertEvent = db.CreateCommand();
        upsertEvent.Transaction = tx;
        upsertEvent.CommandText = "INSERT INTO change_events VALUES($r,$v,(SELECT generation FROM change_clock)) ON CONFLICT(root,path) DO UPDATE SET generation=excluded.generation";
        var eventRoot = upsertEvent.Parameters.Add("$r", SqliteType.Text);
        var eventPath = upsertEvent.Parameters.Add("$v", SqliteType.Text);

        using var upsertGap = db.CreateCommand();
        upsertGap.Transaction = tx;
        upsertGap.CommandText = "INSERT INTO change_gaps VALUES($r,$v,(SELECT generation FROM change_clock)) ON CONFLICT(root) DO UPDATE SET reason=excluded.reason,generation=excluded.generation";
        var gapRoot = upsertGap.Parameters.Add("$r", SqliteType.Text);
        var gapReason = upsertGap.Parameters.Add("$v", SqliteType.Text);

        using var markContent = CreateMarkContentChangeCommand(db, tx, out var contentRoot, out var contentPath, out var contentChanged);

        foreach (var write in batch)
        {
            if (write.Barrier is not null)
            {
                continue;
            }
            bumpClock.ExecuteNonQuery();
            if (write.Path is not null)
            {
                eventRoot.Value = write.Root!;
                eventPath.Value = write.Path;
                upsertEvent.ExecuteNonQuery();
                contentRoot.Value = write.Root!;
                contentPath.Value = write.Path;
                contentChanged.Value = write.ContentChanged ? 1 : 0;
                markContent.ExecuteNonQuery();
            }
            else
            {
                string reason = write.Reason ?? "unknown-gap";
                gapRoot.Value = write.Root!;
                gapReason.Value = reason;
                upsertGap.ExecuteNonQuery();
                MarkIntegrityGap(db, tx, write.Root!, reason);
            }
        }
        tx.Commit();Written();
    }
    public async Task FlushAsync()
    {
        if(failure is not null)throw new IOException("Change journal writer failed",failure);
        var barrier=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await writes.Writer.WriteAsync(new(Barrier:barrier));await barrier.Task;
    }
    public Task<ChangeSnapshot> SnapshotAsync()=>SnapshotAsync(int.MaxValue);
    public Task<ChangeSnapshot> SnapshotAsync(int limit)=>SnapshotAsync(limit,null);
    public async Task<ChangeSnapshot> SnapshotAsync(int limit,IReadOnlyList<string>? selectedRoots)
    {
        var roots=selectedRoots?.ToArray();
        ArgumentOutOfRangeException.ThrowIfLessThan(limit,1);
        await FlushAsync();
        string? serializedRoots=roots is null?null:System.Text.Json.JsonSerializer.Serialize(roots);
        string quietKey=$"all|{limit}|{serializedRoots}";
        if(Quiet(quietKey) is { } unchanged)return unchanged;
        return await Task.Run(()=>
        {
            long version=Interlocked.Read(ref writeVersion);
            // One consistent read: deferred, so it never takes the writer lock (BEGIN IMMEDIATE
            // made every snapshot wait for, then block, the journal's own writer).
            using var db=Open();using var tx=db.BeginTransaction(deferred:true);using var c=db.CreateCommand();c.Transaction=tx;
            c.CommandText="SELECT generation FROM change_clock";var generation=(long)c.ExecuteScalar()!;
            bool truncated=false;
            var events=new List<ChangeEvent>();c.CommandText="SELECT e.root,e.path,e.generation,EXISTS(SELECT 1 FROM change_content_events c WHERE c.root=e.root AND c.path=e.path AND c.generation=e.generation) FROM change_events e WHERE ($roots IS NULL OR e.root COLLATE NOCASE IN (SELECT value FROM json_each($roots))) ORDER BY e.generation,e.root,e.path LIMIT $limit";c.Parameters.AddWithValue("$limit",(long)limit+1);c.Parameters.AddWithValue("$roots",(object?)serializedRoots??DBNull.Value);
            using(var r=c.ExecuteReader())while(r.Read()){if(events.Count==limit){truncated=true;break;}events.Add(new(r.GetString(0),r.GetString(1),r.GetInt64(2)){ContentChanged=r.GetBoolean(3)});}
            var gaps=new List<ChangeGap>();c.CommandText="SELECT g.root,g.reason,g.generation,coalesce(i.generation,0),coalesce(i.revision_domain_changed,0) FROM change_gaps g LEFT JOIN change_integrity_gaps i ON i.root=g.root WHERE ($roots IS NULL OR g.root COLLATE NOCASE IN (SELECT value FROM json_each($roots))) ORDER BY g.root LIMIT $limit";
            using(var r=c.ExecuteReader())while(r.Read()){if(gaps.Count==limit){truncated=true;break;}gaps.Add(new(r.GetString(0),r.GetString(1),r.GetInt64(2)){IntegrityGeneration=r.GetInt64(3),RevisionDomainChanged=r.GetInt64(4)!=0});}
            c.CommandText="SELECT identity FROM change_identity WHERE id=1";string identity=(string)c.ExecuteScalar()!;
            c.CommandText="SELECT DISTINCT root FROM change_content_events WHERE ($roots IS NULL OR root COLLATE NOCASE IN (SELECT value FROM json_each($roots)))";
            var changedRoots=new List<string>();using(var r=c.ExecuteReader())while(r.Read())changedRoots.Add(r.GetString(0));
            tx.Commit();return KeepQuiet(quietKey,version,new ChangeSnapshot(generation,events,gaps){Truncated=truncated,JournalIdentity=identity,ContentChangedRoots=changedRoots});
        });
    }
    /// <summary>Call only after a successful metadata scan. Offline/incomplete roots must be absent.</summary>
    public async Task ConfirmAsync(ChangeSnapshot beforeScan, IEnumerable<string> completeRoots, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var roots = completeRoots.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        await ExecuteWriteAsync(() =>
        {
            token.ThrowIfCancellationRequested();
            using var db = Open();
            using var tx = db.BeginTransaction();
            using var c = db.CreateCommand();
            c.Transaction = tx;
            c.CommandText = """
                DELETE FROM change_events WHERE root=$r AND generation<=$g;
                DELETE FROM change_content_events WHERE root=$r AND generation<=$g;
                DELETE FROM change_gaps WHERE root=$r AND generation<=$g;
                DELETE FROM change_integrity_gaps WHERE root=$r AND generation<=$g;
                INSERT INTO change_cursor VALUES($r,$g) ON CONFLICT(root) DO UPDATE SET confirmed=MAX(confirmed,excluded.confirmed);
                """;
            var rootParam = c.Parameters.Add("$r", SqliteType.Text);
            c.Parameters.AddWithValue("$g", beforeScan.Generation);
            foreach (var root in roots)
            {
                token.ThrowIfCancellationRequested();
                rootParam.Value = root;
                c.ExecuteNonQuery();
            }
            token.ThrowIfCancellationRequested();
            tx.Commit();Written();
        }, token).ConfigureAwait(false);
    }

    async Task ExecuteWriteAsync(Action action, CancellationToken token)
    {
        for (int attempt = 0; ; attempt++)
        {
            await writeGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                await Task.Run(action, token).ConfigureAwait(false);
                return;
            }
            catch (SqliteException error) when ((error.SqliteErrorCode is 5 or 6) && attempt < 4)
            {
            }
            finally
            {
                writeGate.Release();
            }
            await Task.Delay(25 * (1 << attempt), token).ConfigureAwait(false);
        }
    }

    async Task<T> ExecuteWriteAsync<T>(Func<T> action, CancellationToken token)
    {
        for (int attempt = 0; ; attempt++)
        {
            await writeGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                return await Task.Run(action, token).ConfigureAwait(false);
            }
            catch (SqliteException error) when ((error.SqliteErrorCode is 5 or 6) && attempt < 4)
            {
            }
            finally
            {
                writeGate.Release();
            }
            await Task.Delay(25 * (1 << attempt), token).ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        writes.Writer.TryComplete();
        await worker;
        writeGate.Dispose();
    }
}
