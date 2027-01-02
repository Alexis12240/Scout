using Microsoft.Data.Sqlite;
using Scout.Core;

/// <summary>What a search waits for before comparing meanings: the catalog of what may be shown and the index in memory.</summary>
internal static class ReadyIndexChecks
{
    internal static async Task Run(string directory,Action<bool,string> check)
    {
        await Catalog(directory,check);
        LargeIndex(directory,check);
    }

    static async Task Catalog(string directory,Action<bool,string> check)
    {
        string root=Path.Combine(directory,"ready-library");Directory.CreateDirectory(root);
        string Write(string name,string text){string path=Path.Combine(root,name);File.WriteAllText(path,text);return path;}
        for(int i=0;i<12;i++)Write($"apunte {i}.txt","texto del apunte "+i);
        string database=Path.Combine(directory,"ready.sqlite");var store=new IndexStore(database);store.ConfigureAccess([root]);
        async Task Extract(){while(await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256)>0){}}
        await store.IndexMetadataAsync([root],null,CancellationToken.None);await Extract();
        bool Same(SemanticEligibilitySnapshot known)
        {
            var other=new IndexStore(database);other.ConfigureAccess([root]);var whole=other.CreateSemanticEligibility().Documents;
            return known.Documents.OrderBy(d=>d.Path,StringComparer.Ordinal).SequenceEqual(whole.OrderBy(d=>d.Path,StringComparer.Ordinal))
                &&whole.All(d=>known.CanAdmit(d.Path)&&other.CreateSemanticEligibility().CanAdmit(d.Path));
        }
        var before=store.CreateSemanticEligibility();long reads=store.SemanticEligibilityReads;
        check(before.Documents.Count==12&&reads==1,"first search reads the whole catalog once");
        string changed=Write("apunte 3.txt","ahora dice otra cosa bien distinta"),added=Write("nuevo.txt","recién llegado");
        await store.UpdatePathsAsync([changed,added],[root]);await Extract();
        var after=store.CreateSemanticEligibility();
        check(Same(after)&&after.Documents.Count==13,"a changed and a new file are admitted exactly as a whole read would");
        check(store.SemanticEligibilityReads==reads,"after a small change only what changed is read");
        check(before.Documents.Count==12&&!before.TryGetDocument(added,out _)&&!before.CanAdmit(changed),"a search in progress keeps the catalog it began with");
        string moved=Path.Combine(root,"nuevo nombre.txt");File.Move(added,moved);File.Delete(changed);
        await store.UpdatePathsAsync([added,moved,changed],[root]);await Extract();
        after=store.CreateSemanticEligibility();
        check(Same(after)&&!after.TryGetDocument(changed,out _)&&!after.TryGetDocument(added,out _)&&after.CanAdmit(moved),"removed and renamed files leave the next search");
        using(var db=new SqliteConnection("Data Source="+database))
        {
            db.Open();using var c=db.CreateCommand();
            c.CommandText="UPDATE files SET body_stamp=-1 WHERE path=$p";c.Parameters.AddWithValue("$p",moved);c.ExecuteNonQuery();
        }
        after=store.CreateSemanticEligibility();
        check(Same(after)&&!after.CanAdmit(moved),"a file whose text is pending again is not admitted");
        reads=store.SemanticEligibilityReads;
        // Office and many editors save by putting a new file in the place of the old one: another identity, the same path.
        using(var db=new SqliteConnection("Data Source="+database))
        {
            db.Open();using var c=db.CreateCommand();
            c.CommandText="INSERT INTO catalog_instance VALUES('replacement',NULL,NULL,0,'path_fallback'); UPDATE catalog_location SET file_id='replacement' WHERE path=$p";
            c.Parameters.AddWithValue("$p",Path.Combine(root,"apunte 7.txt"));c.ExecuteNonQuery();
        }
        after=store.CreateSemanticEligibility();
        check(Same(after)&&store.SemanticEligibilityReads==reads,"a file saved as a new one in the same place is read alone");
        store.ConfigureAccess([root],[Path.Combine(root,"apunte 5.txt")]);
        check(!store.CreateSemanticEligibility().CanAdmit(Path.Combine(root,"apunte 5.txt")),"a new exclusion is respected at once");
    }

    static void LargeIndex(string directory,Action<bool,string> check)
    {
        string path=Path.Combine(directory,"ready-large.sqlite");const string profile="grande";const int dimension=4,documents=1500;
        var random=new Random(11);float[] Vector()=>[.. Enumerable.Range(0,dimension).Select(_=>(float)(random.NextDouble()-.5)+.01f)];
        var writer=new SemanticStore(path);IndexedDocument Doc(int i,int version=1)=>new($"C:/Grande/{(i%2==0?"Ñandú":"casa")} {i}.txt","t"+i,"root",version,1);
        SemanticStore.SemanticBatchPublishItem Item(int i,string name)
        {int chunks=1+i%4;return new(Doc(i),name,[.. Enumerable.Range(0,chunks).Select(n=>$"texto {i} {n}")],[.. Enumerable.Range(0,chunks).Select(_=>Vector())],dimension);}
        writer.PutBatch([.. Enumerable.Range(0,documents).Select(i=>Item(i,i%10==9?"otro perfil":profile))]);
        using(var db=new SqliteConnection("Data Source="+path))
        {
            db.Open();using var c=db.CreateCommand();
            // Gaps in the rows, a damaged vector and a chunk that spells its path in another case.
            c.CommandText="DELETE FROM semantic_documents WHERE rowid BETWEEN 300 AND 420; UPDATE semantic_chunks SET vector=x'0000' WHERE rowid IN(SELECT rowid FROM semantic_chunks WHERE path LIKE '%casa 7%' LIMIT 3)";c.ExecuteNonQuery();
            c.CommandText="PRAGMA foreign_keys=OFF; UPDATE semantic_chunks SET path=replace(path,'casa','CASA') WHERE path LIKE '%casa 11%'";c.ExecuteNonQuery();
        }
        var query=Vector();var oracle=new SemanticStore(path,searchCacheBytes:0);
        List<(string,float,string)> Search(SemanticStore store)=>[.. store.Search(query,profile,dimension,null,default,limit:400).Select(h=>(h.Hit.Path,h.Score,h.Hit.Preview))];
        var resident=new SemanticStore(path);
        check(Search(resident).SequenceEqual(Search(oracle)),"an index read in pieces answers exactly like SQLite, with gaps, damaged vectors and another case");
        check(resident.PiecewiseSnapshotReads==(Environment.ProcessorCount>1?1:0)&&resident.SearchCacheState.SnapshotBuilds==1,"a large index enters memory with several readers");

        // Someone publishes while Scout loads: whatever version it reads, it is one version, and it catches up.
        using var stop=new CancellationTokenSource();
        var publishing=Task.Run(()=>{for(int n=0;!stop.IsCancellationRequested;n++)writer.PutBatch([Item(n%200*2,profile)]);});
        try
        {
            for(int i=0;i<25;i++)
            {
                var fresh=new SemanticStore(path);var hits=fresh.Search(query,profile,dimension,null,default,limit:documents);
                if(hits.Select(h=>h.Hit.Path).Distinct().Count()!=hits.Count||hits.Any(h=>!float.IsFinite(h.Score)||h.Score==0))throw new Exception("Mixed index versions.");
            }
        }
        finally{stop.Cancel();publishing.GetAwaiter().GetResult();}
        check(Search(resident).SequenceEqual(Search(oracle))&&Search(new SemanticStore(path)).SequenceEqual(Search(oracle)),"publishing during the load never mixes two versions of the index");
        using var cancelled=new CancellationTokenSource();cancelled.CancelAfter(1);
        var interrupted=new SemanticStore(path);
        try{while(true){interrupted.ClearSearchCache();interrupted.Search(query,profile,dimension,null,cancelled.Token);}}catch(OperationCanceledException){}
        check(Search(interrupted).SequenceEqual(Search(oracle)),"typing during the load cancels it cleanly and the next search is exact");
    }
}
