using Scout.Core;
using Microsoft.Data.Sqlite;
using System.Text;
static class IntegrityChecks
{
    sealed class Observer:IContentRevisionObserver
    {
        public readonly Dictionary<string,string?> Tokens=new(StringComparer.OrdinalIgnoreCase);public int Calls;public Action? OnObserve;
        public string? Observe(FileStream source){Calls++;OnObserve?.Invoke();return Tokens.GetValueOrDefault(source.Name);}
    }
    static long Count(string path,string sql){using var db=new SqliteConnection("Data Source="+path);db.Open();using var c=db.CreateCommand();c.CommandText=sql;return Convert.ToInt64(c.ExecuteScalar());}
    public static async Task Run(string directory,Action<bool,string> check)
    {
        string root=Path.Combine(directory,"integrity-library");Directory.CreateDirectory(root);string changed=Path.Combine(root,"changed.txt"),stable=Path.Combine(root,"stable.txt");File.WriteAllText(changed,"alpha");File.WriteAllText(stable,"stable");
        var observer=new Observer();observer.Tokens[changed]="native-before";observer.Tokens[stable]="native-stable";
        string db=Path.Combine(directory,"integrity-catalog.sqlite");var store=new IndexStore(db,false,null,observer);store.ConfigureAccess([root]);await using var catalog=new CatalogCoordinator(store);await catalog.ScanAsync([root],null);
        async Task ExtractPending()
        {
            // Discovery now confirms names independently; the production
            // maintenance lane must still materialize every pending body.
            for(int turn=0;turn<8&&store.State().Pending>0;turn++)await catalog.ContinueExtractionAsync([root]);
            if(store.State().Pending>0)throw new Exception("Independent extraction did not drain the two-file fixture.");
        }
        await ExtractPending();
        var old=store.Documents().Single(d=>d.Path==changed);var untouched=store.Documents().Single(d=>d.Path==stable);
        check(Count(db,"SELECT count(*) FROM catalog_source_revision WHERE token IS NOT NULL")==2,"successful extraction commits its source-revision observation with the body");
        await using var journal=new ChangeJournal(Path.Combine(directory,"integrity-journal.sqlite"));await using var maintenance=new MaintenanceCoordinator(store,journal);
        DateTime stamp=File.GetLastWriteTimeUtc(changed);File.WriteAllText(changed,"bravo");File.SetLastWriteTimeUtc(changed,stamp);observer.Tokens[changed]="native-after";
        journal.TryGap(root,"usn-read-gap");await journal.FlushAsync();journal.TryGap(root,"incremental-update-unverified");await journal.FlushAsync();var before=await journal.SnapshotAsync(512,[root]);
        check(before.Gaps.Single() is {Reason:"incremental-update-unverified",IntegrityGeneration:>0},"later namespace diagnostics cannot erase durable content uncertainty");
        var result=await maintenance.ReconcileAsync([root],async ct=>
        {
            check(!store.IsCurrent(old)&&store.IsCurrent(untouched)&&store.SearchNames("changed").Count==1,"integrity repair invalidates stale body before namespace scan while preserving useful names and unchanged content");
            await catalog.ScanAsync([root],null,ct);
        });
        await ExtractPending();
        var fresh=store.Documents().Single(d=>d.Path==changed);
        check(fresh.RevisionEpoch==old.RevisionEpoch+1&&store.SearchContent("bravo").Count==1&&store.SearchContent("alpha").Count==0,"lost same-size same-timestamp write is reconstructed under a new epoch through actual reconciliation");
        check(store.IsCurrent(untouched)&&store.IntegrityRecovery is {Active:false,Invalidated:1,Preserved:1},"matching native observations preserve unchanged derivatives without reconstructing the whole root");
        check(Count(db,"SELECT count(*) FROM catalog_integrity_history WHERE body='alpha'")==1&&result.Remaining.Gaps.Count==0,"old body is archived and journal uncertainty clears only after a complete scan");
        int calls=observer.Calls;await store.PrepareGapRecoveryAsync(before,[root]);
        check(observer.Calls==calls&&store.IsCurrent(fresh),"replaying an already committed recovery watermark does not re-invalidate completed work");
        journal.TryGap(root,"watcher-overflow");await journal.FlushAsync();var newer=await journal.SnapshotAsync(512,[root]);await store.PrepareGapRecoveryAsync(newer,[root]);calls=observer.Calls;await store.PrepareGapRecoveryAsync(before,[root]);
        check(observer.Calls==calls&&store.IsCurrent(fresh),"an older recovery snapshot cannot overwrite a newer generation's ledger");
        await maintenance.ReconcileAsync([root],ct=>catalog.ScanAsync([root],null,ct));
        journal.TryGap(root,"usn-namespace-change");await journal.FlushAsync();var namesOnly=await journal.SnapshotAsync(512,[root]);calls=observer.Calls;await store.PrepareGapRecoveryAsync(namesOnly,[root]);
        check(namesOnly.Gaps.Single().IntegrityGeneration==0&&observer.Calls==calls,"known namespace-only reconciliation does not launch a content integrity audit");
        await maintenance.ReconcileAsync([root],ct=>catalog.ScanAsync([root],null,ct));
        // A journal replacement changes the meaning of USN numbers. Even identical
        // per-file tokens cannot certify continuity across that domain boundary.
        string hashDb=Path.Combine(directory,"content-hashes.sqlite");var hashes=new ResumableFileHashStore(hashDb);using var bytes=new MemoryStream(Encoding.UTF8.GetBytes("bravo"));hashes.Advance(changed,"local-user",bytes,()=>"same-usn-domain");
        await journal.CommitNtfsAsync(null,new("volume","journal-replaced",100),[],[root]);var replaced=await journal.SnapshotAsync(512,[root]);
        check(replaced.Gaps.Single().RevisionDomainChanged,"new USN revision domain remains a distinct sticky recovery requirement");
        calls=observer.Calls;await store.PrepareGapRecoveryAsync(replaced,[root]);
        long forcedInvalidated=store.IntegrityRecovery.Invalidated;
        check(observer.Calls==calls,"changed revision domain invalidates without redundant per-file observations");
        await maintenance.ReconcileAsync([root],ct=>catalog.ScanAsync([root],null,ct));
        await ExtractPending();
        var replacement=store.Documents().Single(d=>d.Path==changed);
        check(replacement.RevisionEpoch==fresh.RevisionEpoch+1&&forcedInvalidated==2,"journal replacement conservatively rejects old per-file markers even when their values compare equal");
        bytes.Position=0;var pending=hashes.Advance(changed,"local-user",bytes,()=>"same-usn-domain",completedOnly:true);
        check(pending.State=="partial"&&pending.BytesRead==0,"journal-domain recovery fences and resets completed SHA checkpoints without trusting recycled native numbers");
        // New journal identity prevents generation reuse after its database is rebuilt.
        await using var recreated=new ChangeJournal(Path.Combine(directory,"new-integrity-journal.sqlite"));stamp=File.GetLastWriteTimeUtc(changed);File.WriteAllText(changed,"delta");File.SetLastWriteTimeUtc(changed,stamp);observer.Tokens[changed]="native-third";recreated.TryGap(root,"startup-recovery");await recreated.FlushAsync();var recreatedSnapshot=await recreated.SnapshotAsync(512,[root]);
        await store.PrepareGapRecoveryAsync(recreatedSnapshot,[root]);
        check(recreatedSnapshot.JournalIdentity!=before.JournalIdentity&&!store.IsCurrent(replacement),"recreated journal generation one cannot reuse an earlier journal's recovery receipt");
        await using var burst=new ChangeJournal(Path.Combine(directory,"burst-journal.sqlite"));for(int i=0;i<520;i++)burst.TryRecord(root,Path.Combine(root,"metadata-"+i));burst.TryRecord(root,changed,true);await burst.FlushAsync();var bounded=await burst.SnapshotAsync(512,[root]);
        check(bounded.Truncated&&bounded.Events.All(e=>!e.ContentChanged)&&bounded.ContentChangedRoots.Contains(root),"bounded snapshot still reports content writes beyond its visible event page");
        await Resume(directory,check);
    }
    static async Task Resume(string directory,Action<bool,string> check)
    {
        string root=Path.Combine(directory,"integrity-bulk");Directory.CreateDirectory(root);for(int i=0;i<130;i++)File.WriteAllText(Path.Combine(root,$"file-{i:D3}.txt"),"body");
        var observer=new Observer();string path=Path.Combine(directory,"bulk-integrity.sqlite");var store=new IndexStore(path,false,null,observer);store.ConfigureAccess([root]);await store.UpdatePathsAsync(Directory.GetFiles(root),[root]);
        var snapshot=new ChangeSnapshot(100,[],[new(root,"overflow",100){IntegrityGeneration=100}]){JournalIdentity="bulk-fixture"};
        // An unread file has nothing a lost write could make stale: recovery leaves it
        // alone so a read in flight is not discarded.
        string unread=Path.Combine(directory,"integrity-unread");Directory.CreateDirectory(unread);File.WriteAllText(Path.Combine(unread,"pending.txt"),"body");
        string unreadDb=Path.Combine(directory,"unread-integrity.sqlite");var unreadStore=new IndexStore(unreadDb,false,null,observer);unreadStore.ConfigureAccess([unread]);await unreadStore.UpdatePathsAsync(Directory.GetFiles(unread),[unread]);
        long unreadPending=Count(unreadDb,"SELECT count(*) FROM files WHERE body_stamp!=stamp");
        await unreadStore.PrepareGapRecoveryAsync(new ChangeSnapshot(100,[],[new(unread,"overflow",100){IntegrityGeneration=100}]){JournalIdentity="unread-fixture"},[unread]);
        check(unreadPending==1&&Count(unreadDb,"SELECT count(*) FROM files WHERE content_epoch=0")==1&&unreadStore.IntegrityRecovery is {Invalidated:0},"integrity recovery does not re-stamp a file that has not been read yet");
        // The audit below concerns files whose contents were already read.
        using(var db=new SqliteConnection("Data Source="+path)){db.Open();using var c=db.CreateCommand();c.CommandText="UPDATE files SET body='body',body_stamp=stamp; INSERT INTO catalog_source_revision SELECT path,stamp-1,bytes,content_epoch,'older-revision' FROM files";c.ExecuteNonQuery();}
        using(var db=new SqliteConnection("Data Source="+path)){db.Open();using var c=db.CreateCommand();c.CommandText="CREATE TRIGGER fail_audit BEFORE UPDATE OF content_epoch ON files WHEN NEW.path LIKE '%file-001.txt' BEGIN SELECT RAISE(ABORT,'fixture integrity failure'); END;";c.ExecuteNonQuery();}
        bool failed=false;try{await store.PrepareGapRecoveryAsync(snapshot,[root]);}catch(SqliteException){failed=true;}
        check(failed&&Count(path,"SELECT count(*) FROM files WHERE content_epoch<>0")==0&&Count(path,"SELECT count(*) FROM catalog_integrity_history")==0&&Count(path,"SELECT count(*) FROM catalog_integrity_recovery")==0,"failed recovery transaction rolls back epochs history and cursor together");
        check(observer.Calls==0,"missing saved revision markers require no file observation even in a failed transaction");
        check(store.IntegrityRecovery is {Active:false,Invalidated:0,Pages:0},"failed recovery never reports rolled-back mutations as confirmed progress");
        using(var db=new SqliteConnection("Data Source="+path)){db.Open();using var c=db.CreateCommand();c.CommandText="DROP TRIGGER fail_audit; INSERT OR REPLACE INTO catalog_source_revision SELECT path,stamp,bytes,content_epoch,'saved-revision' FROM files";c.ExecuteNonQuery();}observer.Calls=0;
        using var cancel=new CancellationTokenSource();observer.OnObserve=()=>{if(observer.Calls==129)cancel.Cancel();};bool stopped=false;
        try{await store.PrepareGapRecoveryAsync(snapshot,[root],cancel.Token);}catch(OperationCanceledException){stopped=true;}
        check(stopped&&Count(path,"SELECT count(*) FROM files WHERE content_epoch=1")==128&&Count(path,"SELECT count(*) FROM files WHERE content_epoch=0")==2,"cancelled audit commits only its first 128-entry quantum and retains the exact durable cursor");
        observer.OnObserve=null;var reopened=new IndexStore(path,false,null,observer);reopened.ConfigureAccess([root]);await reopened.PrepareGapRecoveryAsync(snapshot,[root]);
        check(Count(path,"SELECT count(*) FROM files WHERE content_epoch=1")==130&&Count(path,"SELECT count(*) FROM files WHERE content_epoch>1")==0,"reopened audit resumes its cursor without invalidating the first batch twice");
        check(reopened.IntegrityRecovery is {Active:false,Checked:2,Invalidated:2},"recovery drains physically and reports only the resumed work without an idle task");
        await ScopedEventAndUnsupportedChecks(directory, check);
    }
    static async Task ScopedEventAndUnsupportedChecks(string directory, Action<bool, string> check)
    {
        string root = Path.Combine(directory, "scoped-and-unsupported");
        Directory.CreateDirectory(root);
        string changed = Path.Combine(root, "changed.txt");
        string stable = Path.Combine(root, "stable.txt");
        string diagram = Path.Combine(root, "Diagrama.vsdx");
        File.WriteAllText(changed, "alpha");
        File.WriteAllText(stable, "stable");
        File.WriteAllBytes(diagram, [1, 2, 3, 4]);
        var observer = new Observer();
        observer.Tokens[changed] = "t-changed-1";
        observer.Tokens[stable] = "t-stable-1";
        observer.Tokens[diagram] = "t-diagram-1";
        string db = Path.Combine(directory, "scoped-catalog.sqlite");
        var store = new IndexStore(db, false, null, observer);
        store.ConfigureAccess([root]);
        await using var catalog = new CatalogCoordinator(store);
        await catalog.ScanAsync([root], null);
        for (int turn = 0; turn < 12 && store.State().Pending > 0; turn++) await catalog.ContinueExtractionAsync([root]);
        check(Count(db, "SELECT count(*) FROM catalog_extraction WHERE coverage='Unsupported' AND path LIKE '%Diagrama.vsdx'") == 1,
            "unsupported fixture enters catalog_extraction with Unsupported coverage");
        int callsBefore = observer.Calls;
        await using var journal = new ChangeJournal(Path.Combine(directory, "scoped-journal.sqlite"));
        var stamp = File.GetLastWriteTimeUtc(changed);
        File.WriteAllText(changed, "bravo");
        File.SetLastWriteTimeUtc(changed, stamp);
        observer.Tokens[changed] = "t-changed-2";
        journal.TryRecord(root, changed, contentChanged: true);
        await journal.FlushAsync();
        var scoped = await journal.SnapshotAsync(512, [root]);
        await store.PrepareGapRecoveryAsync(scoped, [root]);
        check(observer.Calls - callsBefore == 1, "untruncated ContentChanged root audits only the changed path without a full-root scan");
        check(Count(db, "SELECT content_epoch FROM files WHERE path LIKE '%changed.txt'") == 1
            && Count(db, "SELECT content_epoch FROM files WHERE path LIKE '%stable.txt'") == 0,
            "scoped ContentChanged recovery advances only the edited file epoch and leaves stable peers untouched");
        observer.Tokens[diagram] = "t-diagram-2";
        journal.TryGap(root, "watcher-overflow");
        await journal.FlushAsync();
        var gap = await journal.SnapshotAsync(512, [root]);
        await store.PrepareGapRecoveryAsync(gap, [root]);
        check(Count(db, "SELECT count(*) FROM files WHERE content_epoch>0 AND path LIKE '%Diagrama.vsdx'") == 0,
            "unsupported empty-body files never bump content_epoch during full gap recovery");
        // Missing token observation never weakens tokened recovery to metadata-only matching.
        observer.Tokens[stable] = null;
        journal.TryRecord(root, stable, contentChanged: true);
        await journal.FlushAsync();
        await store.PrepareGapRecoveryAsync(await journal.SnapshotAsync(512, [root]), [root]);
        check(Count(db, "SELECT content_epoch FROM files WHERE path LIKE '%stable.txt'") == 1,
            "unobservable tokened file invalidates strictly rather than trusting stamp/bytes metadata");
        // Durable cursor on selectedTargeted resumes >128-path batches without re-auditing slice 1.
        string tRoot = Path.Combine(directory, "targeted-resume-root");
        Directory.CreateDirectory(tRoot);
        var targetedFiles = Enumerable.Range(0, 140).Select(i =>
        {
            string p = Path.Combine(tRoot, $"item-{i:D3}.txt");
            File.WriteAllText(p, $"body {i}");
            return p;
        }).ToArray();
        string tDb = Path.Combine(directory, "targeted-resume.sqlite");
        var tObs = new Observer();
        foreach (string p in targetedFiles) tObs.Tokens[p] = "tok-initial";
        var tStore = new IndexStore(tDb, false, null, tObs);
        tStore.ConfigureAccess([tRoot]);
        await tStore.UpdatePathsAsync(targetedFiles, [tRoot]);
        using (var cdb = new SqliteConnection("Data Source=" + tDb))
        {
            cdb.Open();
            using var seed = cdb.CreateCommand();
            seed.CommandText = "UPDATE files SET body='body',body_stamp=stamp; INSERT INTO catalog_source_revision SELECT path,stamp,bytes,content_epoch,'tok-old' FROM files;";
            seed.ExecuteNonQuery();
        }
        await using var tJournal = new ChangeJournal(Path.Combine(directory, "targeted-resume-journal.sqlite"));
        foreach (string p in targetedFiles) tJournal.TryRecord(tRoot, p, contentChanged: true);
        await tJournal.FlushAsync();
        var tSnap = await tJournal.SnapshotAsync(512, [tRoot]);
        tObs.Calls = 0;
        using var tCancel = new CancellationTokenSource();
        tObs.OnObserve = () => { if (tObs.Calls == 129) tCancel.Cancel(); };
        bool tCanceled = false;
        try { await tStore.PrepareGapRecoveryAsync(tSnap, [tRoot], tCancel.Token); }
        catch (OperationCanceledException) { tCanceled = true; }
        check(tCanceled && Count(tDb, "SELECT count(*) FROM files WHERE content_epoch=1") == 128 && Count(tDb, "SELECT count(*) FROM catalog_integrity_recovery WHERE state='targeted_running'") == 1,
            "targeted recovery persists a durable targeted_running cursor after slice 1 cancellation");
        tObs.OnObserve = null;
        await tStore.PrepareGapRecoveryAsync(tSnap, [tRoot]);
        check(Count(tDb, "SELECT count(*) FROM files WHERE content_epoch=1") == 140 && Count(tDb, "SELECT count(*) FROM catalog_integrity_recovery WHERE state='targeted_complete'") == 1,
            "resumed targeted recovery finishes remaining slices and transitions to targeted_complete");
    }
}
