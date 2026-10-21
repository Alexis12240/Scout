using System.ComponentModel;
using System.Diagnostics;

namespace Scout.Core;

/// <summary>Incremental metadata lane below the durable journal. Watchers remain active.</summary>
public sealed class NtfsChangePump
{
    readonly SemaphoreSlim gate=new(1);
    sealed record RetryState(string Reason,int Attempts,long RetryAt);
    readonly Dictionary<string,RetryState> unavailable=new(StringComparer.OrdinalIgnoreCase);
    readonly Func<string,(INtfsChangeSource? Source,string Reason)>? open;
    long lastPoll;
    public NtfsChangePump(Func<string,(INtfsChangeSource? Source,string Reason)>? open=null)
        =>this.open=open;
    public string Report {get;private set;}="NTFS pendiente; FileSystemWatcher + Win32 activos";
    public async Task RetryUnavailableAsync(CancellationToken token=default)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try{unavailable.Clear();lastPoll=0;}finally{gate.Release();}
    }
    void Defer(string volume,string reason)
    {
        int attempts=unavailable.TryGetValue(volume,out var prior)?Math.Min(prior.Attempts+1,8):1;
        var delay=TimeSpan.FromSeconds(Math.Min(300,5*Math.Pow(2,attempts-1)));
        unavailable[volume]=new(reason,attempts,Stopwatch.GetTimestamp()+(long)(delay.TotalSeconds*Stopwatch.Frequency));
    }
    public async Task PollAsync(IReadOnlyList<string> roots,ChangeJournal journal,CancellationToken token=default)
    {
        if(!await gate.WaitAsync(0,token))return;
        try
        {
            if(lastPoll!=0&&Stopwatch.GetElapsedTime(lastPoll)<TimeSpan.FromSeconds(5))return;
            lastPoll=Stopwatch.GetTimestamp();
            int volumes=0,events=0;
            foreach(var group in roots.GroupBy(Path.GetPathRoot,StringComparer.OrdinalIgnoreCase))
            {
                token.ThrowIfCancellationRequested();if(group.Key is null)continue;
                if(unavailable.TryGetValue(group.Key,out var retry)&&Stopwatch.GetTimestamp()<retry.RetryAt)continue;
                var opened=await Task.Run(()=>{if(open is not null)return open(group.Key);var source=NtfsSources.TryOpen(group.Key,out var reason,group.ToArray());return(Source:source,Reason:reason);},token);
                using var source=opened.Source;
                if(source is null){Defer(group.Key,opened.Reason);continue;}
                volumes++;
                var selected=group.ToArray();NtfsJournalState state;
                try{state=await Task.Run(source.Query,token);}
                catch(Exception error) when(error is Win32Exception or IOException)
                {
                    foreach(var root in selected)journal.TryGap(root,"usn-volume-unavailable");
                    Defer(group.Key,"volume-unavailable -> Win32");continue;
                }
                unavailable.Remove(group.Key);
                var previous=journal.ReadNtfsCursor(source.Key);
                string identity=state.Id.ToString("X16");
                if(previous is null||previous.Journal!=identity||previous.NextUsn<Math.Max(state.First,state.Lowest)||previous.NextUsn>state.Next)
                {
                    await journal.CommitNtfsAsync(previous,new(source.Key,identity,state.Next),[],selected,"usn-baseline-or-gap");continue;
                }
                var budget=Stopwatch.StartNew();
                for(int pageNumber=0;pageNumber<8&&previous.NextUsn<state.Next&&budget.Elapsed<TimeSpan.FromMilliseconds(250);pageNumber++)
                {
                    token.ThrowIfCancellationRequested();
                    NtfsPage page;
                    try{page=await Task.Run(()=>source.Read(previous.NextUsn,state.Id),token);}
                    catch(Exception error) when(error is Win32Exception or IOException)
                    {
                        // Do not advance over unreadable records. Recovery is authoritative Win32.
                        foreach(var root in selected)journal.TryGap(root,"usn-read-gap");
                        Defer(group.Key,"usn-read-fallback");break;
                    }
                    long next=checked((long)page.Next);
                    if(next<=previous.NextUsn)break;
                    var paths=new HashSet<(string Root,string Path)>();var gaps=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    if(page.Reconcile)gaps.UnionWith(selected);
                    await Task.Run(()=>
                    {
                        foreach(var record in page.Records)
                        {
                            token.ThrowIfCancellationRequested();
                            if(budget.Elapsed>TimeSpan.FromMilliseconds(250)){gaps.UnionWith(selected);break;}
                            // Old names, deletes, hard links and directory moves require a
                            // root reconciliation: resolving the current ID alone loses history.
                            if((record.Reason&0x00011200)!=0||(record.Attributes&FileAttributes.Directory)!=0)
                            {
                                var parent=source.Resolve(record.Parent);var present=source.Resolve(record.File);
                                if(parent is null&&present is null){gaps.UnionWith(selected);continue;}
                                var prior=parent is null?null:Path.Combine(parent,record.Name);
                                foreach(var root in selected)
                                {
                                    bool affected=false;
                                    if(prior is not null&&ContentAccessPolicy.IsWithin(prior,root)){paths.Add((root,prior));affected=true;}
                                    if(present is not null&&ContentAccessPolicy.IsWithin(present,root)){paths.Add((root,present));affected=true;}
                                    if(affected)gaps.Add(root);
                                }
                                continue;
                            }
                            var path=source.Resolve(record.File);
                            if(path is null){gaps.UnionWith(selected);continue;}
                            foreach(var root in selected)if(ContentAccessPolicy.IsWithin(path,root))paths.Add((root,path));
                        }
                    },token);
                    var cursor=new NtfsCursor(source.Key,identity,next);
                    await journal.CommitNtfsAsync(previous,cursor,paths.ToArray(),gaps.ToArray());
                    previous=cursor;events+=paths.Count;
                }
            }
            Report=$"Rust USN: {volumes} volúmenes, {events} eventos en la pasada; Win32 + watcher activos"+
                (unavailable.Count==0?"":"; fallback con reintento: "+string.Join(", ",unavailable.Values.Select(v=>v.Reason).Distinct()));
        }
        finally{gate.Release();}
    }
}
