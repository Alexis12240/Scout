namespace Scout.Core;

public enum BackendWorkKind { Query,Text,Media,Catalog,Discovery }
public sealed record BackendAdmissionSnapshot(int Active,int Waiting,long Completed,long Cancelled);

/// <summary>Process root -> inference/catalog domains -> query/text/media workers.
/// Bounded admission complements durable jobs; it does not replace their leases.
/// Interactive inference wins between units, with a three-query starvation bound.</summary>
public sealed class BackendOrchestrator
{
    public static BackendOrchestrator Process {get;}=new();
    readonly object gate=new();
    readonly LinkedList<Pending> waiting=[];
    readonly int capacity;
    int active,inference,catalog,discovery,interactiveBurst;
    long completed,cancelled;
    sealed class Pending(BackendWorkKind kind)
    {
        public readonly BackendWorkKind Kind=kind;
        public readonly TaskCompletionSource<Admission> Result=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public LinkedListNode<Pending>? Node;
    }
    public BackendOrchestrator(int capacity=256)
    {if(capacity<1)throw new ArgumentOutOfRangeException(nameof(capacity));this.capacity=capacity;}
    public BackendAdmissionSnapshot Snapshot {get{lock(gate)return new(active,waiting.Count,completed,cancelled);}}
    public async Task<Admission> AcquireAsync(BackendWorkKind kind,CancellationToken token=default)
    {
        if(!Enum.IsDefined(kind))throw new ArgumentOutOfRangeException(nameof(kind));
        token.ThrowIfCancellationRequested();
        if(kind!=BackendWorkKind.Query)await ResourceGovernor.Process.WaitAsync(token).ConfigureAwait(false);
        else ResourceGovernor.Process.NotifyInput();
        var request=new Pending(kind);
        lock(gate)
        {
            if(waiting.Count>=capacity)throw new InvalidOperationException("Backend admission queue is full; durable work remains pending.");
            request.Node=waiting.AddLast(request);Dispatch();
        }
        using var registration=token.Register(()=>
        {
            lock(gate)
            {
                if(request.Node?.List is null)return;
                waiting.Remove(request.Node);cancelled++;request.Result.TrySetCanceled(token);Dispatch();
            }
        });
        var admission=await request.Result.Task.ConfigureAwait(false);
        if(token.IsCancellationRequested){admission.Dispose();token.ThrowIfCancellationRequested();}
        return admission;
    }
    void Dispatch()
    {
        while(active<Math.Min(3,1+ResourceGovernor.Process.Policy.BackgroundParallelism))
        {
            var eligible=waiting.Where(p=>p.Kind switch{BackendWorkKind.Catalog=>catalog==0,BackendWorkKind.Discovery=>discovery==0,_=>inference==0}).ToArray();
            if(eligible.Length==0)return;
            var next=interactiveBurst<3
                ?eligible.FirstOrDefault(p=>p.Kind==BackendWorkKind.Query)??eligible[0]
                :eligible.FirstOrDefault(p=>p.Kind is BackendWorkKind.Text or BackendWorkKind.Media)??eligible[0];
            waiting.Remove(next.Node!);active++;
            if(next.Kind==BackendWorkKind.Catalog)catalog++;
            else if(next.Kind==BackendWorkKind.Discovery)discovery++;
            else{inference++;interactiveBurst=next.Kind==BackendWorkKind.Query?interactiveBurst+1:0;}
            next.Result.SetResult(new Admission(this,next.Kind));
        }
    }
    public sealed class Admission : IDisposable
    {
        BackendOrchestrator? owner;
        public BackendWorkKind Kind {get;}
        public string Domain=>Kind switch{BackendWorkKind.Catalog=>"backend/catalog/changes",BackendWorkKind.Discovery=>"backend/catalog/discovery",_=>"backend/inference/"+Kind.ToString().ToLowerInvariant()};
        internal Admission(BackendOrchestrator owner,BackendWorkKind kind){this.owner=owner;Kind=kind;}
        public void Dispose()
        {
            var root=Interlocked.Exchange(ref owner,null);if(root is null)return;
            lock(root.gate)
            {
                root.active--;if(Kind==BackendWorkKind.Catalog)root.catalog--;else if(Kind==BackendWorkKind.Discovery)root.discovery--;else root.inference--;
                root.completed++;root.Dispatch();
            }
        }
    }
}
