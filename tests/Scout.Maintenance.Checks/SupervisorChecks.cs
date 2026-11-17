using Scout.Core;
static class SupervisorChecks
{
    sealed class Clock:TimeProvider
    {DateTimeOffset now=DateTimeOffset.FromUnixTimeSeconds(100000);public override DateTimeOffset GetUtcNow()=>now;public void Advance(int seconds)=>now=now.AddSeconds(seconds);}
    static TaskCompletionSource Signal()=>new(TaskCreationOptions.RunContinuationsAsynchronously);
    public static async Task Run(string directory,Action<bool,string> check)
    {
        var clock=new Clock();await using var supervisor=new BackgroundMaintenanceSupervisor(clock);var ready=new BackgroundMaintenanceContext(true);
        int attempts=0;
        Task<bool> Failure(CancellationToken _){attempts++;throw new IOException("private path must not be retained");}
        try{await supervisor.RunAsync(BackgroundMaintenanceKind.ContentHash,ready,Failure);}catch(IOException){}
        var failed=supervisor.Snapshot.Domains.Single(d=>d.Kind==BackgroundMaintenanceKind.ContentHash);
        check(supervisor.Snapshot.Faulted==1&&failed.State==MaintenanceHealthState.WaitingRetry&&failed.Poll.LastFailureClass==nameof(IOException),"supervisor retains a typed current fault and retry deadline without exception messages or paths");
        var deadline=failed.Poll.NextAttempt;
        for(int i=0;i<100;i++)
        {
            supervisor.WakeAll();await supervisor.RunAsync(BackgroundMaintenanceKind.ContentExtraction,ready,_=>Task.FromResult(true));
            await supervisor.RunAsync(BackgroundMaintenanceKind.ContentHash,ready,Failure);
        }
        check(attempts==1&&supervisor.Snapshot.Domains.Single(d=>d.Kind==BackgroundMaintenanceKind.ContentHash).Poll.NextAttempt==deadline,"progress and repeated wakes in other domains cannot defeat a failed component's backoff");
        check(supervisor.Snapshot.Domains.Single(d=>d.Kind==BackgroundMaintenanceKind.ContentExtraction).Poll.Advanced==100,"one failed maintenance component does not stop another component's real progress");
        clock.Advance(30);try{await supervisor.RunAsync(BackgroundMaintenanceKind.ContentHash,ready,Failure);}catch(IOException){}
        check(attempts==2&&supervisor.Snapshot.Domains.Single(d=>d.Kind==BackgroundMaintenanceKind.ContentHash).Poll.NextAttempt==clock.GetUtcNow().AddSeconds(60),"repeated failure increases retry spacing instead of retrying on every host tick");
        supervisor.Retry(BackgroundMaintenanceKind.ContentHash);
        check(supervisor.Snapshot.Faulted==1&&supervisor.Snapshot.Domains.Single(d=>d.Kind==BackgroundMaintenanceKind.ContentHash).State==MaintenanceHealthState.RecoveryReady,"explicit retry makes a probe eligible without falsely declaring recovery");
        await supervisor.RunAsync(BackgroundMaintenanceKind.ContentHash,ready,_=>Task.FromResult(false));
        var recovered=supervisor.Snapshot.Domains.Single(d=>d.Kind==BackgroundMaintenanceKind.ContentHash);
        check(supervisor.Snapshot.Faulted==0&&recovered.Poll is {ConsecutiveFailures:0,LastFailureClass:null,Failed:2}&&recovered.Poll.LastSuccessAt==clock.GetUtcNow(),"successful idle probe clears current fault while retaining cumulative failure evidence");
        int reads=0;Task<bool> Read(CancellationToken _){reads++;return Task.FromResult(false);}
        supervisor.WakeAll();
        await supervisor.RunAsync(BackgroundMaintenanceKind.MftDiscovery,ready with{Foreground=true},Read);
        await supervisor.RunAsync(BackgroundMaintenanceKind.ContentExtraction,ready with{Paused=true},Read);
        check(reads==0&&supervisor.Snapshot.Domains.Single(d=>d.Kind==BackgroundMaintenanceKind.MftDiscovery).BlockReason==MaintenanceBlockReason.Foreground,"foreground and pause policy block callbacks before opening any source");
        await supervisor.RunAsync(BackgroundMaintenanceKind.ContentHash,ready with{Scanning=true},Read);
        await supervisor.RunAsync(BackgroundMaintenanceKind.PdfText,ready with{Scanning=true},Read);
        check(reads==1,"PDF text retains its independent progress during discovery while hash waits for a safe scan boundary");
        await supervisor.RunAsync(BackgroundMaintenanceKind.ContentExtraction,ready with{Scanning=true},Read);
        check(reads==2,"content extraction keeps reading new files and the backlog during a reconciliation sweep");
        var entered=Signal();var release=Signal();
        supervisor.Retry(BackgroundMaintenanceKind.ContentHash);
        var slow=supervisor.RunAsync(BackgroundMaintenanceKind.ContentHash,ready,async _=>{entered.SetResult();await release.Task;throw new IOException("old failed probe");});await entered.Task;
        supervisor.WakeAll();release.SetResult();try{await slow;}catch(IOException){}
        check(supervisor.Snapshot.Domains.Single(d=>d.Kind==BackgroundMaintenanceKind.ContentHash).Poll.NextAttempt==clock.GetUtcNow().AddSeconds(30),"wake during a physically active probe cannot erase its subsequent failure deadline");

        await using(var isolated=new BackgroundMaintenanceSupervisor(clock))
        {
            for(int i=0;i<7;i++)
            {
                try{await isolated.RunAsync(BackgroundMaintenanceKind.MftDiscovery,ready,Failure);}catch(IOException){}
                var state=isolated.Snapshot.Domains.Single(d=>d.Kind==BackgroundMaintenanceKind.MftDiscovery);
                int delay=Math.Min(300,30*(1<<Math.Min(i,4)));
                check(state.Poll.NextAttempt==clock.GetUtcNow().AddSeconds(delay),"failure retry remains bounded at its expected backoff step "+i);
                isolated.WakeAll();clock.Advance(delay);
            }
            isolated.Retry(BackgroundMaintenanceKind.PdfText);
            try{await isolated.RunAsync(BackgroundMaintenanceKind.PdfText,ready,_=>throw new OperationCanceledException("private timeout"));}catch(OperationCanceledException){}
            check(isolated.Snapshot.Domains.Single(d=>d.Kind==BackgroundMaintenanceKind.PdfText).Poll is {Failed:1,Cancelled:0},"an internal timeout without caller cancellation remains a component failure");
        }

        // Scope cancellation must be physical and recognized as cancellation even if
        // the callback swallows the token; new roots cannot overlap the old reader.
        entered=Signal();release=Signal();supervisor.Retry(BackgroundMaintenanceKind.ContentExtraction);
        var old=supervisor.RunAsync(BackgroundMaintenanceKind.ContentExtraction,ready,async _=>{entered.SetResult();await release.Task;return true;});await entered.Task;
        var changing=supervisor.SuspendAndDrainAsync();
        bool refused=false;try{supervisor.Resume();}catch(InvalidOperationException){refused=true;}
        var during=await supervisor.RunAsync(BackgroundMaintenanceKind.ContentExtraction,ready,Read);
        check(!changing.IsCompleted&&refused&&during==MaintenancePollResult.Skipped&&supervisor.Snapshot.Suspended,"scope change rejects new callbacks and cannot resume before the old reader physically returns");
        release.SetResult();bool cancelled=false;try{await old;}catch(BackgroundMaintenanceScopeChangedException){cancelled=true;}await changing;
        var retired=supervisor.Snapshot.Domains.Single(d=>d.Kind==BackgroundMaintenanceKind.ContentExtraction).Poll;
        check(cancelled&&retired.Cancelled==1&&retired.Failed==0&&retired.Advanced==100,"retired scope returns a typed scope cancellation even when its callback swallowed cancellation");
        supervisor.Resume();
        check(await supervisor.RunAsync(BackgroundMaintenanceKind.ContentExtraction,ready,_=>Task.FromResult(true))==MaintenancePollResult.Advanced,"new scope resumes with independent cancellation ownership after physical drainage");

        // Real catalog/extraction/FTS route; recovery is a successful domain attempt,
        // never a forced rewrite of the durable jobs or accepted side-store receipts.
        string root=Path.Combine(directory,"supervised-library");Directory.CreateDirectory(root);string file=Path.Combine(root,"health.txt");File.WriteAllText(file,"supervised recovery evidence");
        var store=new IndexStore(Path.Combine(directory,"supervised-catalog.sqlite"));store.ConfigureAccess([root]);
        await using var catalog=new CatalogCoordinator(store);await catalog.UpdatePathsAsync([file],[root]);
        supervisor.Retry(BackgroundMaintenanceKind.ContentExtraction);
        var real=await supervisor.RunAsync(BackgroundMaintenanceKind.ContentExtraction,ready,ct=>catalog.ContinueExtractionAsync([root],ct));
        check(real==MaintenancePollResult.Advanced&&store.SearchContent("supervised").Count==1,"supervised production extraction publishes own FTS through its existing fenced commit path");

        entered=Signal();release=Signal();supervisor.Retry(BackgroundMaintenanceKind.PdfText);
        var pending=supervisor.RunAsync(BackgroundMaintenanceKind.PdfText,ready,async _=>{entered.SetResult();await release.Task;return false;});await entered.Task;
        var duplicates=await Task.WhenAll(Enumerable.Range(0,50).Select(_=>supervisor.RunAsync(BackgroundMaintenanceKind.PdfText,ready,Read)));
        check(duplicates.All(v=>v==MaintenancePollResult.Skipped)&&supervisor.Snapshot.Active==1,"host ticks never queue duplicate physical maintenance callbacks");
        var close=supervisor.CloseAsync();
        check(!close.IsCompleted&&await supervisor.RunAsync(BackgroundMaintenanceKind.PdfText,ready,Read)==MaintenancePollResult.Skipped,"shutdown rejects new work and drains a non-cooperative callback");
        release.SetResult();cancelled=false;try{await pending;}catch(OperationCanceledException){cancelled=true;}await close;
        check(cancelled&&supervisor.Snapshot is {Closing:true,Active:0}&&supervisor.Snapshot.Domains.All(d=>d.State==MaintenanceHealthState.Closed),"shutdown finishes only after domain cleanup and owns no timer or background task at rest");
    }
}
