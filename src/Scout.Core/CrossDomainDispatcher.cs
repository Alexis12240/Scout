using System.Threading.Channels;
namespace Scout.Core;

public sealed record CrossDomainDispatchSnapshot(int Active,int Waiting,long Granted,long Cancelled,long Rejected)
{public string? LastFailureClass {get;init;} public int MetadataActive {get;init;}}

/// <summary>Arbitrates executable bounded quanta submitted by domain owners sharing
/// a graph. A turn grants ordering only: the handler must still claim its durable
/// stages and process admission. No second resource reservation or graph lease is
/// introduced. One bounded metadata quantum retains a reserved lane even when
/// expensive background turns are full. Interactive queries keep their independent supervisor lane.</summary>
public sealed class CrossDomainDispatcher : IDisposable,IAsyncDisposable
{
    // Process-wide registry: coordinators sharing a graph must share one arbiter.
    // Keys are DurableWorkGraph.DatabasePath, which is already Path.GetFullPath'd,
    // so SnapshotFor's normalization matches ForGraph's key.
    static readonly object registryGate=new();
    static readonly Dictionary<string,CrossDomainDispatcher> processes=new(OperatingSystem.IsWindows()?StringComparer.OrdinalIgnoreCase:StringComparer.Ordinal);

    /// <summary>Returns the live shared dispatcher for this graph, creating one if none
    /// exists or the registered one was disposed. Registration and disposal are
    /// serialized by one lock, so this never hands out an instance already closed.</summary>
    public static CrossDomainDispatcher ForGraph(DurableWorkGraph graph)
    {
        ArgumentNullException.ThrowIfNull(graph);
        lock(registryGate)
        {
            if(processes.TryGetValue(graph.DatabasePath,out var existing))
                return existing;
            var created=new CrossDomainDispatcher(graph){registryKey=graph.DatabasePath};
            processes.Add(graph.DatabasePath,created);
            return created;
        }
    }
    public static CrossDomainDispatchSnapshot? SnapshotFor(string database)
    {
        CrossDomainDispatcher? dispatcher;
        lock(registryGate)
            processes.TryGetValue(Path.GetFullPath(database),out dispatcher);
        return dispatcher?.Snapshot;
    }
    string? registryKey;
    readonly object gate=new();
    readonly DurableWorkGraph graph;
    readonly Func<WorkBudget> budget;
    readonly TimeProvider clock;
    readonly int capacity;
    readonly List<Pending> waiting=new();
    readonly HashSet<string> activeSources=new(StringComparer.Ordinal);
    readonly Queue<WorkDispatchRoute> releasedRoutes=new();
    readonly Channel<bool> signals=Channel.CreateBounded<bool>(new BoundedChannelOptions(1){SingleReader=true,FullMode=BoundedChannelFullMode.DropWrite});
    readonly Task dispatchLoop;
    readonly ITimer timer;
    int active,inference,metadata;
    long granted,cancelled,rejected;
    bool closing;
    string? failureClass;
    public CrossDomainDispatcher(DurableWorkGraph graph,Func<WorkBudget>? budget=null,int capacity=256,TimeProvider? clock=null)
    {
        ArgumentNullException.ThrowIfNull(graph);ArgumentOutOfRangeException.ThrowIfLessThan(capacity,1);
        this.graph=graph;this.budget=budget??(()=>ResourceGovernor.Process.WorkBudget);this.capacity=capacity;this.clock=clock??TimeProvider.System;
        timer=this.clock.CreateTimer(_=>Signal(),null,Timeout.InfiniteTimeSpan,Timeout.InfiniteTimeSpan);
        dispatchLoop=Task.Run(PumpAsync);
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
            waiting.Add(request);Signal();
        }
        using var registration=token.Register(()=>Cancel(request));
        var turn=await request.Result.Task.ConfigureAwait(false);
        if(token.IsCancellationRequested){turn.Dispose();token.ThrowIfCancellationRequested();}
        return turn;
    }
    static bool Inference(WorkDispatchRoute route)=>route is WorkDispatchRoute.Text or WorkDispatchRoute.Media;
    void Signal()=>signals.Writer.TryWrite(true);
    // The serial worker owns all fairness IO. UI-facing Enter, Cancel, Release,
    // Dispose and Snapshot only touch memory; SQLite never runs under gate.
    async Task PumpAsync()
    {
        await foreach(var _ in signals.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                while(true)
                {
                    WorkDispatchRoute[] releases;
                    lock(gate){releases=releasedRoutes.ToArray();releasedRoutes.Clear();}
                    foreach(var route in releases)
                    {
                        try{graph.RecordDispatchRoute(route);}
                        catch(Exception error){lock(gate)failureClass=error.GetType().Name;}
                    }
                    bool hasWaiting;lock(gate)hasWaiting=!closing&&waiting.Count>0;
                    var lane=hasWaiting?graph.DispatchLane():null;
                    lock(gate)
                    {
                        // A release arriving during IO must be persisted before
                        // admitting the next turn with its updated burst history.
                        if(releasedRoutes.Count>0||(!hasWaiting&&!closing&&waiting.Count>0))continue;
                        Dispatch(lane);
                        if(closing&&active==0)signals.Writer.TryComplete();
                        break;
                    }
                }
            }
            catch(Exception error)
            {
                lock(gate)
                {
                    failureClass=error.GetType().Name;
                    foreach(var request in waiting){rejected++;request.Result.TrySetException(new InvalidOperationException("No se pudo planificar el siguiente turno de dominio.",error));}
                    waiting.Clear();
                    if(closing&&active==0)signals.Writer.TryComplete();
                }
            }
        }
    }
    void Dispatch((WorkDispatchRoute Route,int Burst)? lane)
    {
        if(closing)return;
        try
        {
            // The budget asks about the GPU, whose counters are costly: metadata has its own
            // lane and does not need it, and it is the only work of a quiet day.
            int? allowed=null;
            int Allowed(){if(allowed is null){int granted=budget().MaxConcurrent;if(granted<0)throw new InvalidOperationException("Presupuesto de despacho inválido.");allowed=granted;}return allowed.Value;}
            foreach(var old in waiting.Where(p=>p.Token.IsCancellationRequested).ToArray()){waiting.Remove(old);cancelled++;old.Result.TrySetCanceled(old.Token);}
            while(true)
            {
                long now=clock.GetUtcNow().ToUnixTimeMilliseconds();
                var candidates=waiting.Where(p=>!activeSources.Contains(p.Work.Work.Source)&&(!Inference(p.Work.Route)||inference==0)
                    &&(p.Work.Route==WorkDispatchRoute.Metadata?metadata==0:active-metadata<Allowed()))
                    .OrderByDescending(p=>p.Work.Work.Priority+Math.Max(0,(now-p.Work.Work.QueuedAt)/5000.0)).ToArray();
                if(candidates.Length==0)break;
                var selected=candidates[0];
                if(lane is {Burst:>=2} previous&&selected.Work.Route==previous.Route)
                    selected=candidates.FirstOrDefault(p=>p.Work.Route!=previous.Route&&(p.Work.Work.Priority>=selected.Work.Work.Priority||clock.GetElapsedTime(p.Queued)>=TimeSpan.FromSeconds(5)))??selected;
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
    void Cancel(Pending request)
    {
        lock(gate){if(!waiting.Remove(request))return;cancelled++;request.Result.TrySetCanceled(request.Token);Signal();}
    }
    void Release(WorkDispatch work)
    {
        lock(gate)
        {
            active--;if(Inference(work.Route))inference--;if(work.Route==WorkDispatchRoute.Metadata)metadata--;activeSources.Remove(work.Work.Source);
            // Text/media handlers already record their durable defer/yield turn.
            if(!Inference(work.Route))releasedRoutes.Enqueue(work.Route);
            Signal();
        }
    }
    public void Dispose()
    {
        // Unregister before closing. A ForGraph racing with this call either got this
        // instance earlier (its holders then see ObjectDisposedException, as with any
        // disposed object) or gets a fresh dispatcher; never a registered closed one.
        // Active turns of this instance still drain normally; a successor only grants
        // ordering, durable stage claims keep guarding the work itself.
        Unregister();
        lock(gate)
        {
            if(closing)return;closing=true;
            foreach(var request in waiting)request.Result.TrySetException(new ObjectDisposedException(nameof(CrossDomainDispatcher)));
            waiting.Clear();timer.Change(Timeout.InfiniteTimeSpan,Timeout.InfiniteTimeSpan);Signal();
        }
        timer.Dispose();
    }
    void Unregister()
    {
        if(registryKey is null)
            return;
        lock(registryGate)
        {
            if(processes.TryGetValue(registryKey,out var current)&&ReferenceEquals(current,this))
                processes.Remove(registryKey);
        }
    }
    public ValueTask DisposeAsync(){Dispose();return new(dispatchLoop);}
    sealed record Pending(WorkDispatch Work,CancellationToken Token,long Queued)
    {public TaskCompletionSource<Turn> Result {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);}
    public sealed class Turn:IDisposable
    {
        CrossDomainDispatcher? owner;readonly WorkDispatch work;
        internal Turn(CrossDomainDispatcher owner,WorkDispatch work){this.owner=owner;this.work=work;}
        public void Dispose()=>Interlocked.Exchange(ref owner,null)?.Release(work);
    }
}
