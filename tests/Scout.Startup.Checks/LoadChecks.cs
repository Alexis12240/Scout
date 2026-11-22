using System.Diagnostics;
using System.IO;
using System.Management;
using System.Reflection;
using System.Text.Json;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows;
using System.Windows.Media;
using Scout.Core;

internal static partial class Program
{
    sealed record LoadProbe(double ElapsedMs,double UiMs,double FirstPublicationMs,double NamesMs,double LexicalMs,bool InferenceActive);
    sealed record ResourceSample(double ElapsedMs,long AppWorkingSet,long AppPrivateBytes,long? EngineWorkingSet,long? EnginePrivateBytes,double? AppCpuPercent,double? EngineCpuPercent,int? EnginePid);
    sealed record GpuSample(double ElapsedMs,int[] Pids,double? MaxEnginePercent,long? DedicatedBytes,long? SharedBytes,string? Error,double? RawMaxEnginePercent=null);
    static double Percentile(IEnumerable<double> values,double fraction)
    {var sorted=values.Order().ToArray();return sorted.Length==0?0:sorted[Math.Min(sorted.Length-1,(int)Math.Ceiling(sorted.Length*fraction)-1)];}
    static object? Property(object? value,string name)=>value?.GetType().GetProperty(name,Fields|BindingFlags.Public)?.GetValue(value);

