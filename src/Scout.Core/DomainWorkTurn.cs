namespace Scout.Core;

/// <summary>A bounded domain operation joins ordering before acquiring process
/// admission. Dispose releases admission first. Never retain this scope across a
/// child domain operation (scan, parser, inference or recovery).</summary>
internal sealed class DomainWorkTurn : IDisposable
{
    readonly CrossDomainDispatcher.Turn ordering;
    readonly BackendOrchestrator.Admission? admission;
    DomainWorkTurn(CrossDomainDispatcher.Turn ordering,BackendOrchestrator.Admission? admission){this.ordering=ordering;this.admission=admission;}
    internal static async Task<DomainWorkTurn> EnterAsync(DurableWorkGraph graph,WorkDispatchRoute route,string source,string stage,CancellationToken token,BackendWorkKind? kind=null)
    {
        var work=new ScheduledWork(source+"/"+stage,source,stage,stage,10,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),new(MemoryBytes:4096));
        var ordering=await CrossDomainDispatcher.ForGraph(graph).EnterAsync(new(work,route),token).ConfigureAwait(false);
        try
        {
            var admission=kind is {} domain?await BackendOrchestrator.Process.AcquireAsync(domain,token).ConfigureAwait(false):null;
            return new(ordering,admission);
        }
        catch{ordering.Dispose();throw;}
    }
    public void Dispose(){try{admission?.Dispose();}finally{ordering.Dispose();}}
}
