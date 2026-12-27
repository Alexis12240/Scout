using System.Diagnostics;
using System.Security.Cryptography;
using Scout;
using Scout.Core;
internal static partial class Program
{
    static int checks;
    static void Check(bool pass,string message){if(!pass)throw new Exception(message);checks++;Console.WriteLine("PASS "+message);}
    static SemanticEngineOptions Options(string backend="Pytorch",string nativeDevice="Auto")=>new(backend,"Auto",nativeDevice,"","","Equilibrado");
    static float[] Vector(){var result=new float[256];result[0]=1;return result;}
    static byte[] Hash(string path){using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);return SHA256.HashData(file);}
    static async Task Reject(Func<Task> run,string message){bool failed=false;try{await run();}catch(InvalidDataException){failed=true;}Check(failed,message);}
    static async Task Main(string[] args)
    {
        if(args.Length==2&&args[0]=="--inspect-native-profile"){await InspectNativeProfile(args[1]);return;}
        if(args.Length>0){await RunRealCorpus(args);return;}
        var directory=Path.Combine(Path.GetTempPath(),"ScoutEngineChecks-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(directory);
        var fp32=new FakeAdapter("fp32-reference");using var reference=new SemanticEngineSession(Options(),directory,fp32);
        Check(reference.StorePath==Path.Combine(directory,"semantic.sqlite"),"FP32 preserves its existing semantic.sqlite path");
        var original=new SemanticStore(reference.StorePath!);var doc=new IndexedDocument(Path.Combine(directory,"doc.md"),"Document",directory,123,100,10);original.Put(doc,"fp32-reference",new[]{"original"},new[]{Vector()},256);
        var originalHash=Hash(reference.StorePath!);
        var nativeAdapter=new FakeAdapter("llama-verified-profile-v2");using var native=new SemanticEngineSession(Options("LlamaCpp"),directory,nativeAdapter);
        Check(native.StorePath is null&&!Directory.EnumerateFiles(directory,"semantic-native-*.sqlite").Any(),"Native mode cannot open a database before its profile is verified");
        var info=await native.Info(default);var nativePath=native.StorePath!;var separate=new SemanticStore(nativePath);
        Check(nativePath!=reference.StorePath&&Path.GetFileName(nativePath).StartsWith("semantic-native-")&&nativePath==SemanticEngineSession.NativeStorePath(directory,info.Profile),"Native database is deterministically isolated by its actual full profile hash");
        Check(separate.Count()==0&&original.Count()==1,"A native index never imports or advertises FP32 document coverage");
        var batch=await native.Embed(new[]{"title: Document | text: native"},"document",default);separate.SavePending(doc,info.Profile,0,batch,256);
        Check(nativeAdapter.Kinds.SequenceEqual(new[]{"document"})&&nativeAdapter.InfoCalls==1,"Document dispatch preserves title-text input without redundant per-batch info RPC");
        using var reopened=new SemanticEngineSession(Options("LlamaCpp","CPU"),directory,new FakeAdapter(info.Profile));await reopened.Info(default);
        Check(reopened.StorePath==nativePath&&new SemanticStore(reopened.StorePath!).PendingCount([doc],info.Profile,256)==1,"A restarted native session can reuse partial checkpoints under the same profile");
        using var changed=new SemanticEngineSession(Options("LlamaCpp"),directory,new FakeAdapter("different-model-profile"));await changed.Info(default);
        Check(changed.StorePath!=nativePath&&new SemanticStore(changed.StorePath!).PendingCount([doc],"different-model-profile",256)==0,"A changed native profile gets a different database and cannot reuse incompatible pending vectors");
        await native.Embed(new[]{"a question"},"query",default);Check(nativeAdapter.Kinds.Last()=="query","Queries dispatch through the selected backend");
        Check(original.Current(doc,"fp32-reference")&&original.Search(Vector(),"fp32-reference",256,null,default).Count==1&&originalHash.SequenceEqual(Hash(reference.StorePath!)),"Native checkpoints and queries leave the reference index unchanged");
        nativeAdapter.Profile="unexpected-change";await Reject(()=>native.Info(default),"A changed adapter profile is rejected inside an existing session");
        using var wrongDim=new SemanticEngineSession(Options("LlamaCpp"),directory,new FakeAdapter("bad"){Dimension=768});await Reject(()=>wrongDim.Info(default),"A native adapter must expose the index dimension rather than its raw model dimension");
        using var badVectors=new SemanticEngineSession(Options("LlamaCpp"),directory,new FakeAdapter("bad-vectors"){BadVectors=true});await Reject(()=>badVectors.Embed(new[]{"text"},"query",default),"Invalid vectors are rejected before any checkpoint write");
        var pendingAdapter=new FakeAdapter("waiting"){Wait=true};using var pending=new SemanticEngineSession(Options("LlamaCpp"),directory,pendingAdapter);var waiting=pending.Info(default);await Task.Delay(20);Check(pending.RequestActive,"The facade exposes an active request while initialization is pending");pending.Dispose();bool cancelled=false;try{await waiting;}catch(OperationCanceledException){cancelled=true;}await pending.DisposeAsync();Check(cancelled&&pendingAdapter.Disposed,"Disposal cancels only the owned session and releases its adapter");

        int enumerations=0;var started=new List<FakeBackend>();var now=DateTimeOffset.UnixEpoch;bool battery=false;
        var fakeServer=Path.Combine(directory,"llama-server.exe");File.WriteAllText(fakeServer,"Synthetic fixture. This file is never executed.");
        var artifacts=new LlamaBackendOptions(new(fakeServer,Convert.ToHexString(Hash(fakeServer))),new(Path.Combine(directory,"model.gguf"),new string('b',64)),"none");
        var runtime=new LlamaPinnedRuntime(artifacts,(_,_)=>{enumerations++;return Task.FromResult("Available devices:\n  Vulkan7: AMD Radeon(TM) Graphics (8000 MiB, 7000 MiB free)\n  Vulkan9: NVIDIA GeForce GPU (6000 MiB, 5000 MiB free)");});
        var engine=new NativeSemanticEngineAdapter(Options("LlamaCpp","Auto con integrada"),_=>Task.FromResult(runtime),o=>{var backend=new FakeBackend("native-device-independent",o.Device);started.Add(backend);return backend;}){ReadOnBattery=()=>battery,Clock=()=>now};
        using var nativeSession=new SemanticEngineSession(Options("LlamaCpp","Auto con integrada"),directory,engine);await nativeSession.Info(default);string? stablePath=nativeSession.StorePath;
        Check(started.Single(b=>b.Starts==1).Device=="Vulkan9"&&enumerations==1,"Native Auto on AC selects NVIDIA from the runtime inventory without hardcoded ordinals");
        await nativeSession.Embed(new[]{"text"},"document",default);Check(started.Count(b=>b.Starts==1)==1&&enumerations==1,"Subsequent native batches reuse the running backend and cached inventory");
        battery=true;now=now.AddSeconds(2);await nativeSession.Info(default);Check(started.Last(b=>b.Starts==1).Device=="Vulkan9","A short power transient does not recreate the native server");
        now=DateTimeOffset.UnixEpoch.AddSeconds(32);await nativeSession.Info(default);
        Check(started.Last(b=>b.Starts==1).Device=="Vulkan7"&&nativeSession.StorePath==stablePath&&enumerations==1,"Opt-in Auto con integrada switches on battery between requests while preserving the exact native profile/database");
        Check(started.First(b=>b.Starts==1).Disposed,"Switching native devices disposes the prior owned backend at the safe boundary");
        int cpuEnumerations=0;var cpuRuntime=new LlamaPinnedRuntime(artifacts,(_,_)=>{cpuEnumerations++;throw new Exception("CPU must not enumerate GPUs");});
        using var cpuEngine=new NativeSemanticEngineAdapter(Options("LlamaCpp","CPU"),_=>Task.FromResult(cpuRuntime),o=>new FakeBackend("native-device-independent",o.Device));await cpuEngine.Info(default);Check(cpuEnumerations==0,"Explicit native CPU never enumerates or wakes GPU adapters");
        var conservativeBackends=new List<FakeBackend>();using var conservative=new NativeSemanticEngineAdapter(Options("LlamaCpp"),_=>Task.FromResult(cpuRuntime),o=>{var b=new FakeBackend("native-device-independent",o.Device);conservativeBackends.Add(b);return b;}){ReadOnBattery=()=>true};var conservativeInfo=await conservative.Info(default);
        Check(cpuEnumerations==0&&conservativeBackends.Single(b=>b.Starts==1).Device=="none"&&conservative.PowerDescription.Contains("Auto en batería"),"Default native Auto starts CPU on battery without enumerating GPUs and reports automatic policy");
        Check(conservativeInfo.Profile==nativeSession.ActiveProfile&&cpuEngine.PowerDescription.Contains("explícitamente"),"Conservative Auto and explicit CPU have different reasons but retain the same native profile");
        var powerNow=DateTimeOffset.UnixEpoch;bool powerBattery=false;var powerBackends=new List<FakeBackend>();using var conservativeTransition=new NativeSemanticEngineAdapter(Options("LlamaCpp"),_=>Task.FromResult(runtime),o=>{var b=new FakeBackend("native-device-independent",o.Device);powerBackends.Add(b);return b;}){ReadOnBattery=()=>powerBattery,Clock=()=>powerNow};await conservativeTransition.Info(default);powerBattery=true;powerNow=powerNow.AddSeconds(2);await conservativeTransition.Info(default);powerNow=DateTimeOffset.UnixEpoch.AddSeconds(32);await conservativeTransition.Info(default);
        Check(powerBackends.Last(b=>b.Starts==1).Device=="none"&&!powerBackends.Any(b=>b.Device=="Vulkan7"&&b.Starts==1),"Default Auto switches from NVIDIA to CPU on battery without trying the integrated adapter");
        using var mismatch=new NativeSemanticEngineAdapter(Options("LlamaCpp"),_=>Task.FromResult(runtime),o=>new FakeBackend(o.Device=="none"?"native-profile":"incompatible-device-profile",o.Device)){ReadOnBattery=()=>false};await Reject(()=>mismatch.Info(default),"A device switch cannot introduce a different native embedding profile");
        var failStart=new List<FakeBackend>();using var startFallback=new NativeSemanticEngineAdapter(Options("LlamaCpp"),_=>Task.FromResult(runtime),o=>{var b=new FakeBackend("native-device-independent",o.Device){StartError=o.Device=="Vulkan9"?new InvalidOperationException("GPU initialization failed"):null};failStart.Add(b);return b;}){ReadOnBattery=()=>false};
        var fallbackInfo=await startFallback.Info(default);Check(startFallback.DeviceDescription.Contains("CPU")&&startFallback.LastDiagnostic.Contains("GPU initialization failed")&&fallbackInfo.Profile=="native-device-independent","Auto initialization failure is explicit and falls back to CPU with the exact same profile");
        await startFallback.Embed(new[]{"same-text"},"query",default);Check(failStart.Count(b=>b.Device=="Vulkan9")==1&&failStart.Single(b=>b.Device=="Vulkan9").Disposed,"A failed GPU is invalidated for the session instead of retried on every batch");
        var oom=new List<FakeBackend>();using var oomAdapter=new NativeSemanticEngineAdapter(Options("LlamaCpp"),_=>Task.FromResult(runtime),o=>{var b=new FakeBackend("native-device-independent",o.Device){EmbedError=o.Device=="Vulkan9"?new InvalidOperationException("GPU OOM"):null};oom.Add(b);return b;}){ReadOnBattery=()=>false};
        using var oomSession=new SemanticEngineSession(Options("LlamaCpp"),directory,oomAdapter);await oomSession.Info(default);var beforeOomPath=oomSession.StorePath;var retried=await oomSession.Embed(new[]{"title: Example | text: unchanged"},"document",default);
        Check(retried.Length==1&&oomSession.StorePath==beforeOomPath&&oomAdapter.DeviceDescription.Contains("CPU")&&oomAdapter.PowerDescription.Contains("fallo de GPU"),"Auto inference failure retries on CPU without changing the native index profile");
        Check(oom.Single(b=>b.Device=="Vulkan9").Inputs.Single()==oom.Last(b=>b.Device=="none"&&b.Starts==1).Inputs.Single(),"Fallback retries the identical failed input and never drops the pending chunk");
        var noFallback=new List<FakeBackend>();using var limitAdapter=new NativeSemanticEngineAdapter(Options("LlamaCpp"),_=>Task.FromResult(runtime),o=>{var b=new FakeBackend("native-device-independent",o.Device){EmbedError=o.Device=="Vulkan9"?new InvalidDataException("Input exceeds context token budget"):null};noFallback.Add(b);return b;}){ReadOnBattery=()=>false};await limitAdapter.Info(default);await Reject(()=>limitAdapter.Embed(new[]{"too long"},"document",default),"Token-budget or profile errors remain explicit and do not trigger CPU fallback");Check(!noFallback.Any(b=>b.Device=="none"&&b.Starts>0),"An invalid input does not initialize CPU as a misleading GPU recovery");
        using var manualAdapter=new NativeSemanticEngineAdapter(Options("LlamaCpp","NVIDIA"),_=>Task.FromResult(runtime),o=>new FakeBackend("native-device-independent",o.Device){StartError=o.Device=="Vulkan9"?new InvalidOperationException("GPU failed"):null}){ReadOnBattery=()=>false};bool manualFailed=false;try{await manualAdapter.Info(default);}catch(InvalidOperationException ex){manualFailed=ex.Message.Contains("No se ha sustituido por CPU");}Check(manualFailed,"Explicit NVIDIA initialization failure is reported without a silent CPU substitution");
        foreach(var error in new Exception[]{new OperationCanceledException("Cancelled"),new ArgumentException("Invalid input"),new InvalidDataException("Invalid payload"),new ObjectDisposedException("NativeWorkerBackend"),new NotSupportedException("Unsupported"),new UnauthorizedAccessException("Denied")})
        {
            var candidates=new List<FakeBackend>();using var guarded=new NativeSemanticEngineAdapter(Options("LlamaCpp"),_=>Task.FromResult(runtime),o=>{var b=new FakeBackend("native-device-independent",o.Device){EmbedError=o.Device=="Vulkan9"?error:null};candidates.Add(b);return b;}){ReadOnBattery=()=>false};await guarded.Info(default);bool propagated=false;try{await guarded.Embed(new[]{"text"},"query",default);}catch(Exception actual){propagated=actual.GetType()==error.GetType();}string errorLabel=error.GetType().Name;Check(propagated&&!candidates.Any(b=>b.Device=="none"&&b.Starts>0),errorLabel+" propagates without invalidating GPU or starting CPU");
        }
        foreach(var retryable in new Exception[]{new TimeoutException("Worker timed out"),new IOException("Broken pipe")})
        {
            var retryBackends=new List<FakeBackend>();using var retryAdapter=new NativeSemanticEngineAdapter(Options("LlamaCpp"),_=>Task.FromResult(runtime),o=>{var b=new FakeBackend("native-device-independent",o.Device){EmbedError=o.Device=="Vulkan9"?retryable:null};retryBackends.Add(b);return b;}){ReadOnBattery=()=>false};await retryAdapter.Info(default);await retryAdapter.Embed(new[]{"text"},"query",default);Check(retryBackends.Any(b=>b.Device=="none"&&b.Starts==1),retryable.GetType().Name+" inference failure can retry the same profile on CPU in Auto");
        }
        {
            // Regression (#17): a single transient GPU timeout enters cooldown without permanently disabling GPU,
            // recovers back to GPU once cooldown expires, and only permanently falls back after 3 consecutive failures.
            var transientClock=DateTimeOffset.UnixEpoch;
            bool transientGpuFail=true;
            var transientBackends=new List<FakeBackend>();
            using var transientAdapter=new NativeSemanticEngineAdapter(Options("LlamaCpp"),_=>Task.FromResult(runtime),o=>{var b=new FakeBackend("native-device-independent",o.Device){EmbedError=o.Device=="Vulkan9"&&transientGpuFail?new TimeoutException("Transient GPU timeout"):null};transientBackends.Add(b);return b;}){ReadOnBattery=()=>false,Clock=()=>transientClock};
            await transientAdapter.Info(default);
            await transientAdapter.Embed(new[]{"first"},"query",default);
            Check(transientAdapter.ActiveDeviceId=="none"&&transientAdapter.PowerDescription.Contains("fallo de GPU temporal"),"single transient timeout places GPU in cooldown on CPU");
            transientGpuFail=false;
            await transientAdapter.Embed(new[]{"during-cooldown"},"query",default);
            Check(transientAdapter.ActiveDeviceId=="none","subsequent batch during GPU cooldown stays on CPU without thrashing");
            transientClock=transientClock.AddMinutes(3);
            await transientAdapter.Embed(new[]{"recovered"},"query",default);
            Check(transientAdapter.ActiveDeviceId=="Vulkan9"&&transientBackends.Last(b=>b.Starts==1).Device=="Vulkan9","GPU recovers automatically once transient cooldown expires");
            transientGpuFail=true;
            transientBackends.Last(b=>b.Device=="Vulkan9").EmbedError=new TimeoutException("Transient GPU timeout");
            for(int attempt=0;attempt<3;attempt++)
            {
                await transientAdapter.Embed(new[]{"strike-"+attempt},"query",default);
                transientClock=transientClock.AddMinutes(3);
            }
            transientGpuFail=false;
            await transientAdapter.Embed(new[]{"after-three-strikes"},"query",default);
            Check(transientAdapter.ActiveDeviceId=="none"&&transientAdapter.PowerDescription.Contains("para esta sesión"),"three consecutive GPU failures permanently fall back to CPU for the session");
        }
        var noGpuRuntime=new LlamaPinnedRuntime(artifacts,(_,_)=>Task.FromResult("Available devices:\n"));
        foreach(string preference in new[]{"NVIDIA","Integrada"})
        {
            var absentBackends=new List<FakeBackend>();using var absent=new NativeSemanticEngineAdapter(Options("LlamaCpp",preference),_=>Task.FromResult(noGpuRuntime),o=>{var b=new FakeBackend("native-device-independent",o.Device);absentBackends.Add(b);return b;});bool absentFailed=false;try{await absent.Info(default);}catch(InvalidOperationException ex){absentFailed=ex.Message.Contains("No se ha utilizado CPU");}Check(absentFailed&&!absentBackends.Any(b=>b.Starts>0),"Missing explicit "+preference+" is reported without initializing CPU");
        }
        string discoveryRoot=Path.Combine(directory,"discovery"),knownEvaluation=Path.Combine(discoveryRoot,".evaluation"),knownRuntime=Path.Combine(knownEvaluation,"llama-b11671-vulkan","llama-server.exe"),knownModel=Path.Combine(knownEvaluation,"embeddinggemma-2-Q8_0.gguf");Directory.CreateDirectory(Path.GetDirectoryName(knownRuntime)!);File.WriteAllText(knownRuntime,"Discovery-only dummy, never executed.");File.WriteAllText(knownModel,"Discovery-only dummy, never loaded.");File.WriteAllText(Path.Combine(Path.GetDirectoryName(knownRuntime)!,"llama.dll"),"Discovery-only dummy, never loaded.");File.WriteAllText(Path.Combine(knownEvaluation,LlamaPinnedRuntime.ArchiveName),"Discovery-only dummy, never opened as runtime.");
        string explicitRuntime=Path.Combine(directory,"chosen-server.exe"),explicitModel=Path.Combine(directory,"chosen-model.gguf");
        var modelDiscovered=NativeSemanticEngineAdapter.ResolveRuntimePaths(Options("LlamaCpp") with{NativeRuntimePath=explicitRuntime},discoveryRoot);Check(modelDiscovered.RuntimePath==explicitRuntime&&modelDiscovered.ModelPath==knownModel,"A blank model path is discovered independently while preserving the explicit runtime");
        var runtimeDiscovered=NativeSemanticEngineAdapter.ResolveRuntimePaths(Options("LlamaCpp") with{NativeModelPath=explicitModel},discoveryRoot);Check(runtimeDiscovered.RuntimePath==knownRuntime&&runtimeDiscovered.ModelPath==explicitModel,"A blank runtime path is discovered independently while preserving the explicit model");
        var startupEntered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var releaseStartup=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var racingBackends=new List<FakeBackend>();
        var racingAdapter=new NativeSemanticEngineAdapter(Options("LlamaCpp","CPU"),_=>Task.FromResult(cpuRuntime),o=>{var b=new FakeBackend("native-device-independent",o.Device){StartupEntered=startupEntered,StartupWait=releaseStartup};racingBackends.Add(b);return b;});using var racingSession=new SemanticEngineSession(Options("LlamaCpp","CPU"),directory,racingAdapter);var racingInfo=racingSession.Info(default);await startupEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));racingSession.Dispose();releaseStartup.SetResult();try{await racingInfo;}catch(OperationCanceledException){}catch(ObjectDisposedException){}
        await racingSession.DisposeAsync();
        Check(racingBackends.Where(b=>b.Starts==1).All(b=>b.Disposed),"A backend completing initialization after session disposal is still disposed and never attached");
        {
            // Typing cancels each query. The model start it asked for goes on, and the last query gets that same start.
            var typingEntered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var releaseTyping=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var typingBackends=new List<FakeBackend>();
            var typingAdapter=new NativeSemanticEngineAdapter(Options("LlamaCpp","CPU"),_=>Task.FromResult(cpuRuntime),o=>{var b=new FakeBackend("native-device-independent",o.Device){StartupEntered=typingEntered,StartupWait=releaseTyping};typingBackends.Add(b);return b;});
            await using var typing=new SemanticEngineSession(Options("LlamaCpp","CPU"),directory,typingAdapter);
            for(int key=0;key<4;key++)
            {
                using var keystroke=new CancellationTokenSource();var abandoned=typing.InfoForQuery(keystroke.Token);
                await typingEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));keystroke.Cancel();bool left=false;
                try{await abandoned.WaitAsync(TimeSpan.FromSeconds(2));}catch(OperationCanceledException){left=true;}
                Check(left&&typing.RequestActive,"A cancelled query stops waiting at once while the model keeps starting");
            }
            string expected=await typing.ExpectedProfile.WaitAsync(TimeSpan.FromSeconds(2));
            Check(typing.ActiveProfile is null&&typing.StorePath is null&&expected=="native-device-independent","The expected profile is known while the model still loads, without passing for a verified one");
            var last=typing.InfoForQuery(default);releaseTyping.SetResult();var ready=await last.WaitAsync(TimeSpan.FromSeconds(5));
            Check(ready.Profile=="native-device-independent"&&typingBackends.Count(b=>b.Starts==1)==1&&typingBackends.Single(b=>b.Starts==1) is {Disposed:false},"Typing several letters while the model loads starts it only once and never discards it");
            Check(typing.ExpectedStorePath(expected)==typing.StorePath,"The index read ahead is the one the verified session uses");
        }
        {
            var failing=new FakeAdapter("waiting"){Wait=true};var closing=new SemanticEngineSession(Options("LlamaCpp"),directory,failing);var waitingQuery=closing.InfoForQuery(default);
            await closing.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));bool stopped=false;try{await waitingQuery.WaitAsync(TimeSpan.FromSeconds(2));}catch(OperationCanceledException){stopped=true;}
            Check(stopped&&failing.Disposed,"Retiring the session still cancels a model start requested by a query");
        }
        using(var codeSession=new SemanticEngineSession(Options("LlamaCpp"),directory,new FakeAdapter("code-session")))
        {
            await codeSession.Embed(new[]{"fn connection"},"code",default);
            Check(codeSession.ActiveProfile=="code-session","native session accepts the supported code-retrieval query kind");
        }
        using(var legacyCode=new SemanticEngineSession(Options(),directory,new FakeAdapter("reference-code")))
        {
            bool rejectedCode=false;try{await legacyCode.Embed(new[]{"fn connection"},"code",default);}catch(ArgumentException){rejectedCode=true;}
            Check(rejectedCode,"native code prompt is not silently sent to the reference model");
        }
        var codeBackends=new List<FakeBackend>();
        using(var codeAdapter=new NativeSemanticEngineAdapter(Options("LlamaCpp","CPU"),_=>Task.FromResult(cpuRuntime),o=>{var b=new FakeBackend("code-native",o.Device);codeBackends.Add(b);return b;}))
        {
            await codeAdapter.Embed(new[]{"fn connection"},"code",default);
            Check(codeBackends.Single(b=>b.Starts==1).Kinds.Last()==EmbeddingInputKind.CodeQuery,"code query dispatch reaches the existing native code prompt contract");
        }
        Check(LlamaPinnedRuntime.ArchiveSha256.Equals(RuntimeLockCatalog.Llama.Sha256, StringComparison.OrdinalIgnoreCase)
            && LlamaBackendOptions.PinnedModelSha256.Equals(RuntimeLockCatalog.Model.Sha256, StringComparison.OrdinalIgnoreCase)
            && LlamaBackendOptions.PinnedProjectorSha256.Equals(RuntimeLockCatalog.Projector.Sha256, StringComparison.OrdinalIgnoreCase)
            && LlamaPinnedRuntime.ArchiveName == RuntimeLockCatalog.Llama.File,
            "pinned llama/model/projector constants match embedded runtime-lock.json contract");
        {
            var idleClock = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
            var projectorBackends = new List<FakeBackend>();
            var projectorRuntime = new LlamaPinnedRuntime(artifacts, (_, _) => Task.FromResult("Available devices:\n"));
            var projectorAdapter = new NativeSemanticEngineAdapter(
                Options("LlamaCpp", "CPU"),
                _ => Task.FromResult(projectorRuntime),
                o => { var b = new FakeBackend("native-projector-release", o.Device, o.Projector is not null); projectorBackends.Add(b); return b; })
            {
                Clock = () => idleClock
            };
            using (projectorAdapter)
            {
                await projectorAdapter.EmbedMedia(new byte[32], NativeMediaKind.Image, default);
                Check(projectorAdapter.MultimodalActive && projectorBackends.Last().HasProjector,
                    "EmbedMedia activates mmproj worker");
                idleClock = idleClock.AddSeconds(30);
                await projectorAdapter.Embed(new[] { "brief query" }, "query", default);
                Check(projectorAdapter.MultimodalActive,
                    "recent text query within projector hold reuses warm worker without thrashing");
                idleClock = idleClock.AddMinutes(3);
                await projectorAdapter.Embed(new[] { "text pass resumed" }, "document", default);
                Check(!projectorAdapter.MultimodalActive && !projectorBackends.Last().HasProjector && projectorBackends[0].Disposed,
                    "text pass after projector idle hold releases heavy mmproj worker back to lightweight text mode");
            }
        }
        RunContextChecks();
        InstalledRuntimeChecks.Run(directory,Check);
        await RunInferenceCoordinationChecks(directory);
        Console.WriteLine($"{checks} engine session checks passed. Temporary fixture: {directory}");
    }
    sealed class FakeAdapter(string profile):ISemanticEngineAdapter
    {
        internal string Profile=profile;internal int Dimension=256,InfoCalls;internal bool BadVectors,Wait,Disposed;internal readonly List<string> Kinds=new();
        public Action<string>? Progress{set{}}
        public string DeviceDescription=>"Fake backend";
        public async Task<SemanticEngineInfo> Info(CancellationToken token){InfoCalls++;if(Wait)await Task.Delay(Timeout.Infinite,token);return new(Profile,Dimension);}
        public Task<float[][]> Embed(string[] texts,string kind,CancellationToken token){Kinds.Add(kind);return Task.FromResult(texts.Select(_=>BadVectors?new[]{float.NaN}:Vector()).ToArray());}
        public void Dispose()=>Disposed=true;
    }
    sealed class FakeBackend(string profile,string device,bool hasProjector=false):INativeEmbeddingBackend
    {
        internal readonly string Device=device;internal int Starts;internal bool Disposed;internal Exception? StartError,EmbedError;internal readonly List<string> Inputs=new();internal readonly List<EmbeddingInputKind> Kinds=new();internal TaskCompletionSource? StartupEntered,StartupWait;
        public EmbeddingProfile Profile{get;}=new(profile,256,"modelhash","runtimehash","native-policy");
        public int? ProcessId=>null;
        public long CommitBudgetBytes=>hasProjector?3L*1024*1024*1024:2L*1024*1024*1024;
        public bool HasProjector=>hasProjector;
        public async Task StartAsync(CancellationToken token){if(StartError is not null)throw StartError;Starts=1;StartupEntered?.TrySetResult();if(StartupWait is not null)await StartupWait.Task;}
        public Task<EmbeddingBatch> EmbedAsync(IReadOnlyList<string> inputs,EmbeddingInputKind kind,CancellationToken token){Inputs.AddRange(inputs);Kinds.Add(kind);if(EmbedError is not null)throw EmbedError;return Task.FromResult(new EmbeddingBatch(Profile.Id,inputs.Select(_=>Vector()).ToArray(),new(TimeSpan.FromMilliseconds(20),TimeSpan.FromMilliseconds(4),inputs.Count,768,10)));}
        public Task<EmbeddingBatch> EmbedMediaAsync(byte[] bytes,NativeMediaKind kind,CancellationToken token){if(EmbedError is not null)throw EmbedError;return Task.FromResult(new EmbeddingBatch(LlamaRuntimeContracts.MediaProfileId(Profile.Id,LlamaBackendOptions.PinnedProjectorSha256),[Vector()],new(TimeSpan.FromMilliseconds(20),TimeSpan.FromMilliseconds(4),1,768,10)));}
        public ValueTask DisposeAsync(){Disposed=true;return ValueTask.CompletedTask;}
    }
}
