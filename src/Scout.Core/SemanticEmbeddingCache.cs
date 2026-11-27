using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Scout.Cache.Checks")]

namespace Scout.Core;

/// <summary>
/// Optional exact-input cache. Document ownership/checkpoints remain in SemanticStore.
/// Find is read-only by default. Bounded deferred access records are flushed by Put;
/// this makes retention approximate LRU without adding a second pipeline writer.
/// MaxBytes bounds charged logical payload, not SQLite page/WAL file size.
/// </summary>
public sealed class SemanticEmbeddingCache
{
    const int RowOverhead=128,TouchLimit=1024,FindBatchSize=500;
    static readonly UTF8Encoding Utf8=new(false,true);
    readonly string database;
    readonly object touchGate=new();
    readonly Dictionary<Key,long> touches=[];
    long touchSequence,hits,misses,writes,evictions;
    readonly record struct Key(string Profile,int Dimension,string Hash);
    sealed record Prepared(int Index,string Input,byte[] Bytes,Key Key,long Charge);
    sealed record Stored(Prepared Input,byte[] Vector,byte[] Checksum);
    public long MaxBytes{get;}
    // Database identity, shared by wrappers; distinct libraries stay isolated.
    public string ScopeIdentity=>OperatingSystem.IsWindows()?database.ToUpperInvariant():database;
    public long Hits=>Interlocked.Read(ref hits);
    public long Misses=>Interlocked.Read(ref misses);
    public long Writes=>Interlocked.Read(ref writes);
    public long Evictions=>Interlocked.Read(ref evictions);
    public long EstimatedBytes=>ReadState("used_bytes");
    public long EntryCount=>ReadState("entry_count");

