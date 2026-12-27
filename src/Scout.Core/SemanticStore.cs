using Microsoft.Data.Sqlite;
using System.Buffers;
using System.IO.MemoryMappedFiles;
using System.Numerics;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
namespace Scout.Core;
public record IndexedDocument(string Path,string Title,string Root,long Stamp,long Bytes,int Characters=0,int ContentVersion=0,int RevisionEpoch=0);
public record SemanticHit(Hit Hit,float Score)
{
    /// <summary>How far this document stands out for this query, in standard deviations over every document scored.
    /// Null when the search had too few documents to tell, or comes from another store.</summary>
    public double? Standout { get; init; }
    // It describes the search, not the hit: the same file with the same score is the same hit in a narrower search.
    public virtual bool Equals(SemanticHit? other)=>other is not null&&EqualityContract==other.EqualityContract&&Hit==other.Hit&&Score.Equals(other.Score);
    public override int GetHashCode()=>HashCode.Combine(Hit,Score);
}
/// <summary>The spread of one query's scores. A cosine alone says little: some queries sit near 0.3 and others near
/// 0.6 with everything. Distance from the average is comparable between queries.</summary>
internal struct MeaningScale
{
    const int MinimumDocuments=20;
    const double MinimumDeviation=0.02;
    int count;double sum,squares;
    public void Add(float score){if(!float.IsFinite(score))return;count++;sum+=score;squares+=(double)score*score;}
    public readonly void Apply(List<SemanticHit> hits)
    {
        if(count<MinimumDocuments)return;
        double mean=sum/count,deviation=Math.Max(Math.Sqrt(Math.Max(0,squares/count-mean*mean)),MinimumDeviation);
        for(int i=0;i<hits.Count;i++)hits[i]=hits[i] with{Standout=(hits[i].Score-mean)/deviation};
    }
}
public sealed record SemanticSearchTiming(double SnapshotMs,double ScoringMs,double SortingMs,double AccessMs,double DetailsMs,int AccessChecks,int DocumentsScored,bool SnapshotReused,bool SnapshotRefreshed=false);
public sealed record SemanticSnapshotTiming(double RevisionMs,double DocumentCountMs,double VectorCountMs,double MetadataMs,double VectorsMs);
public static class SemanticMath
{
    const int MaxChunkUtf8Bytes = 3600;

    public static IReadOnlyList<string> Chunks(string text, int size = 1600, int overlap = 256)
    {
        if (size <= overlap || overlap < 0)
        {
            throw new ArgumentException("Invalid chunk configuration");
        }
        if (text.Length == 0)
        {
            return Array.Empty<string>();
        }

        int maxUtf8Bytes = size >= 128 ? MaxChunkUtf8Bytes : int.MaxValue;
        bool trackHeadings = size >= 128;
        int headingScanPos = 0;
        bool inCodeFence = false;
        string? activeHeading = null;
        var chunks = new List<string>();
        for (int offset = 0; offset < text.Length;)
        {
            string? headingPrefix = null;
            int effectiveSize = size;
            int effectiveMaxUtf8Bytes = maxUtf8Bytes;
            if (trackHeadings && offset > 0)
            {
                AdvanceHeadingState(text, offset, ref headingScanPos, ref inCodeFence, ref activeHeading);
                if (activeHeading is not null && !StartsWithMarkdownHeading(text.AsSpan(offset)))
                {
                    string candidatePrefix = activeHeading + "\n";
                    int prefixUtf8Bytes = Encoding.UTF8.GetByteCount(candidatePrefix);
                    if (size - candidatePrefix.Length > Math.Max(overlap, 128)
                        && (maxUtf8Bytes == int.MaxValue || maxUtf8Bytes - prefixUtf8Bytes >= 256))
                    {
                        headingPrefix = candidatePrefix;
                        effectiveSize = size - candidatePrefix.Length;
                        if (maxUtf8Bytes < int.MaxValue)
                        {
                            effectiveMaxUtf8Bytes = maxUtf8Bytes - prefixUtf8Bytes;
                        }
                    }
                }
            }

            int maxEnd = offset + Math.Min(effectiveSize, text.Length - offset);
            if (effectiveMaxUtf8Bytes < int.MaxValue && Encoding.UTF8.GetByteCount(text.AsSpan(offset, maxEnd - offset)) > effectiveMaxUtf8Bytes)
            {
                int low = offset + 1;
                int high = maxEnd;
                while (low < high)
                {
                    int mid = low + ((high - low + 1) / 2);
                    if (Encoding.UTF8.GetByteCount(text.AsSpan(offset, mid - offset)) <= effectiveMaxUtf8Bytes)
                    {
                        low = mid;
                    }
                    else
                    {
                        high = mid - 1;
                    }
                }
                maxEnd = low;
            }

            int end = maxEnd < text.Length && size >= 32
                ? FindBoundaryEnd(text, offset, maxEnd)
                : maxEnd;

            if (end < text.Length && char.IsHighSurrogate(text[end - 1]) && char.IsLowSurrogate(text[end]))
            {
                end += end - offset == 1 ? 1 : -1;
            }
            string slice = text.Substring(offset, end - offset);
            chunks.Add(headingPrefix is not null ? headingPrefix + slice : slice);
            if (end == text.Length)
            {
                break;
            }

            int next = end - offset > overlap
                ? end - overlap
                : offset + Math.Max(1, (end - offset) / 2);
            if (size >= 32 && overlap > 0 && end - offset > overlap + 1)
            {
                next = FindBoundaryStart(text, offset, next, end);
            }
            if (next <= offset)
            {
                next = offset + 1;
            }
            if (next < text.Length && char.IsLowSurrogate(text[next]) && char.IsHighSurrogate(text[next - 1]))
            {
                next += next - 1 > offset ? -1 : 1;
            }
            offset = next;
        }
        return chunks;
    }

    static int FindBoundaryEnd(string text, int offset, int maxEnd)
    {
        int minEnd = offset + Math.Max(1, (maxEnd - offset) * 2 / 3);
        int lineBreak = -1;
        int sentenceBreak = -1;
        int wordBreak = -1;
        int delimiterBreak = -1;

        for (int i = maxEnd - 1; i >= minEnd; i--)
        {
            char c = text[i];
            if (c == '\n')
            {
                if ((i >= minEnd + 1 && text[i - 1] == '\n')
                    || (i >= minEnd + 2 && text[i - 1] == '\r' && text[i - 2] == '\n'))
                {
                    return i + 1;
                }
                if (lineBreak < 0)
                {
                    lineBreak = i + 1;
                }
            }
            else if (sentenceBreak < 0 && (c is '.' or '!' or '?') && i + 1 < maxEnd && char.IsWhiteSpace(text[i + 1]))
            {
                sentenceBreak = i + 1;
            }
            else if (wordBreak < 0 && char.IsWhiteSpace(c) && i > offset)
            {
                wordBreak = i;
            }
            else if (delimiterBreak < 0 && c is ',' or '}' or ']' or ';' or ')')
            {
                delimiterBreak = i + 1;
            }
        }

        if (lineBreak > offset) return lineBreak;
        if (sentenceBreak > offset) return sentenceBreak;
        if (wordBreak > offset) return wordBreak;
        if (delimiterBreak > offset) return delimiterBreak;
        return maxEnd;
    }

    static int FindBoundaryStart(string text, int offset, int rawNext, int end)
    {
        int limit = Math.Min(end - 1, rawNext + 64);
        int wordStart = -1;
        int delimiterStart = -1;
        for (int i = rawNext; i < limit; i++)
        {
            char c = text[i];
            if (c == '\n' && i + 1 < end)
            {
                return i + 1;
            }
            if (wordStart < 0 && char.IsWhiteSpace(c))
            {
                int j = i + 1;
                while (j < end && char.IsWhiteSpace(text[j]))
                {
                    j++;
                }
                if (j > offset && j < end)
                {
                    wordStart = j;
                }
            }
            else if (delimiterStart < 0 && (c is ',' or '}' or ']' or ';') && i + 1 < end)
            {
                delimiterStart = i + 1;
            }
        }
        if (wordStart > offset && wordStart < end) return wordStart;
        if (delimiterStart > offset && delimiterStart < end) return delimiterStart;
        return rawNext;
    }

    const int MaxMarkdownHeadingLength = 160;

    static void AdvanceHeadingState(string text, int limit, ref int scanPos, ref bool inCodeFence, ref string? activeHeading)
    {
        while (scanPos < limit)
        {
            int nl = text.IndexOf('\n', scanPos, limit - scanPos);
            if (nl < 0)
            {
                break;
            }
            int lineLen = nl - scanPos;
            if (lineLen > 0 && text[nl - 1] == '\r')
            {
                lineLen--;
            }
            var line = text.AsSpan(scanPos, lineLen);
            if (IsCodeFenceLine(line))
            {
                inCodeFence = !inCodeFence;
            }
            else if (!inCodeFence && TryParseMarkdownHeading(line, out string? heading))
            {
                activeHeading = heading;
            }
            scanPos = nl + 1;
        }
    }

    static bool IsCodeFenceLine(ReadOnlySpan<char> line)
    {
        int i = 0;
        while (i < line.Length && i < 3 && line[i] == ' ') i++;
        if (line.Length - i < 3) return false;
        char c = line[i];
        return (c == '`' || c == '~') && line[i + 1] == c && line[i + 2] == c;
    }

    static bool TryParseMarkdownHeading(ReadOnlySpan<char> line, out string? heading)
    {
        heading = null;
        int i = 0;
        while (i < line.Length && i < 3 && line[i] == ' ') i++;
        int hashes = 0;
        while (i + hashes < line.Length && hashes < 6 && line[i + hashes] == '#') hashes++;
        if (hashes == 0 || i + hashes >= line.Length || line[i + hashes] != ' ') return false;
        var trimmed = line.Slice(i).TrimEnd();
        if (trimmed.Length <= hashes + 1 || trimmed.Length > MaxMarkdownHeadingLength) return false;
        heading = trimmed.ToString();
        return true;
    }

