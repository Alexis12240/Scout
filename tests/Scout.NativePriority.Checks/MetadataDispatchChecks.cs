using Scout.Core;

static class MetadataDispatchChecks
{
    public static async Task Run(string directory,string root,IndexStore store,Action<bool,string> check)
    {
        var graph=new DurableWorkGraph(store.WorkGraphPath);var dispatcher=CrossDomainDispatcher.ForGraph(graph);
        WorkDispatch Work(string source,WorkDispatchRoute route)=>new(new(source,source,"fixture","fixture",10,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),new()),route);
        var held=new List<CrossDomainDispatcher.Turn>();
        string file=Path.Combine(root,"dispatch-metadata.txt");File.WriteAllText(file,"metadata fixture");
        var paths=new[]{file};var roots=new[]{root};
        int opens=0;var pump=new NtfsChangePump(_=>{Interlocked.Increment(ref opens);return(null,"synthetic-unavailable");});
        await using var journal=new ChangeJournal(Path.Combine(directory,"dispatch-journal.sqlite"));
        await using var catalog=new CatalogCoordinator(new Backend(store),nativeChanges:pump);
        try
        {
            for(int i=0;i<ResourceGovernor.Process.WorkBudget.MaxConcurrent;i++)held.Add(await dispatcher.EnterAsync(Work("metadata-held-bg-"+i,WorkDispatchRoute.Extraction)));
            held.Add(await dispatcher.EnterAsync(Work("metadata-held-lane",WorkDispatchRoute.Metadata)));
            using var cancel=new CancellationTokenSource();var update=store.UpdatePathsAsync(paths,roots,cancel.Token);
            paths[0]=Path.Combine(root,"mutated.txt");roots[0]=directory;
            await Wait(()=>dispatcher.Snapshot.Waiting>=1);
            var poll=catalog.PollChangesAsync([root],journal);await Wait(()=>dispatcher.Snapshot.Waiting>=2);
            check(store.SearchNames("dispatch-metadata").Count==0&&opens==0,"metadata publication and native volume opening wait for their shared ordering turn");
            cancel.Cancel();bool stopped=false;try{await update;}catch(OperationCanceledException){stopped=true;}
            check(stopped&&dispatcher.Snapshot.Active==held.Count,"cancelled production metadata update releases only its waiter and publishes no file");
            held[^1].Dispose();held.RemoveAt(held.Count-1);
            await poll.WaitAsync(TimeSpan.FromSeconds(10));
            check(opens==1&&dispatcher.Snapshot.Active==held.Count,"native polling obtains the reserved metadata turn and releases it while background remains full");
            await store.UpdatePathsAsync([file],[root]).WaitAsync(TimeSpan.FromSeconds(10));
            check(store.SearchNames("dispatch-metadata").Count==1,"production metadata remains searchable while all background turns are occupied");
            var capturedFile=Path.Combine(root,"captured-metadata.txt");File.WriteAllText(capturedFile,"captured caller inputs");
            held.Add(await dispatcher.EnterAsync(Work("capture-held-lane",WorkDispatchRoute.Metadata)));
            var capturedPaths=new[]{capturedFile};var capturedRoots=new[]{root};var captured=store.UpdatePathsAsync(capturedPaths,capturedRoots);
            await Wait(()=>dispatcher.Snapshot.Waiting>=1);capturedPaths[0]=Path.Combine(root,"not-the-captured-file.txt");capturedRoots[0]=Path.Combine(directory,"wrong-root");
            held[^1].Dispose();held.RemoveAt(held.Count-1);await captured.WaitAsync(TimeSpan.FromSeconds(10));
            check(store.SearchNames("captured-metadata").Count==1,"production metadata captures paths and access roots before asynchronous admission");
        }
        finally{foreach(var turn in held)turn.Dispose();}
        check(dispatcher.Snapshot is {Active:0,Waiting:0,MetadataActive:0},"metadata and native maintenance leave no ordering turn active at rest");
        string folder=Path.Combine(root,"paged-metadata");Directory.CreateDirectory(folder);
        for(int i=0;i<257;i++)File.WriteAllText(Path.Combine(folder,$"paged-{i:D3}.txt"),"page fixture");
        long before=dispatcher.Snapshot.Granted;await store.UpdatePathsAsync([folder],[root]);
        check(store.CatalogDocuments().Count(d=>d.Path.StartsWith(folder+Path.DirectorySeparatorChar))==257&&dispatcher.Snapshot.Granted-before>=3,"explicit recursive metadata discovery yields multiple bounded ordering quanta without losing descendants");
    }
    static async Task Wait(Func<bool> ready)
    {for(int i=0;i<1000&&!ready();i++)await Task.Delay(10);if(!ready())throw new TimeoutException("Expected metadata dispatcher state.");}
}
