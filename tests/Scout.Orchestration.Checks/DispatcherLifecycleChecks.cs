using Scout.Core;

/// <summary>Lifecycle of the process-wide cross-domain dispatcher registry.</summary>
static class DispatcherLifecycleChecks
{
    public static async Task Run(Action<bool,string> check)
    {
        string root=Path.Combine(Path.GetTempPath(),"Scout-dispatcher-lifecycle-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string database=Path.Combine(root,"graph.sqlite");
            var graph=new DurableWorkGraph(database);
            WorkDispatch Work(string source)
            {
                graph.Enqueue(source,"observe");
                return new(new(source+"/observe",source,"observe","fixture",10,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),new()),WorkDispatchRoute.Metadata);
            }

            var first=CrossDomainDispatcher.ForGraph(graph);
            check(ReferenceEquals(first,CrossDomainDispatcher.ForGraph(new DurableWorkGraph(database))),"graphs opened on one database share a single dispatcher");
            string relative=Path.GetRelativePath(Environment.CurrentDirectory,database);
            check(CrossDomainDispatcher.SnapshotFor(relative) is {Active:0,Waiting:0},"snapshot lookup normalizes the path exactly like registration");

            // Disposing an unregistered instance for the same graph leaves the shared one in place.
            await using(var standalone=new CrossDomainDispatcher(graph)){}
            check(ReferenceEquals(first,CrossDomainDispatcher.ForGraph(graph)),"disposing a private dispatcher does not evict the shared one");

            using(var turn=await first.EnterAsync(Work("before")).WaitAsync(TimeSpan.FromSeconds(5)))
                check(first.Snapshot.Active==1,"shared dispatcher grants a turn");
            await first.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            check(CrossDomainDispatcher.SnapshotFor(database) is null,"disposed shared dispatcher leaves the registry");

            // Before: ForGraph returned the disposed instance forever, so every later
            // EnterAsync for this graph threw ObjectDisposedException.
            var second=CrossDomainDispatcher.ForGraph(graph);
            check(!ReferenceEquals(first,second),"requesting the graph again after disposal creates a fresh dispatcher");
            using(var turn=await second.EnterAsync(Work("after")).WaitAsync(TimeSpan.FromSeconds(5)))
                check(second.Snapshot.Active==1,"fresh dispatcher accepts and grants turns");
            bool closed=false;
            try{await first.EnterAsync(Work("stale"));}
            catch(ObjectDisposedException){closed=true;}
            check(closed,"a holder of the disposed instance is told it is closed");

            // Disposing the stale instance again must not evict its successor.
            first.Dispose();
            check(ReferenceEquals(second,CrossDomainDispatcher.ForGraph(graph)),"repeated disposal of a stale instance keeps the successor registered");

            // Concurrent ForGraph and Dispose: every instance obtained from ForGraph
            // after a disposal completed is live.
            int stale=0;
            for(int round=0;round<50;round++)
            {
                var current=CrossDomainDispatcher.ForGraph(graph);
                var requests=Enumerable.Range(0,8).Select(_=>Task.Run(()=>CrossDomainDispatcher.ForGraph(graph))).ToArray();
                current.Dispose();
                await Task.WhenAll(requests);
                var next=CrossDomainDispatcher.ForGraph(graph);
                if(ReferenceEquals(next,current))
                    stale++;
            }
            check(stale==0,"ForGraph after a completed Dispose never returns the disposed instance under contention");
            await CrossDomainDispatcher.ForGraph(graph).DisposeAsync();
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try{Directory.Delete(root,true);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }
}
