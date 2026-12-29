using Microsoft.Data.Sqlite;
using System.Runtime.InteropServices;
namespace Scout.Core;

/// <summary>A document whose name still has no vector. <see cref="Input"/> is the exact text the model reads.</summary>
public sealed record SemanticNameWork(string Path,string Signature,string Input);

/// <summary>One more vector per document, made from its file name and how its text begins. The vectors of the chunks
/// know nothing about the name, so «acta de nacimiento» could miss a scan called that way. It lives in its own table:
/// adding it leaves the chunks, their vectors and the search revision untouched, and an index without it works as before.</summary>
public sealed partial class SemanticStore
{
    const int NameFormat=1,NameTextCharacters=300,NameTitleCharacters=160;
    NameVectors? nameVectors;

    sealed class NameVectors(string identity,long revision,string profile,int dimension,Dictionary<string,int> rows,float[] vectors)
    {
        object? mapped;int[] map=[];
        public int Count=>rows.Count;
        public bool Matches(string id,long rev,string p,int d)=>identity==id&&revision==rev&&profile==p&&dimension==d;
        public float[] Score(float[] query)
        {
            var scores=new float[Count];
            for(int start=0;start<Count;start+=BlockRows)
            {
                int count=Math.Min(BlockRows,Count-start);var block=vectors.AsSpan(start*dimension,count*dimension);
                if(NativeIdentity.TryScoreBlock(block,query,count,dimension,scores.AsSpan(start,count)))continue;
                for(int i=0;i<count;i++)scores[start+i]=SemanticMath.DotSpan(query,block.Slice(i*dimension,dimension));
            }
            return scores;
        }
        public int Row(string path)=>rows.TryGetValue(path,out int row)?row:-1;
        /// <summary>The row of each document of a snapshot, worked out once per snapshot instead of once per query.</summary>
        public int[] Map(object snapshot,int count,Func<int,string> path)
        {
            if(ReferenceEquals(mapped,snapshot)&&map.Length==count)return map;
            var fresh=new int[count];for(int i=0;i<count;i++)fresh[i]=Row(path(i));
            mapped=snapshot;map=fresh;return fresh;
        }
    }

    /// <summary>The names scored for one query. A document is worth its best chunk or its name, whichever is closer;
    /// the text shown is still the one of its best chunk.</summary>
    sealed class NameScores(NameVectors names,float[] scores)
    {
        public float Best(string path,float score)=>Best(names.Row(path),score);
        public int[] Map(object snapshot,int count,Func<int,string> path)=>names.Map(snapshot,count,path);
        public float Best(int row,float score)=>row>=0&&float.IsFinite(scores[row])&&scores[row]>score?scores[row]:score;
        public void Lift(List<(string Path,float Score,int Ordinal)> documents)
        {
            for(int i=0;i<documents.Count;i++)documents[i]=documents[i] with{Score=Best(documents[i].Path,documents[i].Score)};
        }
    }

    static void InitializeNames(SqliteCommand command)
    {
        // The cascade drops the vector whenever its document is replaced, moved or removed.
        command.CommandText="""
            CREATE TABLE IF NOT EXISTS semantic_names(path TEXT PRIMARY KEY COLLATE NOCASE,format INTEGER NOT NULL,vector BLOB NOT NULL,FOREIGN KEY(path) REFERENCES semantic_documents(path) ON DELETE CASCADE);
            CREATE TABLE IF NOT EXISTS semantic_names_revision(singleton INTEGER PRIMARY KEY CHECK(singleton=1),identity TEXT NOT NULL,revision INTEGER NOT NULL);
            INSERT OR IGNORE INTO semantic_names_revision VALUES(1,hex(randomblob(16)),0);
            """;command.ExecuteNonQuery();
        foreach(var operation in new[]{"INSERT","UPDATE","DELETE"})
        {
            command.CommandText=$"CREATE TRIGGER IF NOT EXISTS scout_names_{operation} AFTER {operation} ON semantic_names BEGIN UPDATE semantic_names_revision SET revision=revision+1 WHERE singleton=1; END";
            command.ExecuteNonQuery();
        }
    }

    /// <summary>What the model reads for a name: «Acta_de-nacimiento.pdf» reads as «Acta de nacimiento».</summary>
    public static string NameInput(string path,string text)
    {
        string file=path[(path.LastIndexOfAny(['\\','/'])+1)..];
        int dot=file.LastIndexOf('.');if(dot>0)file=file[..dot];
        string title=string.Join(' ',file.Split([' ','_','-'],StringSplitOptions.RemoveEmptyEntries));
        if(title.Length==0)title=file;
        return "title: "+Start(title,NameTitleCharacters)+" | text: "+Start(text,NameTextCharacters);
        static string Start(string value,int length)
        {
            if(value.Length<=length)return value;
            return char.IsHighSurrogate(value[length-1])?value[..(length-1)]:value[..length];
        }
    }

    const string NameMissing=" d.profile=$profile AND NOT EXISTS(SELECT 1 FROM semantic_names n WHERE n.path=d.path AND n.format=$format AND length(n.vector)=$bytes)";
    static void NameParameters(SqliteCommand command,string profile,int dimension)
    {
        command.Parameters.AddWithValue("$profile",profile);command.Parameters.AddWithValue("$format",NameFormat);
        command.Parameters.AddWithValue("$bytes",checked(dimension*sizeof(float)));
    }

