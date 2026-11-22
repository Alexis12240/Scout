using Scout.Core;
static class CrossDomainIntegration
{
    public static async Task Run(string root,IndexStore index,Action<bool,string> check)
    {
        var graph=new DurableWorkGraph(index.WorkGraphPath);var dispatcher=CrossDomainDispatcher.ForGraph(graph);
        var turns=new List<CrossDomainDispatcher.Turn>();
        var reservations=new List<WorkLease>();
        string path=Path.Combine(root,"dispatch-cancel.txt");await File.WriteAllTextAsync(path,"cross-domain extraction fixture");
        try
        {
            for(int i=0;i<ResourceGovernor.Process.WorkBudget.MaxConcurrent;i++)
            {
                string source="held-domain-"+i;
                reservations.Add(graph.Claim(graph.Enqueue("held-reservation-"+i,"fixture"))!);
                turns.Add(await dispatcher.EnterAsync(new(new(source+"/fixture",source,"fixture","fixture",10,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),new()),i==0?WorkDispatchRoute.Text:WorkDispatchRoute.Extraction)));
            }
            await index.UpdatePathsAsync([path],[root]);
            check(index.CatalogMetadataForPaths([path]).Any(d=>d.Path==path),"catalog metadata advances while all shared background turns are occupied");
            var revision=index.CaptureExtractionRevision(path,0,false)!;
            await using var extractor=new ExtractionCoordinator(index);
            using var cancelled=new CancellationTokenSource();var pending=extractor.ExtractAsync(revision,cancelled.Token);
            for(int i=0;i<200&&dispatcher.Snapshot.Waiting==0&&!pending.IsCompleted;i++)await Task.Delay(10);
            check(dispatcher.Snapshot.Waiting==1&&index.DocumentBody(path)=="","production extraction waits in the same dispatcher as model work before opening content");
            cancelled.Cancel();bool stopped=false;try{await pending;}catch(OperationCanceledException){stopped=true;}
            check(stopped&&dispatcher.Snapshot.Active==turns.Count&&dispatcher.Snapshot.Waiting==0,"cancelled extraction leaves other domains' scheduling turns intact");
            foreach(var reservation in reservations){graph.Checkpoint(reservation,0);graph.Yield(reservation,"fixture",TimeSpan.Zero);}reservations.Clear();
            foreach(var turn in turns)turn.Dispose();turns.Clear();
            var completed=await extractor.ExtractAsync(revision);
            check(completed.State==ExtractionCommitState.Published&&index.DocumentBody(path).Contains("cross-domain"),"same production source resumes and publishes after the shared turn becomes available");
        }
        finally{foreach(var reservation in reservations)try{graph.Yield(reservation,"cleanup",TimeSpan.Zero);}catch(SemanticSourceChangedException){}foreach(var turn in turns)turn.Dispose();}
    }
}
