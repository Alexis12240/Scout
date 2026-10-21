using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Scout.Core;

namespace Scout;
public partial class MainWindow
{
    ChangeJournal? changeJournal;
    readonly NtfsChangePump nativeChanges=new();
    readonly System.Collections.Generic.HashSet<long> dispatchedChangeGenerations=[];
    string changeJournalError="";
    ChangeSnapshot? lastChangeSnapshot;
    Task InitializeChangeJournalAsync()=>backendActivities.RunAsync(InitializeChangeJournalCore);
    async Task InitializeChangeJournalCore()
    {
        changeJournal=await Task.Run(()=>new ChangeJournal(Path.Combine(ScoutSettings.DataDirectory,"changes.sqlite")));
        foreach(var root in settings.Roots)changeJournal.TryGap(root,"startup-recovery");
        await changeJournal.FlushAsync();
    }
    void QueueJournalChange(string root,string path)=>changeJournal?.TryRecord(root,path);
    void QueueJournalGap(string root,string reason)=>changeJournal?.TryGap(root,reason);

    // Uses the existing fileChangesTimer; no extra polling or scheduling lane.
    async Task<bool> ApplyJournalChangesAsync()
    {
        if(changeJournal is null||!indexReady||applyingFileChanges||paused||exiting)return false;
        applyingFileChanges=true;
        try
        {
            await nativeChanges.PollAsync(settings.Roots.ToArray(),changeJournal);
            var batch=lastChangeSnapshot=await changeJournal.SnapshotAsync();
            var roots=settings.Roots.ToArray();
            dispatchedChangeGenerations.IntersectWith(batch.Events.Select(e=>e.Generation));
            var paths=batch.Events.Where(e=>!dispatchedChangeGenerations.Contains(e.Generation)&&roots.Contains(e.Root,StringComparer.OrdinalIgnoreCase)&&Directory.Exists(e.Root)).Select(e=>e.Path).Distinct(StringComparer.OrdinalIgnoreCase).Take(512).ToArray();
            if(paths.Length==0)return false;
            await store.UpdatePathsAsync(paths,roots);
            // UpdatePaths can swallow transient ACL/IO errors. Do not confirm the durable
            // cursor until catalog_scan proves a complete root sweep. Replay is idempotent.
            foreach(var e in batch.Events.Where(e=>paths.Contains(e.Path,StringComparer.OrdinalIgnoreCase)))dispatchedChangeGenerations.Add(e.Generation);
            changeJournalError="";
            Interlocked.Exchange(ref dirty,1);
            indexCount=await Task.Run(store.Count);RequestAutomaticSemantics();if(!exiting){await RefreshIndexedResults();UpdateStatus();}return true;
        }
        catch(Exception ex)
        {
            changeJournalError=ex.Message;Interlocked.Exchange(ref dirty,1);return false;
        }
        finally{applyingFileChanges=false;}
    }
    async Task<(ChangeSnapshot Snapshot,long Started)?> CaptureChangeReconciliationAsync()
    {
        if(changeJournal is null)return null;
        var snapshot=lastChangeSnapshot=await changeJournal.SnapshotAsync();return (snapshot,DateTime.UtcNow.Ticks);
    }
    async Task CompleteChangeReconciliationAsync((ChangeSnapshot Snapshot,long Started)? scan)
    {
        if(changeJournal is null||scan is null)return;
        var checkpoint=scan.Value;var selected=settings.Roots.ToArray();
        var complete=await Task.Run(()=>
        {
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=Path.Combine(ScoutSettings.DataDirectory,"index.sqlite"),Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString());db.Open();
            using var c=db.CreateCommand();c.CommandText="SELECT root FROM catalog_scan WHERE state='complete' AND errors=0 AND observed_at >= $start";c.Parameters.AddWithValue("$start",checkpoint.Started);
            using var r=c.ExecuteReader();var roots=new System.Collections.Generic.List<string>();
            while(r.Read())if(selected.Contains(r.GetString(0),StringComparer.OrdinalIgnoreCase))roots.Add(r.GetString(0));return roots;
        });
        await changeJournal.ConfirmAsync(checkpoint.Snapshot,complete);
        lastChangeSnapshot=await changeJournal.SnapshotAsync();
    }
    string ChangeJournalReport()=>nativeChanges.Report+"\nDescubrimiento: "+(indexReady?store.DiscoveryReport:"pendiente")+"\n"+
        (mftContinuationError.Length>0?mftContinuationError+"\n":"")+
        "Cola SQLite con generaciones; reinicio y overflow solicitan reconciliación, sin reiniciar vectores.\n"+
        (changeJournal is null?"Journal no inicializado":string.IsNullOrEmpty(changeJournalError)?"Journal activo; confirmación solo tras barrido completo por raíz":"Journal pendiente: "+changeJournalError)+
        (lastChangeSnapshot is null?"":$"\nGeneración {lastChangeSnapshot.Generation}; eventos pendientes {lastChangeSnapshot.Events.Count}; gaps {lastChangeSnapshot.Gaps.Count}: "+string.Join(", ",lastChangeSnapshot.Gaps.Select(g=>g.Reason).Distinct()));
}
