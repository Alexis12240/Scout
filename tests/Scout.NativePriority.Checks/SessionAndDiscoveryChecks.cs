using Microsoft.Data.Sqlite;
using Scout.Core;

static class SessionAndDiscoveryChecks
{
    public static async Task Run(string parent,Action<bool,string> check)
    {
        var root=Path.Combine(parent,"startup-library");Directory.CreateDirectory(root);
        var file=Path.Combine(root,"music-library-respaldo.json");File.WriteAllText(file,"{\"text\":\"respaldo_unique_phrase\"}");
        var store=new IndexStore(Path.Combine(parent,"startup-catalog.sqlite"));store.ConfigureAccess([root]);
        await using var catalog=new CatalogCoordinator(store);
        await catalog.ScanAsync([root],null);
        check(store.SearchNames("music-library-respaldo").Single().Path==file&&store.State().Pending==1,"production discovery publishes JSON name without opening its body");
        check(await catalog.ContinueExtractionAsync([root])&&store.SearchContent("respaldo_unique_phrase").Single().Path==file,"separate production maintenance persists pending JSON content without another scan");
        check(!await catalog.ContinueExtractionAsync([root]),"completed extraction queue becomes idle");
        using(var db=new SqliteConnection("Data Source="+Path.Combine(parent,"startup-catalog.sqlite")))
        {db.Open();using var c=db.CreateCommand();c.CommandText="UPDATE files SET body_version=-1";c.ExecuteNonQuery();}
        check(await catalog.ContinueExtractionAsync([root])&&store.Documents().Single().ContentVersion==0,"incremental maintenance also repairs outdated extractor versions");

        var clock=new Clock();var source=new Source(root,file);
        var journalPath=Path.Combine(parent,"startup-journal.sqlite");
        await using(var journal=new ChangeJournal(journalPath))
        {
            await journal.CommitNtfsAsync(null,new(source.Key,"000000000000000A",100),[],[root]);
            await using var maintenance=new MaintenanceCoordinator(store,journal);
            await maintenance.ReconcileAsync([root],ct=>store.IndexMetadataAsync([root],null,ct));
        }
        clock.Advance(TimeSpan.FromSeconds(10));
        for(int restart=0;restart<3;restart++)
        {
            await using var journal=new ChangeJournal(journalPath);
            var pump=new NtfsChangePump(_=>(source,"fixture"),clock);
            await using var restarted=new CatalogCoordinator(new Backend(store),clock:clock,discoveryDelay:()=>0,nativeChanges:pump);
            await restarted.InitializeSessionAsync([root],journal);
            check((await journal.SnapshotAsync()).Gaps.Count==0,"startup with durable continuous USN creates no synthetic integrity gap: "+restart);
            check(!(await restarted.ApplyChangesAsync([root],journal)).Refresh.Reconcile,"startup keeps saved names and content without heavy reconciliation: "+restart);
            if(restart==0)
            {
                var arrival=Path.Combine(root,"nuevo-respaldo.json");File.WriteAllText(arrival,"{}");journal.TryRecord(root,arrival);await journal.FlushAsync();
                await restarted.ApplyChangesAsync([root],journal);
                check(store.SearchNames("nuevo-respaldo").Single().Path==arrival,"new JSON watcher event is searchable before content extraction");
                var renamed=Path.Combine(root,"respaldo-renombrado.json");File.Move(arrival,renamed);journal.TryRecord(root,arrival);journal.TryRecord(root,renamed);await journal.FlushAsync();
                await restarted.ApplyChangesAsync([root],journal);
                var reopened=new IndexStore(Path.Combine(parent,"startup-catalog.sqlite"),true);reopened.ConfigureAccess([root]);
                check(reopened.SearchNames("nuevo-respaldo").Count==0&&reopened.SearchNames("respaldo-renombrado").Single().Path==renamed,"JSON rename persists the correct path across reopening without a full scan");
            }
        }
        await using(var journal=new ChangeJournal(journalPath))
        {
            var absent=new NtfsChangePump(_=>(null,"unavailable"),clock);
            await using var fallback=new CatalogCoordinator(new Backend(store),clock:clock,discoveryDelay:()=>0,nativeChanges:absent);
            await fallback.InitializeSessionAsync([root],journal);
            // A saved USN cursor can still prove continuity once the service answers.
            check((await journal.SnapshotAsync()).Gaps.Count==0&&!(await fallback.ApplyChangesAsync([root],journal)).Refresh.Reconcile,
                "a session with a saved USN cursor waits for the NTFS service before an offline recovery");
            clock.Advance(CatalogRefreshPolicy.NativeStartupGrace);
            var late=await fallback.ApplyChangesAsync([root],journal);
            check(late.Refresh.Reconcile&&(await journal.SnapshotAsync()).Gaps.Any(g=>g.Reason=="startup-recovery"&&g.IntegrityGeneration>0),"missing native continuity preserves conservative offline integrity recovery");
        }
    }
}
