using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows.Controls;
using System.Windows.Threading;
using Scout.Core;

internal static partial class Program
{
    // Explicit local acceptance probe: live databases remain read-only. Only a
    // small isolated host profile and a report are created; no corpus/model copy.
    static int RunReadOnlyLatency(string[] args)
    {
        if(args.Length!=2||!Path.IsPathFullyQualified(args[1])||Directory.Exists(args[1]))throw new ArgumentException("Supply a new absolute output directory.");
        if(Process.GetProcessesByName("Scout").Any()||Process.GetProcessesByName("llama-server").Any())throw new InvalidOperationException("Close Scout and its model first; no concurrent model is allowed.");
        string source=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Scout"),output=args[1];Directory.CreateDirectory(output);
        var settings=JsonSerializer.Deserialize<ScoutSettings>(File.ReadAllText(Path.Combine(source,"settings.json")))!;
        if(settings.SemanticBackend!="LlamaCpp")throw new InvalidOperationException("This probe requires the current native profile.");
        if(string.IsNullOrWhiteSpace(settings.SemanticNativeRuntimePath))settings.SemanticNativeRuntimePath=Path.GetFullPath(".evaluation/llama-b11671-vulkan/llama-server.exe");
        if(string.IsNullOrWhiteSpace(settings.SemanticNativeModelPath))settings.SemanticNativeModelPath=Path.GetFullPath(".evaluation/embeddinggemma-2-Q8_0.gguf");
        settings.UseWindowsKey=false;settings.UseBackdrop=false;settings.UseAnimations=false;settings.StartWithWindows=false;
        ScoutSettings.ConfigureDataDirectory(Path.Combine(output,"host-profile"));settings.Save();
        typeof(Scout.App).GetProperty("SuppressAutomaticStartup",BindingFlags.Static|BindingFlags.NonPublic)!.SetValue(null,true);var app=new Scout.App();app.InitializeComponent();
        Dispatcher.CurrentDispatcher.BeginInvoke(new Action(async()=>
        {
            Scout.MainWindow? window=null;Scout.SemanticEngineSession? session=null;var records=new List<object>();int code=0;double modelStartupMs=0;
            string[] targets=["Reporte_Practica_01_Mamdani.pdf","2da versión PDS II Unidad 1.pdf"];
            int? Rank(List<Hit> hits,string name){int n=0;foreach(var h in hits.Where(h=>h.Kind=="Archivo")){n++;if(Path.GetFileName(h.Path).Equals(name,StringComparison.OrdinalIgnoreCase))return n;}return null;}
            try
            {
                var options=new Scout.SemanticEngineOptions(settings.SemanticBackend,settings.SemanticDevice,settings.SemanticNativeDevice,settings.SemanticNativeRuntimePath,settings.SemanticNativeModelPath,settings.SemanticMode);
                session=new Scout.SemanticEngineSession(options,source);var load=Stopwatch.StartNew();var info=await session.Info(default);modelStartupMs=load.Elapsed.TotalMilliseconds;
                string vectorPath=session.StorePath!;if(!File.Exists(vectorPath))throw new InvalidOperationException("Verified model profile does not match an existing index; no new index is created.");
                var index=new IndexStore(Path.Combine(source,"index.sqlite"),readOnly:true);index.ConfigureAccess(settings.Roots,settings.ExcludedFolders);
                var vectors=new SemanticStore(vectorPath,readOnly:true);
                window=new Scout.MainWindow();Set(window,"<ManualInitialization>k__BackingField",true);window.Opacity=0;window.ShowActivated=false;window.ShowInTaskbar=false;
                ((System.Windows.Forms.NotifyIcon)Get(window,"tray")!).Visible=false;
                Set(window,"store",index);Set(window,"indexReady",true);Set(window,"indexInitialization",Task.CompletedTask);
                Set(window,"semanticWorker",session);Set(window,"semanticStore",vectors);Set(window,"semanticStorePath",vectorPath);Set(window,"semanticStoreKey",options.Key);
                window.Show();await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                for(int pass=0;pass<2;pass++)
                {
                    var clock=Stopwatch.StartNew();double? firstUseful=null;
                    var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
                    timer.Tick+=(_,_)=>{if(firstUseful is null&&Hits(window).Where(h=>h.Kind=="Archivo").Take(10).Any(h=>targets.Contains(Path.GetFileName(h.Path),StringComparer.OrdinalIgnoreCase)))firstUseful=clock.Elapsed.TotalMilliseconds;};
                    timer.Start();
                    try
                    {
                        ((TextBox)Get(window,"QueryBox")!).Text="un error";((DispatcherTimer)Get(window,"searchTimer")!).Stop();
                        await ((Task)Call(window,"RefreshResults",false)!).WaitAsync(TimeSpan.FromMinutes(3));
                        if(!string.IsNullOrWhiteSpace((string?)Get(window,"semanticError"))||vectors.LastSearchTiming is null)throw new InvalidOperationException("The semantic query did not complete; lexical fallback is not an acceptance result.");
                        var hits=Hits(window);records.Add(new{pass,total_ms=clock.Elapsed.TotalMilliseconds,first_known_pdf_top10_ms=firstUseful,known_ranks=targets.Select(t=>new{document=t,rank=Rank(hits,t)}).ToArray(),stages=new Dictionary<string,double>((Dictionary<string,double>)Get(window,"semanticQueryStages")!),retrieval=vectors.LastSearchTiming,snapshot=vectors.LastSnapshotTiming});
                    }
                    finally{timer.Stop();}
                }
            }
            catch(Exception error){Console.Error.WriteLine(error.GetType().Name+": "+error.Message);code=1;}
            finally
            {
                if(window is not null)try{await (Task)Call(window,"ExitScoutAsync")!;}catch(Exception error){Console.Error.WriteLine(error.GetType().Name);code=1;}
                session?.Dispose();
                var report=new{exit_code=code,model_startup_ms=modelStartupMs,core_sha256=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(typeof(SemanticStore).Assembly.Location))),records,scope="Actual WPF query pipeline with live read-only indices and real native model; hidden window, no typing/debounce/pixel timing. Initial model load separately measured. No reindex, corpus copies or document embeddings; known PDF ranks only."};
                File.WriteAllText(Path.Combine(output,"latency-result.json"),JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));Console.WriteLine(JsonSerializer.Serialize(report));
                Environment.ExitCode=code;app.Shutdown(code);Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
            }
        }));Dispatcher.Run();return Environment.ExitCode;
    }
}
