using Scout.Core;

static class CatalogProgressChecks
{
    public static async Task RunAsync(Action<bool,string> check)
    {
        static TaskCompletionSource Signal()=>new(TaskCreationOptions.RunContinuationsAsynchronously);
        string root=Path.GetFullPath("progress-root");
        var entered=Signal();var release=Signal();
        var backend=new Fake{Extraction=async _=>{entered.TrySetResult();await release.Task;return true;}};
        await using(var catalog=new CatalogCoordinator(backend))
        {
            var extraction=catalog.ContinueExtractionAsync([root]);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            try
            {
                await catalog.ScanAsync([root],null).WaitAsync(TimeSpan.FromSeconds(5));
                await catalog.UpdatePathsAsync([], [root]).WaitAsync(TimeSpan.FromSeconds(5));
                check(!extraction.IsCompleted&&backend.Scans==1&&backend.Updates==1,"blocked physical parser does not block discovery or metadata mailboxes");
            }
            finally{release.TrySetResult();await extraction;}
        }
        entered=Signal();release=Signal();
        backend=new Fake{Scan=async (_,_,_)=>{entered.TrySetResult();await release.Task;},Extraction=_=>Task.FromResult(true)};
        await using(var catalog=new CatalogCoordinator(backend))
        {
            var scan=catalog.ScanAsync([root],null);await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            try
            {
                bool progressed=await catalog.ContinueExtractionAsync([root]).WaitAsync(TimeSpan.FromSeconds(5));
                check(progressed&&!scan.IsCompleted,"blocked physical scan does not block derived mailbox");
            }
            finally{release.TrySetResult();await scan;}
        }
        entered=Signal();release=Signal();
        backend=new Fake{Extraction=async _=>{entered.TrySetResult();await release.Task;return true;}};
        await using(var catalog=new CatalogCoordinator(backend))
        {
            await catalog.ConfigureAccessAsync([root],[]);
            var extraction=catalog.ContinueExtractionAsync([root]);await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var configure=catalog.ConfigureAccessAsync([root+"-next"],[]);
            check(!configure.IsCompleted&&backend.LastConfiguredRoots!.SequenceEqual([root]),"derived physical reader retains old access policy until drained");
            release.TrySetResult();
            try{await extraction;throw new Exception("retired extraction unexpectedly succeeded");}catch(OperationCanceledException){check(true,"retired parser cannot publish success");}
            await configure.WaitAsync(TimeSpan.FromSeconds(5));
        }

        // Leave this small isolated fixture under evaluation for inspection; no
        // personal database is opened, reset or copied by the regression check.
        string fixture=Path.GetFullPath(Path.Combine(".evaluation","catalog-progress-"+Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(fixture);
        string journalPath=Path.Combine(fixture,"changes.sqlite"),work=Path.Combine(fixture,"work"),downloads=Path.Combine(fixture,"downloads"),outside=Path.Combine(fixture,"outside");
        string fresh=Path.Combine(downloads,"ZoomIt"),outsideFile=Path.Combine(outside,"outside.txt");
        var all=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string Old(int i)=>Path.Combine(work,$"blocked-old-{i:0000}");
        await using(var journal=new ChangeJournal(journalPath,4096))
        {
            for(int i=0;i<1600;i++)checkQueued(journal.TryRecord(work,Old(i)));
            checkQueued(journal.TryRecord(downloads,fresh,true));
            for(int i=0;i<400;i++)checkQueued(journal.TryRecord(work,Path.Combine(work,$"newer-{i:0000}")));
            checkQueued(journal.TryRecord(outside,outsideFile));checkQueued(journal.TryGap(downloads,"watcher-overflow"));
            var first=await journal.IncrementalSnapshotAsync(512,[work,downloads]);
            check(first.Events.Any(e=>e.Path==fresh&&e.ContentChanged),"fresh Downloads event survives 1600 blockers and 400 newer Work events");
            check(first.Events.All(e=>e.Root!=outside)&&first.Events.Count<=512&&first.Truncated,"incremental selection is bounded and scoped");
            check(first.Gaps.Any(g=>g.Root==downloads&&g.IntegrityGeneration>0)&&first.ContentChangedRoots.Contains(downloads),"selection retains integrity gaps and content-change evidence");
            all.UnionWith(first.Events.Select(e=>e.Path));
            var oldest=await journal.SnapshotAsync(512,[work,downloads]);
            check(oldest.Events[0].Path==Old(0)&&oldest.Events.Count==512,"selection does not acknowledge or alter normal maintenance snapshots");
        }
        await using(var journal=new ChangeJournal(journalPath,4096))
        {
            var second=await journal.IncrementalSnapshotAsync(512,[work,downloads]);
            check(second.Events.Any(e=>e.Path==Old(500))&&!second.Events.Any(e=>e.Path==Old(0)),"backlog cursor advances across journal restart despite all receipts unconfirmed");
            all.UnionWith(second.Events.Select(e=>e.Path));
            for(int i=0;i<5;i++)all.UnionWith((await journal.IncrementalSnapshotAsync(512,[work,downloads])).Events.Select(e=>e.Path));
            check(Enumerable.Range(0,1600).All(i=>all.Contains(Old(i)))&&all.Count==2001,"durable rotation visits every retained event without starvation");
            using var cancelled=new CancellationTokenSource();cancelled.Cancel();
            try{await journal.IncrementalSnapshotAsync(512,[work,downloads],cancelled.Token);throw new Exception("cancelled selection succeeded");}catch(OperationCanceledException){}
            bool rewrite=true;var visited=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            backend=new Fake{Verified=async (paths,_)=>
            {
                visited.UnionWith(paths);
                if(rewrite&&paths.Contains(fresh)){rewrite=false;checkQueued(journal.TryRecord(downloads,fresh));await journal.FlushAsync();}
                return paths.Select(p=>new CatalogPathReceipt(p,p==fresh,p==fresh)).ToArray();
            }};
            await using var catalog=new CatalogCoordinator(backend,nativeChanges:new NtfsChangePump(_=>(null,"fixture")));
            await catalog.ApplyChangesAsync([work,downloads],journal);
            check(visited.Contains(fresh),"production ApplyChanges dispatches per-source recent event immediately");
            var after=await journal.IncrementalSnapshotAsync(512,[work,downloads]);
            check(after.Events.Any(e=>e.Path==fresh&&e.ContentChanged),"old receipt cannot delete newer same-path event or sticky content change");
            await catalog.ApplyChangesAsync([work,downloads],journal);
            after=await journal.IncrementalSnapshotAsync(512,[work,downloads]);
            check(!after.Events.Any(e=>e.Path==fresh)&&after.Gaps.Any(g=>g.Root==downloads&&g.IntegrityGeneration>0),"exact receipt removes only verified event and preserves reconciliation gap");
            check((await journal.SnapshotAsync(512,[outside])).Events.Single().Path==outsideFile,"unselected source survives dispatch and acknowledgements");
        }
        static void checkQueued(bool value){if(!value)throw new Exception("fixture journal capacity exceeded");}
    }
}
