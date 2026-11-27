using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using Scout.Core;

var root=Path.Combine(Path.GetTempPath(),"Scout-Cache-Checks-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
int passed=0;
void Check(bool condition,string message){if(!condition)throw new Exception(message);passed++;Console.WriteLine("PASS "+message);}
void Reject(Action action,string message){bool rejected=false;try{action();}catch(ArgumentException){rejected=true;}Check(rejected,message);}
SqliteConnection Open(string path){var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString());db.Open();return db;}
void Execute(string path,string sql){using var db=Open(path);using var command=db.CreateCommand();command.CommandText=sql;command.ExecuteNonQuery();}
long Scalar(string path,string sql){using var db=Open(path);using var command=db.CreateCommand();command.CommandText=sql;return Convert.ToInt64(command.ExecuteScalar());}
const string A="title: Niño π | text: contenido exacto";
const string B="title: Otro | text: contenido exacto";
CancellationToken none=CancellationToken.None;
try
{
    string path=Path.Combine(root,"cache.sqlite");
    Execute(path,"PRAGMA journal_mode=WAL;CREATE TABLE semantic_documents(path TEXT,title TEXT);INSERT INTO semantic_documents VALUES('original','intacto');CREATE TABLE semantic_pending(path TEXT,ordinal INTEGER);INSERT INTO semantic_pending VALUES('original',7);");
    var cache=new SemanticEmbeddingCache(path);
    cache.Put("profile-A",3,new[]{A},new[]{new[]{.5f,1f,-2f}},none);
    var hits=cache.Find("profile-A",3,new[]{A,A,B},none);
    Check(hits.Count==2&&hits[0].SequenceEqual(new[]{.5f,1f,-2f}),"Exact title/text input reused at duplicate batch positions");
    hits[0][0]=99;
    Check(hits[1][0]==.5f&&cache.Find("profile-A",3,new[]{A},none)[0][0]==.5f,"Returned vectors cannot mutate another hit or persistent cache");
    Check(cache.Find("profile-B",3,new[]{A},none).Count==0&&cache.Find("PROFILE-A",3,new[]{A},none).Count==0&&cache.Find("profile-A",2,new[]{A},none).Count==0,"Profiles, case and dimensions remain separate");
    Check(cache.Find("profile-A",3,new[]{B,A+" ",A.Normalize(NormalizationForm.FormD)},none).Count==0,"Changed title, whitespace and Unicode bytes are misses");
    var reopened=new SemanticEmbeddingCache(path);
    Check(reopened.Find("profile-A",3,new[]{A},none).Count==1&&reopened.EntryCount==1,"Cache persists across instances without library migration");
    long count=cache.EntryCount,charged=cache.EstimatedBytes;
    foreach(var invalid in new[]{new[]{0f,0f,0f},new[]{float.NaN,1f,0f},new[]{float.PositiveInfinity,0f,1f},new[]{1f,0f}})
        Reject(()=>cache.Put("profile-A",3,new[]{B},new[]{invalid},none),"Invalid zero/nonfinite/wrong-dimension vector rejected before transaction");
    Reject(()=>cache.Put("profile-A",3,new[]{A,B},new[]{new[]{1f,0f,0f}},none),"Mismatched input/vector batch rejected");
    Reject(()=>cache.Put("profile-A",3,new[]{B,"later-invalid"},new[]{new[]{1f,0f,0f},new[]{0f,0f,0f}},none),"Invalid later vector rejects the entire batch");
    Check(cache.EntryCount==count&&cache.EstimatedBytes==charged&&cache.Find("profile-A",3,new[]{B},none).Count==0,"Rejected batch leaves cache state and valid entries unchanged");
    cache.Put("profile-surrogates",3,new[]{"\ud800","\ud801","\ufffd"},new[]{new[]{1f,0f,0f},new[]{0f,1f,0f},new[]{0f,0f,1f}},none);
    var surrogateHits=cache.Find("profile-surrogates",3,new[]{"\ud800","\ud801","\ufffd"},none);
    Check(surrogateHits.Count==1&&surrogateHits.ContainsKey(2)&&surrogateHits[2][2]==1,"Split-surrogate inputs are skipped without aborting inference and never share a replacement-character key");
    cache.Put("profile-A",3,new[]{B,B},new[]{new[]{1f,0f,0f},new[]{0f,1f,0f}},none);
    Check(cache.EntryCount==3&&cache.Find("profile-A",3,new[]{B},none)[0][0]==1,"Duplicate input stores one deterministic first vector");

    // A forged digest key simulates a SHA collision: matching digest alone must not hit.
    string collisionPath=Path.Combine(root,"collision.sqlite");var collision=new SemanticEmbeddingCache(collisionPath);
    collision.Put("profile",3,new[]{B},new[]{new[]{1f,0f,0f}},none);
    Execute(collisionPath,"UPDATE semantic_embedding_cache SET input_hash='"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(A)))+"'");
    Check(collision.Find("profile",3,new[]{A},none).Count==0,"Simulated digest collision verifies full bytes and returns a miss");
    collision.Put("profile",3,new[]{A},new[]{new[]{0f,1f,0f}},none);
    Check(collision.Find("profile",3,new[]{A},none)[0][1]==1,"Put safely replaces a colliding cache slot");
    Check(Scalar(collisionPath,"SELECT SUM(charged_bytes) FROM semantic_embedding_cache")==collision.EstimatedBytes,"Replacement updates byte accounting without double counting");
    Execute(collisionPath,"UPDATE semantic_embedding_cache SET vector=zeroblob(12)");
    Check(collision.Find("profile",3,new[]{A},none).Count==0,"Corrupted vector checksum is never reused");
    using(var db=Open(collisionPath))using(var command=db.CreateCommand())
    {
        var zero=new byte[12];command.CommandText="UPDATE semantic_embedding_cache SET vector=$v,vector_hash=$h";command.Parameters.AddWithValue("$v",zero);command.Parameters.AddWithValue("$h",SHA256.HashData(zero));command.ExecuteNonQuery();
    }
    Check(collision.Find("profile",3,new[]{A},none).Count==0,"Zero vector remains invalid even with a valid checksum");

    // Budget is expressed in charged payload, with persistent O(1) accounting.
    string budgetPath=Path.Combine(root,"budget.sqlite");var probe=new SemanticEmbeddingCache(budgetPath);
    probe.Put("p",2,new[]{"aa"},new[]{new[]{1f,0f}},none);long entry=probe.EstimatedBytes;
    var bounded=new SemanticEmbeddingCache(budgetPath,entry*2);
    bounded.Put("p",2,new[]{"bb"},new[]{new[]{0f,1f}},none);
    bounded.Find("p",2,new[]{"aa"},none); // Deferred LRU must protect this hit on next Put.
    bounded.Put("p",2,new[]{"cc"},new[]{new[]{1f,1f}},none);
    Check(bounded.EntryCount==2&&bounded.EstimatedBytes<=bounded.MaxBytes&&bounded.Find("p",2,new[]{"aa","bb","cc"},none).Keys.SequenceEqual(new[]{0,2}),"Deferred access order protects hot input and evicts only oldest cache entry");
    long before=bounded.EstimatedBytes;
    bounded.Put("p",2,new[]{new string('x',1000)},new[]{new[]{1f,0f}},none);
    Check(bounded.EstimatedBytes==before&&bounded.EntryCount==2,"Oversized input is not inserted or allowed to evict useful cache");
    Check(Scalar(budgetPath,"SELECT SUM(charged_bytes) FROM semantic_embedding_cache")==bounded.EstimatedBytes,"Trigger-maintained budget matches independently summed payload");
    // A full cache evicts on every Put of the text pass. Ordering by the LRU column plus the
    // primary key made SQLite scan and sort every row with its vector (2.5 s on a 64 MiB
    // cache, holding the vector store's writer lock); the eviction order must be served
    // by the LRU index alone.
    string planPath=Path.Combine(root,"plan.sqlite");var planned=new SemanticEmbeddingCache(planPath);
    for(int i=0;i<40;i++)planned.Put("p",2,Enumerable.Range(0,50).Select(j=>$"plan {i}-{j}").ToArray(),Enumerable.Range(0,50).Select(j=>new[]{1f,(float)j+1}).ToArray(),none);
    Execute(planPath,"ANALYZE");
    string plan;
    using(var db=Open(planPath)){using var command=db.CreateCommand();command.CommandText="EXPLAIN QUERY PLAN "+SemanticEmbeddingCache.EvictionOrderSql;
        using var rows=command.ExecuteReader();var steps=new List<string>();while(rows.Read())steps.Add(rows.GetString(3));plan=string.Join(" | ",steps);}
    Check(plan.Contains("USING INDEX semantic_embedding_cache_lru",StringComparison.Ordinal)&&!plan.Contains("TEMP B-TREE",StringComparison.Ordinal),
        $"Eviction reads the oldest entries from the LRU index without sorting the cache ({plan})");
    var disabled=new SemanticEmbeddingCache(budgetPath,0);
    Check(disabled.EntryCount==0&&disabled.EstimatedBytes==0,"Zero budget clears only optional cache rows");

    var cancelled=new CancellationToken(true);
    bool cancelPut=false,cancelFind=false;
    try{cache.Put("profile-A",3,new[]{"never"},new[]{new[]{1f,0f,0f}},cancelled);}catch(OperationCanceledException){cancelPut=true;}
    try{cache.Find("profile-A",3,new[]{A},cancelled);}catch(OperationCanceledException){cancelFind=true;}
    Check(cancelPut&&cancelFind&&cache.EntryCount==3,"Pre-cancelled reads/writes do not mutate persistent cache");
    using(var mid=new CancellationTokenSource())
    {
        bool cancelledDuringValidation=false;
        var vectors=new CancellingVectors(new[]{new[]{1f,0f,0f},new[]{0f,1f,0f}},()=>mid.Cancel());
        try{cache.Put("profile-A",3,new[]{"mid-one","mid-two"},vectors,mid.Token);}catch(OperationCanceledException){cancelledDuringValidation=true;}
        Check(cancelledDuringValidation&&cache.EntryCount==3,"Cancellation during batch validation cannot persist a partial batch");
    }

    // An active WAL writer may coexist with default Find: it must not touch LRU in SQL.
    using(var writer=Open(path))using(var transaction=writer.BeginTransaction())using(var command=writer.CreateCommand())
    {
        command.Transaction=transaction;command.CommandText="UPDATE semantic_pending SET ordinal=8";command.ExecuteNonQuery();
        long oldClock=Scalar(path,"SELECT clock FROM semantic_embedding_cache_state");
        var find=Task.Run(()=>cache.Find("profile-A",3,new[]{A},none));
        Check(find.Wait(TimeSpan.FromSeconds(1))&&find.Result.Count==1,"Read-only Find succeeds while independent WAL checkpoint writer holds transaction");
        Check(Scalar(path,"SELECT clock FROM semantic_embedding_cache_state")==oldClock,"Default Find does not persist LRU or contend as a writer");transaction.Rollback();
    }
    long clockBeforeTouch=Scalar(path,"SELECT clock FROM semantic_embedding_cache_state");cache.Find("profile-A",3,new[]{A},none,touch:true);
    Check(Scalar(path,"SELECT clock FROM semantic_embedding_cache_state")>clockBeforeTouch,"Explicit touch opt-in flushes deferred LRU access records");
    Check(Scalar(path,"SELECT count(*) FROM semantic_documents WHERE path='original' AND title='intacto'")==1&&Scalar(path,"SELECT count(*) FROM semantic_pending WHERE path='original' AND ordinal=7")==1,"Document and pending tables remain untouched");
    Check(cache.Hits>0&&cache.Misses>0&&cache.Writes>0,"Cache metrics report committed activity");
    string walPath=Path.Combine(root,"fresh-wal.sqlite");
    var walCache=new SemanticEmbeddingCache(walPath);
    using(var db=Open(walPath))
    {
        using var c=db.CreateCommand();c.CommandText="PRAGMA journal_mode;";
        Check(string.Equals(c.ExecuteScalar() as string,"wal",StringComparison.OrdinalIgnoreCase),"Fresh SemanticEmbeddingCache enables WAL mode");
    }
    walCache.Put("p",2,new[]{"same"},new[]{new[]{1f,0f}},none);
    long writesBeforeHitPut=walCache.Writes;
    walCache.Put("p",2,new[]{"same"},new[]{new[]{1f,0f}},none);
    Check(walCache.Writes==writesBeforeHitPut,"Put skips rewriting identical BLOB pages for already-cached entries");
    using (var reader = Open(path))
    {
        using var readTx = reader.BeginTransaction(deferred: true);
        using var rc = reader.CreateCommand();
        rc.Transaction = readTx;
        rc.CommandText = "SELECT count(*) FROM semantic_embedding_cache";
        long snapshotCount = Convert.ToInt64(rc.ExecuteScalar());
        var underReader = cache.Compact(walThresholdBytes: 0);
        Check(Convert.ToInt64(rc.ExecuteScalar()) == snapshotCount && underReader.WalBytesAfter >= 0,
            "SemanticEmbeddingCache.Compact succeeds without corrupting under concurrent reader");
        readTx.Commit();
    }
    var cacheCompact = cache.Compact(walThresholdBytes: 0);
    Check(cacheCompact.WalCheckpointed
        && cacheCompact.WalTruncated
        && cacheCompact.WalBytesAfter == 0
        && Scalar(path, "SELECT count(*) FROM semantic_documents WHERE path='original' AND title='intacto'") == 1
        && Scalar(path, "SELECT count(*) FROM semantic_pending WHERE path='original' AND ordinal=7") == 1,
        "SemanticEmbeddingCache.Compact truncates WAL and preserves active semantic documents and pending rows");
    // Batched IN (...) lookup across >500 unique hashes with misses, duplicates, and mutation isolation.
    string batchPath = Path.Combine(root, "batch-find.sqlite");
    var batchCache = new SemanticEmbeddingCache(batchPath);
    var batchInputs = Enumerable.Range(0, 560).Select(i => $"title: doc-{i} | text: payload-{i}").ToArray();
    var batchVectors = Enumerable.Range(0, 560).Select(i => new[] { 1f, i + 1f, -0.5f }).ToArray();
    batchCache.Put("batch-profile", 3, batchInputs, batchVectors, none);
    var queryList = new List<string>(565);
    queryList.AddRange(batchInputs);
    queryList.Add(batchInputs[0]);
    queryList.Add("title: miss | text: absent-1");
    queryList.Add(batchInputs[559]);
    queryList.Add("title: miss | text: absent-2");
    var batchHits = batchCache.Find("batch-profile", 3, queryList, none);
    bool batchValuesMatch = batchHits.Count == 562
        && !batchHits.ContainsKey(561)
        && !batchHits.ContainsKey(563)
        && Enumerable.Range(0, 560).All(i => batchHits.TryGetValue(i, out var v) && v[1] == i + 1f)
        && batchHits[560][1] == 1f
        && batchHits[562][1] == 560f;
    batchHits[0][1] = -999f;
    batchHits[559][1] = -888f;
    Check(batchValuesMatch && batchHits[560][1] == 1f && batchHits[562][1] == 560f,
        "Batched SemanticEmbeddingCache.Find chunks >500 hashes with exact hits, misses, and independent duplicate copies");
    Console.WriteLine($"{passed} cache checks passed; isolated SQLite only, no Scout data or GPU.");
}
finally
{
    SqliteConnection.ClearAllPools();
    string resolved=Path.GetFullPath(root),parent=Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
    if(Path.GetDirectoryName(resolved)==parent&&Path.GetFileName(resolved).StartsWith("Scout-Cache-Checks-",StringComparison.Ordinal))Directory.Delete(resolved,true);
}
sealed class CancellingVectors(float[][] vectors,Action cancel) : IReadOnlyList<float[]>
{
    public int Count=>vectors.Length;
    public float[] this[int index]{get{if(index==1)cancel();return vectors[index];}}
    public IEnumerator<float[]> GetEnumerator()=>((IEnumerable<float[]>)vectors).GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator()=>GetEnumerator();
}