    static bool StartsWithMarkdownHeading(ReadOnlySpan<char> span)
    {
        int i = 0;
        while (i < span.Length && (span[i] is ' ' or '\t' or '\r' or '\n')) i++;
        if (i >= span.Length || span[i] != '#') return false;
        int hashes = 0;
        while (i + hashes < span.Length && hashes < 6 && span[i + hashes] == '#') hashes++;
        return hashes > 0 && i + hashes < span.Length && span[i + hashes] == ' ';
    }
    public static float[] Normalize(float[] vector,int dimension)
    {
        ArgumentNullException.ThrowIfNull(vector);
        if(vector.Length!=dimension)throw new ArgumentException("Dimensión de vector inválida.");
        double squaredNorm=0;
        foreach(float value in vector)
        {
            if(!float.IsFinite(value))throw new ArgumentException("Vector no finito.");
            squaredNorm+=(double)value*value;
        }
        double norm=Math.Sqrt(squaredNorm);
        if(norm<1e-12||!double.IsFinite(norm))throw new ArgumentException("Vector nulo o inválido.");
        var result=new float[dimension];
        for(int index=0;index<dimension;index++)result[index]=(float)(vector[index]/norm);
        return result;
    }
    public static float Dot(float[] a,float[] b)=>DotSpan(a,b);
    internal static float DotSpan(ReadOnlySpan<float> a,ReadOnlySpan<float> b)
    {
        if(a.Length!=b.Length)throw new ArgumentException("Dimensiones incompatibles.");
        return DotSpanUnchecked(a,b,Vector.IsHardwareAccelerated&&a.Length>=Vector<float>.Count);
    }
    internal static float DotSpanUnchecked(ReadOnlySpan<float> a,ReadOnlySpan<float> b,bool useSimd)
    {
        if(!useSimd){double scalar=0;for(int n=0;n<a.Length;n++)scalar+=(double)a[n]*b[n];return (float)scalar;}
        // Widen before multiplication: unlike a float dot product, each product and
        // partial sum retains double precision. Reduction order can still differ.
        var lowSum=Vector<double>.Zero;var highSum=Vector<double>.Zero;int i=0;
        int vecCount=Vector<float>.Count;
        for(;i<=a.Length-vecCount;i+=vecCount)
        {
            Vector.Widen(new Vector<float>(a.Slice(i)),out Vector<double> al,out Vector<double> ah);
            Vector.Widen(new Vector<float>(b.Slice(i)),out Vector<double> bl,out Vector<double> bh);
            lowSum+=al*bl;highSum+=ah*bh;
        }
        double score=Vector.Sum(lowSum)+Vector.Sum(highSum);
        for(;i<a.Length;i++)score+=(double)a[i]*b[i];return (float)score;
    }
    public static float DotScalar(float[] a,float[] b)
    {if(a.Length!=b.Length)throw new ArgumentException("Dimensiones incompatibles.");double score=0;for(int i=0;i<a.Length;i++)score+=(double)a[i]*b[i];return (float)score;}
}
public sealed partial class SemanticStore : IDisposable
{
    readonly string database;
    readonly bool readOnly;
    readonly long searchCacheBudget;
    readonly SemaphoreSlim searchGate=new(1);
    readonly object pathSignatureGate=new();
    CachedPathSignatures? pathSignatureCache;
    CachedCurrentPaths? currentPathsCache;
    SearchSnapshot? searchSnapshot;
    SemanticQuantizedCache.Header? quantizedHeader;
    sealed record CachedPathSignatures(string Identity,long Revision,string Profile,Dictionary<string,string> Signatures);
    sealed record CachedCurrentPaths(string Identity,long Revision,string Profile,IndexedDocument[] Documents,HashSet<string> Matched);
    long snapshotBuilds,snapshotHits,quantizedBuilds,quantizedHits;
    int disposed;
    public (long SnapshotBuilds,long SnapshotBytes,long CacheHits) SearchCacheState
        // Diagnostics must not wait behind an entire vector scan. The published
        // snapshot is immutable; counters are telemetry, not a transaction fence.
        =>(Interlocked.Read(ref snapshotBuilds),Volatile.Read(ref searchSnapshot)?.Bytes??0,Interlocked.Read(ref snapshotHits));
    public (long QuantizedBuilds,long QuantizedHits,bool HasQuantizedHeader) QuantizedCacheState
        =>(Interlocked.Read(ref quantizedBuilds),Interlocked.Read(ref quantizedHits),Volatile.Read(ref quantizedHeader) is not null);
    public bool TryWarmSearchSnapshot(string profile,int dimension,CancellationToken token=default)
    {
        if(Volatile.Read(ref disposed)!=0||searchCacheBudget==0||string.IsNullOrWhiteSpace(profile)||dimension<=0)return false;
        if(!searchGate.Wait(0))return false;
        try
        {
            if(Volatile.Read(ref disposed)!=0)return false;
            using var db=Open();
            using var tx=db.BeginTransaction(deferred:true);
            return GetSearchSnapshot(db,tx,profile,dimension,token,out _) is not null;
        }
        catch(OperationCanceledException){return false;}
        catch(SqliteException){return false;}
        finally{if(Volatile.Read(ref disposed)==0)searchGate.Release();}
    }
    public void ClearSearchCache()
    {
        if(Volatile.Read(ref disposed)!=0)return;
        lock(pathSignatureGate){pathSignatureCache=null;currentPathsCache=null;}
        searchGate.Wait();
        try{searchSnapshot=null;quantizedHeader=null;nameVectors=null;}
        finally{searchGate.Release();}
    }
    public void Dispose()
    {
        if(Interlocked.Exchange(ref disposed,1)!=0)return;
        lock(pathSignatureGate){pathSignatureCache=null;currentPathsCache=null;}
        searchGate.Wait();
        try{searchSnapshot=null;quantizedHeader=null;nameVectors=null;}
        finally{searchGate.Release();}
        searchGate.Dispose();
    }
    public void ClearConnectionPool(){using var db=new SqliteConnection(ConnectionString());SqliteConnection.ClearPool(db);}
    public SemanticSearchTiming? LastSearchTiming {get;private set;}
    public SemanticSnapshotTiming? LastSnapshotTiming {get;private set;}
    public SemanticStore(string path,long searchCacheBytes=256L*1024*1024):this(path,searchCacheBytes,false){}
    public SemanticStore(string path,bool readOnly):this(path,256L*1024*1024,readOnly){}
    public SemanticStore(string path,long searchCacheBytes,bool readOnly):this(path,searchCacheBytes,readOnly,null){}
    public CoordinatorHealthSupervisor Health {get;}
    public SemanticStore(string path,long searchCacheBytes,bool readOnly,CoordinatorHealthSupervisor? health)
    {
        if(searchCacheBytes<0)throw new ArgumentOutOfRangeException(nameof(searchCacheBytes));
        Health=health??new();
        this.readOnly=readOnly;searchCacheBudget=searchCacheBytes;database=path;
        if(readOnly)return;
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!);
        using var db=Open();DerivedRetention.EnableIncrementalAutoVacuumOnFreshDatabase(db);using var c=db.CreateCommand();
        c.CommandText="""
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS semantic_pending(path TEXT COLLATE NOCASE,signature TEXT,profile TEXT,ordinal INTEGER,vector BLOB,PRIMARY KEY(path,signature,profile,ordinal));
            CREATE TABLE IF NOT EXISTS semantic_pending_input(path TEXT COLLATE NOCASE,signature TEXT,profile TEXT,ordinal INTEGER,input_title TEXT NOT NULL,text TEXT NOT NULL,
              PRIMARY KEY(path,signature,profile,ordinal),FOREIGN KEY(path,signature,profile,ordinal) REFERENCES semantic_pending(path,signature,profile,ordinal) ON DELETE CASCADE);
            CREATE TABLE IF NOT EXISTS semantic_pending_revision(singleton INTEGER PRIMARY KEY CHECK(singleton=1),identity TEXT NOT NULL,revision INTEGER NOT NULL);
            INSERT OR IGNORE INTO semantic_pending_revision VALUES(1,hex(randomblob(16)),0);
            CREATE TABLE IF NOT EXISTS semantic_documents(path TEXT PRIMARY KEY COLLATE NOCASE,title TEXT,root TEXT,signature TEXT,profile TEXT);
            CREATE INDEX IF NOT EXISTS semantic_documents_profile ON semantic_documents(profile,path COLLATE NOCASE);
            CREATE TABLE IF NOT EXISTS semantic_chunks(path TEXT,ordinal INTEGER,text TEXT,vector BLOB,PRIMARY KEY(path,ordinal),FOREIGN KEY(path) REFERENCES semantic_documents(path) ON DELETE CASCADE);
            CREATE INDEX IF NOT EXISTS semantic_chunks_path_nocase_ordinal ON semantic_chunks(path COLLATE NOCASE,ordinal);
            CREATE TABLE IF NOT EXISTS semantic_document_input(path TEXT PRIMARY KEY COLLATE NOCASE,input_title TEXT NOT NULL,FOREIGN KEY(path) REFERENCES semantic_documents(path) ON DELETE CASCADE);
            CREATE TABLE IF NOT EXISTS semantic_search_revision(singleton INTEGER PRIMARY KEY CHECK(singleton=1),identity TEXT NOT NULL,revision INTEGER NOT NULL);
            INSERT OR IGNORE INTO semantic_search_revision VALUES(1,hex(randomblob(16)),0);
            """;c.ExecuteNonQuery();
        // Only committed searchable rows invalidate the snapshot. Checkpoints and
        // embedding-cache/LRU traffic deliberately do not cause full reloads.
        foreach(var table in new[]{"semantic_documents","semantic_chunks"})foreach(var operation in new[]{"INSERT","UPDATE","DELETE"})
        {
            c.CommandText=$"CREATE TRIGGER IF NOT EXISTS scout_search_{table}_{operation} AFTER {operation} ON {table} BEGIN UPDATE semantic_search_revision SET revision=revision+1 WHERE singleton=1; END";
            c.ExecuteNonQuery();
        }
        foreach(var table in new[]{"semantic_pending","semantic_pending_input"})foreach(var operation in new[]{"INSERT","UPDATE","DELETE"})
        {
            c.CommandText=$"CREATE TRIGGER IF NOT EXISTS scout_pending_{table}_{operation} AFTER {operation} ON {table} BEGIN UPDATE semantic_pending_revision SET revision=revision+1 WHERE singleton=1; END";
            c.ExecuteNonQuery();
        }
        InitializeNames(c);
        EnsureSearchChangeLog(db);MetadataChangeLog.Initialize(db,false);
    }
    string ConnectionString()=>new SqliteConnectionStringBuilder{DataSource=database,ForeignKeys=true,DefaultTimeout=10,Mode=readOnly?SqliteOpenMode.ReadOnly:SqliteOpenMode.ReadWriteCreate}.ToString();
    SqliteConnection Open()
    {
        var db=new SqliteConnection(ConnectionString());
        try
        {
            db.Open();
            using(var pragma=db.CreateCommand()){pragma.CommandText=readOnly?"PRAGMA mmap_size=67108864; PRAGMA temp_store=MEMORY;":"PRAGMA synchronous=NORMAL; PRAGMA mmap_size=67108864; PRAGMA temp_store=MEMORY;";pragma.ExecuteNonQuery();}
            SqlitePlannerStatistics.RefreshDue(db);
            return db;
        }
        catch{db.Dispose();throw;}
    }
    public bool Current(IndexedDocument doc,string profile)
    {using var db=Open();using var c=db.CreateCommand();c.CommandText="SELECT signature FROM semantic_documents WHERE path=$p AND profile=$profile";c.Parameters.AddWithValue("$p",doc.Path);c.Parameters.AddWithValue("$profile",profile);return c.ExecuteScalar() as string==Signature(doc);}
    public static HashSet<string> FilterCurrentBatch(IndexStore index,IReadOnlyList<IndexedDocument> documents,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(documents);
        return index.FilterCurrentBatch(documents,token);
    }
    Dictionary<string,string>? TryGetCachedProfileSignatures(SqliteConnection db,SqliteCommand c,string profile)
    {
        if(readOnly&&!HasSearchRevision(c))return null;
        c.CommandText="SELECT identity,revision FROM semantic_search_revision WHERE singleton=1";
        string identity="";long revision=-1;
        using(var rev=c.ExecuteReader()){if(rev.Read()){identity=rev.GetString(0);revision=rev.GetInt64(1);}}
        if(revision<0)return null;
        CachedPathSignatures? cached;
        lock(pathSignatureGate)cached=pathSignatureCache;
        if(cached is null||cached.Identity!=identity||cached.Revision!=revision||!string.Equals(cached.Profile,profile,StringComparison.Ordinal))
        {
            var map=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            c.CommandText="SELECT path,signature FROM semantic_documents WHERE profile=$profile";
            c.Parameters.Clear();
            c.Parameters.AddWithValue("$profile",profile);
            using var rows=c.ExecuteReader();
            while(rows.Read())map[rows.GetString(0)]=rows.GetString(1);
            cached=new(identity,revision,profile,map);
            lock(pathSignatureGate){pathSignatureCache=cached;currentPathsCache=null;}
        }
        return cached.Signatures;
    }
    public HashSet<string> CurrentPaths(IEnumerable<IndexedDocument> documents,string profile)
    {
        using var db=Open();
        using var c=db.CreateCommand();
        if(TryGetCachedProfileSignatures(db,c,profile) is {} cachedSignatures)
        {
            var docArray=documents as IndexedDocument[];
            if(docArray is not null)
            {
                lock(pathSignatureGate)
                {
                    if(pathSignatureCache is { } sigCache
                        && currentPathsCache is { } matchedCache
                        && matchedCache.Identity==sigCache.Identity
                        && matchedCache.Revision==sigCache.Revision
                        && string.Equals(matchedCache.Profile,profile,StringComparison.Ordinal)
                        && ReferenceEquals(matchedCache.Documents,docArray))
                        return new HashSet<string>(matchedCache.Matched,StringComparer.OrdinalIgnoreCase);
                }
            }
            var fastResult=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var doc in documents)
            {
                if(cachedSignatures.TryGetValue(doc.Path,out var stored)&&stored==Signature(doc))
                    fastResult.Add(doc.Path);
            }
            if(docArray is not null)
            {
                lock(pathSignatureGate)
                {
                    if(pathSignatureCache is { } sigCache&&string.Equals(sigCache.Profile,profile,StringComparison.Ordinal))
                        currentPathsCache=new(sigCache.Identity,sigCache.Revision,profile,docArray,fastResult);
                }
            }
            return fastResult;
        }

        var live=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(var d in documents)live[d.Path]=Signature(d);
        var result=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if(live.Count==0)return result;
        c.CommandText="SELECT path,signature FROM semantic_documents WHERE profile=$profile AND path COLLATE NOCASE IN (SELECT value FROM json_each($paths))";c.Parameters.AddWithValue("$paths",JsonSerializer.Serialize(live.Keys));c.Parameters.AddWithValue("$profile",profile);using var legacyRows=c.ExecuteReader();
        while(legacyRows.Read())if(live.TryGetValue(legacyRows.GetString(0),out var signature)&&signature==legacyRows.GetString(1))result.Add(legacyRows.GetString(0));return result;
    }
    public int PendingCount(IEnumerable<IndexedDocument> documents,string profile,int dimension)
    {
        var signatures=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(var d in documents)signatures[d.Path]=Signature(d);
        if(signatures.Count==0)return 0;
        int total=0;
        using var db=Open();using var c=db.CreateCommand();c.CommandText="SELECT path,signature,count(*) FROM semantic_pending WHERE profile=$profile AND length(vector)=$bytes AND path COLLATE NOCASE IN (SELECT value FROM json_each($paths)) GROUP BY path,signature";
        c.Parameters.AddWithValue("$profile",profile);c.Parameters.AddWithValue("$bytes",dimension*4);c.Parameters.AddWithValue("$paths",JsonSerializer.Serialize(signatures.Keys));using var r=c.ExecuteReader();
        while(r.Read())if(signatures.TryGetValue(r.GetString(0),out var signature)&&signature==r.GetString(1))total+=r.GetInt32(2);return total;
    }
    public (int Documents,long Chunks,long Pending) State()
    {
        using var db=Open();using var c=db.CreateCommand();c.CommandText="SELECT (SELECT count(*) FROM semantic_documents),(SELECT count(*) FROM semantic_chunks),(SELECT count(*) FROM semantic_pending)";using var r=c.ExecuteReader();r.Read();return(r.GetInt32(0),r.GetInt64(1),r.GetInt64(2));
    }
    static string Signature(IndexedDocument doc)=>$"{doc.Stamp}:{doc.Bytes}:{doc.Title}:{doc.Root}"+(doc.ContentVersion==0?"":$":extract:{doc.ContentVersion}")+(doc.RevisionEpoch==0?"":$":epoch:{doc.RevisionEpoch}");
    static string BaseSignature(IndexedDocument doc)=>$"{doc.Stamp}:{doc.Bytes}:{doc.Title}:{doc.Root}"+(doc.ContentVersion==0?"":$":extract:{doc.ContentVersion}");
    static string StripEpoch(string signature)
    {
        int marker=signature.LastIndexOf(":epoch:",StringComparison.Ordinal);
        if(marker<0)return signature;
        var suffix=signature.AsSpan(marker+7);
        if(suffix.Length==0)return signature;
        foreach(char ch in suffix)if(ch is <'0' or >'9')return signature;
        return signature[..marker];
    }

    /// <summary>Promotes existing semantic publications whose metadata and exact chunked text
    /// match <paramref name="candidates"/> except for an incremented <c>content_epoch</c>,
    /// avoiding redundant GPU re-embedding after integrity recovery or identity re-observation.</summary>
    internal HashSet<string> TryPromoteMatchingEpochBatch(
        IndexStore index,
        IReadOnlyList<IndexedDocument> candidates,
        string profile,
        int dimension,
        CancellationToken token=default,
        IReadOnlyDictionary<string,string>? knownBodies=null)
    {
        var promoted=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if(readOnly||candidates.Count==0)return promoted;
        token.ThrowIfCancellationRequested();

        List<(IndexedDocument Doc,string OldSignature)>? epochMatches=null;
        using(var db=Open())
        using(var c=db.CreateCommand())
        {
            if(TryGetCachedProfileSignatures(db,c,profile) is {} cached)
            {
                foreach(var doc in candidates)
                {
                    if(cached.TryGetValue(doc.Path,out var stored)&&stored!=Signature(doc)&&StripEpoch(stored)==BaseSignature(doc))
                        (epochMatches??=new()).Add((doc,stored));
                }
            }
            else
            {
                var byPath=new Dictionary<string,IndexedDocument>(StringComparer.OrdinalIgnoreCase);
                foreach(var doc in candidates)byPath[doc.Path]=doc;
                c.CommandText="SELECT path,signature FROM semantic_documents WHERE profile=$profile AND path COLLATE NOCASE IN (SELECT value FROM json_each($paths))";
                c.Parameters.AddWithValue("$profile",profile);
                c.Parameters.AddWithValue("$paths",JsonSerializer.Serialize(byPath.Keys));
                using var rows=c.ExecuteReader();
                while(rows.Read())
                {
                    string path=rows.GetString(0),stored=rows.GetString(1);
                    if(byPath.TryGetValue(path,out var doc)&&stored!=Signature(doc)&&StripEpoch(stored)==BaseSignature(doc))
                        (epochMatches??=new()).Add((doc,stored));
                }
            }
        }
        if(epochMatches is null||epochMatches.Count==0)return promoted;

        var verified=new List<(IndexedDocument Doc,string OldSignature,string NewSignature)>();
        bool ipcTitle=profile.Contains("|ipc-b11671-v1",StringComparison.Ordinal);
        var currentBodies = index.LoadCurrentBodiesBatch(epochMatches.Select(m => m.Doc).ToArray(), knownBodies, token);
        int expectedVectorBytes = checked(dimension * sizeof(float));
        byte[]? rentedVec = expectedVectorBytes > 0 ? ArrayPool<byte>.Shared.Rent(expectedVectorBytes) : null;
        try
        {
            using(var db=Open())
            {
                using var inputCmd=db.CreateCommand();
                inputCmd.CommandText="SELECT coalesce(i.input_title,d.title) FROM semantic_documents d LEFT JOIN semantic_document_input i ON i.path=d.path WHERE d.path=$p AND d.profile=$profile";
                var inPath=inputCmd.Parameters.Add("$p",SqliteType.Text);
                inputCmd.Parameters.AddWithValue("$profile",profile);

                using var chunkCmd=db.CreateCommand();
                chunkCmd.CommandText="SELECT ordinal,text,vector,length(vector) FROM semantic_chunks WHERE path=$p ORDER BY ordinal";
                var chPath=chunkCmd.Parameters.Add("$p",SqliteType.Text);

                foreach(var (doc,oldSignature) in epochMatches)
                {
                    token.ThrowIfCancellationRequested();
                    if(doc.Characters>ContentReader.MaxTextChars||!currentBodies.TryGetValue(doc.Path,out var body)||string.IsNullOrWhiteSpace(body)||body.Length>ContentReader.MaxTextChars)continue;

                    inPath.Value=doc.Path;
                    if(inputCmd.ExecuteScalar() is not string storedInputTitle)continue;
                    string expectedInputTitle=ipcTitle?"document":doc.Title;
                    if(!string.Equals(storedInputTitle,expectedInputTitle,StringComparison.Ordinal))continue;

                    var expectedChunks=SemanticDocumentProcessor.SelectChunks(doc.Path,profile,body);
                    if(expectedChunks.Count==0)continue;

                    chPath.Value=doc.Path;
                    int ordinal=0;
                    bool chunksMatch=true;
                    using(var r=chunkCmd.ExecuteReader())
                    {
                        while(r.Read())
                        {
                            token.ThrowIfCancellationRequested();
                            if(ordinal>=expectedChunks.Count||r.GetInt32(0)!=ordinal||!string.Equals(r.GetString(1),expectedChunks[ordinal],StringComparison.Ordinal))
                            {chunksMatch=false;break;}
                            if(r.IsDBNull(2)||r.GetInt64(3)!=expectedVectorBytes)
                            {chunksMatch=false;break;}
                            long copied = r.GetBytes(2, 0, rentedVec!, 0, expectedVectorBytes);
                            if(copied!=expectedVectorBytes||!HasFiniteNonZeroNorm(MemoryMarshal.Cast<byte, float>(rentedVec.AsSpan(0, expectedVectorBytes))))
                            {chunksMatch=false;break;}
                            ordinal++;
                        }
                    }
                    if(!chunksMatch||ordinal!=expectedChunks.Count)continue;
                    verified.Add((doc,oldSignature,Signature(doc)));
                }
            }
        }
        finally
        {
            if (rentedVec is not null) ArrayPool<byte>.Shared.Return(rentedVec);
        }
        if(verified.Count==0)return promoted;
        var stillCurrent = index.FilterCurrentBatch(verified.Select(v => v.Doc).ToArray(), token);
        verified.RemoveAll(v => !stillCurrent.Contains(v.Doc.Path));
        if(verified.Count==0)return promoted;

        DerivedPersistenceHealth.Run(Health,ScoutComponent.PersistenceVectorPublication,()=>
        {
            using var db=Open();
            using var tx=db.BeginTransaction(deferred:false);
            using var update=db.CreateCommand();
            update.Transaction=tx;
            update.CommandText="UPDATE semantic_documents SET title=$t,root=$r,signature=$s WHERE path=$p AND profile=$profile AND signature=$old AND (title IS NOT $t OR root IS NOT $r OR signature IS NOT $s)";
            var upTitle=update.Parameters.Add("$t",SqliteType.Text);
            var upRoot=update.Parameters.Add("$r",SqliteType.Text);
            var upSig=update.Parameters.Add("$s",SqliteType.Text);
            var upPath=update.Parameters.Add("$p",SqliteType.Text);
            update.Parameters.AddWithValue("$profile",profile);
            var upOld=update.Parameters.Add("$old",SqliteType.Text);
            update.Prepare();

            using var clearPending=db.CreateCommand();
            clearPending.Transaction=tx;
            clearPending.CommandText="DELETE FROM semantic_pending WHERE path=$p";
            var cpPath=clearPending.Parameters.Add("$p",SqliteType.Text);
            clearPending.Prepare();

            foreach(var (doc,oldSignature,newSignature) in verified)
            {
                token.ThrowIfCancellationRequested();
                upTitle.Value=doc.Title;
                upRoot.Value=doc.Root;
                upSig.Value=newSignature;
                upPath.Value=doc.Path;
                upOld.Value=oldSignature;
                if(update.ExecuteNonQuery()>0)
                {
                    cpPath.Value=doc.Path;
                    clearPending.ExecuteNonQuery();
                    promoted.Add(doc.Path);
                }
            }
            tx.Commit();
        });
        return promoted;
    }

    static bool HasFiniteNonZeroNorm(ReadOnlySpan<float> vector)
    {
        double sumSq = 0;
        for (int i = 0; i < vector.Length; i++)
        {
            float v = vector[i];
            if (!float.IsFinite(v)) return false;
            sumSq += (double)v * v;
        }
        return sumSq > 1e-12;
    }
    public sealed record SemanticBatchPublishItem(IndexedDocument Doc, string Profile, IReadOnlyList<string> Chunks, IReadOnlyList<float[]> Vectors, int Dimension, string? InputTitle = null);

    public void Put(IndexedDocument doc,string profile,IReadOnlyList<string> chunks,IReadOnlyList<float[]> vectors,int dimension,string? inputTitle=null)
        =>DerivedPersistenceHealth.Run(Health,ScoutComponent.PersistenceVectorPublication,()=>PutCore(doc,profile,chunks,vectors,dimension,inputTitle));

    /// <summary>Publishes a batch of documents and their chunks inside a single SQLite write
    /// transaction so bulk indexing pays one WAL commit per epoch instead of one per document.</summary>
    public void PutBatch(IReadOnlyList<SemanticBatchPublishItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0) return;
        DerivedPersistenceHealth.Run(Health, ScoutComponent.PersistenceVectorPublication, () => PutBatchCore(items));
    }

    void PutBatchCore(IReadOnlyList<SemanticBatchPublishItem> items)
    {
        var prepared = new List<(IndexedDocument Doc, string Profile, string InputTitle, string Signature, IReadOnlyList<string> Chunks, byte[][] Vectors)>(items.Count);
        foreach (var item in items)
        {
            if (item.Chunks.Count != item.Vectors.Count) throw new ArgumentException("Cantidad de vectores incorrecta.");
            var encodedVectors = new byte[item.Chunks.Count][];
            for (int i = 0; i < item.Chunks.Count; i++)
            {
                var normalized = SemanticMath.Normalize(item.Vectors[i], item.Dimension);
                var bytes = new byte[item.Dimension * sizeof(float)];
                Buffer.BlockCopy(normalized, 0, bytes, 0, bytes.Length);
                encodedVectors[i] = bytes;
            }
            prepared.Add((item.Doc, item.Profile, item.InputTitle ?? item.Doc.Title, Signature(item.Doc), item.Chunks, encodedVectors));
        }

        using var db = Open();
        using var tx = db.BeginTransaction(deferred: false);
        using var deleteDoc = db.CreateCommand();
        deleteDoc.Transaction = tx;
        deleteDoc.CommandText = "DELETE FROM semantic_documents WHERE path=$p";
        deleteDoc.Parameters.Add("$p", SqliteType.Text);
        deleteDoc.Prepare();

        using var insertDoc = db.CreateCommand();
        insertDoc.Transaction = tx;
        insertDoc.CommandText = "INSERT INTO semantic_documents VALUES($p,$t,$r,$s,$profile)";
        insertDoc.Parameters.Add("$p", SqliteType.Text);
        insertDoc.Parameters.Add("$t", SqliteType.Text);
        insertDoc.Parameters.Add("$r", SqliteType.Text);
        insertDoc.Parameters.Add("$s", SqliteType.Text);
        insertDoc.Parameters.Add("$profile", SqliteType.Text);
        insertDoc.Prepare();

        using var insertInput = db.CreateCommand();
        insertInput.Transaction = tx;
        insertInput.CommandText = "INSERT INTO semantic_document_input VALUES($p,$title)";
        insertInput.Parameters.Add("$p", SqliteType.Text);
        insertInput.Parameters.Add("$title", SqliteType.Text);
        insertInput.Prepare();

        using var insertChunk = db.CreateCommand();
        insertChunk.Transaction = tx;
        insertChunk.CommandText = "INSERT INTO semantic_chunks VALUES($p,$i,$text,$v)";
        insertChunk.Parameters.Add("$p", SqliteType.Text);
        insertChunk.Parameters.Add("$i", SqliteType.Integer);
        insertChunk.Parameters.Add("$text", SqliteType.Text);
        insertChunk.Parameters.Add("$v", SqliteType.Blob);
        insertChunk.Prepare();

        using var deletePending = db.CreateCommand();
        deletePending.Transaction = tx;
        deletePending.CommandText = "DELETE FROM semantic_pending WHERE path=$p";
        deletePending.Parameters.Add("$p", SqliteType.Text);
        deletePending.Prepare();

        foreach (var item in prepared)
        {
            deleteDoc.Parameters["$p"].Value = item.Doc.Path;
            deleteDoc.ExecuteNonQuery();

            insertDoc.Parameters["$p"].Value = item.Doc.Path;
            insertDoc.Parameters["$t"].Value = item.Doc.Title;
            insertDoc.Parameters["$r"].Value = item.Doc.Root;
            insertDoc.Parameters["$s"].Value = item.Signature;
            insertDoc.Parameters["$profile"].Value = item.Profile;
            insertDoc.ExecuteNonQuery();

            insertInput.Parameters["$p"].Value = item.Doc.Path;
            insertInput.Parameters["$title"].Value = item.InputTitle;
            insertInput.ExecuteNonQuery();

            insertChunk.Parameters["$p"].Value = item.Doc.Path;
            for (int i = 0; i < item.Chunks.Count; i++)
            {
                insertChunk.Parameters["$i"].Value = i;
                insertChunk.Parameters["$text"].Value = item.Chunks[i];
                insertChunk.Parameters["$v"].Value = item.Vectors[i];
                insertChunk.ExecuteNonQuery();
            }

            deletePending.Parameters["$p"].Value = item.Doc.Path;
            deletePending.ExecuteNonQuery();
        }
        tx.Commit();
    }
    void PutCore(IndexedDocument doc,string profile,IReadOnlyList<string> chunks,IReadOnlyList<float[]> vectors,int dimension,string? inputTitle)
    {
        inputTitle??=doc.Title;
        if(chunks.Count!=vectors.Count)throw new ArgumentException("Cantidad de vectores incorrecta.");
        var normalized=vectors.Select(v=>SemanticMath.Normalize(v,dimension)).ToArray();
        using var db=Open();using var tx=db.BeginTransaction();
        using(var c=db.CreateCommand()){c.Transaction=tx;c.CommandText="DELETE FROM semantic_documents WHERE path=$p";c.Parameters.AddWithValue("$p",doc.Path);c.ExecuteNonQuery();}
        using(var c=db.CreateCommand())
        {c.Transaction=tx;c.CommandText="INSERT INTO semantic_documents VALUES($p,$t,$r,$s,$profile)";c.Parameters.AddWithValue("$p",doc.Path);c.Parameters.AddWithValue("$t",doc.Title);c.Parameters.AddWithValue("$r",doc.Root);c.Parameters.AddWithValue("$s",Signature(doc));c.Parameters.AddWithValue("$profile",profile);c.ExecuteNonQuery();}
        using(var c=db.CreateCommand())
        {c.Transaction=tx;c.CommandText="INSERT INTO semantic_document_input VALUES($p,$title)";c.Parameters.AddWithValue("$p",doc.Path);c.Parameters.AddWithValue("$title",inputTitle);c.ExecuteNonQuery();}
        using(var c=db.CreateCommand())
        {
            c.Transaction=tx;c.CommandText="INSERT INTO semantic_chunks VALUES($p,$i,$text,$v)";
            c.Parameters.AddWithValue("$p",doc.Path);c.Parameters.Add("$i",SqliteType.Integer);c.Parameters.Add("$text",SqliteType.Text);c.Parameters.Add("$v",SqliteType.Blob);c.Prepare();
            for(int i=0;i<chunks.Count;i++)
            {
                var bytes=new byte[dimension*sizeof(float)];Buffer.BlockCopy(normalized[i],0,bytes,0,bytes.Length);
                c.Parameters["$i"].Value=i;c.Parameters["$text"].Value=chunks[i];c.Parameters["$v"].Value=bytes;c.ExecuteNonQuery();
            }
        }
        using(var c=db.CreateCommand()){c.Transaction=tx;c.CommandText="DELETE FROM semantic_pending WHERE path=$p";c.Parameters.AddWithValue("$p",doc.Path);c.ExecuteNonQuery();}
        tx.Commit();
    }
    // Production resumption requires exact prepared input, not just an ordinal
    // under the same metadata revision. Older proofless checkpoints stay on disk
    // but must be regenerated before they can be published.
    public Dictionary<int,float[]> PendingVerified(IndexedDocument doc,string profile,int dimension,IReadOnlyList<string> chunks,string inputTitle)
    {
        using var db=Open();using var c=db.CreateCommand();
        c.CommandText="""
            SELECT p.ordinal,p.vector,i.text FROM semantic_pending p JOIN semantic_pending_input i
              ON i.path=p.path AND i.signature=p.signature AND i.profile=p.profile AND i.ordinal=p.ordinal
            WHERE p.path=$p AND p.signature=$s AND p.profile=$profile AND i.input_title=$title
            """;
        c.Parameters.AddWithValue("$p",doc.Path);c.Parameters.AddWithValue("$s",Signature(doc));c.Parameters.AddWithValue("$profile",profile);c.Parameters.AddWithValue("$title",inputTitle);
        using var rows=c.ExecuteReader();var result=new Dictionary<int,float[]>();
        while(rows.Read())
        {
            int ordinal=rows.GetInt32(0);if(ordinal<0||ordinal>=chunks.Count||rows.GetString(2)!=chunks[ordinal])continue;
            var bytes=(byte[])rows.GetValue(1);if(bytes.Length!=dimension*sizeof(float))continue;
            var vector=new float[dimension];Buffer.BlockCopy(bytes,0,vector,0,bytes.Length);
            try{result[ordinal]=SemanticMath.Normalize(vector,dimension);}catch(ArgumentException){/* Recompute corrupt historical entries. */}
        }
        return result;
    }
    // Reuse only exact model input: title and chunk text must both match. A changed
    // file signature alone does not invalidate the embeddings of unchanged chunks.
    public string InputTitle(IndexedDocument doc,string profile)
    {
        if(profile.Contains("|ipc-b11671-v1",StringComparison.Ordinal))return "document";
        using var db=Open();using var c=db.CreateCommand();
        c.CommandText="SELECT i.input_title FROM semantic_document_input i JOIN semantic_documents d ON d.path=i.path WHERE d.path=$p AND d.profile=$profile";
        c.Parameters.AddWithValue("$p",doc.Path);c.Parameters.AddWithValue("$profile",profile);
        if(c.ExecuteScalar() is string title)return title;
        c.CommandText="SELECT input_title FROM semantic_pending_input WHERE path=$p AND signature=$s AND profile=$profile GROUP BY input_title HAVING (SELECT count(DISTINCT input_title) FROM semantic_pending_input WHERE path=$p AND signature=$s AND profile=$profile)=1";
        c.Parameters.AddWithValue("$s",Signature(doc));
        return c.ExecuteScalar() as string??doc.Title;
    }
    public Dictionary<string,float[]> Reusable(IndexedDocument doc,string profile,int dimension)
        =>Reusable(doc,profile,dimension,InputTitle(doc,profile));
    internal Dictionary<string,float[]> Reusable(IndexedDocument doc,string profile,int dimension,string inputTitle)
    {
        var result=new Dictionary<string,float[]>(StringComparer.Ordinal);
        using var db=Open();using var c=db.CreateCommand();
        c.CommandText="SELECT c.text,c.vector FROM semantic_chunks c JOIN semantic_documents d ON c.path=d.path LEFT JOIN semantic_document_input i ON i.path=d.path WHERE d.path=$p AND coalesce(i.input_title,d.title)=$title AND d.profile=$profile AND length(c.vector)=$bytes";
        c.Parameters.AddWithValue("$p",doc.Path);c.Parameters.AddWithValue("$title",inputTitle);c.Parameters.AddWithValue("$profile",profile);c.Parameters.AddWithValue("$bytes",dimension*4);
        using var r=c.ExecuteReader();while(r.Read())
        {var bytes=(byte[])r.GetValue(1);var vector=new float[dimension];Buffer.BlockCopy(bytes,0,vector,0,bytes.Length);try{result.TryAdd(r.GetString(0),SemanticMath.Normalize(vector,dimension));}catch(ArgumentException){/* Ignore invalid historical data; regenerate it. */}}
        return result;
    }
    public void SavePending(IndexedDocument doc,string profile,int start,IReadOnlyList<float[]> vectors,int dimension,IReadOnlyList<string>? texts=null,string? inputTitle=null)
        =>DerivedPersistenceHealth.Run(Health,ScoutComponent.PersistenceVectorCheckpoint,()=>SavePendingCore(doc,profile,start,vectors,dimension,texts,inputTitle));
    void SavePendingCore(IndexedDocument doc,string profile,int start,IReadOnlyList<float[]> vectors,int dimension,IReadOnlyList<string>? texts,string? inputTitle)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        if(texts is not null&&texts.Count!=vectors.Count)throw new ArgumentException("Checkpoint text/vector count differs.");
        inputTitle??=doc.Title;
        var normalized=vectors.Select(v=>SemanticMath.Normalize(v,dimension)).ToArray();using var db=Open();using var tx=db.BeginTransaction();
        using var c=db.CreateCommand();c.Transaction=tx;c.CommandText="INSERT OR REPLACE INTO semantic_pending VALUES($p,$s,$profile,$i,$v)";
        c.Parameters.AddWithValue("$p",doc.Path);c.Parameters.AddWithValue("$s",Signature(doc));c.Parameters.AddWithValue("$profile",profile);c.Parameters.Add("$i",SqliteType.Integer);c.Parameters.Add("$v",SqliteType.Blob);c.Prepare();
        using var proof=db.CreateCommand();proof.Transaction=tx;
        proof.CommandText="INSERT INTO semantic_pending_input VALUES($p,$s,$profile,$i,$title,$text)";
        proof.Parameters.AddWithValue("$p",doc.Path);proof.Parameters.AddWithValue("$s",Signature(doc));proof.Parameters.AddWithValue("$profile",profile);proof.Parameters.Add("$i",SqliteType.Integer);proof.Parameters.AddWithValue("$title",inputTitle);proof.Parameters.Add("$text",SqliteType.Text);
        if(texts is not null)proof.Prepare();
        for(int i=0;i<normalized.Length;i++)
        {
            var bytes=new byte[dimension*4];Buffer.BlockCopy(normalized[i],0,bytes,0,bytes.Length);c.Parameters["$i"].Value=checked(start+i);c.Parameters["$v"].Value=bytes;c.ExecuteNonQuery();
            if(texts is not null){proof.Parameters["$i"].Value=start+i;proof.Parameters["$text"].Value=texts[i];proof.ExecuteNonQuery();}
        }
        tx.Commit();
    }
    public void ClearPending(string path){using var db=Open();using var c=db.CreateCommand();c.CommandText="DELETE FROM semantic_pending WHERE path=$p";c.Parameters.AddWithValue("$p",path);c.ExecuteNonQuery();}
    public int Count(){using var db=Open();using var c=db.CreateCommand();c.CommandText="SELECT count(*) FROM semantic_documents";return Convert.ToInt32(c.ExecuteScalar());}
    sealed record SnapshotDocument(string Path,string Root);
    // Match SQLite NOCASE for the document/chunk join: ASCII folding only.
    // OrdinalIgnoreCase would merge non-ASCII case variants across profiles.
    sealed class SnapshotPathComparer : IEqualityComparer<string>
    {
        public static readonly SnapshotPathComparer Instance=new();
        static char Fold(char c)=>c is >= 'A' and <= 'Z'?(char)(c+32):c;
        public bool Equals(string? a,string? b)
        {
            if(ReferenceEquals(a,b))return true;if(a is null||b is null||a.Length!=b.Length)return false;
            for(int i=0;i<a.Length;i++)if(Fold(a[i])!=Fold(b[i]))return false;return true;
        }
        public int GetHashCode(string value){var hash=new HashCode();foreach(char c in value)hash.Add(Fold(c));return hash.ToHashCode();}
    }
    sealed record VectorBlock(float[] Vectors,int[] Documents,int[] Ordinals,int Count);
    sealed record SearchSnapshot(string Identity,long Revision,string Profile,int Dimension,SnapshotDocument[] Documents,VectorBlock[] Blocks,long Bytes,long MetadataBytes);
    sealed class BlockScanAccumulator(byte[] hasScore,float[] bestScore,int[] bestOrdinal)
    {
        public readonly byte[] HasScore=hasScore;
        public readonly float[] BestScore=bestScore;
        public readonly int[] BestOrdinal=bestOrdinal;
        public int MinDoc=int.MaxValue;
        public int MaxDoc=-1;
    }
    const int BlockRows=4096,DetailsBatchSize=250,ScanCancellationCheckMask=63,ParallelScoringVectorThreshold=BlockRows*2;
    static bool HasSearchRevision(SqliteCommand command)
    {
        command.CommandText="SELECT EXISTS(SELECT 1 FROM sqlite_master WHERE type='table' AND name='semantic_search_revision')";
        return Convert.ToInt64(command.ExecuteScalar())!=0;
    }
    static string FileStamp(string path)
    {
        var file=new FileInfo(path);
        return file.Exists?file.Length+"-"+file.LastWriteTimeUtc.Ticks:"none";
    }
    readonly record struct SnapshotProbe(string Identity,long Revision,bool IsPreRevision,long DocumentCount,long VectorCount);
    SearchSnapshot? GetSearchSnapshot(SqliteConnection db,SqliteTransaction transaction,string profile,int dimension,CancellationToken token,out SnapshotProbe probe)
    {
        probe=default;
        var timing=Stopwatch.StartNew();LastSnapshotTiming=null;
        if(searchCacheBudget==0){searchSnapshot=null;return null;}
        using var command=db.CreateCommand();command.Transaction=transaction;using var cancel=token.Register(command.Cancel);
        string identity;long revision;bool isPreRevision=false;
        if(readOnly&&!HasSearchRevision(command))
        {
            // A previous-runtime index from before the revision table: nothing maintains a
            // revision, so the files themselves identify the snapshot and any change to
            // them forces a full rebuild (never a delta against a missing change log).
            identity="pre-revision:"+FileStamp(database)+":"+FileStamp(database+"-wal");revision=0;isPreRevision=true;
        }
        else
        {
            command.CommandText="SELECT identity,revision FROM semantic_search_revision WHERE singleton=1";
            using var row=command.ExecuteReader();row.Read();identity=row.GetString(0);revision=row.GetInt64(1);
        }
        double revisionMs=timing.Elapsed.TotalMilliseconds;timing.Restart();
        if(searchSnapshot is { } old&&old.Identity==identity&&old.Revision==revision&&old.Profile==profile&&old.Dimension==dimension)
        {snapshotHits++;return old;}
        if(searchSnapshot is {} previous&&previous.Identity==identity&&previous.Profile==profile&&previous.Dimension==dimension)
        {
            var refreshed=RefreshSearchSnapshot(db,transaction,previous,revision,token);
            if(refreshed is not null){searchSnapshot=refreshed;return refreshed;}
        }
        // Release our previous ownership before allocating a replacement. No two
        // searches/builds on this store run concurrently or retain old snapshots.
        searchSnapshot=null;
        command.CommandText="SELECT count(*),coalesce(sum(512+4*(length(path)+length(root))),0) FROM semantic_documents WHERE profile=$profile";
        command.Parameters.AddWithValue("$profile",profile);
        long documents,metadata;
        using(var row=command.ExecuteReader()){row.Read();documents=row.GetInt64(0);metadata=row.GetInt64(1);}
        double documentCountMs=timing.Elapsed.TotalMilliseconds;timing.Restart();
        // Every chunk of the profile, counted in the indexes alone: checking each vector's length here read the
        // whole table once just to reserve memory, and the read below checks it anyway. Only a budget
        // excess or a vector of another dimension needs the exact number.
        command.CommandText="SELECT count(*) FROM semantic_documents d JOIN semantic_chunks c ON c.path COLLATE NOCASE=d.path WHERE d.profile=$profile";
        command.Parameters.AddWithValue("$bytes",checked(dimension*4));
        long count=Convert.ToInt64(command.ExecuteScalar());
        long SnapshotBytes()=>checked(count*(dimension*4L+8)+metadata+((count+BlockRows-1)/BlockRows)*256+dimension*4L+4096);
        if(SnapshotBytes()>searchCacheBudget)
        {
            command.CommandText+=" AND length(c.vector)=$bytes";
            count=Convert.ToInt64(command.ExecuteScalar());
        }
        double vectorCountMs=timing.Elapsed.TotalMilliseconds;timing.Restart();
        // Includes dense payload, both integer arrays, document strings/objects,
        // temporary path dictionary, block arrays and conservative headroom.
        long bytes=SnapshotBytes();
        if(bytes>searchCacheBudget||count>int.MaxValue||documents>int.MaxValue)
        {
            probe=new(identity,revision,isPreRevision,documents,count);
            return null;
        }
        var docs=new SnapshotDocument[(int)documents];var index=new Dictionary<string,int>(StringComparer.Ordinal);
        Dictionary<string,int>? aliases=null;
        command.CommandText="SELECT rowid,path,root FROM semantic_documents WHERE profile=$profile";
        int documentIndex=0;
        using(var rows=command.ExecuteReader())while(rows.Read())
        {token.ThrowIfCancellationRequested();var path=rows.GetString(1);docs[documentIndex]=new(path,rows.GetString(2));index.Add(path,documentIndex++);}
        var blocks=new VectorBlock[(int)((count+BlockRows-1)/BlockRows)];
        for(int b=0;b<blocks.Length;b++)
        {token.ThrowIfCancellationRequested();int length=(int)Math.Min(BlockRows,count-(long)b*BlockRows);blocks[b]=new(new float[checked(length*dimension)],new int[length],new int[length],0);}
        double metadataMs=timing.Elapsed.TotalMilliseconds;timing.Restart();
        // Filter by profile and vector byte length directly in SQL using semantic_documents_profile
        // and semantic_chunks_path_nocase_ordinal so unrelated profiles never load into RAM.
        command.CommandText="SELECT c.path,c.ordinal,c.vector FROM semantic_documents d JOIN semantic_chunks c ON c.path COLLATE NOCASE=d.path WHERE d.profile=$profile AND length(c.vector)=$bytes";
        int rowIndex=0;
        using(var rows=command.ExecuteReader())while(rows.Read())
        {
            token.ThrowIfCancellationRequested();var path=rows.GetString(0);
            if(!index.TryGetValue(path,out int document))
            {
                // Normally both tables retain the same spelling. Build the
                // SQLite-compatible alias map only for an actual lookup miss.
                aliases??=new Dictionary<string,int>(index,SnapshotPathComparer.Instance);
                if(!aliases.TryGetValue(path,out document))continue;
            }
            if(rowIndex>=count)throw new InvalidOperationException("El snapshot semántico excede su reserva.");
            var block=blocks[rowIndex/BlockRows];int slot=rowIndex%BlockRows;
            // GetBytes delegates to GetStream on this provider. Our projection
            // contains a composite-key ordinal but no chunk rowid, which can
            // trigger schema/PK discovery for every row. Read the current BLOB
            // directly once; retain only its copy in the bounded dense block.
            var bytesValue=(byte[])rows.GetValue(2);Buffer.BlockCopy(bytesValue,0,block.Vectors,checked(slot*bytesValue.Length),bytesValue.Length);
            block.Documents[slot]=document;block.Ordinals[slot]=rows.GetInt32(1);rowIndex++;
        }
        for(int b=0;b<blocks.Length;b++)blocks[b]=blocks[b] with{Count=(int)Math.Clamp(rowIndex-(long)b*BlockRows,0,blocks[b].Documents.Length)};
        LastSnapshotTiming=new(revisionMs,documentCountMs,vectorCountMs,metadataMs,timing.Elapsed.TotalMilliseconds);
        token.ThrowIfCancellationRequested();
        var built=new SearchSnapshot(identity,revision,profile,dimension,docs,blocks,bytes,metadata);
        searchSnapshot=built;snapshotBuilds++;return built;
    }
    // eligiblePaths is a caller snapshot (normally OrdinalIgnoreCase on Windows).
    // Exact document top-k; a later chunk can admit a previously rejected path.
    public List<SemanticHit> Search(float[] query,string profile,int dimension,string? root,CancellationToken token,IReadOnlySet<string>? eligiblePaths=null,int limit=100,Func<string,bool>? canAdmit=null)
    {
        token.ThrowIfCancellationRequested();if(limit<1)throw new ArgumentOutOfRangeException(nameof(limit));
        query=SemanticMath.Normalize(query,dimension);
        if(eligiblePaths is {Count:0})return [];
        searchGate.Wait(token);
        try{return SearchCore(query,profile,dimension,root,token,eligiblePaths,limit,canAdmit);}
        finally{searchGate.Release();}
    }
    List<SemanticHit> SearchCore(float[] query,string profile,int dimension,string? root,CancellationToken token,IReadOnlySet<string>? eligiblePaths,int limit,Func<string,bool>? canAdmit)
    {
        static int CompareMatch(string pathA,float scoreA,int ordA,string pathB,float scoreB,int ordB)
        {
            int compare=scoreB.CompareTo(scoreA);if(compare!=0)return compare;
            compare=StringComparer.OrdinalIgnoreCase.Compare(pathA,pathB);if(compare!=0)return compare;
            compare=StringComparer.Ordinal.Compare(pathA,pathB);return compare!=0?compare:ordA.CompareTo(ordB);
        }
        var order=Comparer<(string Path,float Score,int Ordinal)>.Create((a,b)=>CompareMatch(a.Path,a.Score,a.Ordinal,b.Path,b.Score,b.Ordinal));
        using var db=Open();
        try
        {
            using var transaction=db.BeginTransaction(deferred:true);
            var phase=Stopwatch.StartNew();long buildsBefore=snapshotBuilds,refreshesBefore=SearchSnapshotRefreshes;
            var resident=GetSearchSnapshot(db,transaction,profile,dimension,token,out var probe);
            SemanticQuantizedCache.Header? quantized=null;
            HashSet<string>? quantizedDeltaPaths=null;
            bool quantizedReused=false;
            if(resident is null&&searchCacheBudget>0&&probe.DocumentCount>0&&probe.VectorCount>0&&!probe.IsPreRevision)
            {
                quantized=GetOrBuildQuantizedHeader(db,transaction,probe,profile,dimension,token,out quantizedReused,out quantizedDeltaPaths);
            }
            double snapshotMs=phase.Elapsed.TotalMilliseconds;phase.Restart();
            double scoringMs=0,sortingMs=0,accessMs=0,detailsMs=0;
            int accessChecks=0,documentsScored=0;
            var hits=new List<SemanticHit>(limit);
            var admitted=new List<(string Path,float Score,int Ordinal)>(Math.Min(limit,DetailsBatchSize));
            bool usedQuantized=false;
            var scale=new MeaningScale();
            var names=ScoreNames(db,transaction,profile,dimension,query,token);
            if (resident is not null)
            {
                var docs=resident.Documents;
                int docCount = docs.Length;
                if (docCount > 0)
                {
                    (int DocIndex, float Score, int Ordinal)[]? heap = null;
                    int heapCount = 0;
                    var docAllowed = ArrayPool<byte>.Shared.Rent(docCount);
                    var mergedHas = ArrayPool<byte>.Shared.Rent(docCount);
                    var mergedScore = ArrayPool<float>.Shared.Rent(docCount);
                    var mergedOrdinal = ArrayPool<int>.Shared.Rent(docCount);
                    try
                    {
                        mergedHas.AsSpan(0, docCount).Clear();
                        // Evaluate eligibility sequentially so non-thread-safe caller sets
                        // (and cancellation checks) remain deterministic and race-free.
                        for (int d = 0; d < docCount; d++)
                        {
                            if ((d & ScanCancellationCheckMask) == 0)
                            {
                                token.ThrowIfCancellationRequested();
                            }
                            var doc = docs[d];
                            // SQLite's historical root comparison is BINARY, not NOCASE.
                            bool allowed = (root is null || StringComparer.Ordinal.Equals(root, doc.Root))
                                && (eligiblePaths is null || eligiblePaths.Contains(doc.Path));
                            docAllowed[d] = allowed ? (byte)1 : (byte)0;
                        }
                        token.ThrowIfCancellationRequested();

                        long totalVectors = 0;
                        foreach (var block in resident.Blocks)
                        {
                            totalVectors += block.Count;
                        }

                        bool useNativeScoring = NativeIdentity.IsScoringAvailable;
                        if (totalVectors <= ParallelScoringVectorThreshold || resident.Blocks.Length <= 1 || Environment.ProcessorCount <= 1)
                        {
                            int minDoc = int.MaxValue, maxDoc = -1;
                            float[]? scoreBuffer = useNativeScoring ? ArrayPool<float>.Shared.Rent(BlockRows) : null;
                            try
                            {
                                foreach (var block in resident.Blocks)
                                {
                                    ScoreBlock(block, query, dimension, docAllowed, docCount, mergedHas, mergedScore, mergedOrdinal, scoreBuffer, token, ref minDoc, ref maxDoc);
                                }
                            }
                            finally
                            {
                                if (scoreBuffer is not null)
                                {
                                    ArrayPool<float>.Shared.Return(scoreBuffer);
                                }
                            }
                        }
                        else
                        {
                            var blocks = resident.Blocks;
                            int workerCount = Math.Min(Environment.ProcessorCount, blocks.Length);
                            var accumulators = new BlockScanAccumulator?[workerCount];
                            int nextBlock = -1;
                            var parallelOptions = new ParallelOptions
                            {
                                CancellationToken = token,
                                MaxDegreeOfParallelism = workerCount
                            };
                            try
                            {
                                // Zero lock contention during the hot loop: each worker owns its
                                // thread-local accumulator and steals contiguous blocks atomically.
                                Parallel.For(0, workerCount, parallelOptions, workerIndex =>
                                {
                                    int blockIdx = Interlocked.Increment(ref nextBlock);
                                    if (blockIdx >= blocks.Length)
                                    {
                                        return;
                                    }

                                    byte[]? localHas = null;
                                    float[]? localScore = null;
                                    int[]? localOrdinal = null;
                                    BlockScanAccumulator acc;
                                    try
                                    {
                                        localHas = ArrayPool<byte>.Shared.Rent(docCount);
                                        localHas.AsSpan(0, docCount).Clear();
                                        localScore = ArrayPool<float>.Shared.Rent(docCount);
                                        localOrdinal = ArrayPool<int>.Shared.Rent(docCount);
                                        acc = new BlockScanAccumulator(localHas, localScore, localOrdinal);
                                        accumulators[workerIndex] = acc;
                                    }
                                    catch
                                    {
                                        if (localHas is not null) ArrayPool<byte>.Shared.Return(localHas);
                                        if (localScore is not null) ArrayPool<float>.Shared.Return(localScore);
                                        if (localOrdinal is not null) ArrayPool<int>.Shared.Return(localOrdinal);
                                        throw;
                                    }

                                    float[]? localScores = useNativeScoring ? ArrayPool<float>.Shared.Rent(BlockRows) : null;
                                    try
                                    {
                                        do
                                        {
                                            ScoreBlock(blocks[blockIdx], query, dimension, docAllowed, docCount,
                                                acc.HasScore, acc.BestScore, acc.BestOrdinal, localScores, token,
                                                ref acc.MinDoc, ref acc.MaxDoc);
                                            blockIdx = Interlocked.Increment(ref nextBlock);
                                        }
                                        while (blockIdx < blocks.Length);
                                    }
                                    finally
                                    {
                                        if (localScores is not null)
                                        {
                                            ArrayPool<float>.Shared.Return(localScores);
                                        }
                                    }
                                });

                                token.ThrowIfCancellationRequested();
                                // Deterministic lock-free post-merge in fixed worker order.
                                for (int w = 0; w < workerCount; w++)
                                {
                                    var acc = accumulators[w];
                                    if (acc is null || acc.MaxDoc < acc.MinDoc)
                                    {
                                        continue;
                                    }
                                    var localHas = acc.HasScore;
                                    var localScore = acc.BestScore;
                                    var localOrdinal = acc.BestOrdinal;
                                    int end = acc.MaxDoc;
                                    for (int d = acc.MinDoc; d <= end; d++)
                                    {
                                        if (localHas[d] == 0)
                                        {
                                            continue;
                                        }

                                        float score = localScore[d];
                                        int ordinal = localOrdinal[d];
                                        if (mergedHas[d] == 0 || score > mergedScore[d] || (score == mergedScore[d] && ordinal < mergedOrdinal[d]))
                                        {
                                            mergedScore[d] = score;
                                            mergedOrdinal[d] = ordinal;
                                            mergedHas[d] = 1;
                                        }
                                    }
                                }
                            }
                            finally
                            {
                                for (int w = 0; w < workerCount; w++)
                                {
                                    var acc = accumulators[w];
                                    if (acc is not null)
                                    {
                                        ArrayPool<byte>.Shared.Return(acc.HasScore);
                                        ArrayPool<float>.Shared.Return(acc.BestScore);
                                        ArrayPool<int>.Shared.Return(acc.BestOrdinal);
                                    }
                                }
                            }
                        }

                        heap = ArrayPool<(int DocIndex, float Score, int Ordinal)>.Shared.Rent(docCount);
                        var nameRows = names?.Map(docs, docCount, d => docs[d].Path);
                        for (int d = 0; d < docCount; d++)
                        {
                            if (mergedHas[d] != 0)
                            {
                                float score = nameRows is null ? mergedScore[d] : names!.Best(nameRows[d], mergedScore[d]);
                                if (float.IsFinite(score))
                                {
                                    heap[heapCount++] = (d, score, mergedOrdinal[d]);
                                    scale.Add(score);
                                }
                            }
                        }
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(docAllowed);
                        ArrayPool<byte>.Shared.Return(mergedHas);
                        ArrayPool<float>.Shared.Return(mergedScore);
                        ArrayPool<int>.Shared.Return(mergedOrdinal);
                    }

                    scoringMs = phase.Elapsed.TotalMilliseconds;
                    phase.Restart();
                    try
                    {
                        documentsScored = heapCount;
                        // Build a Floyd min-heap in O(N) under CompareMatch so top-K extraction
                        // takes O(K log N) without allocating a full-corpus Dictionary or sorting all N docs.
                        for (int i = (heapCount >> 1) - 1; i >= 0; i--)
                        {
                            SiftDown(heap, heapCount, i, docs);
                        }
                        sortingMs = phase.Elapsed.TotalMilliseconds;

                        HashSet<string>? seenPaths = null;
                        while (hits.Count < limit && heapCount > 0)
                        {
                            token.ThrowIfCancellationRequested();
                            int needed = limit - hits.Count;
                            admitted.Clear();
                            while (admitted.Count < needed && heapCount > 0)
                            {
                                token.ThrowIfCancellationRequested();
                                var top = heap[0];
                                heapCount--;
                                if (heapCount > 0)
                                {
                                    heap[0] = heap[heapCount];
                                    SiftDown(heap, heapCount, 0, docs);
                                }
                                string path = docs[top.DocIndex].Path;
                                seenPaths ??= new HashSet<string>(Math.Min(limit, documentsScored), StringComparer.OrdinalIgnoreCase);
                                if (!seenPaths.Add(path))
                                {
                                    continue;
                                }
                                if (canAdmit is not null)
                                {
                                    phase.Restart();
                                    bool allowed = canAdmit(path);
                                    accessMs += phase.Elapsed.TotalMilliseconds;
                                    accessChecks++;
                                    if (!allowed)
                                    {
                                        continue;
                                    }
                                }
                                admitted.Add((path, top.Score, top.Ordinal));
                            }

                            if (admitted.Count == 0)
                            {
                                break;
                            }

                            phase.Restart();
                            AppendDetailsBatch(db, transaction, admitted, hits, token);
                            detailsMs += phase.Elapsed.TotalMilliseconds;
                        }
                    }
                    finally
                    {
                        if (heap is not null)
                        {
                            ArrayPool<(int DocIndex, float Score, int Ordinal)>.Shared.Return(heap);
                        }
                    }
                }
            }
            else if (quantized is not null
                && TrySearchQuantized(
                    db, transaction, quantized, quantizedDeltaPaths, profile, query, dimension, root, eligiblePaths, limit, canAdmit,
                    order, hits, admitted, phase, token, ref scale, names,
                    out scoringMs, out sortingMs, out accessMs, out detailsMs, out accessChecks, out documentsScored))
            {
                usedQuantized = true;
            }
            else if (searchCacheBudget > 0 && (probe.DocumentCount == 0 || probe.VectorCount == 0))
            {
                // Nothing to score for this profile.
            }
            else
            {
                // Score every document before filesystem admission. Checking transient
                // top-k leaders while scanning chunks caused thousands of permission and
                // identity opens in a large corpus. Final sorted admission is still exact:
                // denied/stale candidates are skipped until the requested budget is full.
                var best=new Dictionary<string,(string Path,float Score,int Ordinal)>(StringComparer.OrdinalIgnoreCase);
                void Admit(string path,int ordinal,float score)
                {
                    if(!float.IsFinite(score))return;
                    var candidate=(Path:path,Score:score,Ordinal:ordinal);
                    if(!best.TryGetValue(path,out var old)||order.Compare(candidate,old)<0)best[path]=candidate;
                }
                using var command = db.CreateCommand();
                command.Transaction = transaction;
                using var cancel = token.Register(command.Cancel);
                command.CommandText = "SELECT d.path,c.ordinal,c.vector FROM semantic_chunks c CROSS JOIN semantic_documents d ON d.path=c.path WHERE d.profile=$profile AND ($root IS NULL OR d.root=$root)";
                command.Parameters.AddWithValue("$profile", profile);
                command.Parameters.AddWithValue("$root", (object?)root ?? DBNull.Value);
                using var rows = command.ExecuteReader();
                int expectedBytes = checked(dimension * sizeof(float));
                if (NativeIdentity.IsScoringAvailable && dimension > 0)
                {
                    int batchCap = Math.Clamp(65536 / dimension, 1, 256);
                    var batchVectors = ArrayPool<float>.Shared.Rent(checked(batchCap * dimension));
                    var batchScores = ArrayPool<float>.Shared.Rent(batchCap);
                    var batchMeta = ArrayPool<(string Path, int Ordinal)>.Shared.Rent(batchCap);
                    int batchCount = 0;
                    void FlushStreamBatch()
                    {
                        if (batchCount == 0)
                        {
                            return;
                        }
                        if (NativeIdentity.TryScoreBlock(batchVectors, query, batchCount, dimension, batchScores))
                        {
                            for (int i = 0; i < batchCount; i++)
                            {
                                Admit(batchMeta[i].Path, batchMeta[i].Ordinal, batchScores[i]);
                            }
                        }
                        else
                        {
                            for (int i = 0; i < batchCount; i++)
                            {
                                Admit(batchMeta[i].Path, batchMeta[i].Ordinal, SemanticMath.DotSpan(query, batchVectors.AsSpan(i * dimension, dimension)));
                            }
                        }
                        batchCount = 0;
                    }
                    try
                    {
                        while (rows.Read())
                        {
                            token.ThrowIfCancellationRequested();
                            var path = rows.GetString(0);
                            if (eligiblePaths is not null && !eligiblePaths.Contains(path))
                            {
                                continue;
                            }

                            var bytes = (byte[])rows.GetValue(2);
                            if (bytes.Length != expectedBytes)
                            {
                                continue;
                            }

                            Buffer.BlockCopy(bytes, 0, batchVectors, checked(batchCount * expectedBytes), expectedBytes);
                            batchMeta[batchCount++] = (path, rows.GetInt32(1));
                            if (batchCount == batchCap)
                            {
                                FlushStreamBatch();
                            }
                        }
                        FlushStreamBatch();
                    }
                    finally
                    {
                        Array.Clear(batchMeta, 0, batchCap);
                        ArrayPool<(string Path, int Ordinal)>.Shared.Return(batchMeta);
                        ArrayPool<float>.Shared.Return(batchScores);
                        ArrayPool<float>.Shared.Return(batchVectors);
                    }
                }
                else
                {
                    while (rows.Read())
                    {
                        token.ThrowIfCancellationRequested();
                        var path = rows.GetString(0);
                        if (eligiblePaths is not null && !eligiblePaths.Contains(path))
                        {
                            continue;
                        }

                        var bytes = (byte[])rows.GetValue(2);
                        if (bytes.Length != expectedBytes)
                        {
                            continue;
                        }

                        var vectorSpan = MemoryMarshal.Cast<byte, float>(bytes.AsSpan());
                        Admit(path, rows.GetInt32(1), SemanticMath.DotSpan(query, vectorSpan));
                    }
                }
                scoringMs=phase.Elapsed.TotalMilliseconds;phase.Restart();
                documentsScored = best.Count;
                var ranked = new (string Path, float Score, int Ordinal)[best.Count];
                best.Values.CopyTo(ranked, 0);
                if (names is not null)
                {
                    for (int i = 0; i < ranked.Length; i++) ranked[i].Score = names.Best(ranked[i].Path, ranked[i].Score);
                }
                foreach (var scored in ranked) scale.Add(scored.Score);
                Array.Sort(ranked, order);
                sortingMs=phase.Elapsed.TotalMilliseconds;
                int rankedIndex = 0;
                while (hits.Count < limit && rankedIndex < ranked.Length)
                {
                    token.ThrowIfCancellationRequested();
                    int needed = limit - hits.Count;
                    admitted.Clear();
                    while (admitted.Count < needed && rankedIndex < ranked.Length)
                    {
                        token.ThrowIfCancellationRequested();
                        var match = ranked[rankedIndex++];
                        if (canAdmit is not null)
                        {
                            phase.Restart();
                            bool allowed = canAdmit(match.Path);
                            accessMs += phase.Elapsed.TotalMilliseconds;
                            accessChecks++;
                            if (!allowed)
                            {
                                continue;
                            }
                        }
                        admitted.Add(match);
                    }

                    if (admitted.Count == 0)
                    {
                        break;
                    }

                    phase.Restart();
                    AppendDetailsBatch(db, transaction, admitted, hits, token);
                    detailsMs += phase.Elapsed.TotalMilliseconds;
                }
            }
            token.ThrowIfCancellationRequested();
            bool snapshotReused = usedQuantized
                ? quantizedReused
                : resident is not null && snapshotBuilds == buildsBefore && SearchSnapshotRefreshes == refreshesBefore;
            scale.Apply(hits);
            LastSearchTiming=new(snapshotMs,scoringMs,sortingMs,accessMs,detailsMs,accessChecks,documentsScored,snapshotReused,SearchSnapshotRefreshes!=refreshesBefore);
            return hits;
        }
        catch(SqliteException)when(token.IsCancellationRequested){throw new OperationCanceledException(token);}

        static int CompareHeapEntry((int DocIndex, float Score, int Ordinal) a, (int DocIndex, float Score, int Ordinal) b, SnapshotDocument[] docs)
            => CompareMatch(docs[a.DocIndex].Path, a.Score, a.Ordinal, docs[b.DocIndex].Path, b.Score, b.Ordinal);

        static void SiftDown((int DocIndex, float Score, int Ordinal)[] items, int count, int index, SnapshotDocument[] docs)
        {
            var item = items[index];
            int half = count >> 1;
            while (index < half)
            {
                int left = (index << 1) + 1;
                int right = left + 1;
                int smallest = left;
                if (right < count && CompareHeapEntry(items[right], items[left], docs) < 0)
                {
                    smallest = right;
                }
                if (CompareHeapEntry(item, items[smallest], docs) <= 0)
                {
                    break;
                }
                items[index] = items[smallest];
                index = smallest;
            }
            items[index] = item;
        }
    }

    static HashSet<string>? TryReadQuantizedDeltaPaths(
        SqliteConnection db,
        SqliteTransaction transaction,
        long fromRevision,
        long toRevision,
        CancellationToken token)
    {
        long gap = toRevision - fromRevision;
        if (gap <= 0 || gap > SearchChangeCapacity)
        {
            return null;
        }
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        using var cancel = token.Register(command.Cancel);
        command.CommandText = "SELECT count(*) FROM sqlite_master WHERE type='table' AND name='semantic_search_changes'";
        if (Convert.ToInt64(command.ExecuteScalar()) == 0)
        {
            return null;
        }
        command.CommandText = "SELECT revision,path,old_path FROM semantic_search_changes WHERE revision>$from AND revision<=$to";
        command.Parameters.AddWithValue("$from", fromRevision);
        command.Parameters.AddWithValue("$to", toRevision);
        var changed = new HashSet<string>(SnapshotPathComparer.Instance);
        long observed = 0;
        using (var rows = command.ExecuteReader())
        {
            while (rows.Read())
            {
                token.ThrowIfCancellationRequested();
                observed++;
                changed.Add(rows.GetString(1));
                if (!rows.IsDBNull(2))
                {
                    changed.Add(rows.GetString(2));
                }
            }
        }
        if (observed != gap || changed.Count > MaxIncrementalDeltaDocuments)
        {
            return null;
        }
        return changed;
    }

    SemanticQuantizedCache.Header? GetOrBuildQuantizedHeader(
        SqliteConnection db,
        SqliteTransaction transaction,
        SnapshotProbe probe,
        string profile,
        int dimension,
        CancellationToken token,
        out bool reused,
        out HashSet<string>? deltaPaths)
    {
        reused = false;
        deltaPaths = null;
        long failedDeltaRevision = -1;
        string cachePath = SemanticQuantizedCache.GetCachePath(database);
        if (quantizedHeader is { } existing
            && existing.Identity == probe.Identity
            && existing.Profile == profile
            && existing.Dimension == dimension)
        {
            var info = new FileInfo(existing.CachePath);
            if (info.Exists && info.Length == existing.TotalFileBytes)
            {
                if (existing.Revision == probe.Revision)
                {
                    reused = true;
                    Interlocked.Increment(ref quantizedHits);
                    return existing;
                }
                if (probe.Revision > existing.Revision)
                {
                    var delta = TryReadQuantizedDeltaPaths(db, transaction, existing.Revision, probe.Revision, token);
                    if (delta is not null)
                    {
                        reused = true;
                        deltaPaths = delta;
                        Interlocked.Increment(ref quantizedHits);
                        return existing;
                    }
                    failedDeltaRevision = existing.Revision;
                }
            }
            quantizedHeader = null;
        }

        var opened = SemanticQuantizedCache.TryOpenExisting(cachePath, probe.Identity, probe.Revision, profile, dimension, allowOlderRevision: true);
        if (opened is not null)
        {
            if (opened.Revision == probe.Revision)
            {
                quantizedHeader = opened;
                reused = true;
                Interlocked.Increment(ref quantizedHits);
                return opened;
            }
            if (probe.Revision > opened.Revision && opened.Revision != failedDeltaRevision)
            {
                var delta = TryReadQuantizedDeltaPaths(db, transaction, opened.Revision, probe.Revision, token);
                if (delta is not null)
                {
                    quantizedHeader = opened;
                    reused = true;
                    deltaPaths = delta;
                    Interlocked.Increment(ref quantizedHits);
                    return opened;
                }
            }
        }

        if (readOnly || probe.DocumentCount > int.MaxValue || probe.VectorCount > int.MaxValue)
        {
            return null;
        }

        var built = SemanticQuantizedCache.TryBuild(
            db,
            transaction,
            cachePath,
            probe.Identity,
            probe.Revision,
            profile,
            dimension,
            (int)probe.DocumentCount,
            probe.VectorCount,
            token);
        if (built is not null)
        {
            quantizedHeader = built;
            Interlocked.Increment(ref quantizedBuilds);
        }
        return built;
    }

    bool TrySearchQuantized(
        SqliteConnection db,
        SqliteTransaction transaction,
        SemanticQuantizedCache.Header header,
        HashSet<string>? deltaPaths,
        string profile,
        float[] query,
        int dimension,
        string? root,
        IReadOnlySet<string>? eligiblePaths,
        int limit,
        Func<string, bool>? canAdmit,
        IComparer<(string Path, float Score, int Ordinal)> order,
        List<SemanticHit> hits,
        List<(string Path, float Score, int Ordinal)> admitted,
        Stopwatch phase,
        CancellationToken token,
        ref MeaningScale scale,
        NameScores? names,
        out double scoringMs,
        out double sortingMs,
        out double accessMs,
        out double detailsMs,
        out int accessChecks,
        out int documentsScored)
    {
        scoringMs = 0;
        sortingMs = 0;
        accessMs = 0;
        detailsMs = 0;
        accessChecks = 0;
        documentsScored = 0;

        SemanticQuantizedCache.DocumentMeta[] docs;
        int docCount = header.DocCount;
        bool hasDelta = deltaPaths is { Count: > 0 };
        if ((docCount == 0 || header.VectorCount == 0) && !hasDelta)
        {
            return true;
        }

        var docAllowed = ArrayPool<byte>.Shared.Rent(Math.Max(docCount, 1));
        var mergedHas = ArrayPool<byte>.Shared.Rent(Math.Max(docCount, 1));
        var mergedScore = ArrayPool<float>.Shared.Rent(Math.Max(docCount, 1));
        var mergedOrdinal = ArrayPool<int>.Shared.Rent(Math.Max(docCount, 1));
        var queryI8 = ArrayPool<sbyte>.Shared.Rent(Math.Max(dimension, 1));
        var heap = ArrayPool<(int DocIndex, float Score, int Ordinal)>.Shared.Rent(Math.Max(docCount, 1));
        int heapCount = 0;
        try
        {
            if (docCount > 0 && header.VectorCount > 0)
            {
                try
                {
                    using var fs = new FileStream(header.CachePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    if (fs.Length != header.TotalFileBytes)
                    {
                        quantizedHeader = null;
                        return false;
                    }
                    using var mmf = MemoryMappedFile.CreateFromFile(fs, null, 0, MemoryMappedFileAccess.Read, HandleInheritability.None, leaveOpen: false);
                    docs = header.GetOrReadDocuments(mmf, token);

                    mergedHas.AsSpan(0, docCount).Clear();
                    for (int d = 0; d < docCount; d++)
                    {
                        if ((d & ScanCancellationCheckMask) == 0)
                        {
                            token.ThrowIfCancellationRequested();
                        }
                        var doc = docs[d];
                        bool allowed = (root is null || StringComparer.Ordinal.Equals(root, doc.Root))
                            && (eligiblePaths is null || eligiblePaths.Contains(doc.Path))
                            && (deltaPaths is null || !deltaPaths.Contains(doc.Path));
                        docAllowed[d] = allowed ? (byte)1 : (byte)0;
                    }
                    token.ThrowIfCancellationRequested();

                    float queryScale = SemanticQuantizedCache.QuantizeVector(query.AsSpan(0, dimension), queryI8.AsSpan(0, dimension));
                    SemanticQuantizedCache.ScoreAllBlocks(
                        mmf,
                        header,
                        queryI8,
                        queryScale,
                        docAllowed,
                        mergedHas,
                        mergedScore,
                        mergedOrdinal,
                        BlockRows,
                        ParallelScoringVectorThreshold,
                        token);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    quantizedHeader = null;
                    return false;
                }

                var nameRows = names?.Map(docs, docCount, d => docs[d].Path);
                for (int d = 0; d < docCount; d++)
                {
                    if (mergedHas[d] != 0 && float.IsFinite(mergedScore[d]))
                    {
                        float score = nameRows is null ? mergedScore[d] : names!.Best(nameRows[d], mergedScore[d]);
                        heap[heapCount++] = (d, score, mergedOrdinal[d]);
                        scale.Add(score);
                    }
                }
            }
            else
            {
                docs = Array.Empty<SemanticQuantizedCache.DocumentMeta>();
            }

            List<(string Path, float Score, int Ordinal)>? deltaScored = null;
            if (hasDelta)
            {
                deltaScored = ScoreDeltaDocumentsFloat32(db, transaction, profile, root, eligiblePaths, deltaPaths!, query, dimension, order, token);
                if (names is not null)
                {
                    names.Lift(deltaScored);
                    deltaScored.Sort(order);
                }
                foreach (var scored in deltaScored) scale.Add(scored.Score);
            }

            scoringMs = phase.Elapsed.TotalMilliseconds;
            phase.Restart();

            documentsScored = heapCount + (deltaScored?.Count ?? 0);
            for (int i = (heapCount >> 1) - 1; i >= 0; i--)
            {
                SiftDownQuantized(heap, heapCount, i, docs);
            }
            sortingMs = phase.Elapsed.TotalMilliseconds;

            int candidateBatchSize = Math.Max(limit * 4, 256);
            var candidatePaths = new List<string>(Math.Min(candidateBatchSize, Math.Max(heapCount, 1)));
            var rescored = new List<(string Path, float Score, int Ordinal)>(Math.Min(candidateBatchSize, Math.Max(heapCount, 1)));
            HashSet<string>? seenPaths = null;
            int deltaIdx = 0;
            int deltaCount = deltaScored?.Count ?? 0;

            while (hits.Count < limit && (heapCount > 0 || deltaIdx < deltaCount))
            {
                token.ThrowIfCancellationRequested();
                rescored.Clear();
                if (heapCount > 0)
                {
                    candidatePaths.Clear();
                    int take = Math.Min(candidateBatchSize, heapCount);
                    for (int i = 0; i < take; i++)
                    {
                        var top = heap[0];
                        heapCount--;
                        if (heapCount > 0)
                        {
                            heap[0] = heap[heapCount];
                            SiftDownQuantized(heap, heapCount, 0, docs);
                        }
                        candidatePaths.Add(docs[top.DocIndex].Path);
                    }

                    phase.Restart();
                    RescoreCandidatesFloat32(db, transaction, candidatePaths, query, dimension, rescored, token);
                    names?.Lift(rescored);
                    rescored.Sort(order);
                    scoringMs += phase.Elapsed.TotalMilliseconds;
                }

                int rescoredIdx = 0;
                while (hits.Count < limit && (rescoredIdx < rescored.Count || (heapCount == 0 && deltaIdx < deltaCount)))
                {
                    token.ThrowIfCancellationRequested();
                    int needed = limit - hits.Count;
                    admitted.Clear();
                    while (admitted.Count < needed && (rescoredIdx < rescored.Count || (heapCount == 0 && deltaIdx < deltaCount)))
                    {
                        token.ThrowIfCancellationRequested();
                        (string Path, float Score, int Ordinal) match;
                        if (rescoredIdx < rescored.Count && deltaIdx < deltaCount)
                        {
                            match = order.Compare(deltaScored![deltaIdx], rescored[rescoredIdx]) <= 0
                                ? deltaScored[deltaIdx++]
                                : rescored[rescoredIdx++];
                        }
                        else if (rescoredIdx < rescored.Count)
                        {
                            match = rescored[rescoredIdx++];
                        }
                        else
                        {
                            match = deltaScored![deltaIdx++];
                        }

                        seenPaths ??= new HashSet<string>(Math.Min(limit, Math.Max(documentsScored, 1)), StringComparer.OrdinalIgnoreCase);
                        if (!seenPaths.Add(match.Path))
                        {
                            continue;
                        }
                        if (canAdmit is not null)
                        {
                            phase.Restart();
                            bool allowed = canAdmit(match.Path);
                            accessMs += phase.Elapsed.TotalMilliseconds;
                            accessChecks++;
                            if (!allowed)
                            {
                                continue;
                            }
                        }
                        admitted.Add(match);
                    }

                    if (admitted.Count == 0)
                    {
                        break;
                    }

                    phase.Restart();
                    AppendDetailsBatch(db, transaction, admitted, hits, token);
                    detailsMs += phase.Elapsed.TotalMilliseconds;
                }
            }
            return true;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(docAllowed);
            ArrayPool<byte>.Shared.Return(mergedHas);
            ArrayPool<float>.Shared.Return(mergedScore);
            ArrayPool<int>.Shared.Return(mergedOrdinal);
            ArrayPool<sbyte>.Shared.Return(queryI8);
            ArrayPool<(int DocIndex, float Score, int Ordinal)>.Shared.Return(heap);
        }

        static int CompareQuantizedHeap((int DocIndex, float Score, int Ordinal) a, (int DocIndex, float Score, int Ordinal) b, SemanticQuantizedCache.DocumentMeta[] docs)
        {
            int compare = b.Score.CompareTo(a.Score);
            if (compare != 0) return compare;
            compare = StringComparer.OrdinalIgnoreCase.Compare(docs[a.DocIndex].Path, docs[b.DocIndex].Path);
            if (compare != 0) return compare;
            compare = StringComparer.Ordinal.Compare(docs[a.DocIndex].Path, docs[b.DocIndex].Path);
            return compare != 0 ? compare : a.Ordinal.CompareTo(b.Ordinal);
        }

        static void SiftDownQuantized((int DocIndex, float Score, int Ordinal)[] items, int count, int index, SemanticQuantizedCache.DocumentMeta[] docs)
        {
            var item = items[index];
            int half = count >> 1;
            while (index < half)
            {
                int left = (index << 1) + 1;
                int right = left + 1;
                int smallest = left;
                if (right < count && CompareQuantizedHeap(items[right], items[left], docs) < 0)
                {
                    smallest = right;
                }
                if (CompareQuantizedHeap(item, items[smallest], docs) <= 0)
                {
                    break;
                }
                items[index] = items[smallest];
                index = smallest;
            }
            items[index] = item;
        }
    }

    static List<(string Path, float Score, int Ordinal)> ScoreDeltaDocumentsFloat32(
        SqliteConnection db,
        SqliteTransaction transaction,
        string profile,
        string? root,
        IReadOnlySet<string>? eligiblePaths,
        HashSet<string> deltaPaths,
        float[] query,
        int dimension,
        IComparer<(string Path, float Score, int Ordinal)> order,
        CancellationToken token)
    {
        var best = new Dictionary<string, (string Path, float Score, int Ordinal)>(StringComparer.OrdinalIgnoreCase);
        void Admit(string path, int ordinal, float score)
        {
            if (!float.IsFinite(score))
            {
                return;
            }
            var candidate = (Path: path, Score: score, Ordinal: ordinal);
            if (!best.TryGetValue(path, out var old) || order.Compare(candidate, old) < 0)
            {
                best[path] = candidate;
            }
        }

        int expectedBytes = checked(dimension * sizeof(float));
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        using var cancel = token.Register(command.Cancel);
        command.CommandText =
            "SELECT d.path,c.ordinal,c.vector "
            + "FROM semantic_documents d "
            + "JOIN semantic_chunks c ON c.path COLLATE NOCASE=d.path "
            + "WHERE d.profile=$profile AND ($root IS NULL OR d.root=$root) "
            + "AND length(c.vector)=$bytes "
            + "AND d.path IN (SELECT value FROM json_each($paths))";
        command.Parameters.AddWithValue("$profile", profile);
        command.Parameters.AddWithValue("$root", (object?)root ?? DBNull.Value);
        command.Parameters.AddWithValue("$bytes", expectedBytes);
        command.Parameters.AddWithValue("$paths", JsonSerializer.Serialize(deltaPaths));

        using var rows = command.ExecuteReader();
        if (NativeIdentity.IsScoringAvailable && dimension > 0)
        {
            int batchCap = Math.Clamp(65536 / dimension, 1, 256);
            var batchVectors = ArrayPool<float>.Shared.Rent(checked(batchCap * dimension));
            var batchScores = ArrayPool<float>.Shared.Rent(batchCap);
            var batchMeta = ArrayPool<(string Path, int Ordinal)>.Shared.Rent(batchCap);
            int batchCount = 0;

            void FlushBatch()
            {
                if (batchCount == 0)
                {
                    return;
                }
                if (NativeIdentity.TryScoreBlock(batchVectors, query, batchCount, dimension, batchScores))
                {
                    for (int i = 0; i < batchCount; i++)
                    {
                        Admit(batchMeta[i].Path, batchMeta[i].Ordinal, batchScores[i]);
                    }
                }
                else
                {
                    for (int i = 0; i < batchCount; i++)
                    {
                        Admit(batchMeta[i].Path, batchMeta[i].Ordinal, SemanticMath.DotSpan(query, batchVectors.AsSpan(i * dimension, dimension)));
                    }
                }
                batchCount = 0;
            }

            try
            {
                while (rows.Read())
                {
                    token.ThrowIfCancellationRequested();
                    string path = rows.GetString(0);
                    if (eligiblePaths is not null && !eligiblePaths.Contains(path))
                    {
                        continue;
                    }
                    var rawBytes = (byte[])rows.GetValue(2);
                    if (rawBytes.Length != expectedBytes)
                    {
                        continue;
                    }
                    Buffer.BlockCopy(rawBytes, 0, batchVectors, checked(batchCount * expectedBytes), expectedBytes);
                    batchMeta[batchCount++] = (path, rows.GetInt32(1));
                    if (batchCount == batchCap)
                    {
                        FlushBatch();
                    }
                }
                FlushBatch();
            }
            finally
            {
                Array.Clear(batchMeta, 0, batchCap);
                ArrayPool<(string Path, int Ordinal)>.Shared.Return(batchMeta);
                ArrayPool<float>.Shared.Return(batchScores);
                ArrayPool<float>.Shared.Return(batchVectors);
            }
        }
        else
        {
            while (rows.Read())
            {
                token.ThrowIfCancellationRequested();
                string path = rows.GetString(0);
                if (eligiblePaths is not null && !eligiblePaths.Contains(path))
                {
                    continue;
                }
                var rawBytes = (byte[])rows.GetValue(2);
                if (rawBytes.Length != expectedBytes)
                {
                    continue;
                }
                Admit(path, rows.GetInt32(1), SemanticMath.DotSpan(query, MemoryMarshal.Cast<byte, float>(rawBytes.AsSpan())));
            }
        }

        var result = new List<(string Path, float Score, int Ordinal)>(best.Count);
        foreach (var entry in best.Values)
        {
            result.Add(entry);
        }
        result.Sort(order);
        return result;
    }

    static void RescoreCandidatesFloat32(
        SqliteConnection db,
        SqliteTransaction transaction,
        List<string> candidatePaths,
        float[] query,
        int dimension,
        List<(string Path, float Score, int Ordinal)> rescored,
        CancellationToken token)
    {
        int expectedBytes = checked(dimension * sizeof(float));
        for (int offset = 0; offset < candidatePaths.Count; offset += DetailsBatchSize)
        {
            token.ThrowIfCancellationRequested();
            int count = Math.Min(DetailsBatchSize, candidatePaths.Count - offset);
            using var command = db.CreateCommand();
            command.Transaction = transaction;
            using var cancel = token.Register(command.Cancel);

            var values = new StringBuilder(count * 12);
            for (int i = 0; i < count; i++)
            {
                if (i > 0) values.Append(',');
                values.Append('(').Append(i).Append(",$p").Append(i).Append(')');
                command.Parameters.AddWithValue("$p" + i, candidatePaths[offset + i]);
            }
            command.Parameters.AddWithValue("$bytes", expectedBytes);

            command.CommandText =
                "WITH wanted(idx,path) AS (VALUES " + values + ") "
                + "SELECT w.idx,c.ordinal,c.vector "
                + "FROM wanted w "
                + "JOIN semantic_chunks c ON c.path=w.path COLLATE NOCASE "
                + "WHERE length(c.vector)=$bytes";

            var hasBest = new bool[count];
            var bestScores = new float[count];
            var bestOrdinals = new int[count];

            void RecordScore(int idx, int ordinal, float score)
            {
                if (!float.IsFinite(score))
                {
                    return;
                }
                if (!hasBest[idx] || score > bestScores[idx] || (score == bestScores[idx] && ordinal < bestOrdinals[idx]))
                {
                    hasBest[idx] = true;
                    bestScores[idx] = score;
                    bestOrdinals[idx] = ordinal;
                }
            }

            using var rows = command.ExecuteReader();
            if (NativeIdentity.IsScoringAvailable && dimension > 0)
            {
                int batchCap = Math.Clamp(65536 / dimension, 1, 256);
                var batchVectors = ArrayPool<float>.Shared.Rent(checked(batchCap * dimension));
                var batchScores = ArrayPool<float>.Shared.Rent(batchCap);
                var batchMeta = ArrayPool<(int Idx, int Ordinal)>.Shared.Rent(batchCap);
                int batchCount = 0;

                void FlushBatch()
                {
                    if (batchCount == 0)
                    {
                        return;
                    }
                    if (NativeIdentity.TryScoreBlock(batchVectors, query, batchCount, dimension, batchScores))
                    {
                        for (int i = 0; i < batchCount; i++)
                        {
                            RecordScore(batchMeta[i].Idx, batchMeta[i].Ordinal, batchScores[i]);
                        }
                    }
                    else
                    {
                        for (int i = 0; i < batchCount; i++)
                        {
                            RecordScore(batchMeta[i].Idx, batchMeta[i].Ordinal, SemanticMath.DotSpan(query, batchVectors.AsSpan(i * dimension, dimension)));
                        }
                    }
                    batchCount = 0;
                }

                try
                {
                    while (rows.Read())
                    {
                        token.ThrowIfCancellationRequested();
                        var rawBytes = (byte[])rows.GetValue(2);
                        if (rawBytes.Length != expectedBytes)
                        {
                            continue;
                        }
                        Buffer.BlockCopy(rawBytes, 0, batchVectors, checked(batchCount * expectedBytes), expectedBytes);
                        batchMeta[batchCount++] = (rows.GetInt32(0), rows.GetInt32(1));
                        if (batchCount == batchCap)
                        {
                            FlushBatch();
                        }
                    }
                    FlushBatch();
                }
                finally
                {
                    ArrayPool<(int Idx, int Ordinal)>.Shared.Return(batchMeta);
                    ArrayPool<float>.Shared.Return(batchScores);
                    ArrayPool<float>.Shared.Return(batchVectors);
                }
            }
            else
            {
                while (rows.Read())
                {
                    token.ThrowIfCancellationRequested();
                    int idx = rows.GetInt32(0);
                    int ordinal = rows.GetInt32(1);
                    var rawBytes = (byte[])rows.GetValue(2);
                    if (rawBytes.Length != expectedBytes)
                    {
                        continue;
                    }
                    RecordScore(idx, ordinal, SemanticMath.DotSpan(query, MemoryMarshal.Cast<byte, float>(rawBytes.AsSpan())));
                }
            }

            for (int i = 0; i < count; i++)
            {
                if (hasBest[i])
                {
                    rescored.Add((candidatePaths[offset + i], bestScores[i], bestOrdinals[i]));
                }
            }
        }
    }

    static void ScoreBlock(
        VectorBlock block,
        float[] query,
        int dimension,
        byte[] docAllowed,
        int docCount,
        byte[] hasScore,
        float[] bestScore,
        int[] bestOrdinal,
        float[]? scoreBuffer,
        CancellationToken token,
        ref int minDoc,
        ref int maxDoc)
    {
        token.ThrowIfCancellationRequested();
        int count = block.Count;
        if (count <= 0)
        {
            return;
        }

        var vectors = block.Vectors;
        var documents = block.Documents;
        var ordinals = block.Ordinals;

        if (scoreBuffer is not null)
        {
            int maxChunk = scoreBuffer.Length;
            for (int start = 0; start < count; start += maxChunk)
            {
                if (start > 0)
                {
                    token.ThrowIfCancellationRequested();
                }
                int sliceCount = Math.Min(maxChunk, count - start);
                var vecSlice = vectors.AsSpan(start * dimension, sliceCount * dimension);
                var docSlice = documents.AsSpan(start, sliceCount);
                if (NativeIdentity.TryScoreBlock(vecSlice, query, sliceCount, dimension, docSlice, docAllowed, docCount, scoreBuffer))
                {
                    for (int i = 0; i < sliceCount; i++)
                    {
                        float score = scoreBuffer[i];
                        if (!float.IsFinite(score))
                        {
                            continue;
                        }
                        int row = start + i;
                        int document = documents[row];
                        if ((uint)document >= (uint)docCount)
                        {
                            continue;
                        }
                        int ordinal = ordinals[row];
                        if (hasScore[document] == 0 || score > bestScore[document] || (score == bestScore[document] && ordinal < bestOrdinal[document]))
                        {
                            bestScore[document] = score;
                            bestOrdinal[document] = ordinal;
                            hasScore[document] = 1;
                            if (document < minDoc)
                            {
                                minDoc = document;
                            }
                            if (document > maxDoc)
                            {
                                maxDoc = document;
                            }
                        }
                    }
                }
                else
                {
                    ScoreBlockSliceManaged(vectors, documents, ordinals, start, sliceCount, query, dimension, docAllowed, docCount, hasScore, bestScore, bestOrdinal, token, ref minDoc, ref maxDoc);
                }
            }
            return;
        }

        ScoreBlockSliceManaged(vectors, documents, ordinals, 0, count, query, dimension, docAllowed, docCount, hasScore, bestScore, bestOrdinal, token, ref minDoc, ref maxDoc);
    }

    static void ScoreBlockSliceManaged(
        float[] vectors,
        int[] documents,
        int[] ordinals,
        int start,
        int sliceCount,
        float[] query,
        int dimension,
        byte[] docAllowed,
        int docCount,
        byte[] hasScore,
        float[] bestScore,
        int[] bestOrdinal,
        CancellationToken token,
        ref int minDoc,
        ref int maxDoc)
    {
        ReadOnlySpan<float> querySpan = query;
        bool useSimd = Vector.IsHardwareAccelerated && dimension >= Vector<float>.Count;
        int end = start + sliceCount;
        int vectorOffset = start * dimension;
        for (int i = start; i < end; i++, vectorOffset += dimension)
        {
            if ((i & ScanCancellationCheckMask) == 0)
            {
                token.ThrowIfCancellationRequested();
            }

            int document = documents[i];
            if ((uint)document >= (uint)docCount || docAllowed[document] == 0)
            {
                continue;
            }

            float score = SemanticMath.DotSpanUnchecked(querySpan, vectors.AsSpan(vectorOffset, dimension), useSimd);
            if (!float.IsFinite(score))
            {
                continue;
            }

            int ordinal = ordinals[i];
            if (hasScore[document] == 0 || score > bestScore[document] || (score == bestScore[document] && ordinal < bestOrdinal[document]))
            {
                bestScore[document] = score;
                bestOrdinal[document] = ordinal;
                hasScore[document] = 1;
                if (document < minDoc)
                {
                    minDoc = document;
                }
                if (document > maxDoc)
                {
                    maxDoc = document;
                }
            }
        }
    }

    static void AppendDetailsBatch(
        SqliteConnection db,
        SqliteTransaction transaction,
        List<(string Path, float Score, int Ordinal)> admitted,
        List<SemanticHit> hits,
        CancellationToken token)
    {
        for (int offset = 0; offset < admitted.Count; offset += DetailsBatchSize)
        {
            token.ThrowIfCancellationRequested();
            int count = Math.Min(DetailsBatchSize, admitted.Count - offset);
            using var command = db.CreateCommand();
            command.Transaction = transaction;
            using var cancel = token.Register(command.Cancel);
            var values = new StringBuilder(count * 18);
            for (int i = 0; i < count; i++)
            {
                if (i > 0)
                {
                    values.Append(',');
                }
                values.Append('(').Append(i).Append(",$p").Append(i).Append(",$o").Append(i).Append(')');
                var item = admitted[offset + i];
                command.Parameters.AddWithValue("$p" + i, item.Path);
                command.Parameters.AddWithValue("$o" + i, item.Ordinal);
            }

            command.CommandText =
                "WITH wanted(idx,path,ordinal) AS (VALUES " + values + ") "
                + "SELECT w.idx,d.title,d.root,c.text "
                + "FROM wanted w "
                + "JOIN semantic_documents d ON d.path=w.path "
                + "JOIN semantic_chunks c ON d.path=c.path AND c.ordinal=w.ordinal";

            var rowsByIndex = new (string Title, string Root, string Text)?[count];
            using var rows = command.ExecuteReader();
            while (rows.Read())
            {
                token.ThrowIfCancellationRequested();
                int idx = rows.GetInt32(0);
                rowsByIndex[idx] ??= (rows.GetString(1), rows.GetString(2), rows.GetString(3));
            }

            for (int i = 0; i < count; i++)
            {
                if (rowsByIndex[i] is { } row)
                {
                    var match = admitted[offset + i];
                    hits.Add(new(new(row.Title, match.Path, System.IO.Path.GetFileName(row.Root), row.Text, HitKinds.File), match.Score));
                }
            }
        }
    }
}
