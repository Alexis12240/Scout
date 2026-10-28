using Scout.Core;

static class OrderingChecks
{
    public static async Task Run(string temporary,Action<bool,string> check)
    {
        using var fixture=await Fixture.Create(temporary,"ordering",2);
        var planner=fixture.Planner();var definition=new MediaPlanDefinition("text","ordered",new(),10,false);
        var dispatcher=new DurableWorkDispatcher(fixture.Graph);var ordering=CrossDomainDispatcher.ForGraph(fixture.Graph);
        var held=new List<CrossDomainDispatcher.Turn>();using var stop=new CancellationTokenSource();Task<MediaPlanningResult>? running=null;
        try
        {
            for(int i=0;i<ResourceGovernor.Process.WorkBudget.MaxConcurrent;i++)
            {
                string source="held-"+i;fixture.Graph.Enqueue(source,"observe");
                held.Add(await ordering.EnterAsync(new(new(source+"/observe",source,"observe","fixture",10,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),new()),i==0?WorkDispatchRoute.Media:WorkDispatchRoute.Extraction)));
            }
            running=planner.PrepareAsync(definition,dispatcher,stop.Token);
            for(int i=0;i<200&&ordering.Snapshot.Waiting==0&&!running.IsCompleted;i++)await Task.Delay(10);
            check(!running.IsCompleted&&ordering.Snapshot.Waiting==1,"media preparation joins the shared catalog ordering queue before scanning");
            await fixture.Store.UpdatePathsAsync([fixture.Pdf.Path],[fixture.Root]).WaitAsync(TimeSpan.FromSeconds(10));
            check(fixture.Store.CanAccessPath(fixture.Pdf.Path),"metadata lane remains available while planning waits for a shared turn");
            using(var query=await BackendOrchestrator.Process.AcquireAsync(BackendWorkKind.Query).WaitAsync(TimeSpan.FromSeconds(10)))
                check(!running.IsCompleted,"interactive query admission is independent of blocked media preparation");
            bool rejected=false;try{await planner.PrepareAsync(definition,new(fixture.Graph));}catch(InvalidOperationException){rejected=true;}
            check(rejected,"same planning owner rejects overlapping preparations explicitly");
            stop.Cancel();bool cancelled=false;try{await running;}catch(OperationCanceledException){cancelled=true;}
            check(cancelled&&dispatcher.RegisteredCount==0&&ordering.Snapshot.Waiting==0,"cancelled waiting plan releases ordering without publishing handlers");
        }
        finally
        {
            stop.Cancel();foreach(var turn in held)turn.Dispose();if(running is not null)try{await running;}catch(OperationCanceledException){}
        }
        var replay=await planner.PrepareAsync(definition,dispatcher);
        check(replay.Scheduled==5&&dispatcher.RegisteredCount==5,"planning owner can retry after cancellation without retaining an active reservation");
    }
}
