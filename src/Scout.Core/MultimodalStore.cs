using Microsoft.Data.Sqlite;
using System.Text;
using System.Text.Json;
namespace Scout.Core;

public sealed record MediaVectorUnit(string Key,string Channel,int? Page,double? StartSeconds,double? EndSeconds,float[] Vector,MediaRegion? Region=null);
public sealed record MediaDocumentState(string Path,string Title,string Root,long Stamp,long Bytes,string Profile,string Coverage,string Detail,int RevisionEpoch=0);

/// <summary>Additive sidecar. The textual index and its profile are never rewritten.</summary>
public sealed partial class MultimodalStore
{
    const int DetailsBatchSize=250;
    const int MaxCachedSearchUnits=16_384;
    readonly string connection;
    readonly object searchCacheGate=new();
    MediaSearchSnapshot? cachedSearchSnapshot;
    long localWriteVersion;

    enum MediaChannelKind : byte
    {
        Other = 0,
        Visual = 1,
        AudioNative = 2,
        PdfText = 3,
        TranscriptText = 4
    }

    sealed class MediaSearchSnapshot(
        string profile,
        long dataVersion,
        long writeVersion,
        string[] paths,
        string[] roots,
        int[] docIndices,
        int[] ordinals,
        MediaChannelKind[] channels,
        float[] vectors)
    {
        public readonly string Profile = profile;
        public readonly long DataVersion = dataVersion;
        public readonly long WriteVersion = writeVersion;
        public readonly string[] Paths = paths;
        public readonly string[] Roots = roots;
        public readonly int[] DocIndices = docIndices;
        public readonly int[] Ordinals = ordinals;
        public readonly MediaChannelKind[] Channels = channels;
        public readonly float[] Vectors = vectors;
        public int UnitCount => Ordinals.Length;
    }

    public void ClearSearchCache()
    {
        lock (searchCacheGate) cachedSearchSnapshot = null;
    }

    void InvalidateSearchCache()
    {
        Interlocked.Increment(ref localWriteVersion);
        lock (searchCacheGate) cachedSearchSnapshot = null;
    }

    static MediaChannelKind ClassifyChannel(string? channel) => channel switch
    {
        "video_frame" or "image_visual" or "pdf_visual" => MediaChannelKind.Visual,
        "audio_native" => MediaChannelKind.AudioNative,
        "pdf_text" or "pdf_ocr" => MediaChannelKind.PdfText,
        "transcript_text" => MediaChannelKind.TranscriptText,
        _ => MediaChannelKind.Other
    };

