namespace Scout.Core;

public enum WorkUnitState { Committed, Partial, Deferred, Changed, Failed, Replaced }
public sealed record WorkUnitOutcome(WorkUnitState State,string? Replacement=null,TimeSpan? RetryAfter=null);
public enum WorkPassStop { Drained, Blocked, UnitLimit, TimeLimit }
public sealed record WorkPassOptions(int MaxSelections,TimeSpan TimeLimit)
{
    // Planning reuses the durable plan, so a pass no longer pays a full re-plan per
    // quantum; a longer bound keeps the model busy while each unit still yields to input.
    public static WorkPassOptions Automatic {get;}=new(128,TimeSpan.FromMinutes(2));
    public static WorkPassOptions Manual {get;}=new(int.MaxValue,Timeout.InfiniteTimeSpan);
}
public sealed record WorkPassProgress(int Selections,int Finished,int Deferred,int Failed,int TextContinuing);
public sealed record WorkPassResult(WorkPassStop Stop,int Selections,int Finished,int Deferred,int Failed,int Blocked);
public sealed class WorkPassHost
{
    public required Func<CancellationToken,Task> Wait {get;init;}
    public Func<bool> CanExecute {get;init;}=()=>true;
    public required Func<WorkDispatch,bool,CancellationToken,Task<WorkUnitOutcome>> Execute {get;init;}
    public Action<WorkPassProgress>? Progress {get;init;}
}

/// <summary>Owns a pass over the durable dispatcher: selection, bounded quanta,
/// replacement, rotation, retry wakeups and the sole cross-domain ordering turn.
/// Domain executors still own physical admission, leases and materialization.
/// Host adapters must drain physical execution before returning an outcome.</summary>
public sealed class WorkPassCoordinator
{
    readonly DurableWorkGraph graph;readonly DurableWorkDispatcher dispatcher;
    readonly AutomaticWorkPolicy wakeups;readonly TimeProvider clock;readonly Func<WorkBudget> budget;
    int running;
    public WorkPassCoordinator(DurableWorkGraph graph,DurableWorkDispatcher dispatcher,AutomaticWorkPolicy wakeups,
        TimeProvider? clock=null,Func<WorkBudget>? budget=null)
    {
        ArgumentNullException.ThrowIfNull(graph);ArgumentNullException.ThrowIfNull(dispatcher);ArgumentNullException.ThrowIfNull(wakeups);
        if(!string.Equals(graph.DatabasePath,dispatcher.DatabasePath,OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal))throw new ArgumentException("El dispatcher pertenece a otro grafo.");
        this.graph=graph;this.dispatcher=dispatcher;this.wakeups=wakeups;this.clock=clock??TimeProvider.System;this.budget=budget??(()=>ResourceGovernor.Process.WorkBudget);
    }
    public async Task<WorkPassResult> RunAsync(WorkPassOptions options,WorkPassHost host,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(options);ArgumentNullException.ThrowIfNull(host);ArgumentNullException.ThrowIfNull(host.Wait);ArgumentNullException.ThrowIfNull(host.Execute);ArgumentNullException.ThrowIfNull(host.CanExecute);
        if(options.MaxSelections<1||options.TimeLimit!=Timeout.InfiniteTimeSpan&&options.TimeLimit<=TimeSpan.Zero)throw new ArgumentOutOfRangeException(nameof(options));
        token.ThrowIfCancellationRequested();if(Interlocked.CompareExchange(ref running,1,0)!=0)throw new InvalidOperationException("Ya hay una pasada ejecutándose en este coordinador.");
        var continued=new Dictionary<string,WorkDispatchRoute>(StringComparer.Ordinal);
        int selections=0,finished=0,deferred=0,failed=0;long started=clock.GetTimestamp();
        WorkPassStop? Limit()=>selections>=options.MaxSelections?WorkPassStop.UnitLimit:
            selections>0&&options.TimeLimit!=Timeout.InfiniteTimeSpan&&clock.GetElapsedTime(started)>=options.TimeLimit?WorkPassStop.TimeLimit:null;
        async Task<WorkDispatch?> Next()=>await Task.Run(()=>dispatcher.NextForDispatch(budget(),token),token);
        async Task<WorkPassResult> Limited(WorkPassStop stop)
        {
            if(dispatcher.ActiveCount==0)return new(deferred+failed>0?WorkPassStop.Blocked:WorkPassStop.Drained,selections,finished,deferred,failed,0);
            int blocked=0;
            if(dispatcher.ActiveCount>0)
            {
                if(await Next() is not null)wakeups.Request();
                else{blocked=dispatcher.ActiveCount;wakeups.Blocked();}
            }
            return new(stop,selections,finished,deferred,failed,blocked);
        }
        void Report()=>host.Progress?.Invoke(new(selections,finished,deferred,failed,continued.Count(p=>p.Value==WorkDispatchRoute.Text)));
        try
        {
            while(true)
            {
                token.ThrowIfCancellationRequested();
                if(Limit() is {} limit)return await Limited(limit);
                await host.Wait(token);token.ThrowIfCancellationRequested();
                if(Limit() is {} afterWait)return await Limited(afterWait);
                var selected=await Next();
                if(selected is null)
                {
                    int blocked=dispatcher.ActiveCount;if(blocked>0)wakeups.Blocked();
                    return new(blocked+deferred+failed>0?WorkPassStop.Blocked:WorkPassStop.Drained,selections,finished,deferred,failed,blocked);
                }
                WorkUnitOutcome outcome;
                using(var turn=await CrossDomainDispatcher.ForGraph(graph).EnterAsync(selected,token))
                {
                    token.ThrowIfCancellationRequested();
                    // Input/pause may have arrived while waiting for ordering. Release
                    // this turn before the next Wait; no lease has been claimed here.
                    if(!host.CanExecute())continue;
                    if(Limit() is not null)continue;
                    outcome=await host.Execute(selected,continued.ContainsKey(selected.Work.Source),token);
                }
                token.ThrowIfCancellationRequested();
                if(outcome is null||!Enum.IsDefined(outcome.State))throw new InvalidDataException("Resultado de unidad inválido.");
                if(outcome.RetryAfter is {} retry&&retry<TimeSpan.Zero)throw new InvalidDataException("Plazo de reintento inválido.");
                string source=selected.Work.Source;selections++;
                if(outcome.State==WorkUnitState.Replaced)
                {
                    if(string.IsNullOrWhiteSpace(outcome.Replacement)||outcome.Replacement==source)throw new InvalidDataException("Replanificación sin una fuente nueva.");
                    await Task.Run(()=>{dispatcher.Register(outcome.Replacement,selected.Route);dispatcher.Defer(source);},token);continued.Remove(source);
                }
                else if(outcome.State==WorkUnitState.Partial)
                {continued[source]=selected.Route;await Task.Run(()=>dispatcher.Yield(source),token);}
                else
                {
                    await Task.Run(()=>dispatcher.Defer(source),token);continued.Remove(source);finished++;
                    if(outcome.State is WorkUnitState.Deferred or WorkUnitState.Changed){deferred++;wakeups.Blocked();}
                    if(outcome.State==WorkUnitState.Failed){failed++;wakeups.Retry(outcome.RetryAfter??TimeSpan.FromMinutes(30));}
                }
                Report();
            }
        }
        finally{Volatile.Write(ref running,0);}
    }
}
