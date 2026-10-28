#nullable enable
using System;
using Scout.Setup.Core;

namespace Scout.Setup;

/// <summary>Only the most recent actual engine sample is retained. At most one
/// UI callback is queued, regardless of copied payload size. Stop revokes queued
/// callbacks before post-commit configuration or another operation begins.</summary>
internal sealed class CoalescingInstallationProgress(Action<Action> post,Action<InstallationProgress> display):IProgress<InstallationProgress>,IDisposable
{
    readonly object gate=new();
    InstallationProgress? latest;
    bool queued,stopped;
    public void Report(InstallationProgress value)
    {
        lock(gate){if(stopped)return;latest=value;if(queued)return;queued=true;}
        try{post(Flush);}catch{lock(gate){queued=false;latest=null;}throw;}
    }
    void Flush()
    {
        InstallationProgress? value;
        lock(gate){if(stopped){queued=false;latest=null;return;}value=latest;latest=null;queued=false;}
        if(value is not null)display(value);
    }
    public void Dispose(){lock(gate){stopped=true;latest=null;}}
}
