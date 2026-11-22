using Scout.Core;
using Microsoft.Data.Sqlite;
using System.Diagnostics;
using System.Text.Json;
static class ScalingBenchmark
{
    public static async Task Run(bool legacy)
    {
        Console.WriteLine("LIMITS: synthetic SQLite metadata; no model/filesystem relevance/Windows acceptance. ManagedBytes are cumulative allocations, not resident RAM. Timings include conservative admission delays. Pass 0=cold check, 1=unchanged, 2=one source deletion.");
        foreach(int count in new[]{10000,50000})
        {
            string root=Path.Combine(Path.GetTempPath(),"scout-text-benchmark-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
            try
            {
                string catalog=Path.Combine(root,"catalog.sqlite"),sidecar=Path.Combine(root,"vectors.sqlite");var index=new IndexStore(catalog);var vectors=new SemanticStore(sidecar,0);
                using(var db=new SqliteConnection("Data Source="+catalog))
                {
                    db.Open();using var tx=db.BeginTransaction();using var c=db.CreateCommand();c.Transaction=tx;c.CommandText="INSERT INTO files(path,name,root,stamp,bytes,body,body_stamp,extension) VALUES($p,$n,$r,1,4,'body',1,'.txt')";
                    c.Parameters.Add("$p",SqliteType.Text);c.Parameters.Add("$n",SqliteType.Text);c.Parameters.AddWithValue("$r",root);
                    for(int i=0;i<count;i++){c.Parameters["$p"].Value=Path.Combine(root,$"doc-{i:D6}.txt");c.Parameters["$n"].Value=$"doc-{i:D6}.txt";c.ExecuteNonQuery();}tx.Commit();
                }
                using(var db=new SqliteConnection("Data Source="+sidecar))
                {
                    db.Open();using var tx=db.BeginTransaction();using var c=db.CreateCommand();c.Transaction=tx;c.CommandText="INSERT INTO semantic_documents VALUES($p,$n,$r,$s,'bench')";
                    c.Parameters.Add("$p",SqliteType.Text);c.Parameters.Add("$n",SqliteType.Text);c.Parameters.AddWithValue("$r",root);c.Parameters.Add("$s",SqliteType.Text);
                    for(int i=0;i<count;i++){string name=$"doc-{i:D6}.txt";c.Parameters["$p"].Value=Path.Combine(root,name);c.Parameters["$n"].Value=name;c.Parameters["$s"].Value=$"1:4:{name}:{root}";c.ExecuteNonQuery();}tx.Commit();
                }
                for(int pass=0;pass<3;pass++)
                {
                    if(pass==2){using var db=new SqliteConnection("Data Source="+catalog);db.Open();using var c=db.CreateCommand();c.CommandText="DELETE FROM files WHERE name='doc-000000.txt'";c.ExecuteNonQuery();}
                    GC.Collect();GC.WaitForPendingFinalizers();long allocated=GC.GetTotalAllocatedBytes(true);var watch=Stopwatch.StartNew();
                    await vectors.RelocateExactMovesAsync(index,"bench",256);double relocationMs=watch.Elapsed.TotalMilliseconds;long relocationBytes=GC.GetTotalAllocatedBytes(true)-allocated;
                    GC.Collect();GC.WaitForPendingFinalizers();allocated=GC.GetTotalAllocatedBytes(true);watch.Restart();SemanticReconciliationReport? report=null;
                    if(legacy){_ = index.Documents();report=await vectors.ReconcileAsync(index);}else report=await vectors.ReconcileAsync(index);
                    double milliseconds=watch.Elapsed.TotalMilliseconds;long bytes=GC.GetTotalAllocatedBytes(true)-allocated;
                    Console.WriteLine(JsonSerializer.Serialize(new{Rows=count,Pass=pass,Strategy=legacy?"legacy-full-snapshot":"bounded-and-incremental",RelocationMs=relocationMs,RelocationManagedBytes=relocationBytes,ReconcileMs=milliseconds,ReconcileManagedBytes=bytes,report?.Cached,report?.Incremental,report?.Examined,report?.MaxPageSize,StoredDocuments=vectors.Count()}));
                }
            }
            finally{SqliteConnection.ClearAllPools();Directory.Delete(root,true);}
        }
    }
}