    static async Task RunLoadCheck(Scout.MainWindow window,IndexStore store,string library,string output)
    {
        string Arg(string key,string fallback){var args=Environment.GetCommandLineArgs();int i=Array.IndexOf(args,key);return i>=0&&i+1<args.Length?args[i+1]:fallback;}
        var retirement=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Set(window,"semanticRelease",retirement.Task);
        using(var stopped=new CancellationTokenSource())
        {
            var admission=(Task)Call(window,"ReadyWorker",stopped.Token)!;
            Check(!admission.IsCompleted&&Get(window,"semanticWorker") is null,"replacement model waits asynchronously for previous retirement");
            bool dispatched=false;await window.Dispatcher.InvokeAsync(()=>dispatched=true,DispatcherPriority.Background);
            Check(dispatched,"dispatcher remains available while previous model retires");
            stopped.Cancel();bool cancelled=false;try{await admission;}catch(OperationCanceledException){cancelled=true;}
            Check(cancelled&&Get(window,"semanticWorker") is null,"cancelled admission never creates a replacement model");
        }
        retirement.SetResult();Set(window,"semanticRelease",Task.CompletedTask);
        bool visible=Environment.GetCommandLineArgs().Contains("--visible-endurance");
        double duration=visible?600:45;
        int cycles=0,totalEncoded=0;var visibleFrames=new List<object>();var semanticProbes=new List<double>();
        long renderedRevision=-1;
        EventHandler? rendered=null;
        if(visible)
        {
            window.GetType().GetProperty("ManualInitialization",Fields)!.SetValue(window,true);
            window.Title="Scout - validacion aislada";window.ShowInTaskbar=true;window.ShowActivated=true;Application.Current.MainWindow=window;window.Show();
            await window.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
            // A hidden console launcher may supply SW_HIDE for the first native show.
            // Exercise a second WPF visibility transition for the interactive fixture.
            window.Hide();window.WindowState=WindowState.Normal;window.Show();window.Activate();window.Title="Scout - validacion aislada";
            rendered=(_,_)=>
            {
                long revision=Convert.ToInt64(Get(window,"searchRevision"));
                if(revision==renderedRevision||Get(window,"searchCompleteMs") is not double complete)return;
                renderedRevision=revision;
                visibleFrames.Add(new{utc=DateTimeOffset.UtcNow,revision,query=((TextBox)Get(window,"QueryBox")!).Text,first_ms=(double?)Get(window,"searchFirstMs"),complete_ms=complete,visible=window.IsVisible,items=Hits(window).Count});
                if(Arg("--load-device","Auto")=="CPU"&&!File.Exists(Path.Combine(output,"manual-input-result.json")))
                {
                    var observed=JsonSerializer.SerializeToElement(visibleFrames);
                    if(new[]{"scoutprobe-03","galaxia"}.All(text=>observed.EnumerateArray().Any(f=>f.GetProperty("query").GetString()==text&&f.GetProperty("visible").GetBoolean()&&f.GetProperty("items").GetInt32()>0)))
                    {
                        File.WriteAllText(Path.Combine(output,"manual-input-result.json"),JsonSerializer.Serialize(new{verified_by="interactive queries rendered in WPF",observed_visible=true,both_queries_show_results=true,output,queries=new[]{"scoutprobe-03","galaxia"}}));
                        File.Delete(Path.Combine(output,"hold-input"));
                    }
                }
            };
            CompositionTarget.Rendering+=rendered;
            if(Arg("--load-device","Auto")=="CPU")File.WriteAllText(Path.Combine(output,"hold-input"),"waiting for keyboard acceptance");
            File.WriteAllText(Path.Combine(Environment.CurrentDirectory,".evaluation","current-visible.json"),JsonSerializer.Serialize(new{output,pid=Environment.ProcessId,title=window.Title}));
        }
        var device=Arg("--load-device","Auto");var loadMode=Arg("--load-mode","Economico");
        var settings=(ScoutSettings)Get(window,"settings")!;
        settings.SemanticEnabled=true;settings.SemanticBackend="LlamaCpp";settings.SemanticNativeDevice=device;settings.SemanticMode=loadMode;
        settings.SemanticNativeRuntimePath=Path.Combine(Environment.CurrentDirectory,".evaluation/llama-b11671-vulkan/llama-server.exe");
        settings.SemanticNativeModelPath=Path.Combine(Environment.CurrentDirectory,".evaluation/embeddinggemma-2-Q8_0.gguf");
        // Guarantee one completed searchable document before bounded CPU work;
        // a long first document may otherwise remain partial for the whole sample.
        await ((Task)Call(window,"IndexSemantic")!).WaitAsync(TimeSpan.FromMinutes(3));
        Check(Get(window,"semanticStore") is SemanticStore seed&&seed.Count()==1,"one real-model seed document is searchable before sustained load");
        for(int file=0;file<8;file++)
            File.WriteAllText(Path.Combine(library,$"scoutprobe-{file:D2}.txt"),string.Concat(Enumerable.Range(0,600).Select(n=>$"scoutprobe nebulosa carga {file:D2} registro {n:D4} valor {n*n+file*17} . ")));
        await store.IndexMetadataAsync([library],null,default);while(await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256)>0){}
        var probes=new List<LoadProbe>();var baseline=new List<LoadProbe>();var resources=new List<ResourceSample>();var gpu=new List<GpuSample>();var dispatch=new List<double>();
        var clock=Stopwatch.StartNew();int enginePid=0;bool finished=false;Task? indexing=null;
        string engineDescription="",power="";double indexMs=0;long saved=0;int encoded=0;double? semanticQueryMs=null;int semanticQueryHits=0;
        using var sampling=new CancellationTokenSource();
        var query=(TextBox)Get(window,"QueryBox")!;
        async Task<LoadProbe> Probe()
        {
            var worker=Get(window,"semanticWorker");bool active=Property(worker,"RequestActive") as bool? ==true;
            if(Property(worker,"ProcessId") is int id)Volatile.Write(ref enginePid,id);
            if(Property(worker,"ActiveProfile") is string)
            {engineDescription=Property(worker,"DeviceDescription") as string??engineDescription;power=Property(worker,"PowerDescription") as string??power;}
            query.Text="scoutprobe";((DispatcherTimer)Get(window,"searchTimer")!).Stop();
            var watch=Stopwatch.StartNew();await ((Task)Call(window,"RefreshResults",false)!).WaitAsync(TimeSpan.FromSeconds(15));var ui=watch.Elapsed.TotalMilliseconds;
            CheckProbe(Hits(window).Any(h=>h.Kind=="App")&&Hits(window).Any(h=>h.Kind=="Archivo"));
            watch.Restart();var names=await Task.Run(()=>store.SearchNames("scoutprobe"));var nameMs=watch.Elapsed.TotalMilliseconds;
            watch.Restart();var lexical=await Task.Run(()=>store.SearchContent("nebulosa"));var lexicalMs=watch.Elapsed.TotalMilliseconds;
            if(names.Count!=9||lexical.Count!=8)throw new InvalidDataException("Load corpus results lost during indexing.");
            return new(clock.Elapsed.TotalMilliseconds,ui,(double?)Get(window,"searchFirstMs")??0,nameMs,lexicalMs,active);
        }
        void CheckProbe(bool ok){if(!ok)throw new InvalidDataException("App/file results missing while indexing.");}
        for(int i=0;i<5;i++)baseline.Add(await Probe());
        var heartbeat=Task.Run(async()=>
        {
            while(!sampling.IsCancellationRequested)
            {
                var watch=Stopwatch.StartNew();await window.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.Background);
                dispatch.Add(watch.Elapsed.TotalMilliseconds);
                try{await Task.Delay(100,sampling.Token);}catch(OperationCanceledException){break;}
            }
        });
        var processSampler=Task.Run(async()=>
        {
            var last=new Dictionary<int,(double Wall,TimeSpan Cpu)>();
            (long Ws,long Private,double? Cpu)? Read(int pid)
            {
                try
                {
                    using var process=Process.GetProcessById(pid);process.Refresh();double wall=clock.Elapsed.TotalMilliseconds;var cpu=process.TotalProcessorTime;
                    double? percent=last.TryGetValue(pid,out var prior)&&wall>prior.Wall?(cpu-prior.Cpu).TotalMilliseconds/(wall-prior.Wall)/Environment.ProcessorCount*100:null;
                    last[pid]=(wall,cpu);return(process.WorkingSet64,process.PrivateMemorySize64,percent);
                }
                catch(ArgumentException){return null;}catch(InvalidOperationException){return null;}
            }
            while(!sampling.IsCancellationRequested)
            {
                int pid=Volatile.Read(ref enginePid);var app=Read(Environment.ProcessId);var engine=pid>0?Read(pid):null;
                if(app is {} a)resources.Add(new(clock.Elapsed.TotalMilliseconds,a.Ws,a.Private,engine?.Ws,engine?.Private,a.Cpu,engine?.Cpu,pid>0?pid:null));
                try{await Task.Delay(500,sampling.Token);}catch(OperationCanceledException){break;}
            }
        });
        var gpuSampler=Task.Run(async()=>
        {
            while(!sampling.IsCancellationRequested)
            {
                var pids=new[]{Environment.ProcessId,Volatile.Read(ref enginePid)}.Where(p=>p>0).Distinct().ToArray();
                try
                {
                    bool Own(string name)=>pids.Any(pid=>name.StartsWith($"pid_{pid}_",StringComparison.Ordinal));
                    double? utilization=null;long? dedicated=null,shared=null;
                    using(var q=new ManagementObjectSearcher("SELECT Name,UtilizationPercentage FROM Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine"))
                    {q.Options.Timeout=TimeSpan.FromSeconds(3);using var rows=q.Get();foreach(ManagementObject row in rows)using(row)if(Own((string)row["Name"]))utilization=Math.Max(utilization??0,Convert.ToDouble(row["UtilizationPercentage"]));}
                    using(var q=new ManagementObjectSearcher("SELECT Name,DedicatedUsage,SharedUsage FROM Win32_PerfFormattedData_GPUPerformanceCounters_GPUProcessMemory"))
                    {q.Options.Timeout=TimeSpan.FromSeconds(3);using var rows=q.Get();foreach(ManagementObject row in rows)using(row)if(Own((string)row["Name"]))
                    {dedicated=(dedicated??0)+Convert.ToInt64(row["DedicatedUsage"]);shared=(shared??0)+Convert.ToInt64(row["SharedUsage"]);}}
                    bool valid=utilization is null||double.IsFinite(utilization.Value)&&utilization>=0&&utilization<=100;
                    gpu.Add(new(clock.Elapsed.TotalMilliseconds,pids,valid?utilization:null,dedicated,shared,valid?null:"GPU utilization counter outside 0..100; unavailable",utilization));
                }
                catch(Exception ex){gpu.Add(new(clock.Elapsed.TotalMilliseconds,pids,null,null,null,ex.Message));}
                try{await Task.Delay(2000,sampling.Token);}catch(OperationCanceledException){break;}
            }
        });
        try
        {
            if(visible)
            {
                // Loading the seed can outlive the initial display transition.
                // Start the measured interval only with the fixture actually shown.
                window.Show();window.WindowState=WindowState.Normal;window.Activate();
                await window.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
                Check(window.IsVisible,"visible fixture is shown before measured endurance starts");
            }
            var watch=Stopwatch.StartNew();indexing=(Task)Call(window,"IndexSemantic")!;
            if(visible)File.WriteAllText(Path.Combine(output,"manual-ready.json"),JsonSerializer.Serialize(new{ready=true,utc=DateTimeOffset.UtcNow,window.IsVisible,window.Title}));
            while(watch.Elapsed<TimeSpan.FromSeconds(duration))
            {
                if(indexing.IsCompleted)
                {
                    await indexing;totalEncoded+=(int)Get(window,"fragmentEncoded")!;cycles++;
                    if(!visible)break;
                    for(int f=0;f<8;f++)File.WriteAllText(Path.Combine(library,$"scoutprobe-{f:D2}.txt"),string.Concat(Enumerable.Range(0,600).Select(n=>$"scoutprobe nebulosa ciclo {cycles} archivo {f} registro {n} valor {n*n+f*17} . ")));
                    await store.IndexMetadataAsync([library],null,default);while(await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256)>0){}indexing=(Task)Call(window,"IndexSemantic")!;
                }
                if(visible&&File.Exists(Path.Combine(output,"hold-input"))){await Task.Delay(100);continue;}
                probes.Add(await Probe());
                if((semanticQueryMs is null||visible&&watch.Elapsed.TotalSeconds>semanticProbes.Count*60)&&probes.Count>=5&&Get(window,"semanticStore") is SemanticStore ready&&ready.Count()>0&&!indexing.IsCompleted)
                {
                    var semanticWatch=Stopwatch.StartNew();
                    var found=await ((Task<List<SemanticHit>>)Call(window,"FindSemanticHits","galaxia documento "+semanticProbes.Count,null!,CancellationToken.None)!).WaitAsync(TimeSpan.FromSeconds(30));
                    semanticQueryMs=semanticWatch.Elapsed.TotalMilliseconds;semanticQueryHits=found.Count;semanticProbes.Add(semanticQueryMs.Value);
                }
                await Task.Delay(250);
            }
            Check(probes.Count>=10&&probes.Count(p=>p.InferenceActive)>=3,"UI and lexical probes overlap actual model requests");
            var worker=Get(window,"semanticWorker");engineDescription=Property(worker,"DeviceDescription") as string??engineDescription;power=Property(worker,"PowerDescription") as string??power;
            if(!indexing.IsCompleted)(Get(window,"semanticCancellation") as CancellationTokenSource)?.Cancel();
            await indexing.WaitAsync(TimeSpan.FromSeconds(45));indexMs=watch.Elapsed.TotalMilliseconds;
            encoded=totalEncoded+(int)Get(window,"fragmentEncoded")!;
            var vectors=(SemanticStore)Get(window,"semanticStore")!;saved=vectors.State().Chunks+vectors.State().Pending;
            Check(semanticQueryMs.HasValue&&semanticQueryHits>0,"semantic query completes during real indexing with saved documents");
            Check(encoded>0&&saved>0&&(int)Get(window,"semanticErrors")! ==0,"real indexing saves vectors while repeated UI queries succeed");
            Check(Percentile(dispatch,.95)<1000,"dispatcher p95 below 1 second during bounded load sample");
            Check(Percentile(probes.Select(p=>p.UiMs),.95)<1000,"internal UI query p95 below 1 second during bounded load sample");
            if(visible)
            {
                var frameJson=JsonSerializer.SerializeToElement(visibleFrames);
                Check(frameJson.EnumerateArray().Count(f=>f.GetProperty("visible").GetBoolean())>10,"visible WPF renders result frames during sustained load");
                if(device=="CPU")
                {
                Check(File.Exists(Path.Combine(output,"manual-input-result.json")),"human-assisted physical input acceptance recorded after helper denial");
                Check(new[]{"scoutprobe-03","galaxia"}.All(text=>frameJson.EnumerateArray().Any(f=>f.GetProperty("query").GetString()==text&&f.GetProperty("items").GetInt32()>0)),"physical input queries reach a WPF result-render frame");
                }
                else Check(File.Exists(Arg("--manual-evidence",Path.Combine(Environment.CurrentDirectory,"docs/qa-section1-current/manual-input.json"))),"physical input route previously validated by user in CPU run");
                Check(watch.Elapsed.TotalSeconds>=duration,"complete ten-minute endurance interval executed");
                Check(semanticProbes.Count>=5,"repeated uncached semantic queries complete during endurance");
                Check(Get(window,"semanticWorker") is null,"owned model retired at test completion");
            }
            finished=true;
        }
        finally
        {
            if(indexing is {IsCompleted:false}){(Get(window,"semanticCancellation") as CancellationTokenSource)?.Cancel();try{await indexing.WaitAsync(TimeSpan.FromSeconds(45));}catch{}}
            if(rendered is not null)CompositionTarget.Rendering-=rendered;
            sampling.Cancel();await Task.WhenAll(heartbeat,processSampler,gpuSampler);
            var result=new{success=finished,device_request=device,mode=loadMode,engine=engineDescription,power,logical_processors=Environment.ProcessorCount,
                duration_ms=indexMs,endurance_seconds=duration,completed_cycles=cycles,visible_window=visible,visibleFrames,semanticProbes,preindexed_seed_documents=1,encoded_inputs=encoded,saved_chunks=saved,semantic_query_ms=semanticQueryMs,semantic_query_hits=semanticQueryHits,
                summary=new{probes=probes.Count,inference_overlap_probes=probes.Count(p=>p.InferenceActive),baseline_ui_p95_ms=Percentile(baseline.Select(p=>p.UiMs),.95),
                    ui_p50_ms=Percentile(probes.Select(p=>p.UiMs),.5),ui_p95_ms=Percentile(probes.Select(p=>p.UiMs),.95),ui_max_ms=probes.Select(p=>p.UiMs).DefaultIfEmpty().Max(),
                    names_p95_ms=Percentile(probes.Select(p=>p.NamesMs),.95),lexical_p95_ms=Percentile(probes.Select(p=>p.LexicalMs),.95),
                    dispatcher_p95_ms=Percentile(dispatch,.95),dispatcher_max_ms=dispatch.DefaultIfEmpty().Max(),
                    app_peak_working_set=resources.Select(r=>r.AppWorkingSet).DefaultIfEmpty().Max(),engine_peak_working_set=resources.Select(r=>r.EngineWorkingSet).Max(),
                    app_cpu_p95_percent=Percentile(resources.Where(r=>r.AppCpuPercent.HasValue).Select(r=>r.AppCpuPercent!.Value),.95),engine_cpu_p95_percent=Percentile(resources.Where(r=>r.EngineCpuPercent.HasValue).Select(r=>r.EngineCpuPercent!.Value),.95),
                    gpu_max_engine_percent=gpu.Select(g=>g.MaxEnginePercent).Max(),gpu_invalid_utilization_samples=gpu.Count(g=>g.Error is not null),gpu_peak_dedicated_bytes=gpu.Select(g=>g.DedicatedBytes).Max(),gpu_peak_shared_bytes=gpu.Select(g=>g.SharedBytes).Max()},
                baseline,probes,resources,gpu,dispatcher_ms=dispatch,
                scope="WPF visibility is recorded in visible_window; automated internal queries exclude typing/debounce and pixels. CPU percentage is normalized by logical processors; working sets may share pages. GPU counters cover app and direct native model PID only; missing counters are null. Admission is endurance_seconds (600 in visible endurance, 45 in bounded load), plus startup/in-flight retirement. Finite protocol; no energy measurement, 24-hour claim or hard GPU allocator cap. Kernel job limits are tested separately."};
            File.WriteAllText(Path.Combine(output,"load-result.json"),JsonSerializer.Serialize(result,new JsonSerializerOptions{WriteIndented=true}));
            Console.WriteLine($"Load evidence: {Path.Combine(output,"load-result.json")}");
        }
    }
}

