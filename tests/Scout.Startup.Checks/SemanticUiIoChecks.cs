using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using Scout.Core;

internal static partial class Program
{
    sealed class UiPulse : IDisposable
    {
        readonly Stopwatch watch=Stopwatch.StartNew();
        readonly DispatcherTimer timer=new(DispatcherPriority.Input){Interval=TimeSpan.FromMilliseconds(20)};
        double last;public double MaxGap {get;private set;} public int Ticks {get;private set;}
        public UiPulse(){timer.Tick+=(_,_)=>{double now=watch.Elapsed.TotalMilliseconds;MaxGap=Math.Max(MaxGap,now-last);last=now;Ticks++;};timer.Start();}
        public void Dispose()=>timer.Stop();
    }
    static async Task<(Task Writer,Task Release)> HoldSqliteWriter(string path,int milliseconds)
    {
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writer=Task.Run(async()=>
        {
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,DefaultTimeout=10}.ToString());db.Open();
            using var transaction=db.BeginTransaction();entered.SetResult();
            await release.Task.ConfigureAwait(false);transaction.Commit();
        });
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var releaseTask=Task.Run(async()=>{await Task.Delay(milliseconds).ConfigureAwait(false);release.SetResult();});
        return(writer,releaseTask);
    }
    static async Task RunSemanticUiIoChecks(Scout.MainWindow window,IndexStore store,string root)
    {
        string graphPath=Path.Combine(root,"heartbeat-graph.sqlite");
        await Scout.MainWindow.OpenSemanticGraphAsync(graphPath,CancellationToken.None);
        double oldGap,newGap;int ticks;
        // Reproduce the previous production constructor call on WPF. The independent
        // writer releases itself, so this deliberate stall is bounded and isolated.
        using(var pulse=new UiPulse())
        {
            await Task.Delay(60);var held=await HoldSqliteWriter(graphPath,1000);
            _=new DurableWorkGraph(graphPath);
            await held.Writer;await Task.Delay(60);oldGap=pulse.MaxGap;
            Check(oldGap>=700,"old synchronous graph admission reproduces a measurable WPF stall");
        }
        using(var pulse=new UiPulse())
        {
            await Task.Delay(60);var held=await HoldSqliteWriter(graphPath,1000);
            var opening=Scout.MainWindow.OpenSemanticGraphAsync(graphPath,CancellationToken.None);
            bool input=false;await window.Dispatcher.InvokeAsync(()=>input=true,DispatcherPriority.Input);
            await Task.Delay(200);
            Check(input&&!opening.IsCompleted&&!held.Release.IsCompleted,"production graph admission keeps input responsive while SQLite writer is retained");
            await opening.WaitAsync(TimeSpan.FromSeconds(10));await held.Writer;await Task.Delay(60);
            newGap=pulse.MaxGap;ticks=pulse.Ticks;
            Check(ticks>=15&&newGap<500,"production graph admission maintains WPF heartbeat under writer contention");
        }
        double checkpointGap;
        var graph=await Scout.MainWindow.OpenSemanticGraphAsync(graphPath,CancellationToken.None);
        ((DispatcherTimer)Get(window,"searchTimer")!).Stop();Set(Get(window,"searchTiming")!,"pendingInput",Stopwatch.GetTimestamp()-Stopwatch.Frequency*2);
        using(var pulse=new UiPulse())
        {
            var held=await HoldSqliteWriter(graphPath,1000);
            bool onUi=true;Action checkpoint=()=>{onUi=window.Dispatcher.CheckAccess();graph.Enqueue("heartbeat-source","observe");};
            var waiting=(Task)Call(window,"WaitForIndexTurn",CancellationToken.None,checkpoint,false)!;
            await Task.Delay(150);
            Check(!waiting.IsCompleted&&!held.Release.IsCompleted,"real activity gate awaits a graph checkpoint while writer is retained");
            await waiting.WaitAsync(TimeSpan.FromSeconds(10));await held.Writer;await Task.Delay(60);
            checkpointGap=pulse.MaxGap;
            Check(!onUi&&pulse.Ticks>=15&&checkpointGap<500,"real graph checkpoint runs outside WPF and preserves heartbeat");
        }
        string jobsPath=Path.Combine(root,"heartbeat-jobs.sqlite");
        using var jobs=await Task.Run(()=>new SemanticJobStore(jobsPath));
        var resources=await Task.Run(()=>new SemanticResourceSession(jobs));
        await Task.Delay(100);
        double sessionGap;int sessionTicks;
        using(var pulse=new UiPulse())
        {
            var held=await HoldSqliteWriter(jobsPath,1000);
            resources.Transition(SemanticSessionMode.Waiting);await Task.Delay(150);
            resources.Transition(SemanticSessionMode.Paused);resources.ObserveBody("fixture");
            Check(resources.Report().Contains("Sesión durable"),"UI can read resource report while writer persistence is blocked");
            var drain=resources.DisposeAsync().AsTask();await Task.Delay(150);
            Check(!drain.IsCompleted&&!held.Release.IsCompleted,"resource disposal awaits physical final persistence asynchronously");
            await drain.WaitAsync(TimeSpan.FromSeconds(10));await held.Writer;await Task.Delay(60);
            sessionGap=pulse.MaxGap;sessionTicks=pulse.Ticks;
            Check(sessionTicks>=15&&sessionGap<500,"pause transitions, reporting and final drain preserve WPF heartbeat");
        }
        var saved=await Task.Run(jobs.Sessions);
        Check(saved.Single().State=="Ended"&&saved.Single().PeakBodyBytes==14,"coalesced telemetry drains final state and observed payload before disposal");
        double pauseGap;
        Set(window,"semanticJobs",jobs);Set(window,"semanticPaused",false);
        try
        {
            using var pulse=new UiPulse();var held=await HoldSqliteWriter(jobsPath,1000);
            Call(window,"ToggleSemanticPause");Call(window,"ToggleSemanticPause");Call(window,"ToggleSemanticPause");
            var persistence=(Task)Get(window,"semanticPausePersistence")!;await Task.Delay(150);
            Check((bool)Get(window,"semanticPaused")!&&!persistence.IsCompleted&&!held.Release.IsCompleted,"rapid UI pause commands update immediately while their durable saves wait");
            await persistence.WaitAsync(TimeSpan.FromSeconds(10));await held.Writer;await Task.Delay(60);pauseGap=pulse.MaxGap;
            Check(await Task.Run(()=>jobs.Paused),"serialized pause saves persist the last user command");
            Check(pulse.Ticks>=15&&pauseGap<500,"pause persistence leaves the WPF heartbeat responsive under a writer lock");
        }
        finally{Set(window,"semanticJobs",null!);Set(window,"semanticPaused",false);}
        var pdfStore=await Task.Run(()=>new IndexStore(Path.Combine(root,"heartbeat-pdf-catalog.sqlite")));
        await Task.Run(()=>{using var db=new SqliteConnection("Data Source="+pdfStore.PdfTextPath);db.Open();using var c=db.CreateCommand();c.CommandText="PRAGMA journal_mode=WAL;CREATE TABLE fixture(id INTEGER)";c.ExecuteNonQuery();});
        var pdfHeld=await HoldSqliteWriter(pdfStore.PdfTextPath,1000);
        var pdfClock=Stopwatch.StartNew();
        await using(var pdf=new PdfTextCoordinator(pdfStore,new NeverPdfReader()))
        {
            Check(pdfClock.ElapsedMilliseconds<300&&!pdfHeld.Release.IsCompleted,"PDF coordinator constructor performs no SQLite IO on WPF");
            var coverage=Task.Run(pdf.Coverage);await Task.Delay(150);
            Check(!coverage.IsCompleted,"lazy PDF store waits for writer on worker");
            await coverage.WaitAsync(TimeSpan.FromSeconds(10));
        }
        await pdfHeld.Writer;

        // Verify background progress coalescing + hidden-window status skip + clean ShowScout transition.
        window.Hide();
        await window.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.Background);
        Set(window,"statusDirtyWhileHidden",false);
        int priorDone=(int)Get(window,"semanticDone")!;
        using(var pulse=new UiPulse())
        {
            await Task.Run(()=>
            {
                for(int i=0;i<500;i++)
                    Call(window,"RecordSemanticProgressAndStatus",new Action(()=>Set(window,"semanticDone",priorDone+i+1)));
            });
            await Task.Delay(80);
            Check((int)Get(window,"semanticDone")! ==priorDone+500,"coalesced background progress keeps counter accurate without blocking UI");
            Check((bool)Get(window,"statusDirtyWhileHidden")!,"hidden window defers footer formatting instead of flooding dispatcher");
            Check(pulse.MaxGap<500,"500 rapid background progress notifications preserve WPF heartbeat");
        }
        Set(window,"semanticDone",priorDone);
        await Task.Run(async()=>
        {
            var budgetTask=(Task)Call(window,"CheckResourceBudget",CancellationToken.None)!;
            await budgetTask.ConfigureAwait(false);
        });
        Check(true,"CheckResourceBudget runs cleanly off the WPF dispatcher thread");
        Call(window,"ShowScout");
        var surface=(System.Windows.Controls.Border)Get(window,"Surface")!;
        Check(window.IsVisible&&surface.Opacity==1.0&&!(bool)Get(window,"statusDirtyWhileHidden")!,"ShowScout flushes deferred status cleanly without fading root surface");
        window.Hide();
        await window.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.Background);

        phases.Add(new{phase="ui-sqlite-heartbeat",baseline_max_gap_ms=oldGap,graph_max_gap_ms=newGap,graph_ticks=ticks,checkpoint_max_gap_ms=checkpointGap,session_max_gap_ms=sessionGap,session_ticks=sessionTicks,pause_max_gap_ms=pauseGap,writer_hold_ms=1000});
    }
    sealed class NeverPdfReader:IPdfTextBatchReader
    {public Task<PdfTextBatch> ReadAsync(PdfPageTextWorker.Request request,CancellationToken token)=>throw new InvalidOperationException("This check must not launch extraction.");}
}
