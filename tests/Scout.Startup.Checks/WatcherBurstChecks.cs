using System.IO;
using System.Collections.Concurrent;
using System.Windows.Threading;
using Scout.Core;

internal static partial class Program
{
    static async Task RunWatcherBurstChecks(Scout.MainWindow window,string root)
    {
        string library=Path.Combine(root,"watcher-burst"),a=Path.Combine(library,"a.txt"),b=Path.Combine(library,"b.txt");
        // Do not yield while delivering this storm: the old code queued one
        // normal-priority UI operation for each of the 10000 notifications.
        for(int i=0;i<10000;i++)Call(window,"QueueWatcherChange",library,i%2==0?a:b,i%3==0);
        Check((int)Get(window,"watcherUiQueued")! ==1,"watcher storm has one pending UI notification");
        var pending=(ConcurrentDictionary<string,byte>)Get(window,"changedPaths")!;
        Check(pending.ContainsKey(a)&&pending.ContainsKey(b),"coalescing preserves paths for fallback metadata updates");
        bool inputBeforeNotification=false;
        await Dispatcher.CurrentDispatcher.InvokeAsync(()=>inputBeforeNotification=(int)Get(window,"watcherUiQueued")! ==1,DispatcherPriority.Input);
        Check(inputBeforeNotification,"user input runs before watcher notification after a file storm");
        await Dispatcher.CurrentDispatcher.InvokeAsync(()=>{},DispatcherPriority.ContextIdle);
        Check((int)Get(window,"watcherUiQueued")! ==0&&(int)Get(window,"dirty")! ==1,"coalesced notification still marks catalog reconciliation due");

        await using var journal=new ChangeJournal(Path.Combine(root,"watcher-journal.sqlite"));
        Set(window,"changeJournal",journal);
        try
        {
            Call(window,"QueueWatcherChange",library,a,true);Call(window,"QueueWatcherChange",library,b,false);Call(window,"QueueWatcherChange",library,null!,false);
            var snapshot=await journal.SnapshotAsync();
            Check(snapshot.Events.Any(e=>e.Path==a&&e.ContentChanged)&&snapshot.Events.Any(e=>e.Path==b),"durable journal retains paths and content-change evidence despite UI coalescing");
            Check(snapshot.Gaps.Any(g=>g.Root==library&&g.Reason=="watcher-overflow"),"overflow retains durable reconciliation gap");
            await Dispatcher.CurrentDispatcher.InvokeAsync(()=>{},DispatcherPriority.ContextIdle);
        }
        finally{Set(window,"changeJournal",null!);pending.Clear();}
    }
}
