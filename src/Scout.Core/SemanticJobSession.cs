using System;
using System.Threading;
namespace Scout.Core;

public sealed class SemanticJobSession : IAsyncDisposable
{
    const int MaxTransientBusyFailures = 10;
    readonly SemanticJobStore store;
    readonly Timer heartbeat;
    Exception? failure;
    int transientBusyFailures;
    public SemanticJobLease Lease {get;}
    public SemanticJobSession(SemanticJobStore store,SemanticJobLease lease)
    {
        this.store=store;Lease=lease;
        heartbeat=new Timer(_=>
        {
            try
            {
                store.Renew(Lease);
                Interlocked.Exchange(ref transientBusyFailures, 0);
            }
            catch (Exception error) when (DurableWorkGraph.IsTransientBusy(error) && Interlocked.Increment(ref transientBusyFailures) < MaxTransientBusyFailures)
            {
                // Transient SQLITE_BUSY / SQLITE_LOCKED does not abort a 10-minute lease.
            }
            catch (Exception e)
            {
                Volatile.Write(ref failure, e);
            }
        },null,TimeSpan.FromSeconds(30),TimeSpan.FromSeconds(30));
    }
    public void Check(){if(Volatile.Read(ref failure) is {} error)throw new InvalidOperationException("Se perdió el lease semántico.",error);}
    public async System.Threading.Tasks.ValueTask DisposeAsync(){await heartbeat.DisposeAsync().ConfigureAwait(false);store.Retry(Lease);}
}
