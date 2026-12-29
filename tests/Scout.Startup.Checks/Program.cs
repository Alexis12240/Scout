using System.Collections;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Scout.Core;

internal static partial class Program
{
    static readonly BindingFlags Fields=BindingFlags.Instance|BindingFlags.NonPublic;
    static int checks;
    static readonly List<object> phases=[];
    [STAThread]
    static int Main()
    {
        var command=Environment.GetCommandLineArgs().Skip(1).ToArray();
        if(Scout.Core.PdfPageTextWorker.TryRun(command) is int pdfTextExit)return pdfTextExit;
        if(Scout.MediaOcrWorker.TryRun(command) is int ocrExit)return ocrExit;
        if(command.FirstOrDefault()=="--media-visual-worker")return (int)typeof(Scout.App).Assembly.GetType("Scout.MediaVisualWorker")!.GetMethod("TryRun",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,new object[]{command})!;
        if(command.FirstOrDefault()=="--image-preview")return RunImagePreviewChecks(command);
        if(command.FirstOrDefault()=="--language-surfaces")return RunLanguageSurfaces(command);
        if(command.FirstOrDefault()=="--pdf-selection")return RunPdfSelectionChecks(command);
        if(command.FirstOrDefault()=="--personal-search")return RunPersonalSearch(command);
        if(command.FirstOrDefault()=="--search-readonly")return RunSearchReadOnly(command);
        if(command.FirstOrDefault()=="--latency-readonly")return RunReadOnlyLatency(command);
        if(command.FirstOrDefault()=="--repairs")return RunRepairs(command);
        if(command.FirstOrDefault()=="--pipeline")return RunPipeline(command);
        if(command.FirstOrDefault()=="--pdf-pages")return RunPdfPages(command);
        if(command.FirstOrDefault()=="--joint-section1")return RunJointSection1(command);
        if(command.FirstOrDefault()=="--pdf-page-preview")return RunPdfPagePreview(command);
        if(command.FirstOrDefault()=="--multimodal")return RunMultimodal(command);
        if(command.FirstOrDefault()=="--dictation")return RunDictationChecks(command);
        if(command.FirstOrDefault()=="--microphone-sound")return RunMicrophoneSound(command);
        if(command.FirstOrDefault()=="--browser-microphone")return RunBrowserMicrophone(command);
        if(command.FirstOrDefault()=="--hold-microphone")return HoldMicrophone(command[1]);
        if(command.FirstOrDefault()=="--dictation-live")return RunLiveDictationChecks(command);
        if(command.FirstOrDefault()=="--microphone")return RunMicrophoneChecks(command);
        if(command.FirstOrDefault()=="--reliability")return RunReliabilityChecks(command);
        if(command.FirstOrDefault()=="--closed-reminders")return RunClosedReminderChecks();
        if(command.FirstOrDefault()=="--shaders")
        {
            var type=typeof(Scout.App).Assembly.GetType("Scout.Glass.GlassShader")!;var all=BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Instance;
            var compiler=Delegate.CreateDelegate(type.GetNestedType("Compiler",BindingFlags.NonPublic)!,type.GetMethod("D3DCompile",all)!);
            foreach(var (field,file) in new[]{("Rest","LiquidGlass.ps"),("Joined","LiquidFusion.ps")})
            {
                var bytes=(byte[])type.GetMethod("Compile",all)!.Invoke(type.GetField(field,all)!.GetValue(null),[compiler])!;
                var to=Path.Combine(command[1],file);Console.WriteLine($"SHADER {file} {bytes.Length} was {new FileInfo(to).Length} same {File.ReadAllBytes(to).AsSpan().SequenceEqual(bytes)}");
                File.WriteAllBytes(to,bytes);Console.WriteLine($"BYTES {file} {Convert.ToBase64String(bytes)}");
            }
            return 0;
        }
        AllowAnimations(command);
        if(command.Contains("--graphics-memory"))GraphicsLedger.Open();
        // Select the isolated profile before constructing any WPF Application.
        var root=Path.Combine(Environment.CurrentDirectory,".evaluation","startup-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        bool rejected=false;
        try{ScoutSettings.ConfigureDataDirectory("relative");}catch(ArgumentException){rejected=true;}
        Check(rejected,"relative data directory rejected");
        ScoutSettings.ConfigureDataDirectory(Path.Combine(root,"profile"));
        Check(ScoutSettings.DataDirectory.StartsWith(root),"all default stores redirected to isolated fixture");
        Check(ScoutSettings.UsesCustomDataDirectory,"alternate profile is identified for shell isolation");
        Check(typeof(Scout.App).Assembly.GetType("Scout.SemanticWorker") is null&&typeof(Scout.App).Assembly.GetType("Scout.PytorchSemanticEngineAdapter") is null,"default production assembly contains no Python worker or reference adapter");
        var oldOptions=new Scout.SemanticEngineOptions("Pytorch","Auto","Auto","","","Equilibrado");
        bool legacyRejected=false;
        try{Scout.SemanticEngineSession.CreateAdapter(oldOptions,Path.Combine(root,"legacy"));}
        catch(NotSupportedException){legacyRejected=true;}
        Check(legacyRejected&&!Directory.Exists(Path.Combine(root,"legacy")),"production rejects a legacy backend explicitly without creating or migrating its index");
        rejected=false;try{ScoutSettings.ConfigureDataDirectory(root);}catch(InvalidOperationException){rejected=true;}
        Check(rejected,"profile cannot be switched after opening");
        AppDomain.CurrentDomain.FirstChanceException+=(_,e)=>{if(e.Exception is InvalidOperationException&&Environment.StackTrace is var where&&where.Contains("TransformToAncestor"))Console.WriteLine("INFO ancestor "+where.Replace("\r","").Replace("\n"," | "));};
        Scout.App.SuppressAutomaticStartup=true;
        var app=new Scout.App();app.InitializeComponent();
        Dispatcher.CurrentDispatcher.BeginInvoke(new Action(async()=>
        {
            Scout.MainWindow? window=null;int code=0;
            try
            {
                var library=Path.Combine(root,"library");Directory.CreateDirectory(library);
                bool partialRename=Environment.GetCommandLineArgs().Contains("--partial-rename");
                bool folderMove=Environment.GetCommandLineArgs().Contains("--folder-move");
                var sourceFolder=Path.Combine(library,"Origen con espacios","Lote");
                if(folderMove)Directory.CreateDirectory(sourceFolder);
                var file=Path.Combine(folderMove?sourceFolder:library,"scoutprobe.txt");File.WriteAllText(file,partialRename?string.Concat(Enumerable.Range(0,200).Select(i=>$"scoutprobe galaxia durable {i:D4} diferente {i*i} . ")):"scoutprobe galaxia durable");
                new ScoutSettings{Roots=[library],SemanticEnabled=false,UseWindowsKey=false,UseBackdrop=false,UseAnimations=false}.Save();
                window=new Scout.MainWindow();
                Call(window,"QueueShortcutRefresh",Path.Combine(root,"fixture.ico"));
                Check((string)Get(window,"queuedIconPath")! == "","alternate profile does not queue installed shortcut edits");
                ((System.Windows.Forms.NotifyIcon)Get(window,"tray")!).Visible=false;
                Set(window,"apps",new List<Hit>{new("ScoutProbe",Environment.ProcessPath!,"Fixture","","App")});
                var query=(TextBox)Get(window,"QueryBox")!;query.Text="scoutprobe";
                ((DispatcherTimer)Get(window,"searchTimer")!).Stop();
                var gate=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                Set(window,"indexInitialization",gate.Task);
                var refresh=(Task)Call(window,"RefreshResults",false)!;
                await Task.Yield();
                Check(!refresh.IsCompleted&&!(bool)Get(window,"indexReady")!,"document query waits for index without blocking dispatcher");
                Check(Hits(window).Any(h=>h.Kind=="App"&&h.Title=="ScoutProbe"),"actual UI publishes application before index initialization completes");
                bool responsive=false;await Dispatcher.CurrentDispatcher.InvokeAsync(()=>responsive=true,DispatcherPriority.Background);
                Check(responsive,"dispatcher processes work while index initialization is pending");
                int uiThreadId=Environment.CurrentManagedThreadId,quickSettingsThreadId=0;
                Scout.QuickSettings.OnReadStateThread=tid=>quickSettingsThreadId=tid;
                try{_=await Scout.QuickSettings.StateAsync("probe-off-ui-thread");}
                finally{Scout.QuickSettings.OnReadStateThread=null;}
                Check(quickSettingsThreadId!=0&&quickSettingsThreadId!=uiThreadId,"QuickSettings.StateAsync queries Windows off the WPF interface thread");
                uint targetTid=0;
                using(var ready=new ManualResetEventSlim())using(var done=new ManualResetEventSlim())
                {
                    var probe=new Thread(()=>{targetTid=Scout.UiThreadSampler.CurrentOsThreadId();ready.Set();done.Wait(5000);}){IsBackground=true};
                    probe.Start();ready.Wait(5000);
                    var sample=Scout.UiThreadSampler.TrySample(targetTid,500);
                    done.Set();probe.Join(2000);
                    string formatted=sample is {} s?UiStallSampleFormatter.Format(targetTid,[s])??"":"";
                    Check(sample is not null&&formatted.Contains("+0x")&&!formatted.Contains(":\\"),"UiThreadSampler captures native module+offset without leaking local paths");
                }
                phases.Add(new{phase="index-pending",app_visible=Hits(window).Any(h=>h.Kind=="App"),index_ready=false});
                await ((Task)Call(window,"InitializeIndex")!).WaitAsync(TimeSpan.FromSeconds(20));
                Check((bool)Get(window,"indexReady")!,"production InitializeIndex opens isolated SQLite");
                gate.SetResult();await refresh.WaitAsync(TimeSpan.FromSeconds(20));
                var store=(IndexStore)Get(window,"store")!;
                await store.IndexMetadataAsync([library],null,CancellationToken.None);while(await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256,CancellationToken.None)>0){}
                Set(window,"semanticBusy",true);
                await ((Task)Call(window,"RefreshResults",false)!).WaitAsync(TimeSpan.FromSeconds(20));
                Check(Hits(window).Any(h=>h.Kind=="App"),"application remains available with semantic task state active");
                Check(Hits(window).Any(h=>h.Path==file),"actual UI retrieves indexed file with semantic task state active");
                Check(FileIdentityBackend.RustReads>0,"UI index and search execute Rust identity");
                Set(window,"semanticBusy",false);
                if(command.Contains("--preferences-busy"))await RunPreferencesBusyChecks(window,root);
                if(command.Contains("--themes"))await RunThemeModeChecks(window,root);
                if(command.Contains("--theme-transition"))await RunThemeTransitionChecks(window,root);
                if(command.Contains("--render-recovery"))RunRenderRecoveryChecks(root);
                if(command.Contains("--focus-0139"))await RunFocus0139Checks(window);
                if(command.Contains("--integrated-0138"))await RunIntegrated0138Checks(window,store,root);
                if(command.Contains("--storage-progress"))await RunStorageProgressChecks(window,root);
                if(command.Contains("--search-reconcile"))RunSearchReconcileChecks(window,root);
                if(command.Contains("--storage-surface"))await RunStorageSurfaceChecks(window,root);
                if(command.Contains("--daily-0135"))await RunDailyUsabilityChecks(window,store,library,root);
                if(command.Contains("--web-pages")){await RunPinnedPageChecks(window);await RunWebPagesChecks(window);await RunLeftoverWindowChecks(window);}
                if(command.Contains("--fragile-flows"))await RunFragileFlowChecks(window);
                if(command.Contains("--shortcuts"))await RunShortcutChecks(window);
                if(command.Contains("--page-turn"))await RunPageTurnChecks(window);
                if(command.Contains("--smoothness"))await RunSmoothnessChecks(window,store,library);
                if(command.Contains("--reopen"))await RunReopenChecks(window);
                if(command.Contains("--graphics-memory"))await RunGraphicsMemoryChecks(window);
                if(command.Contains("--transitions"))await RunTransitionChecks(window,store,library);
                if(command.Contains("--small-touches"))await RunSmallTouchChecks(window,store,library);
                if(command.Contains("--timer"))await RunTimerScreenChecks(window);
                if(command.Contains("--talk"))await RunTalkChecks(window);
                if(command.Contains("--quiet-notices"))await RunQuietNoticeChecks(window);
                if(command.Contains("--entrance"))await RunEntranceChecks(window);
                if(command.Contains("--first-run"))await RunFirstRunChecks(window);
                if(command.Contains("--voice-orders")){await RunLevelChecks(window);await RunVoiceOrderChecks(window);await RunWidgetOrderChecks(window,store,library);}
                if(command.Contains("--key-bridge"))await RunKeyBridgeChecks(window);
                if(command.Contains("--incident-ui")||command.Contains("--incident-hidden"))await RunIncidentUiChecks(window,root);
                if(command.Contains("--catalog-live"))await RunCatalogLiveChecks(window,store,library,root);
                if(command.Contains("--watcher-burst"))await RunWatcherBurstChecks(window,root);
                if(command.Contains("--startup-receipts"))await RunStartupReceiptChecks(root);
                if(command.Contains("--window-freeze")){await RunWindowFreezeChecks(window,store);await RunOutsideFreezeChecks(window,store);}
                if(command.Contains("--ui-freeze"))await RunSemanticUiIoChecks(window,store,root);
                if(command.Contains("--ui-freeze"))await RunCacheUiChecks(window,root);
                if(Environment.GetCommandLineArgs().Contains("--retrieval-lifetime"))await RunRetrievalLifetime(window,store,root);
                if(Environment.GetCommandLineArgs().Contains("--progressive-query"))await RunProgressiveQuery(window,store,root);
                if(Environment.GetCommandLineArgs().Contains("--status-panel"))await RunStatusPanelChecks(window);
                phases.Add(new{phase="index-ready",file_visible=Hits(window).Any(h=>h.Path==file),rust_reads=FileIdentityBackend.RustReads});
                if(Environment.GetCommandLineArgs().Contains("--budget-trip"))await RunBudgetTrip(window,store,library,root);
                if(Environment.GetCommandLineArgs().Contains("--load-check")||Environment.GetCommandLineArgs().Contains("--visible-endurance"))await RunLoadCheck(window,store,library,root);
                if(Environment.GetCommandLineArgs().Contains("--semantic-relocation")||partialRename||folderMove)
                {
                    var settings=(ScoutSettings)Get(window,"settings")!;
                    settings.SemanticEnabled=true;settings.SemanticBackend="LlamaCpp";settings.SemanticNativeDevice="Auto";
                    settings.SemanticNativeRuntimePath=Path.Combine(Environment.CurrentDirectory,".evaluation/llama-b11671-vulkan/llama-server.exe");
                    settings.SemanticNativeModelPath=Path.Combine(Environment.CurrentDirectory,".evaluation/embeddinggemma-2-Q8_0.gguf");
                    settings.SemanticMode="Economico";
                    SemanticStore? partialVectors=null;int saved=0,total=0;
                    if(partialRename)
                    {
                        var doc=store.Documents().Single();total=SemanticMath.Chunks(store.DocumentBody(file)).Count;
                        var first=(Task)Call(window,"IndexSemantic")!;
                        // Observe a durable checkpoint, then request the same cancellation
                        // used by the production UI. Model inputs were produced by the app.
                        var stop=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(10)};
                        stop.Tick+=(_,_)=>
                        {
                            partialVectors??=Get(window,"semanticStore") as SemanticStore;
                            if(partialVectors is null)return;
                            if(partialVectors.State().Pending>0)
                            {((CancellationTokenSource)Get(window,"semanticCancellation")!).Cancel();stop.Stop();}
                        };
                        stop.Start();try{await first.WaitAsync(TimeSpan.FromMinutes(3));}finally{stop.Stop();}
                        saved=(int)(partialVectors?.State().Pending??0);
                        Check(saved>0&&saved<total&&partialVectors!.Count()==0,"production cancellation leaves durable real-model partial checkpoint");
                    }
                    else
                    {
                        await ((Task)Call(window,"IndexSemantic")!).WaitAsync(TimeSpan.FromMinutes(3));
                        Check((int)Get(window,"fragmentDone")! == 1&&(int)Get(window,"semanticErrors")! == 0,"production indexing computes real fixture vector");
                    }
                    var child=Path.Combine(library,folderMove?"Destino con espacios":"moved");Directory.CreateDirectory(child);
                    var movedFile=(folderMove?Path.Combine(child,"Lote","scoutprobe.txt"):Path.Combine(child,"renamed-galaxia.txt"));
                    if(folderMove)
                    {
                        await ((Task)Call(window,"InitializeChangeJournalAsync")!);Call(window,"ResetWatchers");
                        Directory.Move(sourceFolder,Path.Combine(child,"Lote"));
                        var deadline=DateTime.UtcNow.AddSeconds(20);
                        while(DateTime.UtcNow<deadline)
                        {
                            await ((Task)Call(window,"ApplyFileChanges")!);
                            var docs=store.SearchNames("scoutprobe");if(docs.Any(d=>d.Path==movedFile)&&docs.All(d=>d.Path!=file))break;
                            await Task.Delay(100);
                        }
                        Check(store.SearchNames("scoutprobe").Count==1&&store.SearchNames("scoutprobe").Single().Path==movedFile,"real directory move captured by production watcher and journal without injecting paths");
                        await ((Task)Call(window,"IndexNow")!);
                        Check(store.SearchContent("galaxia").Single().Path==movedFile,"production reconciliation extracts content at new folder path");
                    }
                    else
                    {
                        File.Move(file,movedFile);
                        await store.UpdatePathsAsync([file,movedFile],[library]);await store.IndexMetadataAsync([library],null,default);while(await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256)>0){}
                    }
                    var expectedTitle=Path.GetFileName(movedFile);
                    var found=await ((Task<List<SemanticHit>>)Call(window,"FindSemanticHits","galaxia",null!,CancellationToken.None)!).WaitAsync(TimeSpan.FromMinutes(3));
                    if(partialRename)
                    {
                        Check(found.Count==0,"renamed partial document is not published before completion");
                        await ((Task)Call(window,"IndexSemantic")!).WaitAsync(TimeSpan.FromMinutes(3));
                        Check((int)Get(window,"fragmentRestored")! == saved&&(int)Get(window,"semanticErrors")! == 0,"production indexing resumes every saved checkpoint after rename");
                        Check((int)Get(window,"fragmentEncoded")! == total-saved,"actual model computes only missing chunks on resume");
                        found=await ((Task<List<SemanticHit>>)Call(window,"FindSemanticHits","galaxia",null!,CancellationToken.None)!).WaitAsync(TimeSpan.FromMinutes(3));
                        Check(found.Count==1&&found[0].Hit.Path==movedFile&&found[0].Hit.Title==expectedTitle,"completed resumed document found under renamed title");
                        phases.Add(new{phase="partial-rename-resume",total_chunks=total,saved_chunks=saved,restored_chunks=(int)Get(window,"fragmentRestored")!,new_document_inputs=(int)Get(window,"fragmentEncoded")!});
                    }
                    else
                    {
                        Check(found.Count==1&&found[0].Hit.Path==movedFile&&found[0].Hit.Title==expectedTitle,"production semantic query automatically relocates vector and returns moved file");
                        Check(((string)Get(window,"semanticRelocationReport")!).Contains("1 documentos y 1 fragmentos"),"production diagnostic reports completed relocation");
                    }
                    await ((Task)Call(window,"IndexSemantic")!).WaitAsync(TimeSpan.FromMinutes(3));
                    Check((int)Get(window,"semanticAlreadySaved")! == 1&&(int)Get(window,"fragmentDone")! == 0&&(int)Get(window,"semanticErrors")! == 0,"production reindex after move preserves vector without new document inference");
                    phases.Add(new{phase="real-semantic-move",query_found_new_path=true,reindex_document_inputs=0});
                }
                if(command.Contains("--live-shutdown"))await RunLiveShutdown(window,store,library,root);
                else
                {
                    await RunShellPreviewChecks(store,library,root);
                    await RunShutdownChecks(window);
                }
                Console.WriteLine($"{checks} checks passed; hidden WPF integration fixture={root}");
            }
            catch(Exception ex){Console.Error.WriteLine(ex);code=1;}
            finally
            {
                File.WriteAllText(Path.Combine(root,"result.json"),JsonSerializer.Serialize(new{exit_code=code,checks,phases,
                    visible_endurance=Environment.GetCommandLineArgs().Contains("--visible-endurance"),
                    real_model_relocation=Environment.GetCommandLineArgs().Contains("--semantic-relocation"),
                    real_model_partial_rename=Environment.GetCommandLineArgs().Contains("--partial-rename"),
                    real_folder_move=Environment.GetCommandLineArgs().Contains("--folder-move"),
                    scope="Visibility is recorded in visible_endurance; production WPF window; gate tests use controlled pending-index/semantic-busy state. Optional real model relocation. No physical power event, visible rendering or latency claim."},new JsonSerializerOptions{WriteIndented=true}));
                if(window is not null)await (Task)Call(window,"ExitScoutAsync")!;
                Environment.ExitCode=code;
                Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
            }
        }));
        Dispatcher.Run();return Environment.ExitCode;
    }
    static void Check(bool ok,string text){if(!ok)throw new Exception(text);Console.WriteLine("PASS "+text);checks++;}
    static object? Get(object target,string name)=>target.GetType().GetField(name,Fields) is {} field?field.GetValue(target):target.GetType().GetProperty(name,Fields)!.GetValue(target);
    static async Task InstallSession(object window,object session)
    {
        if(Get(window,"modelSessions") is IAsyncDisposable previous)await previous.DisposeAsync();
        var typed=(Scout.SemanticEngineSession)session;bool first=true;
        var owner=new InferenceSessionOwner<Scout.SemanticEngineOptions,Scout.SemanticEngineSession>(options=>
        {
            if(first){first=false;return typed;}
            return (Scout.SemanticEngineSession)Call(window,"CreateModelSession",options)!;
        },options=>options.Key);
        await owner.GetAsync(typed.Options);
        Set(window,"modelSessions",owner);
    }
    static void Set(object target,string name,object value)=>target.GetType().GetField(name,Fields)!.SetValue(target,value);
    static object? Call(object target,string name,params object?[] args)
    {
        var methods=target.GetType().GetMethods(Fields).Where(m=>m.Name==name).ToArray();
        var method=methods.Length==1?methods[0]:methods.FirstOrDefault(m=>m.GetParameters().Length==args.Length)
            ??methods.First(m=>{var p=m.GetParameters();return args.Length<=p.Length&&Enumerable.Range(args.Length,p.Length-args.Length).All(i=>p[i].HasDefaultValue);});
        var parameters=method.GetParameters();
        if(args.Length<parameters.Length)
        {
            var padded=new object?[parameters.Length];
            Array.Copy(args,padded,args.Length);
            for(int i=args.Length;i<parameters.Length;i++)
                padded[i]=parameters[i].HasDefaultValue?parameters[i].DefaultValue:Type.Missing;
            args=padded;
        }
        return method.Invoke(target,args);
    }
    static List<Hit> Hits(object target)=>((IEnumerable)((Scout.ResultPublisher<Scout.ResultItem>)Get(target,"results")!).Visible).Cast<object>().Select(x=>(Hit)x.GetType().GetProperty("Hit")!.GetValue(x)!).ToList();
}
