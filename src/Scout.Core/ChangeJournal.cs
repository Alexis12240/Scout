using Microsoft.Data.Sqlite;
using System.Collections.Concurrent;
using System.Threading.Channels;

namespace Scout.Core;

public sealed record ChangeEvent(string Root,string Path,long Generation);
public sealed record ChangeGap(string Root,string Reason,long Generation);
public sealed record ChangeSnapshot(long Generation,IReadOnlyList<ChangeEvent> Events,IReadOnlyList<ChangeGap> Gaps);

/// <summary>Metadata provider journal. No content/vector ownership and no elevated filesystem access.</summary>
public sealed partial class ChangeJournal : IAsyncDisposable
{
    readonly string connectionString;
    readonly Channel<Write> writes;
    readonly ConcurrentDictionary<string,string> overflow=new(StringComparer.OrdinalIgnoreCase);
    readonly Task worker;
    Exception? failure;
    record Write(string? Root=null,string? Path=null,string? Reason=null,TaskCompletionSource? Barrier=null);

    public ChangeJournal(string database,int capacity=2048)
    {
        if(capacity<1)throw new ArgumentOutOfRangeException(nameof(capacity));
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(database))!);
        connectionString=new SqliteConnectionStringBuilder{DataSource=database,Pooling=false,DefaultTimeout=1}.ToString();
        using(var db=Open())
        {
            using var c=db.CreateCommand();c.CommandText="""
                PRAGMA journal_mode=WAL;
                CREATE TABLE IF NOT EXISTS change_clock(id INTEGER PRIMARY KEY CHECK(id=1), generation INTEGER NOT NULL);
                INSERT OR IGNORE INTO change_clock VALUES(1,0);
                CREATE TABLE IF NOT EXISTS change_events(root TEXT COLLATE NOCASE,path TEXT COLLATE NOCASE,generation INTEGER NOT NULL,PRIMARY KEY(root,path));
                CREATE TABLE IF NOT EXISTS change_gaps(root TEXT PRIMARY KEY COLLATE NOCASE,reason TEXT NOT NULL,generation INTEGER NOT NULL);
                CREATE TABLE IF NOT EXISTS change_cursor(root TEXT PRIMARY KEY COLLATE NOCASE,confirmed INTEGER NOT NULL);
                CREATE TABLE IF NOT EXISTS ntfs_cursor(volume TEXT PRIMARY KEY COLLATE NOCASE,journal TEXT NOT NULL,next_usn INTEGER NOT NULL);
                """;c.ExecuteNonQuery();
        }
        writes=Channel.CreateBounded<Write>(new BoundedChannelOptions(capacity){SingleReader=true,FullMode=BoundedChannelFullMode.Wait});
        worker=Task.Run(Consume);
    }
    SqliteConnection Open(){var db=new SqliteConnection(connectionString);db.Open();return db;}
    // Watcher callbacks must never wait for SQLite or a full queue. Startup gap repairs an
    // abrupt exit before a queued event/overflow marker reaches WAL.
    public bool TryRecord(string root,string path)=>Enqueue(new(root,path));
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
                for(int attempt=0;;attempt++)
                {
                    try { Persist(db,batch);break; }
                    catch(SqliteException error) when((error.SqliteErrorCode is 5 or 6)&&attempt<4)
                    {await Task.Delay(25*(1<<attempt));}
                }
                foreach(var write in batch)write.Barrier?.TrySetResult();
            }
        }
        catch(Exception ex)
        {
            failure=ex;writes.Writer.TryComplete(ex);
            foreach(var write in batch)write.Barrier?.TrySetException(ex);
            while(writes.Reader.TryRead(out var queued))queued.Barrier?.TrySetException(ex);
            throw;
        }
    }
    void Persist(SqliteConnection db,IReadOnlyList<Write> batch)
    {
        using var tx=db.BeginTransaction();using var c=db.CreateCommand();c.Transaction=tx;
        foreach(var write in batch)
        {
        if(write.Barrier is not null)continue;
        c.Parameters.Clear();
        c.CommandText="UPDATE change_clock SET generation=generation+1 WHERE id=1;";c.ExecuteNonQuery();
        c.CommandText=write.Path is not null
            ?"INSERT INTO change_events VALUES($r,$v,(SELECT generation FROM change_clock)) ON CONFLICT(root,path) DO UPDATE SET generation=excluded.generation"
            :"INSERT INTO change_gaps VALUES($r,$v,(SELECT generation FROM change_clock)) ON CONFLICT(root) DO UPDATE SET reason=excluded.reason,generation=excluded.generation";
        c.Parameters.AddWithValue("$r",write.Root!);c.Parameters.AddWithValue("$v",write.Path??write.Reason??"unknown-gap");c.ExecuteNonQuery();
        }
        tx.Commit();
    }
    public async Task FlushAsync()
    {
        if(failure is not null)throw new IOException("Change journal writer failed",failure);
        var barrier=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await writes.Writer.WriteAsync(new(Barrier:barrier));await barrier.Task;
    }
    public async Task<ChangeSnapshot> SnapshotAsync()
    {
        await FlushAsync();
        return await Task.Run(()=>
        {
            using var db=Open();using var tx=db.BeginTransaction();using var c=db.CreateCommand();c.Transaction=tx;
            c.CommandText="SELECT generation FROM change_clock";var generation=(long)c.ExecuteScalar()!;
            var events=new List<ChangeEvent>();c.CommandText="SELECT root,path,generation FROM change_events";
            using(var r=c.ExecuteReader())while(r.Read())events.Add(new(r.GetString(0),r.GetString(1),r.GetInt64(2)));
            var gaps=new List<ChangeGap>();c.CommandText="SELECT root,reason,generation FROM change_gaps";
            using(var r=c.ExecuteReader())while(r.Read())gaps.Add(new(r.GetString(0),r.GetString(1),r.GetInt64(2)));
            tx.Commit();return new ChangeSnapshot(generation,events,gaps);
        });
    }
    /// <summary>Call only after a successful metadata scan. Offline/incomplete roots must be absent.</summary>
    public Task ConfirmAsync(ChangeSnapshot beforeScan,IEnumerable<string> completeRoots)=>Task.Run(()=>
    {
        using var db=Open();using var tx=db.BeginTransaction();
        foreach(var root in completeRoots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            using var c=db.CreateCommand();c.Transaction=tx;
            c.CommandText="""
                DELETE FROM change_events WHERE root=$r AND generation<=$g;
                DELETE FROM change_gaps WHERE root=$r AND generation<=$g;
                INSERT INTO change_cursor VALUES($r,$g) ON CONFLICT(root) DO UPDATE SET confirmed=MAX(confirmed,excluded.confirmed);
                """;
            c.Parameters.AddWithValue("$r",root);c.Parameters.AddWithValue("$g",beforeScan.Generation);c.ExecuteNonQuery();
        }
        tx.Commit();
    });
    public async ValueTask DisposeAsync(){writes.Writer.TryComplete();await worker;}
}
