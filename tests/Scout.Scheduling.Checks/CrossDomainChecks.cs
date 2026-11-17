using Scout.Core;
using Microsoft.Data.Sqlite;
static class CrossDomainChecks
{
    sealed class Clock:TimeProvider
    {
        long time;public override long TimestampFrequency=>1000;
        public override long GetTimestamp()=>time;
        public void Advance(long milliseconds)=>time+=milliseconds;
    }
    public static async Task Run(Action<bool,string> check)
    {
        string root=Path.Combine(Path.GetTempPath(),"Scout-cross-domain-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        try
        {
            var graph=new DurableWorkGraph(Path.Combine(root,"graph.sqlite"));int slots=1;
            WorkBudget Budget()=>new(slots,long.MaxValue,long.MaxValue,long.MaxValue,long.MaxValue);
            WorkDispatch Work(string source,WorkDispatchRoute route,int priority=10)
            {
                graph.Enqueue(source,"observe");
                return new(new(source+"/observe",source,"observe","fixture",priority,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),new()),route);
            }
            await using var dispatcher=new CrossDomainDispatcher(graph,Budget);
            var held=await dispatcher.EnterAsync(Work("held",WorkDispatchRoute.Text));
            var text=dispatcher.EnterAsync(Work("text",WorkDispatchRoute.Text));
            var extraction=dispatcher.EnterAsync(Work("extract",WorkDispatchRoute.Extraction,20));
            check(!text.IsCompleted&&!extraction.IsCompleted&&dispatcher.Snapshot.Waiting==2,"text and extraction submit into one bounded ordering queue");
            held.Dispose();using(var turn=await extraction.WaitAsync(TimeSpan.FromSeconds(2)))
                check(!text.IsCompleted,"higher-priority extraction runs before a queued text quantum");
            using(var turn=await text.WaitAsync(TimeSpan.FromSeconds(2))){}
            check(dispatcher.Snapshot is {Active:0,Waiting:0,Granted:3},"cross-domain quanta release their ordering turns exactly once");
            var gate=await dispatcher.EnterAsync(Work("age-gate",WorkDispatchRoute.Extraction));
            var recent=dispatcher.EnterAsync(Work("recent",WorkDispatchRoute.Extraction,20));
            var old=Work("aged",WorkDispatchRoute.Text,0);old=old with{Work=old.Work with{QueuedAt=DateTimeOffset.UtcNow.AddMinutes(-2).ToUnixTimeMilliseconds()}};
            var aged=dispatcher.EnterAsync(old);gate.Dispose();
            using(var turn=await aged.WaitAsync(TimeSpan.FromSeconds(2)))check(!recent.IsCompleted,"durable queue age prevents starvation across domain priorities");
            using(var turn=await recent.WaitAsync(TimeSpan.FromSeconds(2))){}
            slots=2;
            using(var model=await dispatcher.EnterAsync(Work("model",WorkDispatchRoute.Media)))
            {
                var secondModel=dispatcher.EnterAsync(Work("model-two",WorkDispatchRoute.Text));
                using(var parser=await dispatcher.EnterAsync(Work("parser",WorkDispatchRoute.Extraction)))
                    check(!secondModel.IsCompleted&&dispatcher.Snapshot.Active==2,"parser can overlap a model quantum while inference quanta remain exclusive");
                using var cancelled=new CancellationTokenSource();
                var waiting=dispatcher.EnterAsync(Work("cancel",WorkDispatchRoute.Extraction),cancelled.Token);
                // It may be admitted immediately now; cancel only after occupying
                // both scheduling slots with distinct sources.
                using var admitted=await waiting;var another=dispatcher.EnterAsync(Work("cancel-pending",WorkDispatchRoute.Extraction),cancelled.Token);cancelled.Cancel();
                bool stopped=false;try{await another;}catch(OperationCanceledException){stopped=true;}
                check(stopped&&dispatcher.Snapshot.Active==2,"cancelling a queued source cannot release other domains' turns");
                admitted.Dispose();model.Dispose();using var next=await secondModel.WaitAsync(TimeSpan.FromSeconds(2));
            }
            var identical=Work("exclusive-source",WorkDispatchRoute.Extraction);
            var firstOwner=await dispatcher.EnterAsync(identical);var duplicate=dispatcher.EnterAsync(identical);
            check(!duplicate.IsCompleted&&dispatcher.Snapshot.Active==1,"two controllers cannot hold a shared ordering turn for the same durable source");
            firstOwner.Dispose();using(var nextOwner=await duplicate.WaitAsync(TimeSpan.FromSeconds(2))){}
            slots=1;
            using(var turn=await dispatcher.EnterAsync(Work("no-double-lease",WorkDispatchRoute.Extraction)))
            {
                var actual=graph.ClaimScheduled("no-double-lease/observe",Budget());
                check(actual is not null,"ordering turn introduces no second graph lease or resource reservation");
                graph.Complete(actual!,"actual-work",()=>true);
            }
            // Own graph: the shared dispatcher above persists released routes
            // asynchronously, and a late write would replace the Text burst this
            // case prepares (it made the check time out, then hang in DisposeAsync
            // on the turn already granted to the preferred work).
            var fairGraph=new DurableWorkGraph(Path.Combine(root,"fair-graph.sqlite"));
            WorkDispatch FairWork(string source,WorkDispatchRoute route,int priority=10)
            {
                fairGraph.Enqueue(source,"observe");
                return new(new(source+"/observe",source,"observe","fixture",priority,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),new()),route);
            }
            var fairClock=new Clock();await using(var fair=new CrossDomainDispatcher(fairGraph,Budget,clock:fairClock))
            {
                var heldModel=await fair.EnterAsync(FairWork("fair-held",WorkDispatchRoute.Text));
                var lane=new DurableWorkDispatcher(fairGraph);lane.Register("fair-a",WorkDispatchRoute.Text);lane.Defer("fair-a");lane.Register("fair-b",WorkDispatchRoute.Text);lane.Defer("fair-b");
                var preferred=fair.EnterAsync(FairWork("fair-model",WorkDispatchRoute.Text,20));
                var catalog=fair.EnterAsync(FairWork("fair-catalog",WorkDispatchRoute.Catalog,10));
                fairClock.Advance(6000);heldModel.Dispose();
                using(var turn=await catalog.WaitAsync(TimeSpan.FromSeconds(2)))check(!preferred.IsCompleted,"waiting catalog work gets a bounded fairness turn despite higher-priority background model work");
                using(var turn=await preferred.WaitAsync(TimeSpan.FromSeconds(2))){}
            }
            slots=1;
            using(var background=await dispatcher.EnterAsync(Work("metadata-background",WorkDispatchRoute.Text)))
            {
                var metadata=await dispatcher.EnterAsync(Work("metadata-first",WorkDispatchRoute.Metadata)).WaitAsync(TimeSpan.FromSeconds(2));
                check(dispatcher.Snapshot is {Active:2,MetadataActive:1},"bounded metadata retains a reserved ordering lane while the background budget is full");
                var second=dispatcher.EnterAsync(Work("metadata-second",WorkDispatchRoute.Metadata));
                var extra=dispatcher.EnterAsync(Work("metadata-extra-background",WorkDispatchRoute.Extraction));
                check(!second.IsCompleted&&!extra.IsCompleted,"metadata quanta serialize and do not expand the background budget");
                using(var cancel=new CancellationTokenSource())
                {
                    var abandoned=dispatcher.EnterAsync(Work("metadata-cancel",WorkDispatchRoute.Metadata),cancel.Token);cancel.Cancel();
                    bool stopped=false;try{await abandoned;}catch(OperationCanceledException){stopped=true;}
                    check(stopped&&dispatcher.Snapshot.MetadataActive==1,"cancelled metadata waiter does not release the active owner");
                }
                metadata.Dispose();using(var next=await second.WaitAsync(TimeSpan.FromSeconds(2)))
                    check(!extra.IsCompleted,"metadata handoff preserves occupied background work");
                background.Dispose();using(var next=await extra.WaitAsync(TimeSpan.FromSeconds(2))){}
            }
            slots=0;
            using(var zero=await dispatcher.EnterAsync(Work("metadata-zero-background",WorkDispatchRoute.Metadata)).WaitAsync(TimeSpan.FromSeconds(2)))
                check(dispatcher.Snapshot.MetadataActive==1,"zero background slots still allow the reserved metadata lane");
            slots=1;
            await using var full=new CrossDomainDispatcher(graph,Budget,1);
            using var current=await full.EnterAsync(Work("full",WorkDispatchRoute.Text));bool rejected=false;
            try{await full.EnterAsync(Work("overflow",WorkDispatchRoute.Extraction));}catch(InvalidOperationException){rejected=true;}
            check(rejected,"queue bound includes already granted scheduling turns");
            check(ReferenceEquals(CrossDomainDispatcher.ForGraph(graph),CrossDomainDispatcher.ForGraph(new DurableWorkGraph(graph.DatabasePath))),"coordinators sharing a graph resolve to the same process dispatcher");
        }
        finally{SqliteConnection.ClearAllPools();Directory.Delete(root,true);}
    }
}
