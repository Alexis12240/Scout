using Scout.Core;
static class SharedDispatchChecks
{
    public static async Task Run(string folder,Action<bool,string> check)
    {
        string library=Path.Combine(folder,"shared-library");Directory.CreateDirectory(library);
        string path=Path.Combine(library,"named.txt");await File.WriteAllTextAsync(path,"shared maintenance source");
        var store=new IndexStore(Path.Combine(folder,"shared-index.sqlite"));store.ConfigureAccess([library]);
        var graph=new DurableWorkGraph(store.WorkGraphPath);var dispatcher=CrossDomainDispatcher.ForGraph(graph);
        var held=new List<CrossDomainDispatcher.Turn>();
        await using var journal=new ChangeJournal(Path.Combine(folder,"shared-journal.sqlite"));
        await using var maintenance=new MaintenanceCoordinator(store,journal);
        try
        {
            int count=ResourceGovernor.Process.WorkBudget.MaxConcurrent;
            for(int i=0;i<count;i++)
            {
                string source="hold-shared-"+i;
                held.Add(await dispatcher.EnterAsync(new(new(source,source,"fixture","fixture",10,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),new()),i==0?WorkDispatchRoute.Text:WorkDispatchRoute.Extraction)));
            }
            using(var stop=new CancellationTokenSource())
            {
                var scan=store.IndexMetadataAsync([library],null,stop.Token);
                await WaitQueued(dispatcher,scan);
                check(dispatcher.Snapshot.Waiting==1&&!scan.IsCompleted,"production discovery enters the shared queue before acquiring its process permit");
                await store.UpdatePathsAsync([path],[library]);
                check(store.CatalogMetadataForPaths([path]).Any(d=>d.Path==path),"reserved metadata lane remains available while discovery waits behind another domain");
                using(await BackendOrchestrator.Process.AcquireAsync(BackendWorkKind.Query).WaitAsync(TimeSpan.FromSeconds(2)))
                    check(true,"interactive admission remains independent of queued discovery");
                stop.Cancel();bool cancelled=false;try{await scan;}catch(OperationCanceledException){cancelled=true;}
                check(cancelled&&dispatcher.Snapshot.Active==count&&dispatcher.Snapshot.Waiting==0,"cancelling queued discovery cannot release other domain turns");
            }
            journal.TryGap(library,"shared-recovery");await journal.FlushAsync();
            using(var stop=new CancellationTokenSource())
            {
                bool called=false;
                var reconcile=maintenance.ReconcileAsync([library],_=>{called=true;return Task.CompletedTask;},stop.Token);
                await WaitQueued(dispatcher,reconcile);
                check(dispatcher.Snapshot.Waiting==1&&!called,"production maintenance capture joins the shared queue before invoking a scan");
                stop.Cancel();bool cancelled=false;try{await reconcile;}catch(OperationCanceledException){cancelled=true;}
                check(cancelled&&!called&&(await journal.SnapshotAsync()).Gaps.Any(g=>g.Root==library),"cancelled maintenance retains its outbox gap without starting nested work");
            }
            foreach(var turn in held)turn.Dispose();held.Clear();
            var result=await maintenance.ReconcileAsync([library],async ct=>{await store.IndexMetadataAsync([library],null,ct);while(await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256,ct)>0){}}).WaitAsync(TimeSpan.FromSeconds(8));
            check(result.ConfirmedRoots.Contains(library)&&store.DocumentBody(path).Contains("shared"),"capture, discovery, extraction, recovery and confirmation compose without an outer-turn deadlock");
            check(dispatcher.Snapshot is {Active:0,Waiting:0},"composed production maintenance drains all shared turns");
        }
        finally{foreach(var turn in held)turn.Dispose();}
    }
    static async Task WaitQueued(CrossDomainDispatcher dispatcher,Task operation)
    {
        for(int i=0;i<300&&dispatcher.Snapshot.Waiting==0&&!operation.IsCompleted;i++)await Task.Delay(10);
        if(operation.IsFaulted)await operation;
    }
}