    static long ReadDataVersion(SqliteConnection db, SqliteTransaction tx)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "PRAGMA data_version;";
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    MediaSearchSnapshot? TryGetOrBuildSearchSnapshot(SqliteConnection db, SqliteTransaction tx, string profile, CancellationToken token)
    {
        long dataVersion = ReadDataVersion(db, tx);
        long writeVersion = Volatile.Read(ref localWriteVersion);
        lock (searchCacheGate)
        {
            if (cachedSearchSnapshot is { } existing
                && existing.Profile == profile
                && existing.DataVersion == dataVersion
                && existing.WriteVersion == writeVersion)
            {
                return existing;
            }
        }

        using var countCmd = db.CreateCommand();
        countCmd.Transaction = tx;
        countCmd.CommandText = "SELECT count(*) FROM media_documents d JOIN media_units u ON d.path = u.path WHERE d.profile = $p";
        countCmd.Parameters.AddWithValue("$p", profile);
        long totalUnits = Convert.ToInt64(countCmd.ExecuteScalar());
        if (totalUnits == 0 || totalUnits > MaxCachedSearchUnits)
        {
            return null;
        }

        int unitCap = (int)totalUnits;
        var docIndexByPath = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var paths = new List<string>();
        var roots = new List<string>();
        var docIndices = new int[unitCap];
        var ordinals = new int[unitCap];
        var channels = new MediaChannelKind[unitCap];
        var vectors = new float[unitCap * SemanticModelContract.Dimension];

        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT d.path, d.root, u.ordinal, u.vector, json_extract(u.payload,'$.Channel')
            FROM media_documents d
            JOIN media_units u ON d.path = u.path
            WHERE d.profile = $p
            """;
        cmd.Parameters.AddWithValue("$p", profile);

        int count = 0;
        using (var reg = token.Register(cmd.Cancel))
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                if (count >= unitCap) break;
                var bytes = (byte[])reader.GetValue(3);
                if (bytes.Length != SemanticModelContract.Dimension * sizeof(float))
                {
                    throw new InvalidDataException("Dimensión multimedia inválida.");
                }

                string path = reader.GetString(0);
                if (!docIndexByPath.TryGetValue(path, out int docIdx))
                {
                    docIdx = paths.Count;
                    docIndexByPath.Add(path, docIdx);
                    paths.Add(path);
                    roots.Add(reader.GetString(1));
                }

                docIndices[count] = docIdx;
                ordinals[count] = reader.GetInt32(2);
                channels[count] = ClassifyChannel(reader.IsDBNull(4) ? null : reader.GetString(4));
                Buffer.BlockCopy(bytes, 0, vectors, count * SemanticModelContract.Dimension * sizeof(float), bytes.Length);
                count++;
            }
        }

        if (count != unitCap)
        {
            Array.Resize(ref docIndices, count);
            Array.Resize(ref ordinals, count);
            Array.Resize(ref channels, count);
            Array.Resize(ref vectors, count * SemanticModelContract.Dimension);
        }

        var built = new MediaSearchSnapshot(profile, dataVersion, writeVersion, paths.ToArray(), roots.ToArray(), docIndices, ordinals, channels, vectors);
        lock (searchCacheGate)
        {
            if (Volatile.Read(ref localWriteVersion) == writeVersion)
            {
                cachedSearchSnapshot = built;
            }
        }
        return built;
    }
    public MultimodalStore(string path):this(path,null){}
    public CoordinatorHealthSupervisor Health {get;}
    public MultimodalStore(string path,CoordinatorHealthSupervisor? health)
    {
        Health=health??new();
        connection=new SqliteConnectionStringBuilder{DataSource=System.IO.Path.GetFullPath(path),Pooling=true,DefaultTimeout=10}.ToString();
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!);
        using var db=Open();DerivedRetention.EnableIncrementalAutoVacuumOnFreshDatabase(db);using var c=db.CreateCommand();
        c.CommandText="PRAGMA journal_mode;";
        if(!string.Equals(c.ExecuteScalar() as string,"wal",StringComparison.OrdinalIgnoreCase))
        {c.CommandText="PRAGMA journal_mode=WAL;";c.ExecuteNonQuery();}
        c.CommandText="""
          CREATE TABLE IF NOT EXISTS media_documents(path TEXT COLLATE NOCASE PRIMARY KEY,title TEXT,root TEXT,stamp INTEGER,bytes INTEGER,profile TEXT,coverage TEXT,detail TEXT);
          CREATE TABLE IF NOT EXISTS media_units(path TEXT COLLATE NOCASE,ordinal INTEGER,payload TEXT NOT NULL,vector BLOB NOT NULL,PRIMARY KEY(path,ordinal));
          CREATE TABLE IF NOT EXISTS pdf_progress(path TEXT COLLATE NOCASE PRIMARY KEY,stamp INTEGER,bytes INTEGER,profile TEXT,total INTEGER,completed INTEGER);
          CREATE TABLE IF NOT EXISTS media_cache(key TEXT,profile TEXT,vector BLOB NOT NULL,PRIMARY KEY(key,profile));
          CREATE TABLE IF NOT EXISTS media_prune_cursor(sweep TEXT PRIMARY KEY,after TEXT NOT NULL);
          """;c.ExecuteNonQuery();InitializeContinuations(db);InitializePdfOcrPending(db);DerivedSourceProof.Initialize(db);
    }
    SqliteConnection Open(){var db=new SqliteConnection(connection);db.Open();SqlitePlannerStatistics.RefreshDue(db);return db;}
    public (long Documents,long Units,long Partial,long Empty) State()
    {
        using var db=Open();using var c=db.CreateCommand();c.CommandText="SELECT count(*),(SELECT count(*) FROM media_units),coalesce(sum(coverage='partial'),0),coalesce(sum(coverage='empty'),0) FROM media_documents";
        using var r=c.ExecuteReader();r.Read();return(r.GetInt64(0),r.GetInt64(1),r.GetInt64(2),r.GetInt64(3));
    }
    public bool IsCurrent(IndexedDocument d,string profile,string pdfProcessor="",string timelineProcessor="")=>CurrentPaths([d],profile,pdfProcessor,timelineProcessor).Contains(d.Path);
    public HashSet<string> CurrentPaths(IReadOnlyList<IndexedDocument> documents,string profile,string pdfProcessor="",string timelineProcessor="")
    {
        using var db=Open();using var c=db.CreateCommand();
        c.CommandText="SELECT d.path,d.stamp,d.bytes,p.completed,p.total,p.processor,t.completed,t.duration,t.processor,coalesce(e.epoch,0) FROM media_documents d LEFT JOIN pdf_progress p ON p.path=d.path AND p.stamp=d.stamp AND p.bytes=d.bytes AND p.profile=d.profile LEFT JOIN media_timeline t ON t.path=d.path AND t.stamp=d.stamp AND t.bytes=d.bytes AND t.profile=d.profile LEFT JOIN derived_revision e ON e.path=d.path WHERE d.profile=$f AND d.path IN (SELECT value FROM json_each($paths)) AND d.coverage IN ('complete','partial','empty') AND NOT EXISTS(SELECT 1 FROM pdf_ocr_pending q WHERE q.path=d.path AND q.stamp=d.stamp AND q.bytes=d.bytes AND q.profile=d.profile AND q.epoch=coalesce(e.epoch,0))";c.Parameters.AddWithValue("$f",profile);c.Parameters.AddWithValue("$paths",JsonSerializer.Serialize(documents.Select(d=>d.Path)));
        var signatures=new Dictionary<string,(long Stamp,long Bytes,long Epoch)>(StringComparer.OrdinalIgnoreCase);
        using(var rows=c.ExecuteReader())while(rows.Read())
        {
            string path=rows.GetString(0);
            if(Path.GetExtension(path).Equals(".pdf",StringComparison.OrdinalIgnoreCase)&&(rows.IsDBNull(3)||rows.GetInt32(4)<=0||rows.GetInt32(3)!=rows.GetInt32(4)||rows.GetString(5)!=pdfProcessor))continue;
            if(MediaFormats.IsAudioVideo(path)&&(rows.IsDBNull(6)||rows.GetDouble(6)<rows.GetDouble(7)||rows.GetString(8)!=timelineProcessor))continue;
            signatures[path]=(rows.GetInt64(1),rows.GetInt64(2),rows.GetInt64(9));
        }
        return documents.Where(d=>signatures.TryGetValue(d.Path,out var signature)&&signature==(d.Stamp,d.Bytes,d.RevisionEpoch)).Select(d=>d.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }
    public PdfTextProgress PdfProgress(IndexedDocument doc,string profile,string processor="")
    {
        using var db=Open();if(!DerivedRevision.Matches(db,doc))return new(0,0);using var c=db.CreateCommand();c.CommandText="SELECT completed,total FROM pdf_progress WHERE path=$p AND stamp=$s AND bytes=$b AND profile=$f AND processor=$processor";
        c.Parameters.AddWithValue("$p",doc.Path);c.Parameters.AddWithValue("$s",doc.Stamp);c.Parameters.AddWithValue("$b",doc.Bytes);c.Parameters.AddWithValue("$f",profile);
        c.Parameters.AddWithValue("$processor",processor);using(var r=c.ExecuteReader())if(r.Read())return new(r.GetInt32(0),r.GetInt32(1));
        // Older partial documents retain their units. Their text channel has no
        // per-page checkpoint yet, so pages are revisited using the exact cache.
        return new(0,0);
    }
    public (long Completed,long Total,long Pending) PdfState(string profile,string processor="")
    {
        using var db=Open();using var c=db.CreateCommand();c.CommandText="SELECT coalesce(sum(p.completed),0),coalesce(sum(p.total),0),coalesce(sum(p.completed<p.total OR EXISTS(SELECT 1 FROM pdf_ocr_pending q WHERE q.path=p.path)),0) FROM pdf_progress p JOIN media_documents d ON d.path=p.path AND d.stamp=p.stamp AND d.bytes=p.bytes AND d.profile=p.profile WHERE p.profile=$f AND p.processor=$processor";c.Parameters.AddWithValue("$f",profile);c.Parameters.AddWithValue("$processor",processor);
        using var r=c.ExecuteReader();r.Read();return(r.GetInt64(0),r.GetInt64(1),r.GetInt64(2));
    }
    public float[]? CachedPublished(string key,string profile,IndexedDocument doc)
    {
        var cached=Cached(key,profile);if(cached is not null)return cached;
        using var db=Open();using var c=db.CreateCommand();c.CommandText="SELECT u.vector FROM media_units u JOIN media_documents d ON u.path=d.path WHERE d.path=$p AND d.stamp=$s AND d.bytes=$b AND d.profile=$f AND json_extract(u.payload,'$.Key')=$k LIMIT 1";
        c.Parameters.AddWithValue("$p",doc.Path);c.Parameters.AddWithValue("$s",doc.Stamp);c.Parameters.AddWithValue("$b",doc.Bytes);c.Parameters.AddWithValue("$f",profile);c.Parameters.AddWithValue("$k",key);
        if(c.ExecuteScalar() is not byte[] bytes||bytes.Length!=SemanticModelContract.Dimension*sizeof(float))return null;
        var vector=new float[SemanticModelContract.Dimension];Buffer.BlockCopy(bytes,0,vector,0,bytes.Length);return SemanticMath.Normalize(vector,SemanticModelContract.Dimension);
    }
    /// <summary>Call outside job/checkpoint locks; a full read is cancellable.
    /// The returned proof is persisted atomically with a successful publication.</summary>
    public PreparedSourceProof? PrepareSourceProof(IndexedDocument document,CancellationToken token)
    {using var db=Open();return DerivedSourceProof.Prepare(db,document,token);}
    public void PublishPdfPage(MediaDocumentState d,int page,int total,IReadOnlyList<MediaVectorUnit> units,Func<bool> current,string processor="",PreparedSourceProof? proof=null,bool revisit=false,string? ocrPending=null,DateTimeOffset? retryAt=null)
        =>DerivedPersistenceHealth.Run(Health,ScoutComponent.PersistenceMediaPdf,()=>PublishPdfPageCore(d,page,total,units,current,processor,proof,revisit,ocrPending,retryAt));
    void PublishPdfPageCore(MediaDocumentState d,int page,int total,IReadOnlyList<MediaVectorUnit> units,Func<bool> current,string processor,PreparedSourceProof? proof,bool revisit,string? ocrPending,DateTimeOffset? retryAt)
    {
        if(page<1||page>total||units.Count==0||units.Any(u=>u.Page!=page))throw new InvalidDataException("Unidad PDF incompleta.");
        if(!current())throw new DerivedPublicationChangedException("El PDF cambió antes del checkpoint.");
        using var db=Open();using var tx=db.BeginTransaction();
        DerivedSourceProof.Persist(db,tx,new(d.Path,d.Title,d.Root,d.Stamp,d.Bytes,RevisionEpoch:d.RevisionEpoch),proof);using var c=db.CreateCommand();c.Transaction=tx;
        c.CommandText="SELECT stamp,bytes,profile FROM media_documents WHERE path=$p";c.Parameters.AddWithValue("$p",d.Path);bool same=false;
        using(var r=c.ExecuteReader())if(r.Read())same=r.GetInt64(0)==d.Stamp&&r.GetInt64(1)==d.Bytes&&r.GetString(2)==d.Profile;
        same&=DerivedRevision.Epoch(db,d.Path,tx)==d.RevisionEpoch;
        c.CommandText="SELECT total,processor FROM pdf_progress WHERE path=$p";
        using(var r=c.ExecuteReader())
        {
            if(!r.Read())same=false;
            else if(same)
            {
                if(r.GetString(1)!=processor)same=false;
                else if(r.GetInt32(0)!=total)throw new InvalidDataException("El total PDF cambió sin cambiar su revisión.");
            }
        }
        if(!same){c.CommandText="DELETE FROM media_units WHERE path=$p; DELETE FROM pdf_progress WHERE path=$p; DELETE FROM pdf_ocr_pending WHERE path=$p";c.ExecuteNonQuery();}
        c.CommandText="SELECT completed FROM pdf_progress WHERE path=$p AND processor=$processor";c.Parameters.AddWithValue("$processor",processor);var value=c.ExecuteScalar();c.Parameters.RemoveAt("$processor");int expected=value is null?0:Convert.ToInt32(value);
        c.CommandText="SELECT count(*) FROM pdf_ocr_pending WHERE path=$p AND page=$repair";c.Parameters.AddWithValue("$repair",page);
        bool pendingRepair=Convert.ToInt64(c.ExecuteScalar())>0;c.Parameters.RemoveAt("$repair");
        if(revisit ? page>expected||!pendingRepair : page!=expected+1)throw new DerivedCheckpointChangedException("Checkpoint PDF fuera de secuencia.");
        int frontier=revisit?expected:page;
        SavePdfOcrPending(db,tx,d,page,processor,ocrPending,retryAt);
        c.CommandText="SELECT count(*) FROM pdf_ocr_pending WHERE path=$p";
        if(Convert.ToInt64(c.ExecuteScalar())>0)d=d with{Coverage="partial",Detail=d.Detail+" · OCR pendiente"};
        c.CommandText="SELECT ordinal,payload FROM media_units WHERE path=$p";var old=new List<int>();int ordinal=0;
        using(var r=c.ExecuteReader())while(r.Read()){ordinal=Math.Max(ordinal,r.GetInt32(0)+1);if(JsonSerializer.Deserialize<MediaVectorUnit>(r.GetString(1))?.Page==page)old.Add(r.GetInt32(0));}
        foreach(int id in old){c.CommandText="DELETE FROM media_units WHERE path=$p AND ordinal=$n";c.Parameters.AddWithValue("$n",id);c.ExecuteNonQuery();c.Parameters.RemoveAt("$n");}
        foreach(var unit in units)
        {
            var vector=SemanticMath.Normalize(unit.Vector,SemanticModelContract.Dimension);byte[] bytes=new byte[SemanticModelContract.Dimension*sizeof(float)];Buffer.BlockCopy(vector,0,bytes,0,bytes.Length);
            c.CommandText="INSERT INTO media_units VALUES($p,$n,$v,$b)";c.Parameters.AddWithValue("$n",ordinal++);c.Parameters.AddWithValue("$v",JsonSerializer.Serialize(unit with{Vector=Array.Empty<float>()}));c.Parameters.AddWithValue("$b",bytes);c.ExecuteNonQuery();c.Parameters.RemoveAt("$n");c.Parameters.RemoveAt("$v");c.Parameters.RemoveAt("$b");
        }
        c.CommandText="INSERT INTO media_documents VALUES($p,$t,$r,$s,$b,$f,$c,$d) ON CONFLICT(path) DO UPDATE SET title=excluded.title,root=excluded.root,stamp=excluded.stamp,bytes=excluded.bytes,profile=excluded.profile,coverage=excluded.coverage,detail=excluded.detail";
        c.Parameters.Clear();c.Parameters.AddWithValue("$p",d.Path);c.Parameters.AddWithValue("$t",d.Title);c.Parameters.AddWithValue("$r",d.Root);c.Parameters.AddWithValue("$s",d.Stamp);c.Parameters.AddWithValue("$b",d.Bytes);c.Parameters.AddWithValue("$f",d.Profile);c.Parameters.AddWithValue("$c",d.Coverage);c.Parameters.AddWithValue("$d",d.Detail);c.ExecuteNonQuery();
        c.CommandText="INSERT INTO pdf_progress(path,stamp,bytes,profile,total,completed,processor) VALUES($p,$s,$b,$f,$total,$page,$processor) ON CONFLICT(path) DO UPDATE SET stamp=excluded.stamp,bytes=excluded.bytes,profile=excluded.profile,total=excluded.total,completed=excluded.completed,processor=excluded.processor";
        c.Parameters.Clear();c.Parameters.AddWithValue("$p",d.Path);c.Parameters.AddWithValue("$s",d.Stamp);c.Parameters.AddWithValue("$b",d.Bytes);c.Parameters.AddWithValue("$f",d.Profile);c.Parameters.AddWithValue("$total",total);c.Parameters.AddWithValue("$page",frontier);c.Parameters.AddWithValue("$processor",processor);c.ExecuteNonQuery();
        if(!current())throw new DerivedPublicationChangedException("El PDF cambió al confirmar la página.");DerivedRevision.Mark(db,tx,d.Path,d.RevisionEpoch);tx.Commit();InvalidateSearchCache();
    }
    public float[]? Cached(string key,string profile)
    {
        using var db=Open();using var c=db.CreateCommand();c.CommandText="SELECT vector FROM media_cache WHERE key=$k AND profile=$p";c.Parameters.AddWithValue("$k",key);c.Parameters.AddWithValue("$p",profile);
        if(c.ExecuteScalar() is not byte[] bytes||bytes.Length!=SemanticModelContract.Dimension*sizeof(float))return null;
        float[] v=new float[SemanticModelContract.Dimension];Buffer.BlockCopy(bytes,0,v,0,bytes.Length);return SemanticMath.Normalize(v,SemanticModelContract.Dimension);
    }
    public void Cache(string key,string profile,float[] vector)
        =>DerivedPersistenceHealth.Run(Health,ScoutComponent.PersistenceMediaCache,()=>CacheCore(key,profile,vector));
    void CacheCore(string key,string profile,float[] vector)
    {
        var v=SemanticMath.Normalize(vector,SemanticModelContract.Dimension);byte[] bytes=new byte[v.Length*sizeof(float)];Buffer.BlockCopy(v,0,bytes,0,bytes.Length);
        using var db=Open();using var tx=db.BeginTransaction();using var c=db.CreateCommand();c.Transaction=tx;c.CommandText="INSERT OR REPLACE INTO media_cache VALUES($k,$p,$v)";
        c.Parameters.AddWithValue("$k",key);c.Parameters.AddWithValue("$p",profile);c.Parameters.AddWithValue("$v",bytes);c.ExecuteNonQuery();
        // Keep at most 64 MiB of vector payloads in the reusable cache. Published
        // document units are independent and survive cache eviction.
        c.CommandText="DELETE FROM media_cache WHERE rowid IN (SELECT rowid FROM media_cache ORDER BY rowid DESC LIMIT -1 OFFSET 65536)";c.Parameters.Clear();c.ExecuteNonQuery();tx.Commit();
    }
    public void Publish(MediaDocumentState d,IReadOnlyList<MediaVectorUnit> units,Func<bool> current,PreparedSourceProof? proof=null)
        =>DerivedPersistenceHealth.Run(Health,ScoutComponent.PersistenceMediaImage,()=>PublishCore(d,units,current,proof));
    void PublishCore(MediaDocumentState d,IReadOnlyList<MediaVectorUnit> units,Func<bool> current,PreparedSourceProof? proof)
    {
        if(!current())throw new DerivedPublicationChangedException("El archivo cambió antes de publicar medios.");
        using var db=Open();using var tx=db.BeginTransaction();
        DerivedSourceProof.Persist(db,tx,new(d.Path,d.Title,d.Root,d.Stamp,d.Bytes,RevisionEpoch:d.RevisionEpoch),proof);
        using var c=db.CreateCommand();c.Transaction=tx;
        c.CommandText="DELETE FROM media_units WHERE path=$p; DELETE FROM pdf_progress WHERE path=$p; DELETE FROM pdf_ocr_pending WHERE path=$p; INSERT OR REPLACE INTO media_documents VALUES($p,$t,$r,$s,$b,$f,$c,$d)";
        c.Parameters.AddWithValue("$p",d.Path);c.Parameters.AddWithValue("$t",d.Title);c.Parameters.AddWithValue("$r",d.Root);c.Parameters.AddWithValue("$s",d.Stamp);c.Parameters.AddWithValue("$b",d.Bytes);c.Parameters.AddWithValue("$f",d.Profile);c.Parameters.AddWithValue("$c",d.Coverage);c.Parameters.AddWithValue("$d",d.Detail);c.ExecuteNonQuery();
        for(int n=0;n<units.Count;n++)
        {
            var vector=SemanticMath.Normalize(units[n].Vector,SemanticModelContract.Dimension);byte[] bytes=new byte[SemanticModelContract.Dimension*sizeof(float)];Buffer.BlockCopy(vector,0,bytes,0,bytes.Length);
            using var put=db.CreateCommand();put.Transaction=tx;put.CommandText="INSERT INTO media_units VALUES($p,$n,$v,$b)";put.Parameters.AddWithValue("$p",d.Path);put.Parameters.AddWithValue("$n",n);put.Parameters.AddWithValue("$v",JsonSerializer.Serialize(units[n] with{Vector=Array.Empty<float>()}));put.Parameters.AddWithValue("$b",bytes);put.ExecuteNonQuery();
        }
        if(!current())throw new DerivedPublicationChangedException("El archivo cambió durante publicación multimedia.");DerivedRevision.Mark(db,tx,d.Path,d.RevisionEpoch);tx.Commit();InvalidateSearchCache();
    }
    struct MediaPathScore
    {
        public string Path;
        public int BestOrdinal;
        public float BestScore;
        public int StrongSupportingUnits;
        public bool HasVisualMatch;
        public bool HasAudioOrTranscriptMatch;
        public int UnitCount;

        public readonly float EffectiveScore(MediaQueryIntent intent)
        {
            float score = BestScore;
            if (UnitCount > 1 && BestScore > 0.25f)
            {
                // Bounded multi-unit corroboration bonus: rewards videos/media where multiple frames
                // or both visual + audio/transcript channels match, while preserving the best timestamp ordinal.
                int extra = Math.Min(4, StrongSupportingUnits);
                float corroboration = extra * 0.015f + (HasVisualMatch && HasAudioOrTranscriptMatch ? 0.025f : 0f);
                score += Math.Min(0.06f, corroboration);
            }

            if (intent != MediaQueryIntent.None && BestScore > 0.15f)
            {
                bool modalityMatch = intent switch
                {
                    MediaQueryIntent.Video => MediaFormats.IsVideo(Path),
                    MediaQueryIntent.Audio => MediaFormats.IsAudio(Path),
                    MediaQueryIntent.Image => MediaFormats.IsImage(Path),
                    _ => false
                };
                if (modalityMatch)
                {
                    score += 0.03f;
                }
            }

            return Math.Clamp(score, -1f, 1f);
        }
    }

    /// <summary>Scores media units in a compact scan and materializes document metadata
    /// and JSON payloads only for ranked candidates needed to satisfy limit.</summary>
    public List<SemanticHit> Search(float[] query, string profile, string? root,
        Func<MediaDocumentState, bool> canAdmit, CancellationToken token,
        bool audioOnly = false, float[]? textQuery = null, int limit = 100,
        MediaQueryIntent mediaIntent = MediaQueryIntent.None)
    {
        ArgumentNullException.ThrowIfNull(canAdmit);
        if (limit <= 0)
        {
            return [];
        }

        query = SemanticMath.Normalize(query, SemanticModelContract.Dimension);
        using var db = Open();
        using var transaction = db.BeginTransaction(deferred: true);

        (string Path, int Ordinal, float Score)[] ranked;
        var snapshot = TryGetOrBuildSearchSnapshot(db, transaction, profile, token);
        if (snapshot is not null)
        {
            int docCount = snapshot.Paths.Length;
            var scores = new MediaPathScore[docCount];
            var hasEntry = new bool[docCount];
            int hitDocs = 0;

            for (int u = 0; u < snapshot.UnitCount; u++)
            {
                if ((u & 255) == 0) token.ThrowIfCancellationRequested();
                var ch = snapshot.Channels[u];
                if (audioOnly && ch is not (MediaChannelKind.AudioNative or MediaChannelKind.TranscriptText))
                {
                    continue;
                }

                int docIdx = snapshot.DocIndices[u];
                if (root is not null && !string.Equals(snapshot.Roots[docIdx], root, StringComparison.Ordinal))
                {
                    continue;
                }

                float[] activeQuery = textQuery is not null && ch is MediaChannelKind.PdfText or MediaChannelKind.TranscriptText
                    ? textQuery
                    : query;
                float score = SemanticMath.DotSpan(activeQuery, snapshot.Vectors.AsSpan(u * SemanticModelContract.Dimension, SemanticModelContract.Dimension));
                bool isVisual = ch == MediaChannelKind.Visual;
                bool isAudioOrTranscript = ch is MediaChannelKind.AudioNative or MediaChannelKind.TranscriptText;

                if (!hasEntry[docIdx])
                {
                    hasEntry[docIdx] = true;
                    hitDocs++;
                    scores[docIdx] = new MediaPathScore
                    {
                        Path = snapshot.Paths[docIdx],
                        BestOrdinal = snapshot.Ordinals[u],
                        BestScore = score,
                        UnitCount = 1,
                        HasVisualMatch = isVisual && score > 0.25f,
                        HasAudioOrTranscriptMatch = isAudioOrTranscript && score > 0.25f
                    };
                }
                else
                {
                    ref var entry = ref scores[docIdx];
                    entry.UnitCount++;
                    if (isVisual && score > 0.25f) entry.HasVisualMatch = true;
                    if (isAudioOrTranscript && score > 0.25f) entry.HasAudioOrTranscriptMatch = true;

                    if (score > entry.BestScore)
                    {
                        if (entry.BestScore > 0.25f && entry.BestScore >= 0.80f * score)
                        {
                            entry.StrongSupportingUnits++;
                        }
                        entry.BestScore = score;
                        entry.BestOrdinal = snapshot.Ordinals[u];
                    }
                    else if (score > 0.25f && score >= 0.80f * entry.BestScore)
                    {
                        entry.StrongSupportingUnits++;
                    }
                }
            }

            if (hitDocs == 0)
            {
                transaction.Commit();
                return [];
            }

            var list = new List<(string Path, int Ordinal, float Score)>(hitDocs);
            for (int d = 0; d < docCount; d++)
            {
                if (hasEntry[d])
                {
                    list.Add((scores[d].Path, scores[d].BestOrdinal, scores[d].EffectiveScore(mediaIntent)));
                }
            }
            list.Sort(static (a, b) =>
            {
                int cmp = b.Score.CompareTo(a.Score);
                return cmp != 0 ? cmp : StringComparer.OrdinalIgnoreCase.Compare(a.Path, b.Path);
            });
            ranked = list.ToArray();
        }
        else
        {
            using var command = db.CreateCommand();
            command.Transaction = transaction;
            string audioFilter = audioOnly ? " AND json_extract(u.payload,'$.Channel') IN ('audio_native','transcript_text')" : "";
            command.CommandText = $"""
                SELECT d.path, u.ordinal, u.vector, json_extract(u.payload,'$.Channel')
                FROM media_documents d
                JOIN media_units u ON d.path = u.path
                WHERE d.profile = $p AND ($r IS NULL OR d.root = $r){audioFilter}
                """;
            command.Parameters.AddWithValue("$p", profile);
            command.Parameters.AddWithValue("$r", (object?)root ?? DBNull.Value);

            var best = new Dictionary<string, MediaPathScore>(StringComparer.OrdinalIgnoreCase);
            using (var registration = token.Register(command.Cancel))
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    token.ThrowIfCancellationRequested();
                    var bytes = (byte[])reader.GetValue(2);
                    if (bytes.Length != SemanticModelContract.Dimension * sizeof(float))
                    {
                        throw new InvalidDataException("Dimensión multimedia inválida.");
                    }

                    var vector = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(bytes.AsSpan());
                    string channel = reader.IsDBNull(3) ? "" : reader.GetString(3);
                    float[] activeQuery = query;
                    if (textQuery is not null && channel is "pdf_text" or "pdf_ocr" or "transcript_text")
                    {
                        activeQuery = textQuery;
                    }

                    float score = SemanticMath.DotSpan(activeQuery, vector);
                    string path = reader.GetString(0);
                    int ordinal = reader.GetInt32(1);
                    bool isVisual = channel is "video_frame" or "image_visual" or "pdf_visual";
                    bool isAudioOrTranscript = channel is "audio_native" or "transcript_text";

                    if (!best.TryGetValue(path, out var entry))
                    {
                        entry = new MediaPathScore
                        {
                            Path = path,
                            BestOrdinal = ordinal,
                            BestScore = score,
                            UnitCount = 1,
                            HasVisualMatch = isVisual && score > 0.25f,
                            HasAudioOrTranscriptMatch = isAudioOrTranscript && score > 0.25f
                        };
                    }
                    else
                    {
                        entry.UnitCount++;
                        if (isVisual && score > 0.25f) entry.HasVisualMatch = true;
                        if (isAudioOrTranscript && score > 0.25f) entry.HasAudioOrTranscriptMatch = true;

                        if (score > entry.BestScore)
                        {
                            if (entry.BestScore > 0.25f && entry.BestScore >= 0.80f * score)
                            {
                                entry.StrongSupportingUnits++;
                            }
                            entry.BestScore = score;
                            entry.BestOrdinal = ordinal;
                        }
                        else if (score > 0.25f && score >= 0.80f * entry.BestScore)
                        {
                            entry.StrongSupportingUnits++;
                        }
                    }

                    best[path] = entry;
                }
            }

            if (best.Count == 0)
            {
                transaction.Commit();
                return [];
            }

            ranked = best.Values
                .Select(x => (x.Path, Ordinal: x.BestOrdinal, Score: x.EffectiveScore(mediaIntent)))
                .OrderByDescending(x => x.Score)
                .ThenBy(x => x.Path, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        var results = new List<SemanticHit>();
        int rankedIndex = 0;
        while (results.Count < limit && rankedIndex < ranked.Length)
        {
            token.ThrowIfCancellationRequested();
            int remaining = limit - results.Count;
            int batchCount = Math.Min(Math.Min(remaining, DetailsBatchSize), ranked.Length - rankedIndex);
            using var details = db.CreateCommand();
            details.Transaction = transaction;
            using var detailsCancel = token.Register(details.Cancel);
            var values = new StringBuilder(batchCount * 18);
            for (int i = 0; i < batchCount; i++)
            {
                if (i > 0)
                {
                    values.Append(',');
                }
                values.Append('(').Append(i).Append(",$p").Append(i).Append(",$o").Append(i).Append(')');
                var match = ranked[rankedIndex + i];
                details.Parameters.AddWithValue("$p" + i, match.Path);
                details.Parameters.AddWithValue("$o" + i, match.Ordinal);
            }
            details.Parameters.AddWithValue("$prof", profile);
            details.CommandText =
                "WITH wanted(idx,path,ordinal) AS (VALUES " + values + ") "
                + "SELECT w.idx, d.title, d.root, d.stamp, d.bytes, d.profile, d.coverage, d.detail, coalesce(e.epoch, 0), u.payload "
                + "FROM wanted w "
                + "JOIN media_documents d ON d.path = w.path AND d.profile = $prof "
                + "JOIN media_units u ON u.path = d.path AND u.ordinal = w.ordinal "
                + "LEFT JOIN derived_revision e ON e.path = d.path";

            var rowsByIndex = new (MediaDocumentState Document, string Payload)?[batchCount];
            using (var dr = details.ExecuteReader())
            {
                while (dr.Read())
                {
                    token.ThrowIfCancellationRequested();
                    int idx = dr.GetInt32(0);
                    if (rowsByIndex[idx] is not null)
                    {
                        continue;
                    }
                    var match = ranked[rankedIndex + idx];
                    var document = new MediaDocumentState(
                        match.Path,
                        dr.GetString(1),
                        dr.GetString(2),
                        dr.GetInt64(3),
                        dr.GetInt64(4),
                        dr.GetString(5),
                        dr.GetString(6),
                        dr.GetString(7),
                        dr.GetInt32(8));
                    rowsByIndex[idx] = (document, dr.GetString(9));
                }
            }

            for (int i = 0; i < batchCount && results.Count < limit; i++)
            {
                token.ThrowIfCancellationRequested();
                if (rowsByIndex[i] is not { } row)
                {
                    continue;
                }
                if (!canAdmit(row.Document))
                {
                    continue;
                }

                var unit = JsonSerializer.Deserialize<MediaVectorUnit>(row.Payload)
                    ?? throw new InvalidDataException("Unidad multimedia inválida.");
                var match = ranked[rankedIndex + i];
                results.Add(new SemanticHit(new Hit(row.Document.Title, row.Document.Path,
                    System.IO.Path.GetFileName(row.Document.Root),
                    Label(unit) + ScoutLocalization.Text(UiStrings.MediaCoverage, "es-MX") + $"{row.Document.Coverage} · {row.Document.Detail}",
                    HitKinds.File)
                {
                    Media = new MediaEvidence(unit.Channel, 0, 0, unit.Page,
                        unit.StartSeconds, unit.EndSeconds, Region: unit.Region),
                    StampUtcTicks = row.Document.Stamp
                }, match.Score));
            }
            rankedIndex += batchCount;
        }
        transaction.Commit();
        return results;
    }
    // The preview keeps the Spanish label and " · cobertura " separator: Scout.App parses and localizes it.
    static string Label(MediaVectorUnit unit)=>MediaChannels.Label(unit.Channel,unit.Page,unit.StartSeconds,unit.EndSeconds,"es-MX");

    const int PruneDeleteBatchSize = 64;

    /// <summary>One bounded, cursor-resumable page of the reconciliation "media sidecar paths ⊆ catalog".
    /// Removes orphaned rows across all path-keyed multimodal tables when a file is no longer in
    /// the catalog, without touching the content-addressed <c>media_cache</c>.</summary>
    public (int Inspected, int Pruned, bool Complete) PruneAbsentPaths(
        Func<IReadOnlyCollection<string>, IReadOnlySet<string>> cataloged,
        int limit = 256,
        int maxDelete = 256,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(cataloged);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxDelete, 1);
        token.ThrowIfCancellationRequested();

        const string Sweep = "absent-paths";
        using var db = Open();
        string after;
        using (var cur = db.CreateCommand())
        {
            cur.CommandText = "SELECT after FROM media_prune_cursor WHERE sweep=$sweep";
            cur.Parameters.AddWithValue("$sweep", Sweep);
            after = cur.ExecuteScalar() as string ?? "";
        }

        // Indexed range seeks on every path-keyed table outside any write transaction.
        var merged = new SortedSet<string>(AsciiNoCaseComparer.Instance);
        string[] queries =
        [
            "SELECT path FROM media_documents WHERE path>$after ORDER BY path LIMIT $limit",
            "SELECT path FROM pdf_progress WHERE path>$after ORDER BY path LIMIT $limit",
            "SELECT path FROM media_timeline WHERE path>$after ORDER BY path LIMIT $limit",
            "SELECT DISTINCT path FROM media_units WHERE path>$after ORDER BY path LIMIT $limit",
            "SELECT DISTINCT path FROM pdf_ocr_pending WHERE path>$after ORDER BY path LIMIT $limit",
            "SELECT path FROM derived_revision WHERE path>$after ORDER BY path LIMIT $limit",
            "SELECT path FROM derived_source_proof WHERE path>$after ORDER BY path LIMIT $limit",
        ];
        foreach (string sql in queries)
        {
            token.ThrowIfCancellationRequested();
            using var cmd = db.CreateCommand();
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("$after", after);
            cmd.Parameters.AddWithValue("$limit", limit);
            using var reg = token.Register(cmd.Cancel);
            using var rows = cmd.ExecuteReader();
            while (rows.Read())
            {
                if (!rows.IsDBNull(0))
                {
                    merged.Add(rows.GetString(0));
                }
            }
        }

        var page = new List<string>(Math.Min(limit, merged.Count));
        foreach (string candidate in merged)
        {
            if (page.Count >= limit) break;
            page.Add(candidate);
        }

        var presentRaw = page.Count == 0 ? new HashSet<string>() : cataloged(page);
        var present = new HashSet<string>(presentRaw, StringComparer.OrdinalIgnoreCase);

        var toDelete = new List<string>();
        int processed = 0;
        foreach (string candidate in page)
        {
            token.ThrowIfCancellationRequested();
            if (toDelete.Count >= maxDelete) break;
            processed++;
            if (present.Contains(candidate)) continue;
            toDelete.Add(candidate);
        }

        int pruned = 0;
        foreach (var batch in toDelete.Chunk(PruneDeleteBatchSize))
        {
            token.ThrowIfCancellationRequested();
            using var tx = db.BeginTransaction();
            using var del = db.CreateCommand();
            del.Transaction = tx;
            del.CommandText = """
                DELETE FROM media_units WHERE path=$p;
                DELETE FROM pdf_progress WHERE path=$p;
                DELETE FROM media_timeline WHERE path=$p;
                DELETE FROM pdf_ocr_pending WHERE path=$p;
                DELETE FROM derived_revision WHERE path=$p;
                DELETE FROM derived_source_proof WHERE path=$p;
                DELETE FROM media_documents WHERE path=$p;
                """;
            var p = del.Parameters.Add("$p", SqliteType.Text);
            foreach (string path in batch)
            {
                token.ThrowIfCancellationRequested();
                p.Value = path;
                if (del.ExecuteNonQuery() > 0)
                {
                    pruned++;
                }
            }
            tx.Commit();
            InvalidateSearchCache();
        }

        bool complete = processed == page.Count && merged.Count < limit;
        string nextAfter = complete || processed == 0 ? "" : page[processed - 1];
        using (var saveCursor = db.CreateCommand())
        {
            saveCursor.CommandText = "INSERT INTO media_prune_cursor(sweep,after) VALUES($sweep,$after) ON CONFLICT(sweep) DO UPDATE SET after=excluded.after";
            saveCursor.Parameters.AddWithValue("$sweep", Sweep);
            saveCursor.Parameters.AddWithValue("$after", nextAfter);
            saveCursor.ExecuteNonQuery();
        }

        return (processed, pruned, complete);
    }

    sealed class AsciiNoCaseComparer : IComparer<string>
    {
        public static readonly AsciiNoCaseComparer Instance = new();
        static char Fold(char c) => c is >= 'A' and <= 'Z' ? (char)(c + 32) : c;
        public int Compare(string? x, string? y)
        {
            if (ReferenceEquals(x, y)) return 0;
            if (x is null) return -1;
            if (y is null) return 1;
            int len = Math.Min(x.Length, y.Length);
            for (int i = 0; i < len; i++)
            {
                int cmp = Fold(x[i]).CompareTo(Fold(y[i]));
                if (cmp != 0) return cmp;
            }
            return x.Length.CompareTo(y.Length);
        }
    }
}

public sealed partial class IndexStore
{
    public List<IndexedDocument> MediaDocuments()
    {
        using var db=Open();using var c=db.CreateCommand();c.CommandText="SELECT path,name,root,stamp,bytes,content_epoch FROM files ORDER BY root,name";
        var result=new List<IndexedDocument>();using var r=c.ExecuteReader();while(r.Read()){string path=r.GetString(0);if(MediaFormats.IsImage(path)||MediaFormats.IsAudioVideo(path)||System.IO.Path.GetExtension(path).Equals(".pdf",StringComparison.OrdinalIgnoreCase))result.Add(new(path,r.GetString(1),r.GetString(2),r.GetInt64(3),r.GetInt64(4),RevisionEpoch:r.GetInt32(5)));}return result;
    }
    public bool IsMediaCurrent(IndexedDocument document)
    {
        using var db = Open();
        return IsMediaCurrent(db, document);
    }

    /// <summary>Verifies access policy, catalog revision, and physical file identity
    /// in a single SQLite lookup on the caller's open connection.</summary>
    internal bool IsMediaCurrent(SqliteConnection db, IndexedDocument document)
    {
        using var c = db.CreateCommand();
        c.CommandText = """
            SELECT f.root, f.stamp, f.bytes, f.content_epoch, i.native_id, i.created, v.native_serial
            FROM files f
            LEFT JOIN catalog_location l ON l.path = f.path
            LEFT JOIN catalog_instance i ON i.id = l.file_id
            LEFT JOIN catalog_volume v ON v.id = i.volume_id
            WHERE f.path = $p
            """;
        c.Parameters.AddWithValue("$p", document.Path);
        using var r = c.ExecuteReader();
        if (!r.Read())
        {
            return false;
        }

        string root = r.GetString(0);
        if (!CanAccessPath(document.Path, root))
        {
            return false;
        }

        if (r.GetInt64(1) != document.Stamp || r.GetInt64(2) != document.Bytes || r.GetInt64(3) != document.RevisionEpoch)
        {
            return false;
        }

        string? nativeId = r.IsDBNull(4) ? null : r.GetString(4);
        long created = nativeId is null ? 0 : r.GetInt64(5);
        string? nativeSerial = nativeId is null || r.IsDBNull(6) ? null : r.GetString(6);
        return IsObservedFileCurrent(document.Path, document.Stamp, document.Bytes, nativeId, created, nativeSerial);
    }
}
