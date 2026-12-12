using System.Diagnostics;
using Scout;

static class ResultRefreshChecks
{
    internal static void Run(Action<bool,string> check)
    {
        RunAsync(check).GetAwaiter().GetResult();
    }

    static async Task RunAsync(Action<bool,string> check)
    {
        var scheduler=new ResultRefreshScheduler();
        int full=0;
        Task Full()
        {
            full++;
            return Task.CompletedTask;
        }
        void Fail(Exception error)=>throw new Exception("unexpected refresh failure",error);

        await scheduler.RefreshAsync(eligible:false,()=>true,()=>null,Full,Fail);
        check(full==0&&!scheduler.Pending,"refresh: a view that cannot show results drops the request");

        await scheduler.RefreshAsync(true,()=>false,()=>null,Full,Fail);
        check(full==0&&scheduler.Pending&&!scheduler.Running,"refresh: a busy user keeps the request pending without refreshing");
        await scheduler.RefreshAsync(eligible:false,()=>true,()=>null,Full,Fail);
        check(!scheduler.Pending&&scheduler.DirtyWhileIneligible,"refresh: leaving the refreshable view clears pending and retains hidden-dirty flag");
        check(scheduler.ConsumeIneligibleRefresh()&&!scheduler.DirtyWhileIneligible&&!scheduler.ConsumeIneligibleRefresh(),"refresh: hidden-dirty flag is consumed once upon reopening");

        await scheduler.RefreshAsync(true,()=>true,()=>null,Full,Fail);
        check(full==1&&!scheduler.Pending&&!scheduler.Running,"refresh: an idle view refreshes once with a full background search");

        int incremental=0;
        Func<Task<bool>> Applies(bool result)=>()=>
        {
            incremental++;
            return Task.FromResult(result);
        };
        await scheduler.RefreshAsync(true,()=>true,()=>Applies(true),Full,Fail);
        check(incremental==1&&full==1,"refresh: an incremental refresh of the current documents avoids the full search");
        await scheduler.RefreshAsync(true,()=>true,()=>Applies(false),Full,Fail);
        check(incremental==2&&full==2,"refresh: a declined incremental refresh falls back to the full search");

        // Requests that arrive while a refresh runs are coalesced into one more round.
        var gate=new TaskCompletionSource();
        int rounds=0;
        async Task Slow()
        {
            rounds++;
            if(rounds==1)
            {
                await gate.Task;
            }
        }
        var running=scheduler.RefreshAsync(true,()=>true,()=>null,Slow,Fail);
        check(scheduler.Running&&!running.IsCompleted,"refresh: a slow refresh stays running");
        await scheduler.RefreshAsync(true,()=>true,()=>null,Slow,Fail);
        await scheduler.RefreshAsync(true,()=>true,()=>null,Slow,Fail);
        check(rounds==1&&scheduler.Pending,"refresh: requests during a running refresh only mark it pending");
        gate.SetResult();
        await running;
        check(rounds==2&&!scheduler.Pending&&!scheduler.Running,"refresh: pending requests run as one more round after the current one");

        scheduler.BeginForeground();
        await scheduler.RefreshAsync(true,()=>scheduler.ForegroundSearches==0,()=>null,Full,Fail);
        check(scheduler.Pending&&full==2,"refresh: a foreground search defers background refreshes");
        scheduler.BeginForeground();
        check(!scheduler.EndForeground()&&scheduler.EndForeground()&&scheduler.ForegroundSearches==0,"refresh: only the last foreground search hands over to the pending refresh");
        await scheduler.RefreshAsync(true,()=>scheduler.ForegroundSearches==0,()=>null,Full,Fail);
        scheduler.BeginForeground();
        check(full==3&&!scheduler.EndForeground(),"refresh: nothing is handed over when no refresh is pending");

        Exception? reported=null;
        await scheduler.RefreshAsync(true,()=>true,()=>null,()=>throw new OperationCanceledException(),error=>reported=error);
        check(reported is null&&!scheduler.Running,"refresh: cancellation ends the refresh quietly");
        await scheduler.RefreshAsync(true,()=>true,()=>null,()=>Task.FromException(new IOException("locked")),error=>reported=error);
        check(reported is IOException&&!scheduler.Running,"refresh: other failures are reported and release the refresh");

        var idle=new ResultRefreshScheduler();
        check(!idle.RecentlyActive(false)&&idle.RecentlyActive(true),"refresh: without input only a scheduled search counts as activity");
        idle.NoteInput(Stopwatch.GetTimestamp());
        check(idle.RecentlyActive(false),"refresh: input in the last 600 ms counts as activity");
        idle.NoteInput(Stopwatch.GetTimestamp()-Stopwatch.Frequency);
        check(!idle.RecentlyActive(false),"refresh: input older than 600 ms does not");
        idle.BeginForeground();
        check(idle.RecentlyActive(false),"refresh: a running foreground search counts as activity");

        idle.BeginInitialDocuments(10);
        check(idle.AwaitingInitialDocuments,"refresh: initial lexical phase marks preview deferral active");
        idle.BeginInitialDocuments(11);
        idle.CompleteInitialDocuments(10);
        check(idle.AwaitingInitialDocuments,"refresh: completing an obsolete search revision does not clear a newer initial lexical wait");
        idle.CompleteInitialDocuments(11);
        check(!idle.AwaitingInitialDocuments,"refresh: completing the current initial lexical revision unblocks preview immediately even before semantic tail ends");
        idle.BeginInitialDocuments(12);
        idle.ClearInitialDocuments();
        check(!idle.AwaitingInitialDocuments,"refresh: non-document search clears any pending initial lexical wait");
    }
}
