using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
namespace Scout.Core;

public sealed record FileHashProgress(string State,long Completed,long Total,long BytesRead,string? Sha256=null);
public sealed record PendingFileHash(string Key,string Path,string Scope,string Revision);

/// <summary>Checkpoint engine for a seekable, revision-pinned byte source. This
/// class computes fingerprints; it does not certify filesystem identity/access.
/// Production supplies a locked Windows handle and native revision markers.</summary>
public sealed class ResumableFileHashStore
{
    readonly string connection;
    public ResumableFileHashStore(string database)
    {
        database=Path.GetFullPath(database);Directory.CreateDirectory(Path.GetDirectoryName(database)!);
        connection=new SqliteConnectionStringBuilder{DataSource=database,Pooling=false,DefaultTimeout=10}.ToString();
        using var db=Open();DerivedRetention.EnableIncrementalAutoVacuumOnFreshDatabase(db);using var c=db.CreateCommand();
        c.CommandText="PRAGMA journal_mode;";
        if(!string.Equals(c.ExecuteScalar() as string,"wal",StringComparison.OrdinalIgnoreCase))
        {c.CommandText="PRAGMA journal_mode=WAL;";c.ExecuteNonQuery();}
        c.CommandText="""
            CREATE TABLE IF NOT EXISTS file_hash_checkpoint(
              key TEXT PRIMARY KEY,path TEXT NOT NULL,scope TEXT NOT NULL,revision TEXT NOT NULL,total INTEGER NOT NULL,
              offset INTEGER NOT NULL,state BLOB NOT NULL,hash TEXT,generation INTEGER NOT NULL,updated INTEGER NOT NULL);
            CREATE INDEX IF NOT EXISTS file_hash_pending ON file_hash_checkpoint(updated,key) WHERE hash IS NULL;
            CREATE INDEX IF NOT EXISTS file_hash_order ON file_hash_checkpoint(updated,key);
            CREATE INDEX IF NOT EXISTS file_hash_path ON file_hash_checkpoint(path);
            CREATE TABLE IF NOT EXISTS file_hash_publication(key TEXT PRIMARY KEY,revision TEXT NOT NULL,hash TEXT NOT NULL);
            """;c.ExecuteNonQuery();
    }
    SqliteConnection Open()
    {
        var db=new SqliteConnection(connection);
        db.Open();
        using var c=db.CreateCommand();
        c.CommandText="PRAGMA synchronous=NORMAL;";
        c.ExecuteNonQuery();
        SqlitePlannerStatistics.RefreshDue(db);
        return db;
    }
    public PendingFileHash? NextPending()
    {
        using var db=Open();using var c=db.CreateCommand();
        c.CommandText="""
            SELECT c.key,c.path,c.scope,c.revision FROM file_hash_checkpoint c
            WHERE c.hash IS NULL OR (c.scope='local-user' AND NOT EXISTS(
              SELECT 1 FROM file_hash_publication p WHERE p.key=c.key AND p.revision=c.revision AND p.hash=c.hash))
            ORDER BY c.updated,c.key LIMIT 1
            """;
        using var row=c.ExecuteReader();return row.Read()?new(row.GetString(0),row.GetString(1),row.GetString(2),row.GetString(3)):null;
    }
    public bool ConfirmPublished(PendingFileHash pending,string hash)
    {
        using var db=Open();using var c=db.CreateCommand();
        c.CommandText="""
            INSERT INTO file_hash_publication(key,revision,hash)
            SELECT key,revision,hash FROM file_hash_checkpoint WHERE key=$key AND revision=$revision AND hash=$hash
            ON CONFLICT(key) DO UPDATE SET revision=excluded.revision,hash=excluded.hash
            """;
        c.Parameters.AddWithValue("$key",pending.Key);c.Parameters.AddWithValue("$revision",pending.Revision);c.Parameters.AddWithValue("$hash",hash);
        return c.ExecuteNonQuery()==1;
    }
    // Unavailable/excluded sources retain their checkpoints and move behind other
    // pending sources. They are never deleted merely because a volume is offline.
    public void Defer(PendingFileHash pending)
    {
        using var db=Open();using var c=db.CreateCommand();
        c.CommandText="UPDATE file_hash_checkpoint SET updated=MAX($now,COALESCE((SELECT MAX(updated)+1 FROM file_hash_checkpoint),$now)) WHERE key=$key";
        c.Parameters.AddWithValue("$key",pending.Key);c.Parameters.AddWithValue("$now",DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());c.ExecuteNonQuery();
    }
    /// <summary>Forget trust in native revision numbers after journal replacement.
    /// Retain rows and advance the generation to fence in-flight old SHA quanta.</summary>
    public void InvalidateRevisions(IReadOnlyList<string> paths,CancellationToken token=default)
    {
        if(paths.Count>128)throw new ArgumentOutOfRangeException(nameof(paths));token.ThrowIfCancellationRequested();
        using var db=Open();using var tx=db.BeginTransaction();using var c=db.CreateCommand();c.Transaction=tx;
        c.CommandText="DELETE FROM file_hash_publication WHERE key IN (SELECT key FROM file_hash_checkpoint WHERE path=$p); UPDATE file_hash_checkpoint SET generation=generation+1,offset=0,state=$state,hash=NULL,updated=$now WHERE path=$p";
        c.Parameters.Add("$p",SqliteType.Text);c.Parameters.AddWithValue("$state",new CheckpointSha256().Export());c.Parameters.AddWithValue("$now",DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        foreach(string path in paths)
        {
            token.ThrowIfCancellationRequested();string canonical=Path.GetFullPath(path);
            // Advance stores Windows keys/paths in uppercase. Use the same
            // canonical path here so a journal gap actually fences its hashes.
            if(OperatingSystem.IsWindows())canonical=canonical.ToUpperInvariant();
            c.Parameters["$p"].Value=canonical;c.ExecuteNonQuery();
        }
        token.ThrowIfCancellationRequested();tx.Commit();
    }
    public FileHashProgress Advance(string path,string scope,Stream source,Func<string?> revision,int quantumBytes=16*1024*1024,CancellationToken token=default,Action<int,CancellationToken>? pace=null,bool completedOnly=false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);ArgumentException.ThrowIfNullOrWhiteSpace(scope);ArgumentNullException.ThrowIfNull(source);ArgumentNullException.ThrowIfNull(revision);
        if(!source.CanRead||!source.CanSeek||quantumBytes<64||quantumBytes>64*1024*1024||quantumBytes%64!=0)throw new ArgumentOutOfRangeException(nameof(quantumBytes));
        token.ThrowIfCancellationRequested();long total=source.Length;
        if(total<0||total>long.MaxValue/8)throw new ArgumentOutOfRangeException(nameof(source));
        string? marker=revision();if(string.IsNullOrEmpty(marker)||marker.Length>16384)return new("unsupported_revision",0,total,0);
        string canonical=Path.GetFullPath(path);if(OperatingSystem.IsWindows())canonical=canonical.ToUpperInvariant();
        string key=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new[]{canonical,scope}))));
        long offset=0,generation=0;CheckpointSha256 hash=new();bool reset=false;string? complete=null;
        using(var db=Open())
        using(var tx=db.BeginTransaction())
        {
            using var c=db.CreateCommand();c.Transaction=tx;c.CommandText="SELECT revision,total,offset,state,hash,generation FROM file_hash_checkpoint WHERE key=$key";c.Parameters.AddWithValue("$key",key);
            using(var row=c.ExecuteReader())
            {
                if(row.Read())
                {
                    generation=row.GetInt64(5);
                    if(row.GetString(0)==marker&&row.GetInt64(1)==total)
                    {
                        offset=row.GetInt64(2);
                        if(!row.IsDBNull(4)&&offset==total&&row.GetString(4) is {Length:64} saved&&saved.All(Uri.IsHexDigit))complete=saved;
                        else try{if(offset<0||offset>total)throw new InvalidDataException();hash=CheckpointSha256.Restore((byte[])row[3],offset);}
                        catch(Exception error) when(error is InvalidDataException or InvalidCastException){reset=true;}
                    }
                    else reset=true;
                }
                else reset=true;
            }
            // Publication after a background quantum may only consume a complete
            // matching digest. It never starts another quantum after a revision race.
            if(completedOnly&&complete is null)
            {token.ThrowIfCancellationRequested();return new("partial",reset?0:offset,total,0);}
            if(reset)
            {
                hash=new();offset=0;generation=checked(generation+1);
                c.CommandText="INSERT INTO file_hash_checkpoint VALUES($key,$path,$scope,$revision,$total,0,$state,NULL,$generation,$now) ON CONFLICT(key) DO UPDATE SET revision=excluded.revision,total=excluded.total,offset=0,state=excluded.state,hash=NULL,generation=excluded.generation,updated=excluded.updated";
                c.Parameters.AddWithValue("$path",canonical);c.Parameters.AddWithValue("$scope",scope);c.Parameters.AddWithValue("$revision",marker);c.Parameters.AddWithValue("$total",total);c.Parameters.AddWithValue("$state",hash.Export());c.Parameters.AddWithValue("$generation",generation);c.Parameters.AddWithValue("$now",DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());c.ExecuteNonQuery();
            }
            token.ThrowIfCancellationRequested();tx.Commit();
        }
        if(complete is not null)return revision()==marker&&source.Length==total?new("complete",total,total,0,complete):new("revision_changed",0,total,0);
        source.Position=offset;long read=0;var buffer=new byte[64*1024];
        while(offset+read<total&&read<quantumBytes)
        {
            token.ThrowIfCancellationRequested();int count=(int)Math.Min(buffer.Length,Math.Min(total-offset-read,quantumBytes-read));
            int n=source.Read(buffer,0,count);if(n==0)return new("revision_changed",0,total,read);
            pace?.Invoke(n,token);hash.Append(buffer.AsSpan(0,n));read+=n;
        }
        token.ThrowIfCancellationRequested();if(revision()!=marker||source.Length!=total)return new("revision_changed",0,total,read);
        long next=offset+read;bool finished=next==total;string? digest=finished?Convert.ToHexString(hash.Finish()):null;byte[] state=finished?Array.Empty<byte>():hash.Export();
        using(var db=Open())
        using(var tx=db.BeginTransaction())
        {
            using var c=db.CreateCommand();c.Transaction=tx;c.CommandText="UPDATE file_hash_checkpoint SET offset=$next,state=$state,hash=$hash,updated=$now WHERE key=$key AND revision=$revision AND total=$total AND offset=$old AND generation=$generation AND hash IS NULL";
            c.Parameters.AddWithValue("$next",next);c.Parameters.AddWithValue("$state",state);c.Parameters.AddWithValue("$hash",(object?)digest??DBNull.Value);c.Parameters.AddWithValue("$now",DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());c.Parameters.AddWithValue("$key",key);c.Parameters.AddWithValue("$revision",marker);c.Parameters.AddWithValue("$total",total);c.Parameters.AddWithValue("$old",offset);c.Parameters.AddWithValue("$generation",generation);
            token.ThrowIfCancellationRequested();if(c.ExecuteNonQuery()!=1)return new("superseded",offset,total,read);
            tx.Commit();
        }
        return new(finished?"complete":"partial",next,total,read,digest);
    }
}
