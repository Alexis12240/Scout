using Microsoft.Data.Sqlite;
using Scout.Core;

internal static class IncrementalSnapshotChecks
{
    internal static void Run(string directory,Action<bool,string> check)
    {
        string path=Path.Combine(directory,"incremental.sqlite");const string profile="delta";
        var cached=new SemanticStore(path);var writer=new SemanticStore(path);var oracle=new SemanticStore(path,searchCacheBytes:0);
        IndexedDocument Doc(string name)=>new("C:/delta/"+name+".txt",name,"root",1,1);
        var a=Doc("a");var b=Doc("b");var c=Doc("c");
        writer.Put(a,profile,["a"],[[1,0]],2);writer.Put(b,profile,["b"],[[0,1]],2);
        List<SemanticHit> Search(SemanticStore store,string? root=null)=>store.Search([1,0],profile,2,root,default);
        Search(cached);long builds=cached.SearchCacheState.SnapshotBuilds;
        writer.Put(a,profile,["changed a","a second"],[[0,1],[-1,0]],2);writer.Put(c,profile,["new c"],[[1,0]],2);
        check(Search(cached).SequenceEqual(Search(oracle))&&cached.SearchCacheState.SnapshotBuilds==builds&&cached.LastSearchTiming is {SnapshotRefreshed:true,SnapshotReused:false},"incremental add/update preserves streaming scores, excerpts and order without a full load");
        writer.Put(a,profile,["second change"],[[1,0]],2);
        check(Search(cached).SequenceEqual(Search(oracle))&&cached.SearchSnapshotRefreshes==2,"consecutive deltas do not resurrect obsolete chunk slots");
        using var db=new SqliteConnection("Data Source="+path);db.Open();
        void Execute(string sql){using var command=db.CreateCommand();command.CommandText=sql;command.ExecuteNonQuery();}
        Execute("UPDATE semantic_documents SET root='other' WHERE path='C:/delta/a.txt'; UPDATE semantic_chunks SET vector=x'0000' WHERE path='C:/delta/c.txt'");
        check(Search(cached,"other").SequenceEqual(Search(oracle,"other"))&&Search(cached).SequenceEqual(Search(oracle)),"incremental root changes and malformed vectors match current SQLite evidence");
        writer.Put(b,"other-profile",["wrong profile"],[[1,0]],2);
        check(Search(cached).SequenceEqual(Search(oracle))&&!Search(cached).Any(h=>h.Hit.Path==b.Path),"profile migration removes previously cached document vectors");
        Execute("DELETE FROM semantic_documents WHERE path='C:/delta/a.txt'");
        check(Search(cached).SequenceEqual(Search(oracle)),"incremental cascaded deletion never returns a cached deleted winner");
        writer.Put(c,profile,["restored"],[[1,0]],2);Search(cached);
        using(var transaction=db.BeginTransaction())
        {
            using var update=db.CreateCommand();update.Transaction=transaction;update.CommandText="UPDATE semantic_chunks SET text=text WHERE path='C:/delta/c.txt'";
            for(int i=0;i<8200;i++)update.ExecuteNonQuery();transaction.Commit();
        }
        long beforeGap=cached.SearchCacheState.SnapshotBuilds;
        check(Search(cached).SequenceEqual(Search(oracle))&&cached.SearchCacheState.SnapshotBuilds==beforeGap+1,"wrapped durable change log forces an exact full rebuild instead of applying incomplete history");
        using(var count=db.CreateCommand()){count.CommandText="SELECT count(*) FROM semantic_search_changes";check(Convert.ToInt64(count.ExecuteScalar())==8192,"durable invalidation log stays bounded at 8192 entries");}
        Execute("UPDATE semantic_chunks SET text='after cancellation' WHERE path='C:/delta/c.txt'");
        using(var cancelled=new CancellationTokenSource()){cancelled.Cancel();try{cached.Search([1,0],profile,2,null,cancelled.Token);throw new Exception("Expected cancellation");}catch(OperationCanceledException){}}
        check(Search(cached).SequenceEqual(Search(oracle)),"cancelled delta cannot publish partial cache state and next query remains exact");
        long beforeRollback=cached.SearchSnapshotRefreshes;
        using(var transaction=db.BeginTransaction())
        {
            using var update=db.CreateCommand();update.Transaction=transaction;update.CommandText="UPDATE semantic_chunks SET text='uncommitted'";update.ExecuteNonQuery();transaction.Rollback();
        }
        check(Search(cached).SequenceEqual(Search(oracle))&&cached.SearchSnapshotRefreshes==beforeRollback,"rolled-back writes cannot publish durable changes or invalidate a committed cache");
        var beforeMigration=Search(oracle);
        foreach(string table in new[]{"semantic_documents","semantic_chunks"})foreach(string operation in new[]{"INSERT","UPDATE","DELETE"})
            Execute($"DROP TRIGGER scout_search_{table}_{operation}; CREATE TRIGGER scout_search_{table}_{operation} AFTER {operation} ON {table} BEGIN UPDATE semantic_search_revision SET revision=revision+1 WHERE singleton=1; END;");
        Execute("DROP TABLE semantic_search_changes");
        check(new SemanticStore(path,readOnly:true).Search([1,0],profile,2,null,default).SequenceEqual(beforeMigration),"older database without a change log remains searchable in read-only mode");
        var legacyReader=new SemanticStore(path,384L*1024*1024,readOnly:true);var legacyFirst=legacyReader.Search([1,0],profile,2,null,default);
        long legacyBuilds=legacyReader.SearchCacheState.SnapshotBuilds,legacyHits=legacyReader.SearchCacheState.CacheHits;
        check(legacyReader.Search([1,0],profile,2,null,default).SequenceEqual(legacyFirst)&&legacyBuilds==1&&legacyReader.SearchCacheState.SnapshotBuilds==1&&legacyReader.SearchCacheState.CacheHits==legacyHits+1,
            "read-only previous-runtime index keeps a resident snapshot: the second query reuses it instead of rescanning SQLite");
        foreach(string table in new[]{"semantic_documents","semantic_chunks"})foreach(string operation in new[]{"INSERT","UPDATE","DELETE"})
            Execute($"DROP TRIGGER scout_search_{table}_{operation};");
        Execute("DROP TABLE semantic_search_revision");
        var preRevision=new SemanticStore(path,384L*1024*1024,readOnly:true);var preFirst=preRevision.Search([1,0],profile,2,null,default);
        check(preFirst.SequenceEqual(beforeMigration)&&preRevision.Search([1,0],profile,2,null,default).SequenceEqual(preFirst)&&preRevision.SearchCacheState.SnapshotBuilds==1,
            "read-only database from before semantic_search_revision stays searchable and keeps its resident snapshot");
        _=new SemanticStore(path);long beforeMigrationBuilds=cached.SearchCacheState.SnapshotBuilds;
        check(Search(cached).SequenceEqual(beforeMigration)&&cached.SearchCacheState.SnapshotBuilds==beforeMigrationBuilds+1,"atomic change-log migration preserves vectors and changes identity so existing readers rebuild safely");
        var boundedPath=Path.Combine(directory,"delta-budget.sqlite");var bounded=new SemanticStore(boundedPath,searchCacheBytes:7000);
        var largeDoc=Doc("budget");bounded.Put(largeDoc,profile,["before"],[[1,0]],2);Search(bounded);long boundedBuilds=bounded.SearchCacheState.SnapshotBuilds;
        bounded.Put(largeDoc,profile,["after"],[[0,1]],2);Search(bounded);
        check(bounded.SearchCacheState.SnapshotBytes<=7000&&bounded.SearchCacheState.SnapshotBuilds==boundedBuilds+1,"delta exceeding peak memory budget compacts with a full rebuild instead of exceeding the cap");
    }
}
