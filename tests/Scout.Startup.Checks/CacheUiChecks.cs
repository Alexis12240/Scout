using System.IO;
using System.Reflection;
using System.Windows.Threading;
using Scout.Core;

internal static partial class Program
{
    static async Task RunCacheUiChecks(Scout.MainWindow window,string root)
    {
        var vectors=await Task.Run(()=>new SemanticStore(Path.Combine(root,"cache-heartbeat.sqlite")));
        var semaphore=(SemaphoreSlim)typeof(SemanticStore).GetField("searchGate",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(vectors)!;
        using var pulse=new UiPulse();await Task.Delay(60);
        semaphore.Wait();
        // Release from a worker so a regression is a bounded failure, not a hang.
        var release=Task.Run(async()=>{await Task.Delay(800);semaphore.Release();});
        var snapshot=vectors.SearchCacheState;
        bool input=false;await Dispatcher.CurrentDispatcher.InvokeAsync(()=>input=true,DispatcherPriority.Input);
        await Task.Delay(150);
        Check(input&&!release.IsCompleted&&snapshot.SnapshotBytes==0,"cache diagnostics never wait for the active vector scan semaphore");
        await release;await Task.Delay(60);
        Check(pulse.Ticks>=15&&pulse.MaxGap<500,"cache diagnostics preserve WPF heartbeat while vector scan is retained");
        phases.Add(new{phase="cache-ui-heartbeat",max_gap_ms=pulse.MaxGap,ticks=pulse.Ticks,scan_gate_hold_ms=800});

        var previous=Get(window,"semanticStore");var lastUse=Get(window,"semanticLastUse");
        var recent=(Dictionary<string,float[]>)Get(window,"recentQueryVectors")!;
        string key="freeze-check-"+Guid.NewGuid().ToString("N");
        semaphore.Wait();var idleRelease=Task.Run(async()=>{await Task.Delay(800);semaphore.Release();});
        try
        {
            Set(window,"semanticStore",vectors);Set(window,"semanticLastUse",DateTime.UtcNow-TimeSpan.FromMinutes(6));
            Call(window,"ReleaseIdleModel");
            await Dispatcher.CurrentDispatcher.InvokeAsync(()=>{},DispatcherPriority.Input);await Task.Delay(100);
            Check((bool)Get(window,"clearingIdleSearchCaches")!&&!idleRelease.IsCompleted,"idle cache retirement waits outside WPF while a scan owns its gate");
            Set(window,"queryBusy",true);recent[key]=[1f];
            await idleRelease;
            var deadline=DateTime.UtcNow.AddSeconds(5);
            while((bool)Get(window,"clearingIdleSearchCaches")!&&DateTime.UtcNow<deadline)await Task.Delay(20);
            Check(!(bool)Get(window,"clearingIdleSearchCaches")!&&recent.ContainsKey(key),"query state created during idle retirement survives its async completion");
        }
        finally{await idleRelease;recent.Remove(key);Set(window,"queryBusy",false);Set(window,"semanticStore",previous!);Set(window,"semanticLastUse",lastUse!);}
    }
}
