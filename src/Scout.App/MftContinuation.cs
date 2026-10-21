using System;
using System.Linq;
using System.Threading.Tasks;
using Scout.Core;

namespace Scout;

public partial class MainWindow
{
    bool mftContinuationRunning;
    DateTime nextMftContinuation;
    int mftRootTurn;
    string mftContinuationError="";
    Task RunMftContinuation()=>backendActivities.RunAsync(RunMftContinuationCore);
    async Task RunMftContinuationCore()
    {
        if(exiting||!indexReady||paused||indexingBusy||applyingFileChanges||queryBusy||foregroundSearches>0||mftContinuationRunning||DateTime.UtcNow<nextMftContinuation)return;
        var policy=ResourceGovernor.Process.Policy;
        nextMftContinuation=DateTime.UtcNow.AddSeconds(policy.DelayMilliseconds==0?3:15);
        if(policy.DelayMilliseconds>=150)return;
        mftContinuationRunning=true;
        try
        {
            var roots=settings.Roots.ToArray();string cache=store.WorkGraphPath+".mft.sqlite";
            var pending=await Task.Run(()=>roots.Where(root=>MftDiscovery.NeedsContinuation(root,cache)).ToArray(),ntfsAccessLifetime.Token);
            if(pending.Length==0){nextMftContinuation=DateTime.UtcNow.AddMinutes(1);return;}
            string root=pending[(mftRootTurn++&int.MaxValue)%pending.Length];
            await store.SeedAuthorizedMftAsync([root],ntfsAccessLifetime.Token);
            mftContinuationError="";
        }
        catch(OperationCanceledException) when(ntfsAccessLifetime.IsCancellationRequested){}
        catch(Exception error){mftContinuationError="MFT pendiente: "+error.Message;nextMftContinuation=DateTime.UtcNow.AddMinutes(1);}
        finally{mftContinuationRunning=false;}
    }
}
