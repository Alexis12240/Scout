using System;
using System.Threading;
using System.Windows.Threading;
namespace Scout;

public partial class MainWindow
{
    int watcherUiQueued;
    long watcherChangeTicks;
    void QueueWatcherChange(string root,string? path,bool contentChanged=false)
    {
        // Preserve every durable event. Only the UI debounce notification is
        // coalesced; extraction/copy storms must not flood the input dispatcher.
        if(path is not null)QueueJournalChange(root,path,contentChanged);else QueueJournalGap(root,"watcher-overflow");
        if(path is not null&&changeJournal is null)changedPaths[path]=0;
        Interlocked.Exchange(ref watcherChangeTicks,DateTime.UtcNow.Ticks);
        if(Interlocked.CompareExchange(ref watcherUiQueued,1,0)!=0)return;
        Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>
        {
            Interlocked.Exchange(ref watcherUiQueued,0);
            if(exiting)return;
            changedAt=new DateTime(Interlocked.Read(ref watcherChangeTicks),DateTimeKind.Utc);
            if(changeJournal is null)Interlocked.Exchange(ref dirty,1);
        }));
    }
}