    public int UnnamedCount(string profile,int dimension)
    {
        using var db=Open();using var c=db.CreateCommand();NameParameters(c,profile,dimension);
        c.CommandText="SELECT count(*) FROM semantic_documents d JOIN semantic_chunks c ON c.path=d.path AND c.ordinal=0 WHERE"+NameMissing;
        return Convert.ToInt32(c.ExecuteScalar());
    }

    /// <summary>The next documents without a name vector, in path order after <paramref name="after"/>, so that one that
    /// cannot be saved is not asked for again and again in the same pass.</summary>
    public IReadOnlyList<SemanticNameWork> Unnamed(string profile,int dimension,string after,int limit)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit,1);
        using var db=Open();using var c=db.CreateCommand();NameParameters(c,profile,dimension);
        c.Parameters.AddWithValue("$after",after);c.Parameters.AddWithValue("$limit",limit);c.Parameters.AddWithValue("$characters",NameTextCharacters);
        c.CommandText="SELECT d.path,d.signature,substr(c.text,1,$characters) FROM semantic_documents d JOIN semantic_chunks c ON c.path=d.path AND c.ordinal=0 WHERE d.path>$after AND"+NameMissing+" ORDER BY d.path COLLATE NOCASE LIMIT $limit";
        var result=new List<SemanticNameWork>(limit);using var rows=c.ExecuteReader();
        while(rows.Read()){string path=rows.GetString(0);result.Add(new(path,rows.GetString(1),NameInput(path,rows.GetString(2))));}
        return result;
    }

    /// <summary>Saves the vectors of <paramref name="work"/>. A document that changed or left meanwhile is skipped: its
    /// new version is asked for in the next round. Returns how many were saved.</summary>
    public int PutNames(string profile,int dimension,IReadOnlyList<SemanticNameWork> work,IReadOnlyList<float[]> vectors)
    {
        ArgumentNullException.ThrowIfNull(work);ArgumentNullException.ThrowIfNull(vectors);
        if(work.Count!=vectors.Count)throw new ArgumentException("Cantidad de vectores incorrecta.");
        if(work.Count==0)return 0;
        var normalized=vectors.Select(v=>SemanticMath.Normalize(v,dimension)).ToArray();
        int saved=0;
        DerivedPersistenceHealth.Run(Health,ScoutComponent.PersistenceVectorPublication,()=>
        {
            using var db=Open();using var tx=db.BeginTransaction(deferred:false);using var c=db.CreateCommand();c.Transaction=tx;
            c.CommandText="INSERT OR REPLACE INTO semantic_names(path,format,vector) SELECT path,$format,$vector FROM semantic_documents WHERE path=$path AND profile=$profile AND signature=$signature";
            c.Parameters.AddWithValue("$format",NameFormat);c.Parameters.AddWithValue("$profile",profile);
            var path=c.Parameters.Add("$path",SqliteType.Text);var signature=c.Parameters.Add("$signature",SqliteType.Text);var vector=c.Parameters.Add("$vector",SqliteType.Blob);
            for(int i=0;i<work.Count;i++)
            {
                path.Value=work[i].Path;signature.Value=work[i].Signature;vector.Value=MemoryMarshal.AsBytes(normalized[i].AsSpan()).ToArray();
                saved+=c.ExecuteNonQuery();
            }
            tx.Commit();
        });
        return saved;
    }

    /// <summary>Null when this index has no name vectors for the profile: the search is then the one it always was.</summary>
    NameScores? ScoreNames(SqliteConnection db,SqliteTransaction transaction,string profile,int dimension,float[] query,CancellationToken token)
    {
        using var c=db.CreateCommand();c.Transaction=transaction;using var cancel=token.Register(c.Cancel);
        if(readOnly)
        {
            // An index of a previous version, opened only to read, does not have the table.
            c.CommandText="SELECT count(*) FROM sqlite_master WHERE type='table' AND name IN('semantic_names','semantic_names_revision')";
            if(Convert.ToInt64(c.ExecuteScalar())!=2)return null;
        }
        string identity;long revision;
        c.CommandText="SELECT identity,revision FROM semantic_names_revision WHERE singleton=1";
        using(var row=c.ExecuteReader()){if(!row.Read())return null;identity=row.GetString(0);revision=row.GetInt64(1);}
        var names=nameVectors;
        if(names is null||!names.Matches(identity,revision,profile,dimension))
        {
            nameVectors=null;NameParameters(c,profile,dimension);
            const string from=" FROM semantic_names n JOIN semantic_documents d ON d.path=n.path WHERE d.profile=$profile AND n.format=$format AND length(n.vector)=$bytes";
            c.CommandText="SELECT count(*)"+from;int count=Convert.ToInt32(c.ExecuteScalar());
            var vectors=new float[checked(count*dimension)];var paths=new Dictionary<string,int>(count,SnapshotPathComparer.Instance);
            c.CommandText="SELECT d.path,n.vector"+from;
            using(var rows=c.ExecuteReader())while(rows.Read())
            {
                token.ThrowIfCancellationRequested();int index=paths.Count;
                if(index<count&&paths.TryAdd(rows.GetString(0),index))((byte[])rows.GetValue(1)).AsSpan().CopyTo(MemoryMarshal.AsBytes(vectors.AsSpan(index*dimension,dimension)));
            }
            names=new(identity,revision,profile,dimension,paths,vectors);
            if(searchCacheBudget>0)nameVectors=names;
        }
        return names.Count==0?null:new(names,names.Score(query));
    }
}
