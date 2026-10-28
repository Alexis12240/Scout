using System.Collections.Concurrent;
namespace Scout.Core;

public sealed record CrossDomainDispatchSnapshot(int Active,int Waiting,long Granted,long Cancelled,long Rejected)
{public string? LastFailureClass {get;init;} public int MetadataActive {get;init;}}

/// <summary>Arbitrates executable bounded quanta submitted by domain owners sharing
/// a graph. A turn grants ordering only: the handler must still claim its durable
/// stages and process admission. No second resource reservation or graph lease is
/// introduced. One bounded metadata quantum retains a reserved lane even when
/// expensive background turns are full. Interactive queries keep their independent supervisor lane.</summary>
public sealed class CrossDomainDispatcher : IDisposable
{
    static readonly ConcurrentDictionary<string,CrossDomainDispatcher> processes=new(OperatingSystem.IsWindows()?StringComparer.OrdinalIgnoreCase:StringComparer.Ordinal);
    public static CrossDomainDispatcher ForGraph(DurableWorkGraph graph)=>processes.GetOrAdd(graph.DatabasePath,_=>new(graph));
    public static CrossDomainDispatchSnapshot? SnapshotFor(string database)
        =>processes.TryGetValue(Path.GetFullPath(database),out var dispatcher)?dispatcher.Snapshot:null;
    readonly object gate=new();
    readonly DurableWorkGraph graph;
    readonly Func<WorkBudget> budget;
    readonly TimeProvider clock;
    readonly int capacity;
    readonly List<Pending> waiting=new();
    readonly HashSet<string> activeSources=new(StringComparer.Ordinal);
    readonly ITimer timer;
    int active,inference,metadata;
    long granted,cancelled,rejected;
    bool closing;
    string? failureClass;
    public CrossDomainDispatcher(DurableWorkGraph graph,Func<WorkBudget>? budget=null,int capacity=256,TimeProvider? clock=null)
    {
        ArgumentNullException.ThrowIfNull(graph);ArgumentOutOfRangeException.ThrowIfLessThan(capacity,1);
        this.graph=graph;this.budget=budget??(()=>ResourceGovernor.Process.WorkBudget);this.capacity=capacity;this.clock=clock??TimeProvider.System;
        timer=this.clock.CreateTimer(_=>Refresh(),null,Timeout.InfiniteTimeSpan,Timeout.InfiniteTimeSpan);
    }
    public CrossDomainDispatchSnapshot Snapshot {get{lock(gate)return new(active,waiting.Count,granted,cancelled,rejected){LastFailureClass=failureClass,MetadataActive=metadata};}}
    public async Task<Turn> EnterAsync(WorkDispatch work,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(work);if(!Enum.IsDefined(work.Route))throw new ArgumentOutOfRangeException(nameof(work));token.ThrowIfCancellationRequested();
        var request=new Pending(work,token,clock.GetTimestamp());
        lock(gate)
        {
            ObjectDisposedException.ThrowIf(closing,this);
            if(waiting.Count+active>=capacity){rejected++;throw new InvalidOperationException("La cola de despacho entre dominios está llena; el trabajo durable permanece pendiente.");}
            waiting.Add(request);Dispatch();
        }
        using var registration=token.Register(()=>Cancel(request));
        var turn=await request.Result.Task.ConfigureAwait(false);
        if(token.IsCancellationRequested){turn.Dispose();token.ThrowIfCancellationRequested();}
        return turn;
    }
    static bool Inference(WorkDispatchRoute route)=>route is WorkDispatchRoute.Text or WorkDispatchRoute.Media;
    void Dispatch()
    {
        if(closing)return;
        try
        {
            var limits=budget();if(limits.MaxConcurrent<0)throw new InvalidOperationException("Presupuesto de despacho inválido.");
            foreach(var old in waiting.Where(p=>p.Token.IsCancellationRequested).ToArray()){waiting.Remove(old);cancelled++;old.Result.TrySetCanceled(old.Token);}
            while(true)
            {
                long now=clock.GetUtcNow().ToUnixTimeMilliseconds();
                var candidates=waiting.Where(p=>!activeSources.Contains(p.Work.Work.Source)&&(!Inference(p.Work.Route)||inference==0)
                    &&(p.Work.Route==WorkDispatchRoute.Metadata?metadata==0:active-metadata<limits.MaxConcurrent))
                    .OrderByDescending(p=>p.Work.Work.Priority+Math.Max(0,(now-p.Work.Work.QueuedAt)/5000.0)).ToArray();
                if(candidates.Length==0)break;
                var selected=candidates[0];
                if(graph.DispatchLane() is {Burst:>=2} lane&&selected.Work.Route==lane.Route)
                    selected=candidates.FirstOrDefault(p=>p.Work.Route!=lane.Route&&(p.Work.Work.Priority>=selected.Work.Work.Priority||clock.GetElapsedTime(p.Queued)>=TimeSpan.FromSeconds(5)))??selected;
                waiting.Remove(selected);active++;if(Inference(selected.Work.Route))inference++;if(selected.Work.Route==WorkDispatchRoute.Metadata)metadata++;
                activeSources.Add(selected.Work.Work.Source);granted++;
                selected.Result.TrySetResult(new(this,selected.Work));
            }
        }
        catch(Exception error)
        {
            failureClass=error.GetType().Name;
            foreach(var request in waiting){rejected++;request.Result.TrySetException(new InvalidOperationException("No se pudo planificar el siguiente turno de dominio.",error));}
            waiting.Clear();
        }
        timer.Change(waiting.Count>0?TimeSpan.FromMilliseconds(250):Timeout.InfiniteTimeSpan,Timeout.InfiniteTimeSpan);
    }
    void Refresh(){lock(gate)Dispatch();}
    void Cancel(Pending request)
    {
        lock(gate){if(!waiting.Remove(request))return;cancelled++;request.Result.TrySetCanceled(request.Token);Dispatch();}
    }
    void Release(WorkDispatch work)
    {
        lock(gate)
        {
            active--;if(Inference(work.Route))inference--;if(work.Route==WorkDispatchRoute.Metadata)metadata--;activeSources.Remove(work.Work.Source);
            // Text/media handlers already record their durable defer/yield turn.
            try{if(!Inference(work.Route))graph.RecordDispatchRoute(work.Route);}
            catch(Exception error){failureClass=error.GetType().Name;}
            finally{Dispatch();}
        }
    }
    public void Dispose()
    {
        lock(gate)
        {
            if(closing)return;closing=true;
            foreach(var request in waiting)request.Result.TrySetException(new ObjectDisposedException(nameof(CrossDomainDispatcher)));
            waiting.Clear();timer.Change(Timeout.InfiniteTimeSpan,Timeout.InfiniteTimeSpan);
        }
        timer.Dispose();
    }
    sealed record Pending(WorkDispatch Work,CancellationToken Token,long Queued)
    {public TaskCompletionSource<Turn> Result {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);}
    public sealed class Turn:IDisposable
    {
        CrossDomainDispatcher? owner;readonly WorkDispatch work;
        internal Turn(CrossDomainDispatcher owner,WorkDispatch work){this.owner=owner;this.work=work;}
        public void Dispose()=>Interlocked.Exchange(ref owner,null)?.Release(work);
    }
}
