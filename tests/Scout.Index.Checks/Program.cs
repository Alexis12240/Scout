using Scout.Core;
using Microsoft.Data.Sqlite;
using System.Diagnostics;
if(args.Contains("--repair-empty")){await RepairAttemptChecks.Run();return;}
if(args.Contains("--folders")){await FolderChecks.Run();return;}
await ExtractionPriorityChecks.Run();
await ChangingFilesChecks.Run();
await TranscriptionTurnChecks.Run();
var temporary=Path.Combine(Path.GetTempPath(),"ScoutIncremental-"+Guid.NewGuid());Directory.CreateDirectory(temporary);
var root=Path.Combine(temporary,"watched");Directory.CreateDirectory(root);var db=Path.Combine(temporary,"index.sqlite");int checks=0;
void Check(bool condition,string message){if(!condition)throw new Exception(message);Console.WriteLine("PASS "+message);checks++;}
try
{
    async Task IndexAllAsync(IndexStore target,IEnumerable<string> roots,IProgress<IndexProgress>? progress=null,CancellationToken token=default)
    {await target.IndexMetadataAsync(roots,progress,token);while(await target.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256,token)>0){}}
    List<Hit> SearchAll(IndexStore target,string text,string? filterRoot=null,CancellationToken token=default)
        =>HybridSearch.Fuse(text,target.SearchContent(text,filterRoot,token),target.SearchNames(text,filterRoot,token)).Select(r=>r.Hit).ToList();
    var store=new IndexStore(db);var original=Path.Combine(root,"original.txt");File.WriteAllText(original,"original searchable body");
    await IndexAllAsync(store,[root]);Check(store.State()==(1,1,0),"Names/content state distinguishes completed extraction");
    var originalDocument=store.Documents().Single();var changed=Path.Combine(root,"pending.txt");File.WriteAllText(changed,"pending_unique_text");
    using(var canceled=new CancellationTokenSource())
    {
        try{await store.IndexMetadataAsync([root],new Inline(p=>{if(p.Current=="Nombres disponibles")canceled.Cancel();}),canceled.Token);}catch(OperationCanceledException){}
    }
    Check(store.SearchNames("pending").Count==1&&store.SearchContent("pending_unique_text").Count==0,"Canceled extraction leaves all names immediately searchable");
    Check(store.State()==(2,1,1),"Pending extraction is persisted separately from metadata");
    store=new IndexStore(db);var last=new IndexProgress(0,0,0,"");await IndexAllAsync(store,[root],new Inline(p=>last=p));
    Check(last.Updated==0&&store.SearchContent("pending_unique_text").Count==1,"Reopen resumes pending content without metadata rebuild");
    Check(store.IsCurrent(originalDocument),"Unchanged document signatures survive startup scan");
    using(var locked=new FileStream(original,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
    {
        await IndexAllAsync(store,[root],new Inline(p=>last=p));
        Check(last.Updated==0&&last.Errors==0,"Restart scans metadata without attempting to reopen unchanged locked content");
    }
    var vectorsPath=Path.Combine(temporary,"semantic.sqlite");var vectors=new SemanticStore(vectorsPath);var documents=store.Documents();
    vectors.Put(documents[0],"profile",["body"],[new float[]{1,0}],2);vectors.SavePending(documents[1],"profile",0,[new float[]{0,1}],2,["pending_unique_text"],documents[1].Title);
    await IndexAllAsync(store,[root],new Inline(p=>last=p));vectors=new SemanticStore(vectorsPath);var reopenedStore=new IndexStore(db);documents=reopenedStore.Documents();await vectors.ReconcileAsync(reopenedStore);
    Check(last.Updated==0&&vectors.CurrentPaths(documents,"profile").Count==1,"Restart requires no embeddings for completed unchanged documents");
    Check(vectors.PendingCount(documents,"profile",2)==1&&vectors.PendingVerified(documents[1],"profile",2,["pending_unique_text"],documents[1].Title).Count==1,"Restart preserves exact compatible fragment checkpoints");
    using var entered=new ManualResetEventSlim();using var release=new ManualResetEventSlim();
    var scanning=store.IndexMetadataAsync([root],new Inline(p=>{if(p.Current=="Nombres disponibles"){entered.Set();release.Wait(TimeSpan.FromSeconds(10));}}),default);
    Check(entered.Wait(TimeSpan.FromSeconds(5)),"Background extraction queue is active during fast-lane fixture");
    var arrival=Path.Combine(root,"arrival.unknownformat");File.WriteAllText(arrival,"binary-like payload");var watch=Stopwatch.StartNew();
    await store.UpdatePathsAsync([arrival],[root]).WaitAsync(TimeSpan.FromSeconds(2));watch.Stop();
    Check(store.SearchNames("arrival").Single().Path==arrival,"New unsupported file name appears while full indexing remains busy");
    Check(!scanning.IsCompleted,"Fast metadata lane does not wait for extraction queue completion");Console.WriteLine($"MEASURE fast metadata insert while index busy: {watch.Elapsed.TotalMilliseconds:F2} ms");
    var renamed=Path.Combine(root,"renamed.mp4");File.Move(arrival,renamed);await store.UpdatePathsAsync([arrival,renamed],[root]);
    Check(store.SearchNames("arrival").Count==0&&store.SearchNames("renamed").Count==1,"Renames update filename results without waiting for semantic work");
    File.Delete(renamed);await store.UpdatePathsAsync([renamed],[root]);Check(store.SearchNames("renamed").Count==0,"Deleted names disappear incrementally");
    var excluded=Path.Combine(root,"node_modules");Directory.CreateDirectory(excluded);var excludedFile=Path.Combine(excluded,"forbidden.txt");File.WriteAllText(excludedFile,"secret");
    await store.UpdatePathsAsync([excludedFile],[root]);Check(store.SearchNames("forbidden").Count==0,"Fast watcher lane respects the same exclusions as full indexing");
    release.Set();await scanning;
    File.WriteAllText(original,"changed_content_with_new_signature");await store.UpdatePathsAsync([original],[root]);
    Check(!store.IsCurrent(originalDocument)&&store.DocumentBodySnapshot(originalDocument) is null,"Metadata change invalidates an in-flight semantic snapshot");
    int beforeReplacement=vectors.Count();await vectors.ReconcileAsync(store);
    Check(vectors.Count()==beforeReplacement&&vectors.Count()>0,"Concurrent reconciliation retains prior reusable vectors while a live file awaits content extraction");
    Check(store.SearchNames("original").Count==1&&store.SearchContent("searchable").Count==0,"Changed file stays discoverable while stale content is removed");
    await IndexAllAsync(store,[root]);Check(store.SearchContent("changed_content_with_new_signature").Count==1,"Background extraction fills content of incrementally updated names");
    var shortBody=Path.Combine(root,"project-source.txt");var weakBody=Path.Combine(root,"library-symbols.txt");
    File.WriteAllText(shortBody,"The xed instruction belongs to our own project.");File.WriteAllText(weakBody,"xedParser xedEncoding xedGenerated");
    await IndexAllAsync(store,[root]);
    Check(store.SearchContent("xed").Any(h=>h.Path==shortBody)&&store.SearchContent("xed").All(h=>h.Path!=weakBody),"Short content query matches an exact token without flooding prefix-only symbols or dropping own source");
    Check(SearchAll(store,"project xed").Any(h=>h.Path==shortBody),"A multiword query can match a filename term plus a body term without weakening short content precision");

    var shortName=Path.Combine(root,"xed-project.txt");File.WriteAllText(shortName,"other content");await store.UpdatePathsAsync([shortName],[root]);
    Check(store.SearchNames("xed").Any(h=>h.Path==shortName)&&SearchAll(store,"xed").Any(h=>h.Path==shortName),"Short filename prefix remains immediately searchable independently of body policy");
    var pathOnly=Path.Combine(root,"xed-packages");Directory.CreateDirectory(pathOnly);
    for(int i=0;i<85;i++)File.WriteAllText(Path.Combine(pathOnly,$"module_{i}.txt"),"unrelated body");
    await store.UpdatePathsAsync([pathOnly],[root]);
    Check(store.SearchNames("xed").First().Path==shortName,"Filename hit ranks before numerous parent-directory hits before applying the result limit");

    var movedFolder=Path.Combine(root,"moved-in");Directory.CreateDirectory(movedFolder);Directory.CreateDirectory(Path.Combine(movedFolder,"inside"));
    var movedFile=Path.Combine(movedFolder,"inside","moved-document.PDF");File.WriteAllText(movedFile,"placeholder");
    var backupFile=Path.Combine(movedFolder,"misleading.pdf.backup");File.WriteAllText(backupFile,"placeholder");
    await store.UpdatePathsAsync([movedFolder],[root]);
    Check(store.SearchNames("moved-document").Single().Path==movedFile,"Moved-in directory event discovers descendant filenames immediately");
    Check(store.SearchNames(".p").Any(h=>h.Path==movedFile)&&store.SearchNames(".pd").Any(h=>h.Path==movedFile)&&store.SearchNames(".pdf").Any(h=>h.Path==movedFile),"Incomplete extensions progressively match indexed final extensions without case sensitivity");
    Check(store.SearchNames(".pd").All(h=>h.Path!=backupFile),"Extension search does not match an earlier dot in a compound filename");
    var movedAgain=Path.Combine(root,"renamed-folder");Directory.Move(movedFolder,movedAgain);await store.UpdatePathsAsync([movedFolder,movedAgain],[root]);
    Check(store.SearchNames("moved-document").Single().Path==Path.Combine(movedAgain,"inside","moved-document.PDF"),"Renamed directory replaces old descendant paths without waiting for a full scan");
    var accessRoot=Path.Combine(temporary,"access-budget");Directory.CreateDirectory(accessRoot);
    var accessIndex=new IndexStore(Path.Combine(temporary,"access-budget.sqlite"));
    var blocked=Path.Combine(accessRoot,"blocked-results");Directory.CreateDirectory(blocked);
    for(int index=0;index<105;index++)File.WriteAllText(Path.Combine(blocked,$"alpha-{index:D3}.pdf"),"rank fixture");
    var visiblePdf=Path.Combine(accessRoot,"alpha_zzz-visible.pdf");File.WriteAllText(visiblePdf,"rank fixture");
    await accessIndex.UpdatePathsAsync([blocked,visiblePdf],[accessRoot]);
    Check(accessIndex.SearchNames(".pdf").All(h=>h.Path!=visiblePdf),"blocked-candidate fixture really places over 100 matches before the visible file");
    accessIndex.ConfigureAccess([accessRoot],[blocked]);
    Check(accessIndex.SearchNames(".pdf").Any(h=>h.Path==visiblePdf),"extension search streams past more than 100 excluded candidates");
    Check(accessIndex.SearchNames("alpha").Any(h=>h.Path==visiblePdf),"lexical search streams past excluded candidates before admitting results");
    using(var canceledExtension=new CancellationTokenSource()){canceledExtension.Cancel();bool observed=false;try{store.SearchNames(".pd",null,canceledExtension.Token);}catch(OperationCanceledException){observed=true;}Check(observed,"Extension queries observe cancellation like text queries");}
    // Recreate the legacy schema without modern triggers referencing its absent column.
    using(var connection=new SqliteConnection("Data Source="+db)){connection.Open();using var command=connection.CreateCommand();command.CommandText="DROP INDEX IF EXISTS files_body_metadata; DROP INDEX IF EXISTS files_extraction_state; DROP INDEX IF EXISTS files_metadata_cover; DROP TRIGGER IF EXISTS catalog_move_body; DROP TRIGGER IF EXISTS catalog_metadata_update; ALTER TABLE files DROP COLUMN body_stamp";command.ExecuteNonQuery();}
    using(var connection=new SqliteConnection("Data Source="+db)){connection.Open();using var command=connection.CreateCommand();command.CommandText="DROP INDEX files_extension; ALTER TABLE files DROP COLUMN extension; DROP TRIGGER files_au; CREATE TRIGGER files_au AFTER UPDATE ON files BEGIN INSERT INTO search(search,rowid,name,path,body) VALUES('delete',old.id,old.name,old.path,old.body); INSERT INTO search(rowid,name,path,body) VALUES(new.id,new.name,new.path,new.body); END";command.ExecuteNonQuery();}
    store=new IndexStore(db);await IndexAllAsync(store,[root],new Inline(p=>last=p));
    Check(last.Updated==0&&store.SearchContent("changed_content_with_new_signature").Count==1,"Legacy schema migration preserves bodies and signatures without re-extraction");
    Check(store.SearchNames(".pd").Any(h=>h.Path.EndsWith("moved-document.PDF")),"Legacy extension migration populates existing files without re-extraction");
    using(var connection=new SqliteConnection("Data Source="+db))
    {
        connection.Open();using var command=connection.CreateCommand();command.CommandText="SELECT sql FROM sqlite_master WHERE name='files_au'";
        Check((command.ExecuteScalar() as string??"").Contains("UPDATE OF name,path,body"),"Legacy broad FTS trigger is upgraded before metadata migrations");
        command.CommandText="SELECT total_changes()";var before=Convert.ToInt64(command.ExecuteScalar());
        command.CommandText="UPDATE files SET extension=extension WHERE path=$p";command.Parameters.AddWithValue("$p",original);command.ExecuteNonQuery();
        command.CommandText="SELECT total_changes()";var after=Convert.ToInt64(command.ExecuteScalar());
        Check(after-before==1,"Metadata-only update writes one file row without rebuilding FTS content or growing its WAL");
    }

    var nested=Path.Combine(root,"nested");Directory.CreateDirectory(nested);var nestedFile=Path.Combine(nested,"nested.txt");File.WriteAllText(nestedFile,"nested_unique_content");
    await IndexAllAsync(store,[root,nested]);await IndexAllAsync(store,[root,nested],new Inline(p=>last=p));
    Check(last.Updated==0&&store.SearchContent("nested_unique_content",nested).Count==1,"Overlapping configured roots retain stable closest-root signatures");
    Check(store.SearchNames("original").Count==1&&store.SearchNames("changed_content_with_new_signature").Count==0,"Fast names search excludes content-only matches");
    using(var canceled=new CancellationTokenSource()){canceled.Cancel();bool observed=false;try{store.SearchContent("original",null,canceled.Token);}catch(OperationCanceledException){observed=true;}Check(observed,"Obsolete file queries observe cancellation");}
    {
        var trailingRoot=Path.Combine(temporary,"trailing-sep-root");Directory.CreateDirectory(trailingRoot);
        var trailingEmpty=Path.Combine(trailingRoot,"EmptyDir");Directory.CreateDirectory(trailingEmpty);
        var trailingFile=Path.Combine(trailingRoot,"deleted.txt");File.WriteAllText(trailingFile,"trailing body");
        var trailingSub=Path.Combine(trailingRoot,"Sub");Directory.CreateDirectory(trailingSub);
        var trailingItem=Path.Combine(trailingSub,"item.txt");File.WriteAllText(trailingItem,"sub item");
        var trailingDb=Path.Combine(temporary,"trailing-sep.sqlite");
        var trailingStore=new IndexStore(trailingDb);trailingStore.ConfigureAccess([trailingRoot]);
        await trailingStore.IndexMetadataAsync([trailingRoot],null,default);
        Directory.Delete(trailingEmpty);
        var emptyReceipts=await trailingStore.UpdateVerifiedPathsAsync([trailingEmpty+Path.DirectorySeparatorChar],[trailingRoot+Path.DirectorySeparatorChar]);
        Check(emptyReceipts.Single() is {Confirmed:true,Changed:true} er&&er.Path==trailingEmpty,"UpdateVerifiedPathsAsync confirms a deleted directory with trailing separator");
        File.Delete(trailingFile);
        var fileReceipts=await trailingStore.UpdateVerifiedPathsAsync([trailingFile+Path.DirectorySeparatorChar],[trailingRoot+Path.DirectorySeparatorChar]);
        Check(fileReceipts.Single() is {Confirmed:true,Changed:true} fr&&fr.Path==trailingFile&&trailingStore.CatalogMetadataForPaths([trailingFile]).Count==0,"UpdateVerifiedPathsAsync confirms a deleted file with trailing separator");
        Directory.Delete(trailingSub,true);
        await trailingStore.UpdatePathsAsync([trailingSub+Path.DirectorySeparatorChar],[trailingRoot+Path.DirectorySeparatorChar]);
        Check(trailingStore.Count()==0,"UpdatePathsAsync removes deleted directory descendants when passed with trailing separator");
    }
    {
        var renameRoot=Path.Combine(temporary,"folder-rename-preserve");Directory.CreateDirectory(renameRoot);
        var oldFolder=Path.Combine(renameRoot,"ProjectA");Directory.CreateDirectory(oldFolder);
        var oldDoc=Path.Combine(oldFolder,"spec.txt");File.WriteAllText(oldDoc,"folder_rename_preserved_body_unique");
        var standalone=Path.Combine(renameRoot,"standalone.txt");File.WriteAllText(standalone,"standalone_delete_body");
        var renameDb=Path.Combine(temporary,"folder-rename-preserve.sqlite");
        var renameStore=new IndexStore(renameDb);renameStore.ConfigureAccess([renameRoot]);
        await IndexAllAsync(renameStore,[renameRoot]);
        Check(renameStore.State()==(2,2,0)&&renameStore.SearchContent("folder_rename_preserved_body_unique").Count==1,"Folder rename fixture starts with extracted bodies");
        var newFolder=Path.Combine(renameRoot,"ProjectB");
        var newDoc=Path.Combine(newFolder,"spec.txt");
        Directory.Move(oldFolder,newFolder);
        var renameReceipts=await renameStore.UpdateVerifiedPathsAsync([oldFolder,newFolder],[renameRoot]);
        Check(renameReceipts.Single(r=>r.Path==oldFolder) is {Confirmed:false,Changed:false}
            &&renameReceipts.Single(r=>r.Path==newFolder) is {Confirmed:false,Changed:true},
            "UpdateVerifiedPathsAsync leaves renamed folder with indexed descendants unconfirmed while publishing the new folder name");
        string? preservedBody;string? preservedAvailability;
        using(var checkDb=new SqliteConnection("Data Source="+renameDb))
        {
            checkDb.Open();using var c=checkDb.CreateCommand();
            c.CommandText="SELECT body FROM files WHERE path=$p";c.Parameters.AddWithValue("$p",oldDoc);
            preservedBody=c.ExecuteScalar() as string;
            c.CommandText="SELECT availability FROM catalog_location WHERE path=$p";
            preservedAvailability=c.ExecuteScalar() as string;
        }
        Check(renameStore.State()==(2,2,0)&&preservedBody=="folder_rename_preserved_body_unique"&&preservedAvailability=="available",
            "UpdateVerifiedPathsAsync does not purge descendant file bodies or mark locations missing before reconciliation");
        File.Delete(standalone);
        var singleDeleteReceipts=await renameStore.UpdateVerifiedPathsAsync([standalone],[renameRoot]);
        Check(singleDeleteReceipts.Single() is {Confirmed:true,Changed:true}
            &&renameStore.State()==(1,1,0)
            &&renameStore.CatalogMetadataForPaths([standalone]).Count==0,
            "Single-file deletion via UpdateVerifiedPathsAsync still deletes and confirms immediately");
        await renameStore.IndexMetadataAsync([renameRoot],null,default);
        Check(renameStore.CatalogMetadataForPaths([oldDoc,newDoc,standalone]).Single().Path==newDoc&&renameStore.SearchNames("ProjectB").Any(h=>h.Path==newFolder),
            "Subsequent reconciliation replaces old folder descendants with renamed paths cleanly");
        if(OperatingSystem.IsWindows())
        {
            using var moveDb=new SqliteConnection("Data Source="+renameDb);
            moveDb.Open();using var c=moveDb.CreateCommand();
            c.CommandText="SELECT count(*) FROM catalog_location old JOIN catalog_location now ON now.file_id=old.file_id AND now.revision_id=old.revision_id WHERE old.path=$old AND old.availability='missing' AND now.path=$now AND now.availability='available'";
            c.Parameters.AddWithValue("$old",oldDoc);c.Parameters.AddWithValue("$now",newDoc);
            Check(Convert.ToInt64(c.ExecuteScalar())==1,"Reconciliation preserves move identity link from old folder path to renamed path");
        }
        var outer=Path.Combine(renameRoot,"Outer");var inner=Path.Combine(outer,"Inner");Directory.CreateDirectory(inner);
        await renameStore.IndexMetadataAsync([renameRoot],null,default);
        var outerRenamed=Path.Combine(renameRoot,"OuterRenamed");Directory.Move(outer,outerRenamed);
        var nestedReceipts=await renameStore.UpdateVerifiedPathsAsync([outer,outerRenamed],[renameRoot]);
        Check(nestedReceipts.Single(r=>r.Path==outer) is {Confirmed:false,Changed:false}
            &&nestedReceipts.Single(r=>r.Path==outerRenamed) is {Confirmed:false,Changed:true},
            "UpdateVerifiedPathsAsync also defers missing folders that have indexed child folders");
    }
    if(args.Contains("--benchmark"))
    {
        var bulk=Path.Combine(temporary,"bulk");Directory.CreateDirectory(bulk);for(int i=0;i<2000;i++)File.WriteAllText(Path.Combine(bulk,$"file_{i}.txt"),$"sensor_temperature_{i}");
        var timer=Stopwatch.StartNew();await IndexAllAsync(store,[bulk]);timer.Stop();Console.WriteLine($"MEASURE 2000 file first metadata+content pass: {timer.Elapsed.TotalMilliseconds:F2} ms");
        timer.Restart();await IndexAllAsync(store,[bulk],new Inline(p=>last=p));timer.Stop();Check(last.Updated==0,"Benchmark unchanged pass performs no content updates");Console.WriteLine($"MEASURE 2000 unchanged metadata check: {timer.Elapsed.TotalMilliseconds:F2} ms");
        var samples=new List<double>();for(int i=0;i<100;i++){timer.Restart();var hits=store.SearchContent("sensor_temperature_1234");timer.Stop();if(hits.Count!=1)throw new Exception("Benchmark query mismatch");samples.Add(timer.Elapsed.TotalMilliseconds);}
        samples.Sort();Console.WriteLine($"MEASURE file query median {samples[50]:F3} ms; p95 {samples[95]:F3} ms (Core SQLite only, excludes WPF/debounce)");
    }
    Console.WriteLine($"{checks} incremental checks passed.");
}
finally{SqliteConnection.ClearAllPools();Directory.Delete(temporary,true);}
sealed class Inline(Action<IndexProgress> action):IProgress<IndexProgress>{public void Report(IndexProgress value)=>action(value);}
