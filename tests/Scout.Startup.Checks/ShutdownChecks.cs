using Scout.Core;
using System.Windows.Threading;
using System.Diagnostics;
using System.Text.Json;
using System.IO;

internal static partial class Program
{
    static async Task RunLiveShutdown(Scout.MainWindow window,IndexStore store,string library,string output)
    {
        var settings=(ScoutSettings)Get(window,"settings")!;
        settings.SemanticEnabled=true;settings.SemanticBackend="LlamaCpp";settings.SemanticNativeDevice="CPU";settings.SemanticMode="Economico";
        settings.SemanticNativeRuntimePath=Path.Combine(Environment.CurrentDirectory,".evaluation/llama-b11671-vulkan/llama-server.exe");
        settings.SemanticNativeModelPath=Path.Combine(Environment.CurrentDirectory,".evaluation/embeddinggemma-2-Q8_0.gguf");
        await ((Task)Call(window,"IndexSemantic")!).WaitAsync(TimeSpan.FromMinutes(3));
        var vectors=(SemanticStore)Get(window,"semanticStore")!;
        Check(vectors.Count()==1,"live shutdown starts with one real-model committed document");
        string file=Path.Combine(library,"shutdown-long.txt");
        File.WriteAllText(file,string.Join("\n",Enumerable.Range(0,2800).Select(i=>$"Cancelación de prueba {i:D6}: preservar fragmentos reales y no perder el documento completo anterior {i*i}.")));
        await store.IndexMetadataAsync([library],null,default);while(await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256)>0){}
        var indexing=(Task)Call(window,"IndexSemantic")!;var deadline=Stopwatch.StartNew();int? pid=null;
        while(true)
        {
            if(indexing.IsCompleted)throw new InvalidOperationException("Indexing ended before live cancellation admission.");
            var worker=Get(window,"semanticWorker");
            if(vectors.State().Pending>0&&worker is not null&&(bool)worker.GetType().GetProperty("RequestActive",Fields)!.GetValue(worker)!)
            {pid=(int?)worker.GetType().GetProperty("ProcessId",Fields)!.GetValue(worker);break;}
            if(deadline.Elapsed>TimeSpan.FromMinutes(3))throw new TimeoutException("Live inference/checkpoint boundary was not reached.");
            await Task.Delay(10);
        }
        Check(pid.HasValue,"live shutdown is requested during actual inference after durable progress");
        var watch=Stopwatch.StartNew();var close=(Task)Call(window,"ExitScoutAsync")!;
        await Task.WhenAll(indexing,close).WaitAsync(TimeSpan.FromSeconds(45));watch.Stop();
        bool retired=false;try{using var worker=Process.GetProcessById(pid!.Value);retired=worker.HasExited;}catch(ArgumentException){retired=true;}
        Check(retired&&Get(window,"semanticWorker") is null,"real shutdown retires its owned model process");
        var state=vectors.State();Check(state.Documents==1&&state.Pending>0,"real shutdown preserves committed seed and partial checkpoints without publishing a partial document");
        using(var recovered=new SemanticJobStore(Path.Combine(ScoutSettings.DataDirectory,"semantic-jobs.sqlite")))
        {Check(recovered.Sessions().All(s=>s.State is "Ended" or "Interrupted"),"real shutdown drains timers and closes durable sessions before releasing the coordinator");}
        Check(((BackendActivityScope)Get(window,"backendActivities")!).Active==0,"real shutdown leaves no admitted backend activity");
        File.WriteAllText(Path.Combine(output,"live-shutdown.json"),JsonSerializer.Serialize(new{success=true,elapsed_ms=watch.Elapsed.TotalMilliseconds,model_retired=retired,committed_documents=state.Documents,partial_chunks=state.Pending,scope="Real CPU inference and cancellation on isolated files; no personal data or visible-input claim"},new JsonSerializerOptions{WriteIndented=true}));
    }
    static async Task RunShutdownChecks(Scout.MainWindow window)
    {
        var scope=(BackendActivityScope)Get(window,"backendActivities")!;
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);bool finalized=false;
        var saving=scope.RunAsync(async()=>{try{await release.Task;}finally{await Task.Yield();finalized=true;}});
        try
        {
            var closing=(Task)Call(window,"ExitScoutAsync")!;
            var drainWait=Stopwatch.StartNew();
            while(!scope.Closing&&!closing.IsCompleted&&drainWait.Elapsed<TimeSpan.FromSeconds(5))await Task.Delay(10);
            Check((bool)Get(window,"exiting")!&&scope.Closing&&!closing.IsCompleted,"production shutdown stops admission and waits for a pending save");
            bool serviced=false;await Dispatcher.CurrentDispatcher.InvokeAsync(()=>serviced=true,DispatcherPriority.Background);
            Check(serviced&&!finalized,"dispatcher remains available while shutdown drains pending work");
            await (Task)Call(window,"IndexSemantic")!;
            Check(Get(window,"semanticWorker") is null,"new semantic work cannot start a model while the app is closing");
            release.SetResult();await saving;await closing.WaitAsync(TimeSpan.FromSeconds(20));
            Check(finalized&&scope.Active==0&&Get(window,"semanticGraph") is null,"production shutdown completes only after asynchronous cleanup has drained");
        }
        finally{release.TrySetResult();}
    }
}
