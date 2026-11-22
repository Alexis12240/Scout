using Scout.Core;
using Microsoft.Data.Sqlite;
static class ReconciliationChecks
{
    static void Sql(string file,string sql){using var db=new SqliteConnection("Data Source="+file);db.Open();using var c=db.CreateCommand();c.CommandText=sql;c.ExecuteNonQuery();}
    static long Count(string file,string sql){using var db=new SqliteConnection("Data Source="+file);db.Open();using var c=db.CreateCommand();c.CommandText=sql;return Convert.ToInt64(c.ExecuteScalar());}
    static float[] V(){var v=new float[256];v[0]=1;return v;}
    public static async Task Run(string parent,Action<bool,string> check)
    {
        string root=Path.Combine(parent,"reconcile-pages");Directory.CreateDirectory(root);string catalog=Path.Combine(root,"catalog.sqlite"),side=Path.Combine(root,"vectors.sqlite");var index=new IndexStore(catalog);index.ConfigureAccess([root]);var vectors=new SemanticStore(side,0);
        using(var db=new SqliteConnection("Data Source="+catalog)){db.Open();using var tx=db.BeginTransaction();using var c=db.CreateCommand();c.Transaction=tx;c.CommandText="INSERT INTO files(path,name,root,stamp,bytes,body,body_stamp,extension) VALUES($p,$n,$r,1,4,'body',1,'.txt')";c.Parameters.Add("$p",SqliteType.Text);c.Parameters.Add("$n",SqliteType.Text);c.Parameters.AddWithValue("$r",root);for(int i=0;i<260;i++){c.Parameters["$p"].Value=Path.Combine(root,$"live-{i:D3}.txt");c.Parameters["$n"].Value=$"live-{i:D3}.txt";c.ExecuteNonQuery();}tx.Commit();}
        for(int i=0;i<260;i++)
        {
            var live=index.CatalogMetadataForPaths([Path.Combine(root,$"live-{i:D3}.txt")]).Single();vectors.Put(live,"p",["body"],[V()],256);
            var missing=live with{Path=Path.Combine(root,$"missing-{i:D3}.txt")};vectors.Put(missing,"p",["body"],[V()],256);vectors.SavePending(missing,"p",0,[V()],256,["body"]);
        }
        var first=index.CatalogMetadataForPaths([Path.Combine(root,"live-000.txt")]).Single();vectors.SavePending(first,"p",0,[V()],256,["body"]);index.ConfigureAccess([root],[first.Path]);
        var full=await vectors.ReconcileAsync(index);
        check(full.PublishedRemoved==260&&full.PendingRevisionsRemoved==260&&full.MaxPageSize==128&&full.Pages>=6,"paged reconciliation removes all confirmed orphans across multiple published and pending pages");
        check(vectors.Count()==260&&vectors.PendingCount([first],"p",256)==1,"catalogue membership retains vectors and checkpoints even for currently excluded sources");
        await vectors.ReconcileAsync(index);var idle=await vectors.ReconcileAsync(index);
        check(idle.Cached&&idle.Examined==0&&idle.Pages==0,"unchanged reconciliation skips enumeration rather than allocating another catalogue snapshot");
        Sql(catalog,"DELETE FROM files WHERE name='live-000.txt'");var delta=await vectors.ReconcileAsync(index);
        check(delta.Incremental&&delta.Examined<=2&&delta.PublishedRemoved==1&&delta.PendingRevisionsRemoved==1,"one source deletion reconciles only its published and pending records through durable path deltas");
        var second=index.CatalogMetadataForPaths([Path.Combine(root,"live-001.txt")]).Single();vectors.SavePending(second,"p",0,[V()],256,["body"]);await vectors.ReconcileAsync(index);
        Sql(catalog,"UPDATE files SET content_epoch=content_epoch+1 WHERE name='live-001.txt'");var changed=await vectors.ReconcileAsync(index);
        check(changed.Incremental&&changed.PendingRevisionsRemoved==1&&vectors.Count()==259,"epoch delta removes stale checkpoints while retaining published vectors for guarded input reuse");
        await vectors.ReconcileAsync(index);
        var overflow=index.CatalogMetadataForPaths([Path.Combine(root,"live-002.txt")]).Single();vectors.SavePending(overflow,"p",0,[V()],256,["body"]);await vectors.ReconcileAsync(index);
        using(var db=new SqliteConnection("Data Source="+catalog)){db.Open();using var tx=db.BeginTransaction();using var c=db.CreateCommand();c.Transaction=tx;c.CommandText="UPDATE files SET content_epoch=content_epoch+1 WHERE name='live-002.txt'";for(int i=0;i<8200;i++)c.ExecuteNonQuery();tx.Commit();}
        var repaired=await vectors.ReconcileAsync(index);
        check(!repaired.Incremental&&repaired.PendingRevisionsRemoved==1&&Count(catalog,"SELECT count(*) FROM catalog_metadata_changes")<=8192,"overflowed source delta ring forces a safe full scan and keeps the journal bounded");
        Sql(catalog,"UPDATE catalog_metadata_generation SET identity='recreated',revision=0");var reset=await vectors.ReconcileAsync(index);
        check(!reset.Cached&&!reset.Incremental,"recreated source generation cannot reuse an earlier reconciliation receipt");
        var graph=new DurableWorkGraph(index.WorkGraphPath);var ordering=CrossDomainDispatcher.ForGraph(graph);var held=new List<CrossDomainDispatcher.Turn>();
        var orphan=first with{Path=Path.Combine(root,"cancel-orphan.txt")};vectors.Put(orphan,"p",["body"],[V()],256);
        try
        {
            for(int i=0;i<ResourceGovernor.Process.WorkBudget.MaxConcurrent;i++){string id="reconcile-held-"+i;held.Add(await ordering.EnterAsync(new(new(id,id,"fixture","fixture",10,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),new()),WorkDispatchRoute.Extraction)));}
            using var stop=new CancellationTokenSource();var pending=vectors.ReconcileAsync(index,graph,stop.Token);
            for(int i=0;i<500&&ordering.Snapshot.Waiting==0&&!pending.IsCompleted;i++)await Task.Delay(10);
            check(ordering.Snapshot.Waiting==1&&vectors.Current(orphan,"p"),"reconciliation joins shared ordering before mutating its next bounded page");
            stop.Cancel();bool cancelled=false;try{await pending;}catch(OperationCanceledException){cancelled=true;}
            check(cancelled&&vectors.Current(orphan,"p")&&ordering.Snapshot.Active==held.Count,"cancelled reconciliation retains its uncommitted page and never releases another owner's turn");
        }
        finally{foreach(var turn in held)turn.Dispose();}
        await vectors.ReconcileAsync(index);check(!vectors.Current(orphan,"p"),"reconciliation resumes safely after ordering cancellation");
        var sameSignature=first with{Path=Path.Combine(root,"same-signature-publisher.txt")};vectors.Put(sameSignature,"p",["old"],[V()],256);bool replaced=false;
        var guarded=await vectors.ReconcileAsync(index,progress:new Inline(page=>{if(!replaced){replaced=true;vectors.Put(sameSignature,"p",["replacement"],[V()],256);}}));
        check(guarded.DeferredPages>0&&vectors.Current(sameSignature,"p"),"a replacement publication with the same signature survives a reconciliation page captured before its commit");
        var followup=await vectors.ReconcileAsync(index);
        check(!followup.Cached&&!vectors.Current(sameSignature,"p"),"deferred reconciliation is never cached as complete and rechecks the newer state on the next pass");
        var empty=new IndexStore(Path.Combine(root,"empty.sqlite"));await vectors.ReconcileAsync(empty);
        check(vectors.Count()==0,"pooled sidecar connections detach the prior catalogue before reconciling against another source");
        await Moves(parent,check);
    }
    static async Task Moves(string parent,Action<bool,string> check)
    {
        string root=Path.Combine(parent,"text-move-pages");Directory.CreateDirectory(root);var files=Enumerable.Range(0,132).Select(i=>Path.Combine(root,$"new-{i:D3}.txt")).ToArray();foreach(string file in files)File.WriteAllText(file,"exact relocation input "+Path.GetFileName(file));
        string catalog=Path.Combine(parent,"text-moves-catalog.sqlite"),side=Path.Combine(parent,"text-moves-vectors.sqlite");var index=new IndexStore(catalog);index.ConfigureAccess([root]);await index.IndexMetadataAsync([root],null,default);while(await index.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256)>0){}var vectors=new SemanticStore(side,0);
        var documents=index.Documents().OrderBy(d=>d.Path,StringComparer.Ordinal).ToArray();
        for(int i=0;i<documents.Length;i++)
        {
            var doc=documents[i];string oldPath=Path.Combine(root,$"old-{i:D3}.txt");
            using(var db=new SqliteConnection("Data Source="+catalog)){db.Open();using var c=db.CreateCommand();c.CommandText="UPDATE catalog_instance SET provider='win32_file_id' WHERE id=(SELECT file_id FROM catalog_location WHERE path=$new);INSERT INTO catalog_location SELECT $old,root,file_id,revision_id,'missing',observed_at FROM catalog_location WHERE path=$new";c.Parameters.AddWithValue("$new",doc.Path);c.Parameters.AddWithValue("$old",oldPath);c.ExecuteNonQuery();}
            var old=doc with{Path=oldPath,Title=Path.GetFileName(oldPath)};var chunks=SemanticMath.Chunks(index.DocumentBodySnapshot(doc)!);
            if(i>=130)vectors.SavePending(old,"p",0,[V()],256,chunks,old.Title);else vectors.Put(old,"p",chunks,[V()],256);
        }
        // Synthetic SQL relationships test page-wide ambiguity and exact inputs.
        // They do not establish native Windows identity or substitute a hash proof.
        using(var db=new SqliteConnection("Data Source="+catalog)){db.Open();using var c=db.CreateCommand();c.CommandText="INSERT INTO catalog_location SELECT $alias,root,file_id,revision_id,'available',observed_at FROM catalog_location WHERE path=$one;INSERT INTO catalog_location SELECT $history,root,file_id,revision_id,'missing',observed_at FROM catalog_location WHERE path=$two";c.Parameters.AddWithValue("$alias",Path.Combine(root,"zz-alias.txt"));c.Parameters.AddWithValue("$history",Path.Combine(root,"zz-history.txt"));c.Parameters.AddWithValue("$one",documents[0].Path);c.Parameters.AddWithValue("$two",documents[1].Path);c.ExecuteNonQuery();}
        var competing=documents[1] with{Path=Path.Combine(root,"zz-history.txt"),Title="zz-history.txt"};vectors.Put(competing,"p",SemanticMath.Chunks(index.DocumentBodySnapshot(documents[1])!),[V()],256);
        var moved=await vectors.RelocateExactMovesAsync(index,"p",256);
        check(moved.MovedDocuments==130&&moved.PendingDocuments==2&&moved.Pages==2&&moved.MaxPageSize==128,"paged relocation preserves exact completed and pending vector reuse beyond the first 128 candidates");
        var oldFirst=documents[0] with{Path=Path.Combine(root,"old-000.txt"),Title="old-000.txt"};
        check(vectors.Current(oldFirst,"p")&&!vectors.Current(documents[0],"p")&&!vectors.Current(documents[1],"p"),"hard-link alternatives and competing histories outside the page prevent ambiguous relocation");
        string waiting=documents[0].Path;
        using(var db=new SqliteConnection("Data Source="+catalog)){db.Open();using var c=db.CreateCommand();c.CommandText="UPDATE files SET body='',body_stamp=-1 WHERE path=$p";c.Parameters.AddWithValue("$p",waiting);c.ExecuteNonQuery();}
        var retained=await vectors.ReconcileAsync(index);
        check(retained.RetainedMoves>=2&&vectors.Current(oldFirst,"p"),"reconciliation retains move-source vectors while their destination is still unavailable or awaiting extraction");
        using(var db=new SqliteConnection("Data Source="+catalog)){db.Open();using var c=db.CreateCommand();c.CommandText="DELETE FROM files WHERE path=$p";c.Parameters.AddWithValue("$p",waiting);c.ExecuteNonQuery();}
        var gone=await vectors.ReconcileAsync(index);
        check(gone.Incremental&&!vectors.Current(oldFirst,"p"),"target deletion expands its delta to missing aliases so retained move sources do not become permanent orphans");
        // An earlier empty missing history must not poison a later rename.
        var rename=documents[2];string renamed=Path.Combine(root,"renamed-again.txt");File.Move(rename.Path,renamed);
        using(var db=new SqliteConnection("Data Source="+catalog)){db.Open();using var c=db.CreateCommand();c.CommandText="UPDATE catalog_location SET availability='missing' WHERE path=$old;INSERT INTO catalog_location SELECT $new,root,file_id,revision_id,'available',observed_at FROM catalog_location WHERE path=$old;UPDATE files SET path=$new,name='renamed-again.txt' WHERE path=$old";c.Parameters.AddWithValue("$old",rename.Path);c.Parameters.AddWithValue("$new",renamed);c.ExecuteNonQuery();}
        var again=await vectors.RelocateExactMovesAsync(index,"p",256);
        var newDoc=index.CatalogMetadataForPaths([renamed]).Single();
        check(again.MovedDocuments==1&&vectors.Current(newDoc,"p"),"repeated rename reuses surviving vectors despite earlier missing histories without derived input");
        var dispatcher=CrossDomainDispatcher.ForGraph(new(index.WorkGraphPath));check(dispatcher.Snapshot is {Active:0,Waiting:0},"paged relocation and reconciliation leave no shared turn active at rest");
    }
    sealed class Inline(Action<SemanticReconciliationPage> report):IProgress<SemanticReconciliationPage>{public void Report(SemanticReconciliationPage page)=>report(page);}

}
