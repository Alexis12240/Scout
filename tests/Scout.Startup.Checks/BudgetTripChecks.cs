using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using Scout.Core;

internal static partial class Program
{
    static async Task RunBudgetTrip(Scout.MainWindow window,IndexStore index,string library,string output)
    {
        var settings=(ScoutSettings)Get(window,"settings")!;
        settings.SemanticEnabled=true;settings.SemanticBackend="LlamaCpp";settings.SemanticNativeDevice="Auto";settings.SemanticMode="Economico";
        settings.SemanticNativeRuntimePath=Path.Combine(Environment.CurrentDirectory,".evaluation/llama-b11671-vulkan/llama-server.exe");
        settings.SemanticNativeModelPath=Path.Combine(Environment.CurrentDirectory,".evaluation/embeddinggemma-2-Q8_0.gguf");
        var pressure=GC.AllocateUninitializedArray<byte>(96*1024*1024);
        for(int i=0;i<pressure.Length;i+=4096)pressure[i]=1;
        var prior=Environment.GetEnvironmentVariable("SCOUT_HOST_PRIVATE_BYTES");
        try
        {
            Environment.SetEnvironmentVariable("SCOUT_HOST_PRIVATE_BYTES",(64L*1024*1024).ToString());
            await ((Task)Call(window,"IndexSemantic")!).WaitAsync(TimeSpan.FromMinutes(3));
            Console.WriteLine("Budget status: "+Get(window,"semanticStatus")+"; error="+Get(window,"semanticError"));
            Check(((string)Get(window,"semanticError")!).Contains("RAM privada"),"actual host budget excess stops production indexing explicitly");
            Check(Get(window,"semanticWorker") is null&&(int)Get(window,"fragmentEncoded")! ==0,"budget rejection releases owned model before any new inference");
            Check(index.SearchContent("galaxia").Count==1,"budget rejection preserves lexical index");
        }
        finally{Environment.SetEnvironmentVariable("SCOUT_HOST_PRIVATE_BYTES",prior);}
        await ((Task)Call(window,"IndexSemantic")!).WaitAsync(TimeSpan.FromMinutes(3));
        Check((int)Get(window,"semanticErrors")! ==0&&(int)Get(window,"fragmentEncoded")! ==1,"production indexing resumes after restored host budget");
        var vectors=(SemanticStore)Get(window,"semanticStore")!;
        Check(vectors.Count()==1,"budget recovery commits exactly one document");
        File.WriteAllText(Path.Combine(library,"partial-budget.txt"),string.Concat(Enumerable.Range(0,220).Select(i=>$"galaxia checkpoint presupuesto {i:D4} valor {i*i} . ")));
        await index.IndexMetadataAsync([library],null,default);while(await index.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256)>0){}
        int saved=0;
        var trip=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(10)};
        trip.Tick+=(_,_)=>
        {
            if(vectors.State().Pending>0){Environment.SetEnvironmentVariable("SCOUT_HOST_PRIVATE_BYTES",(64L*1024*1024).ToString());trip.Stop();}
        };
        try
        {
            trip.Start();await ((Task)Call(window,"IndexSemantic")!).WaitAsync(TimeSpan.FromMinutes(3));
            saved=(int)vectors.State().Pending;
            Check(saved>0&&vectors.Count()==1&&((string)Get(window,"semanticError")!).Contains("RAM privada"),"budget trip during actual indexing preserves durable partial checkpoint and completed seed");
        }
        finally{trip.Stop();Environment.SetEnvironmentVariable("SCOUT_HOST_PRIVATE_BYTES",prior);}
        await ((Task)Call(window,"IndexSemantic")!).WaitAsync(TimeSpan.FromMinutes(3));
        Check((int)Get(window,"fragmentRestored")! ==saved&&vectors.Count()==2,"budget recovery resumes partial work instead of starting over");
        var wsPrior=Environment.GetEnvironmentVariable("SCOUT_MODEL_WORKING_SET_BYTES");
        try
        {
            Environment.SetEnvironmentVariable("SCOUT_MODEL_WORKING_SET_BYTES",(64L*1024*1024).ToString());
            await ((Task)Call(window,"IndexSemantic")!).WaitAsync(TimeSpan.FromMinutes(3));
            Check(((string)Get(window,"semanticError")!).Contains("working set")&&Get(window,"semanticWorker") is null,"actual mapped model RAM excess stops and retires worker");
            Check(vectors.Count()==2,"working set rejection preserves committed embeddings");
        }
        finally{Environment.SetEnvironmentVariable("SCOUT_MODEL_WORKING_SET_BYTES",wsPrior);}
        var gpuPrior=Environment.GetEnvironmentVariable("SCOUT_GPU_BYTES");
        try
        {
            settings.SemanticNativeDevice="NVIDIA";
            Environment.SetEnvironmentVariable("SCOUT_GPU_BYTES",(64L*1024*1024).ToString());
            var workerTask=(Task)Call(window,"ReadyWorker",CancellationToken.None)!;await workerTask;
            var worker=workerTask.GetType().GetProperty("Result")!.GetValue(workerTask)!;
            await ((Task)worker.GetType().GetMethod("Info",Fields)!.Invoke(worker,[CancellationToken.None])!).WaitAsync(TimeSpan.FromMinutes(3));
            bool rejected=false;
            for(int i=0;i<6&&!rejected;i++)
            {
                await Task.Delay(2200);
                try{await ((Task)Call(window,"CheckResourceBudget",CancellationToken.None)!);}
                catch(InvalidOperationException ex)when(ex.Message.Contains("GPU")){rejected=true;}
            }
            Check(rejected&&Get(window,"semanticWorker") is null,"actual GPU budget excess retires model at safe boundary");
            Check(vectors.Count()==2,"GPU rejection preserves confirmed embeddings");
        }
        finally{Environment.SetEnvironmentVariable("SCOUT_GPU_BYTES",gpuPrior);Call(window,"ReleaseWorker");await (Task)Get(window,"semanticRelease")!;}
        GC.KeepAlive(pressure);
        File.WriteAllText(Path.Combine(output,"budget-trip.json"),JsonSerializer.Serialize(new{success=true,checks,host_guard=true,gpu_guard=true,checkpoint_preserved=true},new JsonSerializerOptions{WriteIndented=true}));
    }
}
