using System;
using System.Threading;
using Scout.Core;
namespace Scout;

internal sealed class SemanticJobSession : IAsyncDisposable
{
    readonly SemanticJobStore store;
    readonly Timer heartbeat;
    Exception? failure;
    internal SemanticJobLease Lease {get;}
    internal SemanticJobSession(SemanticJobStore store,SemanticJobLease lease)
    {
        this.store=store;Lease=lease;
        heartbeat=new Timer(_=>{try{store.Renew(Lease);}catch(Exception e){Volatile.Write(ref failure,e);}},null,TimeSpan.FromSeconds(30),TimeSpan.FromSeconds(30));
    }
    internal void Check(){if(Volatile.Read(ref failure) is {} error)throw new InvalidOperationException("Se perdió el lease semántico.",error);}
    public async System.Threading.Tasks.ValueTask DisposeAsync(){await heartbeat.DisposeAsync().ConfigureAwait(false);store.Retry(Lease);}
}