    public SemanticEmbeddingCache(string database,long maxBytes=64L*1024*1024)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(database);
        if(maxBytes<0)throw new ArgumentOutOfRangeException(nameof(maxBytes));
        this.database=Path.GetFullPath(database);MaxBytes=maxBytes;
        Directory.CreateDirectory(Path.GetDirectoryName(this.database)!);
        using var db=Open();
        DerivedRetention.EnableIncrementalAutoVacuumOnFreshDatabase(db);
        using(var wal=db.CreateCommand())
        {
            wal.CommandText="PRAGMA journal_mode=WAL;";
            wal.ExecuteNonQuery();
        }
        using var tx=db.BeginTransaction();
        using(var command=db.CreateCommand())
        {
            command.Transaction=tx;
            command.CommandText="""
                CREATE TABLE IF NOT EXISTS semantic_embedding_cache(
                    profile TEXT COLLATE BINARY NOT NULL,dimension INTEGER NOT NULL,
                    input_hash TEXT COLLATE BINARY NOT NULL,input_bytes BLOB NOT NULL,
                    vector BLOB NOT NULL,vector_hash BLOB NOT NULL,
                    charged_bytes INTEGER NOT NULL CHECK(charged_bytes>=0),last_used INTEGER NOT NULL,
                    PRIMARY KEY(profile,dimension,input_hash));
                CREATE INDEX IF NOT EXISTS semantic_embedding_cache_lru ON semantic_embedding_cache(last_used);
                CREATE TABLE IF NOT EXISTS semantic_embedding_cache_state(
                    id INTEGER PRIMARY KEY CHECK(id=1),used_bytes INTEGER NOT NULL CHECK(used_bytes>=0),
                    entry_count INTEGER NOT NULL CHECK(entry_count>=0),clock INTEGER NOT NULL);
                CREATE TRIGGER IF NOT EXISTS semantic_embedding_cache_added AFTER INSERT ON semantic_embedding_cache BEGIN
                    UPDATE semantic_embedding_cache_state SET used_bytes=used_bytes+NEW.charged_bytes,entry_count=entry_count+1 WHERE id=1;
                END;
                CREATE TRIGGER IF NOT EXISTS semantic_embedding_cache_removed AFTER DELETE ON semantic_embedding_cache BEGIN
                    UPDATE semantic_embedding_cache_state SET used_bytes=used_bytes-OLD.charged_bytes,entry_count=entry_count-1 WHERE id=1;
                END;
                CREATE TRIGGER IF NOT EXISTS semantic_embedding_cache_resized AFTER UPDATE OF charged_bytes ON semantic_embedding_cache BEGIN
                    UPDATE semantic_embedding_cache_state SET used_bytes=used_bytes-OLD.charged_bytes+NEW.charged_bytes WHERE id=1;
                END;
                """;
            command.ExecuteNonQuery();
            command.CommandText="SELECT COUNT(*) FROM semantic_embedding_cache_state WHERE id=1";
            if(Convert.ToInt64(command.ExecuteScalar())==0)
            {
                command.CommandText="INSERT INTO semantic_embedding_cache_state SELECT 1,COALESCE(SUM(charged_bytes),0),COUNT(*),COALESCE(MAX(last_used),0) FROM semantic_embedding_cache";
                command.ExecuteNonQuery();
            }
        }
        // Constructor-only schema/state initialization. No semantic document table is read.
        long removed=Evict(db,tx,CancellationToken.None);tx.Commit();Interlocked.Add(ref evictions,removed);
    }

    SqliteConnection Open(bool readOnly=false)
    {
        var db=new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource=database,
            Mode=readOnly?SqliteOpenMode.ReadOnly:SqliteOpenMode.ReadWriteCreate,
            DefaultTimeout=10
        }.ToString());
        db.Open();
        if(!readOnly)
        {
            using var pragma=db.CreateCommand();
            pragma.CommandText="PRAGMA synchronous=NORMAL;";
            pragma.ExecuteNonQuery();
        }
        return db;
    }
    long ReadState(string column)
    {
        using var db=Open(true);using var command=db.CreateCommand();
        command.CommandText="SELECT "+column+" FROM semantic_embedding_cache_state WHERE id=1";
        return Convert.ToInt64(command.ExecuteScalar());
    }
    static void ValidateIdentity(string profile,int dimension)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profile);
        if(dimension<=0||dimension>int.MaxValue/sizeof(float))throw new ArgumentOutOfRangeException(nameof(dimension));
        _=Utf8.GetByteCount(profile);
    }
    Prepared? Prepare(string profile,int dimension,string input,int index)
    {
        ArgumentNullException.ThrowIfNull(input);
        int bytes;
        // The legacy character chunker can split a valid surrogate pair. Do not
        // turn that into U+FFFD in the cache key or abort the existing inference
        // path: malformed input is simply not cacheable under exact UTF-8 identity.
        try{bytes=Utf8.GetByteCount(input);}catch(EncoderFallbackException){return null;}
        long charge=checked((long)bytes+Utf8.GetByteCount(profile)+(long)dimension*sizeof(float)+RowOverhead);
        if(charge>MaxBytes)return null;
        var encoded=Utf8.GetBytes(input);
        return new(index,input,encoded,new(profile,dimension,Convert.ToHexString(SHA256.HashData(encoded))),charge);
    }
    void Remember(Key key)
    {
        lock(touchGate)
        {
            if(touches.ContainsKey(key)||touches.Count<TouchLimit)touches[key]=++touchSequence;
        }
    }
    Key[] TakeTouches()
    {
        lock(touchGate){var result=touches.OrderBy(pair=>pair.Value).Select(pair=>pair.Key).ToArray();touches.Clear();return result;}
    }

    public Dictionary<int,float[]> Find(string profile,int dimension,IReadOnlyList<string> inputs,CancellationToken token,bool touch=false)
    {
        ValidateIdentity(profile,dimension);ArgumentNullException.ThrowIfNull(inputs);token.ThrowIfCancellationRequested();
        var prepared=new List<Prepared>();
        for(int index=0;index<inputs.Count;index++){token.ThrowIfCancellationRequested();var input=Prepare(profile,dimension,inputs[index],index);if(input is not null)prepared.Add(input);}
        var found=new Dictionary<int,float[]>();
        if(prepared.Count>0)
        {
            var groups=new Dictionary<string,List<Prepared>>(StringComparer.Ordinal);
            var uniqueOrder=new List<string>();
            foreach(var item in prepared)
            {
                if(!groups.TryGetValue(item.Key.Hash,out var list))
                {
                    list=new List<Prepared>(1);
                    groups.Add(item.Key.Hash,list);
                    uniqueOrder.Add(item.Key.Hash);
                }
                list.Add(item);
            }
            var decoded=new Dictionary<string,(byte[] Input,float[] Vector)>(StringComparer.Ordinal);
            long vectorSize=(long)dimension*sizeof(float);
            using var db=Open(true);using var tx=db.BeginTransaction(deferred:true);
            for(int offset=0;offset<uniqueOrder.Count;offset+=FindBatchSize)
            {
                token.ThrowIfCancellationRequested();
                int count=Math.Min(FindBatchSize,uniqueOrder.Count-offset);
                using var command=db.CreateCommand();command.Transaction=tx;
                var placeholders=new StringBuilder(count*5);
                for(int i=0;i<count;i++)
                {
                    if(i>0)placeholders.Append(',');
                    string name="$h"+i;
                    placeholders.Append(name);
                    command.Parameters.AddWithValue(name,uniqueOrder[offset+i]);
                }
                command.CommandText=
                    "SELECT input_hash,input_bytes,vector,vector_hash FROM semantic_embedding_cache "
                    +"WHERE profile=$p AND dimension=$d AND input_hash IN ("+placeholders+") "
                    +"AND typeof(input_bytes)='blob' AND typeof(vector)='blob' AND length(vector)=$vectorSize "
                    +"AND typeof(vector_hash)='blob' AND length(vector_hash)=32";
                command.Parameters.AddWithValue("$p",profile);
                command.Parameters.AddWithValue("$d",dimension);
                command.Parameters.AddWithValue("$vectorSize",vectorSize);
                using var rows=command.ExecuteReader();
                while(rows.Read())
                {
                    token.ThrowIfCancellationRequested();
                    string hash=rows.GetString(0);
                    if(!groups.TryGetValue(hash,out var group))continue;
                    if(rows.GetValue(1) is not byte[] storedInput||rows.GetValue(2) is not byte[] bytes||rows.GetValue(3) is not byte[] checksum||!SHA256.HashData(bytes).AsSpan().SequenceEqual(checksum))continue;
                    // Verify exact input bytes before decoding the vector; hash collisions are misses.
                    bool anyMatch=false;
                    for(int i=0;i<group.Count;i++)
                    {
                        if(storedInput.AsSpan().SequenceEqual(group[i].Bytes)){anyMatch=true;break;}
                    }
                    if(!anyMatch)continue;
                    var vector=Decode(bytes,dimension);if(vector is null)continue;
                    decoded[hash]=(storedInput,vector);
                }
            }
            // Populate hits and LRU touches in deterministic input order.
            foreach(string hash in uniqueOrder)
            {
                if(!decoded.TryGetValue(hash,out var entry))continue;
                var group=groups[hash];
                bool assignedFirst=false;
                foreach(var duplicate in group)
                {
                    if(!duplicate.Bytes.AsSpan().SequenceEqual(entry.Input))continue;
                    found.Add(duplicate.Index,assignedFirst?(float[])entry.Vector.Clone():entry.Vector);
                    assignedFirst=true;
                }
                Remember(group[0].Key);
            }
            token.ThrowIfCancellationRequested();tx.Commit();
        }
        token.ThrowIfCancellationRequested();
        if(touch)FlushTouches(token);
        Interlocked.Add(ref hits,found.Count);Interlocked.Add(ref misses,inputs.Count-found.Count);
        return found;
    }

    public void Put(string profile,int dimension,IReadOnlyList<string> inputs,IReadOnlyList<float[]> vectors,CancellationToken token)
    {
        ValidateIdentity(profile,dimension);ArgumentNullException.ThrowIfNull(inputs);ArgumentNullException.ThrowIfNull(vectors);token.ThrowIfCancellationRequested();
        if(inputs.Count!=vectors.Count)throw new ArgumentException("Input/vector counts differ.");
        // Snapshot and validate every vector, including oversized/duplicate inputs,
        // before beginning a transaction. Invalid batches never partially populate cache.
        var ready=new Dictionary<Key,Stored>();
        for(int index=0;index<inputs.Count;index++)
        {
            token.ThrowIfCancellationRequested();var input=Prepare(profile,dimension,inputs[index],index);
            var bytes=Encode(vectors[index],dimension);
            if(input is not null&&!ready.ContainsKey(input.Key))ready.Add(input.Key,new(input,bytes,SHA256.HashData(bytes)));
        }
        token.ThrowIfCancellationRequested();var deferred=TakeTouches();
        if(ready.Count==0&&deferred.Length==0)return;
        var touched=deferred.Length>0?new HashSet<Key>(deferred):null;
        using var db=Open();
        using var tx=db.BeginTransaction();
        try
        {
            long clock=Clock(db,tx);ApplyTouches(db,tx,deferred,ref clock,token);
            using var insert=db.CreateCommand();insert.Transaction=tx;
            insert.CommandText="""
                INSERT OR IGNORE INTO semantic_embedding_cache(profile,dimension,input_hash,input_bytes,vector,vector_hash,charged_bytes,last_used)
                VALUES($p,$d,$h,$input,$vector,$checksum,$charge,$used);
                """;
            insert.Parameters.Add("$p",SqliteType.Text);insert.Parameters.Add("$d",SqliteType.Integer);insert.Parameters.Add("$h",SqliteType.Text);
            insert.Parameters.Add("$input",SqliteType.Blob);insert.Parameters.Add("$vector",SqliteType.Blob);insert.Parameters.Add("$checksum",SqliteType.Blob);
            insert.Parameters.Add("$charge",SqliteType.Integer);insert.Parameters.Add("$used",SqliteType.Integer);
            insert.Prepare();

            using var matches=db.CreateCommand();matches.Transaction=tx;
            matches.CommandText="""
                SELECT 1 FROM semantic_embedding_cache
                WHERE profile=$p AND dimension=$d AND input_hash=$h AND input_bytes=$input AND vector_hash=$checksum;
                """;
            matches.Parameters.Add("$p",SqliteType.Text);matches.Parameters.Add("$d",SqliteType.Integer);matches.Parameters.Add("$h",SqliteType.Text);
            matches.Parameters.Add("$input",SqliteType.Blob);matches.Parameters.Add("$checksum",SqliteType.Blob);
            matches.Prepare();

            using var touchOnly=db.CreateCommand();touchOnly.Transaction=tx;
            touchOnly.CommandText="UPDATE semantic_embedding_cache SET last_used=$used WHERE profile=$p AND dimension=$d AND input_hash=$h;";
            touchOnly.Parameters.Add("$p",SqliteType.Text);touchOnly.Parameters.Add("$d",SqliteType.Integer);touchOnly.Parameters.Add("$h",SqliteType.Text);
            touchOnly.Parameters.Add("$used",SqliteType.Integer);
            touchOnly.Prepare();

            using var replace=db.CreateCommand();replace.Transaction=tx;
            replace.CommandText="""
                UPDATE semantic_embedding_cache
                SET input_bytes=$input,vector=$vector,vector_hash=$checksum,charged_bytes=$charge,last_used=$used
                WHERE profile=$p AND dimension=$d AND input_hash=$h;
                """;
            replace.Parameters.Add("$p",SqliteType.Text);replace.Parameters.Add("$d",SqliteType.Integer);replace.Parameters.Add("$h",SqliteType.Text);
            replace.Parameters.Add("$input",SqliteType.Blob);replace.Parameters.Add("$vector",SqliteType.Blob);replace.Parameters.Add("$checksum",SqliteType.Blob);
            replace.Parameters.Add("$charge",SqliteType.Integer);replace.Parameters.Add("$used",SqliteType.Integer);
            replace.Prepare();

            long actualWrites=0;
            foreach(var stored in ready.Values)
            {
                token.ThrowIfCancellationRequested();
                SetKey(insert,stored.Input.Key);
                insert.Parameters["$input"].Value=stored.Input.Bytes;
                insert.Parameters["$vector"].Value=stored.Vector;
                insert.Parameters["$checksum"].Value=stored.Checksum;
                insert.Parameters["$charge"].Value=stored.Input.Charge;
                long used=checked(++clock);
                insert.Parameters["$used"].Value=used;
                if(insert.ExecuteNonQuery()==1)
                {
                    actualWrites++;
                    continue;
                }
                // Avoid rewriting identical BLOB pages for cache hits; only bump LRU if not already touched.
                SetKey(matches,stored.Input.Key);
                matches.Parameters["$input"].Value=stored.Input.Bytes;
                matches.Parameters["$checksum"].Value=stored.Checksum;
                if(matches.ExecuteScalar() is not null)
                {
                    if(touched is null||!touched.Contains(stored.Input.Key))
                    {
                        SetKey(touchOnly,stored.Input.Key);
                        touchOnly.Parameters["$used"].Value=used;
                        touchOnly.ExecuteNonQuery();
                    }
                    else
                    {
                        clock--;
                    }
                    continue;
                }
                SetKey(replace,stored.Input.Key);
                replace.Parameters["$input"].Value=stored.Input.Bytes;
                replace.Parameters["$vector"].Value=stored.Vector;
                replace.Parameters["$checksum"].Value=stored.Checksum;
                replace.Parameters["$charge"].Value=stored.Input.Charge;
                replace.Parameters["$used"].Value=used;
                replace.ExecuteNonQuery();
                actualWrites++;
            }
            SaveClock(db,tx,clock);long removed=Evict(db,tx,token);token.ThrowIfCancellationRequested();tx.Commit();
            Interlocked.Add(ref writes,actualWrites);Interlocked.Add(ref evictions,removed);
        }
        catch{foreach(var key in deferred)Remember(key);throw;}
    }

    void FlushTouches(CancellationToken token)
    {
        var deferred=TakeTouches();if(deferred.Length==0)return;
        using var db=Open();
        DerivedRetention.EnableIncrementalAutoVacuumOnFreshDatabase(db);
        using(var wal=db.CreateCommand())
        {
            wal.CommandText="PRAGMA journal_mode=WAL;";
            wal.ExecuteNonQuery();
        }
        using var tx=db.BeginTransaction();
        try{long clock=Clock(db,tx);ApplyTouches(db,tx,deferred,ref clock,token);SaveClock(db,tx,clock);token.ThrowIfCancellationRequested();tx.Commit();}
        catch{foreach(var key in deferred)Remember(key);throw;}
    }
    static void SetKey(SqliteCommand command,Key key)
    {command.Parameters["$p"].Value=key.Profile;command.Parameters["$d"].Value=key.Dimension;command.Parameters["$h"].Value=key.Hash;}
    static long Clock(SqliteConnection db,SqliteTransaction tx)
    {using var c=db.CreateCommand();c.Transaction=tx;c.CommandText="SELECT clock FROM semantic_embedding_cache_state WHERE id=1";return Convert.ToInt64(c.ExecuteScalar());}
    static void SaveClock(SqliteConnection db,SqliteTransaction tx,long clock)
    {using var c=db.CreateCommand();c.Transaction=tx;c.CommandText="UPDATE semantic_embedding_cache_state SET clock=$clock WHERE id=1";c.Parameters.AddWithValue("$clock",clock);c.ExecuteNonQuery();}
    static void ApplyTouches(SqliteConnection db,SqliteTransaction tx,Key[] keys,ref long clock,CancellationToken token)
    {
        using var c=db.CreateCommand();c.Transaction=tx;c.CommandText="UPDATE semantic_embedding_cache SET last_used=$used WHERE profile=$p AND dimension=$d AND input_hash=$h";
        c.Parameters.Add("$used",SqliteType.Integer);c.Parameters.Add("$p",SqliteType.Text);c.Parameters.Add("$d",SqliteType.Integer);c.Parameters.Add("$h",SqliteType.Text);c.Prepare();
        foreach(var key in keys){token.ThrowIfCancellationRequested();SetKey(c,key);c.Parameters["$used"].Value=checked(++clock);c.ExecuteNonQuery();}
    }
    /// <summary>Oldest entries first. The rowid tie-break is part of the LRU index, so the
    /// order is read from the index; breaking ties by the key forced a scan and sort of
    /// every cached vector on each eviction.</summary>
    internal const string EvictionOrderSql="SELECT profile,dimension,input_hash,charged_bytes FROM semantic_embedding_cache ORDER BY last_used,rowid LIMIT 128";
    long Evict(SqliteConnection db,SqliteTransaction tx,CancellationToken token)
    {
        using var state=db.CreateCommand();state.Transaction=tx;state.CommandText="SELECT used_bytes FROM semantic_embedding_cache_state WHERE id=1";
        long used=Convert.ToInt64(state.ExecuteScalar()),removed=0;
        using var oldest=db.CreateCommand();oldest.Transaction=tx;oldest.CommandText=EvictionOrderSql;
        using var delete=db.CreateCommand();delete.Transaction=tx;delete.CommandText="DELETE FROM semantic_embedding_cache WHERE profile=$p AND dimension=$d AND input_hash=$h";
        delete.Parameters.Add("$p",SqliteType.Text);delete.Parameters.Add("$d",SqliteType.Integer);delete.Parameters.Add("$h",SqliteType.Text);delete.Prepare();
        while(used>MaxBytes)
        {
            token.ThrowIfCancellationRequested();var victims=new List<(Key Key,long Charge)>();
            using(var rows=oldest.ExecuteReader())while(rows.Read())victims.Add((new(rows.GetString(0),rows.GetInt32(1),rows.GetString(2)),rows.GetInt64(3)));
            if(victims.Count==0)throw new InvalidDataException("Cache byte accounting is inconsistent.");
            foreach(var victim in victims)
            {if(used<=MaxBytes)break;token.ThrowIfCancellationRequested();SetKey(delete,victim.Key);delete.ExecuteNonQuery();used-=victim.Charge;removed++;}
        }
        return removed;
    }
    static byte[] Encode(float[] vector,int dimension)
    {
        ArgumentNullException.ThrowIfNull(vector);if(vector.Length!=dimension)throw new ArgumentException("Embedding dimension differs.");
        var bytes=new byte[checked(dimension*sizeof(float))];double norm=0;
        for(int index=0;index<vector.Length;index++)
        {float value=vector[index];if(!float.IsFinite(value))throw new ArgumentException("Embedding is not finite.");norm+=(double)value*value;BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(index*4,4),BitConverter.SingleToInt32Bits(value));}
        if(norm<1e-24)throw new ArgumentException("Embedding is zero or too small.");return bytes;
    }
    static float[]? Decode(byte[] bytes,int dimension)
    {
        if(bytes.Length!=(long)dimension*sizeof(float))return null;var result=new float[dimension];double norm=0;
        for(int index=0;index<dimension;index++)
        {float value=BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(index*4,4)));if(!float.IsFinite(value))return null;result[index]=value;norm+=(double)value*value;}
        return norm<1e-24?null:result;
    }

    /// <summary>Enforces cache byte budget and checkpoints WAL/reclaims pages safely
    /// without touching semantic_documents, semantic_chunks, or legacy tables.</summary>
    public DatabaseCompactionResult Compact(
        long walThresholdBytes = 4L * 1024 * 1024,
        int maxVacuumPages = 256,
        CancellationToken token = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(walThresholdBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(maxVacuumPages);
        token.ThrowIfCancellationRequested();
        long dbBytesBefore = File.Exists(database) ? new FileInfo(database).Length : 0;
        using var db = Open();
        long removed;
        using (var tx = db.BeginTransaction())
        {
            removed = Evict(db, tx, token);
            token.ThrowIfCancellationRequested();
            tx.Commit();
        }
        Interlocked.Add(ref evictions, removed);
        var wal = DerivedRetention.CompactWalAndPages(
            db,
            database,
            walThresholdBytes,
            maxVacuumPages,
            allowFullVacuum: false,
            forceCheckpoint: removed > 0,
            token);
        long dbBytesAfter = File.Exists(database) ? new FileInfo(database).Length : 0;
        return new(
            (int)Math.Min(int.MaxValue, removed),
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
