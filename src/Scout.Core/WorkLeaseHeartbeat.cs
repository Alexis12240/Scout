namespace Scout.Core;

/// <summary>Renews a graph owner independently of parser/model progress. A failed
/// renewal cancels only this unit; disposal drains callbacks before its caller yields.</summary>
public sealed class WorkLeaseHeartbeat : IAsyncDisposable
{
    readonly object gate=new();
    readonly DurableWorkGraph graph;
    readonly WorkLease lease;
    readonly CancellationTokenSource cancellation;
    readonly ITimer timer;
    Exception? failure;
    bool finished;
    public WorkLeaseHeartbeat(DurableWorkGraph graph,WorkLease lease,CancellationToken token=default,TimeProvider? clock=null)
    {
        this.graph=graph;this.lease=lease;cancellation=CancellationTokenSource.CreateLinkedTokenSource(token);
        timer=(clock??TimeProvider.System).CreateTimer(Renew,null,TimeSpan.FromSeconds(20),TimeSpan.FromSeconds(20));
    }
    public CancellationToken Token=>cancellation.Token;
    void Renew(object? state)
    {
        bool cancel=false;
        lock(gate)
        {
            if(finished||failure is not null)return;
            try{graph.Checkpoint(lease,0);}catch(Exception error){failure=error;cancel=true;}
        }
        if(cancel)try{cancellation.Cancel();}catch(AggregateException){}
    }
    public void Check()
    {
        lock(gate)
        {
            if(failure is not null)System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            cancellation.Token.ThrowIfCancellationRequested();
        }
    }
    public void Complete(string receipt,Func<bool> current)
    {
        lock(gate){Check();graph.Complete(lease,receipt,current);finished=true;}
    }
    public async ValueTask DisposeAsync()
    {
        lock(gate)finished=true;
        await timer.DisposeAsync().ConfigureAwait(false);
        cancellation.Dispose();
    }
}
