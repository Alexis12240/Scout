using Microsoft.Data.Sqlite;
using Scout.Core;

static class FolderChecks
{
    public static async Task Run()
    {
        var fixture=Path.Combine(Path.GetTempPath(),"ScoutFolders-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(fixture);
        int checks=0;void Check(bool ok,string label){if(!ok)throw new Exception(label);checks++;Console.WriteLine("PASS "+label);}
        try
        {
            var root=Path.Combine(fixture,"Downloads");Directory.CreateDirectory(root);
            var folder=Path.Combine(root,"ZoomIt");Directory.CreateDirectory(folder);
            var archive=Path.Combine(root,"ZoomIt.zip");File.WriteAllText(archive,"zip fixture");
            File.WriteAllText(Path.Combine(folder,"guide.txt"),"zoom_help_unique");
            var empty=Path.Combine(root,"empty-tools");Directory.CreateDirectory(empty);
            var database=Path.Combine(fixture,"catalog.sqlite");var store=new IndexStore(database);store.ConfigureAccess([root]);
            await store.IndexMetadataAsync([root],null,default);
            var hits=store.SearchNames("ZoomIt");
            Check(hits[0].Path==folder&&hits[0].Kind=="Carpeta"&&hits.Any(h=>h.Path==archive&&h.Kind=="Archivo"),"extracted folder appears before its ZIP while both remain distinct");
            Check(store.SearchNames("empty-tools").Single().Kind=="Carpeta","empty folders are indexed by the Win32 scan");
            var onlyFolders=SearchQuery.Parse("busca la carpeta ZoomIt");
            Check(store.SearchNames(onlyFolders.Text,filter:onlyFolders).Select(hit=>hit.Path).SequenceEqual([folder]),"a folder that is asked for leaves the file with its name out");
            var inside=SearchQuery.Parse("busca guide en la carpeta ZoomIt");
            Check(inside.Text=="guide"&&store.SearchNames(inside.Text,filter:inside).Select(hit=>hit.Path).SequenceEqual([Path.Combine(folder,"guide.txt")])&&store.SearchNames("empty-tools",filter:inside).Count==0,"and what is asked for inside a folder is only looked for there");
            Check(store.CatalogMetadataForPaths([archive,Path.Combine(folder,"guide.txt"),folder,empty]).Count==2&&store.State().Names==2,"folders never become documents or extraction candidates");
            Check(!new ContentAccessPolicy([root]).Check(folder).Allowed&&new ContentAccessPolicy([root]).CheckDirectory(folder).Allowed,"directory authorization does not weaken file-content authorization");
            Check(store.CanAccessDirectory(folder),"opened directory can be checked again before launch");
            Check(store.SearchNames(".zip").All(h=>h.Kind=="Archivo"),"extension searches remain files only");
            var typed=SearchQuery.Parse("ZoomIt ext:zip");Check(store.SearchNames(typed.Text,filter:typed).All(h=>h.Kind=="Archivo"),"structured file filters do not invent folder extensions or sizes");
            for(int turn=0;turn<4&&store.State().Pending>0;turn++)await store.ContinueExtractionAsync();
            Check(store.State().Pending==0&&!await store.ContinueExtractionAsync(),"independent extraction drains file bodies without trying directories");
            var restored=new IndexStore(database,true);restored.ConfigureAccess([root]);
            Check(restored.SearchNames("ZoomIt").First().Path==folder,"folder names survive a read-only reopen");
            restored.ConfigureAccess([root],[folder]);Check(restored.SearchNames("ZoomIt").All(h=>h.Path!=folder),"folder results honor explicit exclusions");
            restored.ConfigureAccess([empty]);Check(restored.SearchNames("ZoomIt").Count==0,"folder results honor currently selected roots");
            var arrival=Path.Combine(root,"NewFolder");Directory.CreateDirectory(arrival);File.WriteAllText(Path.Combine(arrival,"child.txt"),"child");
            var receipts=await store.UpdateVerifiedPathsAsync([arrival],[root]);
            Check(receipts.Single() is {Confirmed:false,Changed:true}&&store.SearchNames("NewFolder").Single().Path==arrival,"directory event publishes its name immediately while retaining descendant uncertainty");
            Check(store.SearchNames("child").Count==0,"single directory receipt does not silently recurse outside its bounded metadata turn");
            await using(var journal=new ChangeJournal(Path.Combine(fixture,"changes.sqlite")))
            await using(var catalog=new CatalogCoordinator(store))
            {
                var other=Path.Combine(root,"OtherFolder");Directory.CreateDirectory(other);journal.TryRecord(root,other);await journal.FlushAsync();
                var update=await catalog.ApplyChangesAsync([root],journal);
                Check(update.Applied>0&&update.Changes.Events.Any(e=>e.Path==other)&&store.SearchNames("OtherFolder").Single().Kind=="Carpeta","coordinator publishes directory progress without falsely confirming its subtree");
            }
            var renamed=Path.Combine(root,"RenamedFolder");Directory.Move(arrival,renamed);await store.UpdatePathsAsync([arrival,renamed],[root]);
            Check(store.SearchNames("NewFolder").Count==0&&store.SearchNames("RenamedFolder").Any(h=>h.Path==renamed&&h.Kind=="Carpeta"),"directory rename removes old path and publishes the new directory");
            Check(store.SearchNames("child").Single().Path==Path.Combine(renamed,"child.txt"),"explicit directory discovery keeps descendant files separate");
            Directory.Delete(renamed,true);await store.UpdatePathsAsync([renamed],[root]);
            Check(store.SearchNames("RenamedFolder").Count==0&&store.SearchNames("child").Count==0,"directory deletion removes folder and descendant file names");
            var trailingEmpty=Path.Combine(root,"TrailingEmpty");Directory.CreateDirectory(trailingEmpty);
            var trailingFile=Path.Combine(root,"trailing-deleted.txt");File.WriteAllText(trailingFile,"trailing file");
            var trailingSub=Path.Combine(root,"TrailingSub");Directory.CreateDirectory(trailingSub);
            var trailingItem=Path.Combine(trailingSub,"trailing-item.txt");File.WriteAllText(trailingItem,"trailing item");
            await store.IndexMetadataAsync([root],null,default);
            Directory.Delete(trailingEmpty);
            var emptyReceipts=await store.UpdateVerifiedPathsAsync([trailingEmpty+Path.DirectorySeparatorChar],[root+Path.DirectorySeparatorChar]);
            Check(emptyReceipts.Single() is {Confirmed:true,Changed:true} emptyReceipt&&emptyReceipt.Path==trailingEmpty,
                "UpdateVerifiedPathsAsync confirms a deleted directory passed with a trailing separator");
            File.Delete(trailingFile);
            var fileReceipts=await store.UpdateVerifiedPathsAsync([trailingFile+Path.DirectorySeparatorChar],[root+Path.DirectorySeparatorChar]);
            Check(fileReceipts.Single() is {Confirmed:true,Changed:true} fileReceipt&&fileReceipt.Path==trailingFile&&store.CatalogMetadataForPaths([trailingFile]).Count==0,
                "UpdateVerifiedPathsAsync confirms a deleted file passed with a trailing separator");
            Directory.Delete(trailingSub,true);
            await store.UpdatePathsAsync([trailingSub+Path.DirectorySeparatorChar],[root+Path.DirectorySeparatorChar]);
            using(var verifyDb=new SqliteConnection("Data Source="+database))
            {
                verifyDb.Open();using var c=verifyDb.CreateCommand();
                c.CommandText="SELECT count(*) FROM catalog_folders WHERE path IN ($e,$s)";
                c.Parameters.AddWithValue("$e",trailingEmpty);c.Parameters.AddWithValue("$s",trailingSub);
                Check(Convert.ToInt64(c.ExecuteScalar())==0&&store.CatalogMetadataForPaths([trailingItem]).Count==0,
                    "trailing directory separator deletions remove catalog_folders rows and descendant files before reconciliation");
            }
            var renameSrc=Path.Combine(root,"RenameSrc");Directory.CreateDirectory(renameSrc);
            var renameFile=Path.Combine(renameSrc,"keep.txt");File.WriteAllText(renameFile,"keep_body_across_verified_rename");
            await store.IndexMetadataAsync([root],null,default);
            while(await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256)>0){}
            var renameDst=Path.Combine(root,"RenameDst");
            Directory.Move(renameSrc,renameDst);
            var renameReceipts=await store.UpdateVerifiedPathsAsync([renameSrc,renameDst],[root]);
            Check(renameReceipts.Single(r=>r.Path==renameSrc) is {Confirmed:false,Changed:false}
                &&renameReceipts.Single(r=>r.Path==renameDst) is {Confirmed:false,Changed:true}
                &&store.Documents().Any(d=>d.Path==renameFile),
                "UpdateVerifiedPathsAsync preserves descendant bodies on folder rename until reconciliation");
            Directory.Delete(renameDst,true);
            Directory.Delete(empty);await store.IndexMetadataAsync([root],null,default);
            using(var db=new SqliteConnection("Data Source="+database))
            {
                db.Open();using var c=db.CreateCommand();c.CommandText="SELECT count(*) FROM catalog_folders WHERE name='empty-tools'";Check(Convert.ToInt64(c.ExecuteScalar())==0,"complete Win32 reconciliation prunes a removed directory");
                c.CommandText="INSERT INTO folder_search(folder_search,rank) VALUES('integrity-check',1)";c.ExecuteNonQuery();Check(true,"folder FTS remains consistent after updates and deletions");
                c.CommandText="DROP TRIGGER folders_ai; DROP TRIGGER folders_ad; DROP TRIGGER folders_au; DROP TABLE folder_search; DROP TABLE catalog_folders; DROP TABLE catalog_folder_coverage";c.ExecuteNonQuery();
            }
            var legacy=new IndexStore(database,true);legacy.ConfigureAccess([root]);
            Check(legacy.SearchNames("ZoomIt").Any(h=>h.Path==archive),"read-only legacy catalogue works without folder tables");
            var migrated=new IndexStore(database);migrated.ConfigureAccess([root]);var before=await migrated.ReconciliationEvidenceAsync([root]);
            Check(!before.Single().FoldersReady&&migrated.SearchContent("zoom_help_unique").Count==1,"folder migration preserves existing text and marks only folder coverage pending");
            Check(new CatalogRefreshPolicy().Decide([root],[new(root,true,DateTimeOffset.UtcNow,"fixture")],new(0,[],[]),before).Reconcile,"existing complete file catalogue schedules one folder discovery pass");
            await migrated.IndexMetadataAsync([root],null,default);
            Check((await migrated.ReconciliationEvidenceAsync([root])).Single().FoldersReady&&migrated.SearchNames("ZoomIt").First().Path==folder,"normal reconciliation completes folder coverage without reextracting files");
            using var cancel=new CancellationTokenSource();cancel.Cancel();bool cancelled=false;try{migrated.SearchNames("ZoomIt",token:cancel.Token);}catch(OperationCanceledException){cancelled=true;}Check(cancelled,"folder name query honors cancellation");
            Console.WriteLine($"{checks} folder checks passed.");
        }
        finally{SqliteConnection.ClearAllPools();Directory.Delete(fixture,true);}
    }
}
