using Microsoft.Data.Sqlite;
namespace Scout.Core;
public record IndexedDocument(string Path,string Title,string Root,long Stamp,long Bytes,int Characters=0);
public record SemanticHit(Hit Hit,float Score);
public static class SemanticMath
{
    public static IReadOnlyList<string> Chunks(string text,int size=3000,int overlap=350)
    {
        if(size<=overlap || overlap<0)throw new ArgumentException("Invalid chunk configuration");
        var chunks=new List<string>();
        for(int offset=0;offset<text.Length;offset+=size-overlap)
        {var length=Math.Min(size,text.Length-offset);chunks.Add(text.Substring(offset,length));if(offset+length==text.Length)break;}
        return chunks;
    }
    public static float[] Normalize(float[] vector,int dimension)
    {
        if(vector.Length!=dimension || vector.Any(v=>!float.IsFinite(v)))throw new ArgumentException("Dimensión o valores de vector inválidos.");
        var norm=Math.Sqrt(vector.Sum(v=>(double)v*v));if(norm<1e-12)throw new ArgumentException("Vector nulo.");
        return vector.Select(v=>(float)(v/norm)).ToArray();
    }
    public static float Dot(float[] a,float[] b)
    {if(a.Length!=b.Length)throw new ArgumentException("Dimensiones incompatibles.");double score=0;for(int i=0;i<a.Length;i++)score+=(double)a[i]*b[i];return (float)score;}
}
public sealed class SemanticStore
{
    readonly string database;
    public SemanticStore(string path)
    {
        database=path;Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!);
        using var db=Open();using var c=db.CreateCommand();
        c.CommandText="""
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS semantic_pending(path TEXT COLLATE NOCASE,signature TEXT,profile TEXT,ordinal INTEGER,vector BLOB,PRIMARY KEY(path,signature,profile,ordinal));
            CREATE TABLE IF NOT EXISTS semantic_documents(path TEXT PRIMARY KEY COLLATE NOCASE,title TEXT,root TEXT,signature TEXT,profile TEXT);
            CREATE TABLE IF NOT EXISTS semantic_chunks(path TEXT,ordinal INTEGER,text TEXT,vector BLOB,PRIMARY KEY(path,ordinal),FOREIGN KEY(path) REFERENCES semantic_documents(path) ON DELETE CASCADE);
            """;c.ExecuteNonQuery();
    }
    SqliteConnection Open(){var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=database,ForeignKeys=true,DefaultTimeout=10}.ToString());db.Open();return db;}
    public bool Current(IndexedDocument doc,string profile)
    {using var db=Open();using var c=db.CreateCommand();c.CommandText="SELECT signature FROM semantic_documents WHERE path=$p AND profile=$profile";c.Parameters.AddWithValue("$p",doc.Path);c.Parameters.AddWithValue("$profile",profile);return c.ExecuteScalar() as string==Signature(doc);}
    public HashSet<string> CurrentPaths(IEnumerable<IndexedDocument> documents,string profile)
    {
        var live=documents.ToDictionary(d=>d.Path,Signature,StringComparer.OrdinalIgnoreCase);var result=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var db=Open();using var c=db.CreateCommand();c.CommandText="SELECT path,signature FROM semantic_documents WHERE profile=$profile";c.Parameters.AddWithValue("$profile",profile);using var rows=c.ExecuteReader();
        while(rows.Read())if(live.TryGetValue(rows.GetString(0),out var signature)&&signature==rows.GetString(1))result.Add(rows.GetString(0));return result;
    }
    public int PendingCount(IEnumerable<IndexedDocument> documents,string profile,int dimension)
    {
        var signatures=documents.ToDictionary(d=>d.Path,Signature,StringComparer.OrdinalIgnoreCase);int total=0;
        using var db=Open();using var c=db.CreateCommand();c.CommandText="SELECT path,signature,count(*) FROM semantic_pending WHERE profile=$profile AND length(vector)=$bytes GROUP BY path,signature";
        c.Parameters.AddWithValue("$profile",profile);c.Parameters.AddWithValue("$bytes",dimension*4);using var r=c.ExecuteReader();
        while(r.Read())if(signatures.TryGetValue(r.GetString(0),out var signature)&&signature==r.GetString(1))total+=r.GetInt32(2);return total;
    }
    public (int Documents,long Chunks,long Pending) State()
    {
        using var db=Open();using var c=db.CreateCommand();c.CommandText="SELECT (SELECT count(*) FROM semantic_documents),(SELECT count(*) FROM semantic_chunks),(SELECT count(*) FROM semantic_pending)";using var r=c.ExecuteReader();r.Read();return(r.GetInt32(0),r.GetInt64(1),r.GetInt64(2));
    }
    static string Signature(IndexedDocument doc)=>$"{doc.Stamp}:{doc.Bytes}:{doc.Title}:{doc.Root}";
    public void Put(IndexedDocument doc,string profile,IReadOnlyList<string> chunks,IReadOnlyList<float[]> vectors,int dimension)
    {
        if(chunks.Count!=vectors.Count)throw new ArgumentException("Cantidad de vectores incorrecta.");
        var normalized=vectors.Select(v=>SemanticMath.Normalize(v,dimension)).ToArray();
        using var db=Open();using var tx=db.BeginTransaction();
        using(var c=db.CreateCommand()){c.Transaction=tx;c.CommandText="DELETE FROM semantic_documents WHERE path=$p";c.Parameters.AddWithValue("$p",doc.Path);c.ExecuteNonQuery();}
        using(var c=db.CreateCommand())
        {c.Transaction=tx;c.CommandText="INSERT INTO semantic_documents VALUES($p,$t,$r,$s,$profile)";c.Parameters.AddWithValue("$p",doc.Path);c.Parameters.AddWithValue("$t",doc.Title);c.Parameters.AddWithValue("$r",doc.Root);c.Parameters.AddWithValue("$s",Signature(doc));c.Parameters.AddWithValue("$profile",profile);c.ExecuteNonQuery();}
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
    public Dictionary<int,float[]> Pending(IndexedDocument doc,string profile,int dimension)
    {
        using var db=Open();using var c=db.CreateCommand();c.CommandText="SELECT ordinal,vector FROM semantic_pending WHERE path=$p AND signature=$s AND profile=$profile";c.Parameters.AddWithValue("$p",doc.Path);c.Parameters.AddWithValue("$s",Signature(doc));c.Parameters.AddWithValue("$profile",profile);using var r=c.ExecuteReader();var result=new Dictionary<int,float[]>();
        while(r.Read()){var bytes=(byte[])r.GetValue(1);if(bytes.Length!=dimension*4)continue;var vector=new float[dimension];Buffer.BlockCopy(bytes,0,vector,0,bytes.Length);result[r.GetInt32(0)]=SemanticMath.Normalize(vector,dimension);}return result;
    }
    // Reuse only exact model input: title and chunk text must both match. A changed
    // file signature alone does not invalidate the embeddings of unchanged chunks.
    public Dictionary<string,float[]> Reusable(IndexedDocument doc,string profile,int dimension)
    {
        var result=new Dictionary<string,float[]>(StringComparer.Ordinal);
        using var db=Open();using var c=db.CreateCommand();
        c.CommandText="SELECT c.text,c.vector FROM semantic_chunks c JOIN semantic_documents d ON c.path=d.path WHERE d.path=$p AND d.title=$title AND d.profile=$profile AND length(c.vector)=$bytes";
        c.Parameters.AddWithValue("$p",doc.Path);c.Parameters.AddWithValue("$title",doc.Title);c.Parameters.AddWithValue("$profile",profile);c.Parameters.AddWithValue("$bytes",dimension*4);
        using var r=c.ExecuteReader();while(r.Read())
        {var bytes=(byte[])r.GetValue(1);var vector=new float[dimension];Buffer.BlockCopy(bytes,0,vector,0,bytes.Length);try{result.TryAdd(r.GetString(0),SemanticMath.Normalize(vector,dimension));}catch(ArgumentException){/* Ignore invalid historical data; regenerate it. */}}
        return result;
    }
    public void SavePending(IndexedDocument doc,string profile,int start,IReadOnlyList<float[]> vectors,int dimension)
    {
        var normalized=vectors.Select(v=>SemanticMath.Normalize(v,dimension)).ToArray();using var db=Open();using var tx=db.BeginTransaction();
        using var c=db.CreateCommand();c.Transaction=tx;c.CommandText="INSERT OR REPLACE INTO semantic_pending VALUES($p,$s,$profile,$i,$v)";
        c.Parameters.AddWithValue("$p",doc.Path);c.Parameters.AddWithValue("$s",Signature(doc));c.Parameters.AddWithValue("$profile",profile);c.Parameters.Add("$i",SqliteType.Integer);c.Parameters.Add("$v",SqliteType.Blob);c.Prepare();
        for(int i=0;i<normalized.Length;i++){var bytes=new byte[dimension*4];Buffer.BlockCopy(normalized[i],0,bytes,0,bytes.Length);c.Parameters["$i"].Value=start+i;c.Parameters["$v"].Value=bytes;c.ExecuteNonQuery();}tx.Commit();
    }
    public void ClearPending(string path){using var db=Open();using var c=db.CreateCommand();c.CommandText="DELETE FROM semantic_pending WHERE path=$p";c.Parameters.AddWithValue("$p",path);c.ExecuteNonQuery();}
    public void Reconcile(IEnumerable<IndexedDocument> live)
    {
        var documents=live.ToDictionary(d=>d.Path,StringComparer.OrdinalIgnoreCase);var paths=documents.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        using var db=Open();var removed=new List<string>();
        using(var c=db.CreateCommand()){c.CommandText="SELECT path FROM semantic_documents";using var r=c.ExecuteReader();while(r.Read())if(!paths.Contains(r.GetString(0)))removed.Add(r.GetString(0));}
        var stalePending=new List<(string Path,string Signature)>();
        using(var c=db.CreateCommand()){c.CommandText="SELECT DISTINCT path,signature FROM semantic_pending";using var r=c.ExecuteReader();while(r.Read()){var path=r.GetString(0);var signature=r.GetString(1);if(!documents.TryGetValue(path,out var doc)||signature!=Signature(doc))stalePending.Add((path,signature));}}
        using var tx=db.BeginTransaction();foreach(var pending in stalePending){using var c=db.CreateCommand();c.Transaction=tx;c.CommandText="DELETE FROM semantic_pending WHERE path=$p AND signature=$s";c.Parameters.AddWithValue("$p",pending.Path);c.Parameters.AddWithValue("$s",pending.Signature);c.ExecuteNonQuery();}foreach(var path in removed){using var c=db.CreateCommand();c.Transaction=tx;c.CommandText="DELETE FROM semantic_documents WHERE path=$p";c.Parameters.AddWithValue("$p",path);c.ExecuteNonQuery();}tx.Commit();
    }
    public int Count(){using var db=Open();using var c=db.CreateCommand();c.CommandText="SELECT count(*) FROM semantic_documents";return Convert.ToInt32(c.ExecuteScalar());}
    public List<SemanticHit> Search(float[] query,string profile,int dimension,string? root,CancellationToken token)
    {
        query=SemanticMath.Normalize(query,dimension);
        var best=new Dictionary<string,(float Score,int Ordinal)>(StringComparer.OrdinalIgnoreCase);
        using var db=Open();
        using(var c=db.CreateCommand())
        {
            // Do not transfer every document body or allocate a float[] per row.
            // Fetch excerpts only for the final twenty winning documents.
            c.CommandText="SELECT d.path,c.ordinal,c.vector FROM semantic_documents d JOIN semantic_chunks c ON d.path=c.path WHERE d.profile=$profile AND ($root IS NULL OR d.root=$root)";
            c.Parameters.AddWithValue("$profile",profile);c.Parameters.AddWithValue("$root",(object?)root??DBNull.Value);
            var vector=new float[dimension];var bytes=new byte[dimension*sizeof(float)];using var r=c.ExecuteReader();
            while(r.Read())
            {
                token.ThrowIfCancellationRequested();if(r.GetBytes(2,0,null,0,0)!=bytes.Length)continue;
                r.GetBytes(2,0,bytes,0,bytes.Length);
                Buffer.BlockCopy(bytes,0,vector,0,bytes.Length);var score=SemanticMath.Dot(query,vector);
                var path=r.GetString(0);if(!float.IsFinite(score))continue;
                if(!best.TryGetValue(path,out var previous)||score>previous.Score)best[path]=(score,r.GetInt32(1));
            }
        }
        var hits=new List<SemanticHit>();using var details=db.CreateCommand();
        details.CommandText="SELECT d.title,d.root,c.text FROM semantic_documents d JOIN semantic_chunks c ON d.path=c.path WHERE d.path=$p AND c.ordinal=$ordinal";
        details.Parameters.Add("$p",SqliteType.Text);details.Parameters.Add("$ordinal",SqliteType.Integer);details.Prepare();
        foreach(var match in best.OrderByDescending(h=>h.Value.Score).Take(20))
        {
            token.ThrowIfCancellationRequested();details.Parameters["$p"].Value=match.Key;details.Parameters["$ordinal"].Value=match.Value.Ordinal;
            using var r=details.ExecuteReader();if(r.Read())hits.Add(new(new(r.GetString(0),match.Key,System.IO.Path.GetFileName(r.GetString(1)),r.GetString(2),"Archivo"),match.Value.Score));
        }
        return hits;
    }
}
