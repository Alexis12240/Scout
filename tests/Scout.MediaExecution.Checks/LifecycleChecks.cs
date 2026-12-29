using Scout.Core;

static class LifecycleChecks
{
    static TaskCompletionSource Signal()=>new(TaskCreationOptions.RunContinuationsAsynchronously);
    public static async Task Run(string root,Action<bool,string> check)
    {
        using(var f=await Fixture.Create(root,"lifecycle"))
        {
            var result=await f.Execute();string source=DurableWorkGraph.Source(f.Doc,f.Definition.WorkProfile(f.Doc));
            check(result is {State:MediaUnitState.Committed,PublishedNow:true}&&f.JobState()=="committed","core executor confirms image job only after actual sidecar publication");
            check(f.Graph.Completed(source+"/media")&&f.Graph.Completed(source+"/publish")&&f.Jobs.Cursor(f.Definition.Profile)==f.Doc.Path,"media publication advances durable graph receipts and profile cursor");
            var repeated=await f.Execute();
            check(repeated is {State:MediaUnitState.Committed,PublishedNow:false}&&f.RunCalls==1,"already-current output skips reader/model execution without double-counting publication");
            f.MediaSql("DELETE FROM media_documents; DELETE FROM media_units");var recovered=await f.Execute();
            check(recovered.PublishedNow&&f.RunCalls==2&&f.Encoded==1,"lost sidecar materialization reopens committed work while preserving exact cached inference");
        }
        using(var f=await Fixture.Create(root,"published-receipt"))
        {
            await f.Execute();int runs=f.RunCalls;
            var key=f.Jobs.Enqueue(f.Doc,f.Definition.Profile,rebuildMissing:true);var lease=f.Jobs.Claim(key)!;
            f.Jobs.Retry(lease,"crash after publication",TimeSpan.FromMinutes(30));
            check(f.JobState()=="retry_wait","fixture simulates committed sidecar with delayed job receipt");
            var recovered=await f.Execute();
            check(recovered.State==MediaUnitState.Committed&&!recovered.PublishedNow&&f.RunCalls==runs&&f.JobState()=="committed","production media fast path repairs queue receipt without decoding embedding or double counting");
            key=f.Jobs.Enqueue(f.Doc,f.Definition.Profile,rebuildMissing:true);lease=f.Jobs.Claim(key)!;
            await f.Execute();f.Jobs.Renew(lease);
            check(f.JobState()=="running","production recovery preserves a live job owner while recognizing its published output");
            f.Jobs.Retry(lease);
        }
        using(var f=await Fixture.Create(root,"false-complete"))
        {
            f.Run=(_,_,_,_)=>Task.FromResult(true);var result=await f.Execute();
            check(result is {State:MediaUnitState.Failed,FailureClass:nameof(InvalidDataException)}&&result.RetryAfter==TimeSpan.FromMinutes(30),"runtime cannot claim completion without a materialized image");
            string source=DurableWorkGraph.Source(f.Doc,f.Definition.WorkProfile(f.Doc));
            check(!f.Graph.Completed(source+"/publish")&&f.JobState()=="retry_wait","false completion retains pending graph state and a durable retry deadline");
            var deferred=await f.Execute();check(deferred.State==MediaUnitState.Deferred&&f.RunCalls==1,"retry deadline prevents immediate repeated runtime failures");
        }
        using(var f=await Fixture.Create(root,"pause"))
        {
            f.EntryWait=_=>throw new MediaQuantumYieldException();
            check((await f.Execute()).State==MediaUnitState.Partial&&f.JobState()=="absent","pause before admission yields without creating a job lease");
            f.EntryWait=null;f.OnWait=()=>throw new MediaQuantumYieldException();
            check((await f.Execute()).State==MediaUnitState.Partial&&f.JobState()=="pending"&&f.ReadDisposed,"pause inside image quantum yields its lease and drains the reader");
            f.OnWait=null;check((await f.Execute()).PublishedNow,"paused image resumes from durable pending work");
        }
        using(var f=await Fixture.Create(root,"budget"))
        {
            f.Run=(_,_,_,_)=>throw new MediaResourceBudgetException("synthetic budget");bool raised=false;
            try{await f.Execute();}catch(MediaResourceBudgetException){raised=true;}
            check(raised&&f.JobState()=="retry_wait"&&f.Sidecar.State().Units==0,"resource stop propagates to supervisor while retaining recoverable job state");
            f.Run=null;check((await f.Execute()).PublishedNow,"budget stop permits retry when the resource policy allows it");
        }
        using(var f=await Fixture.Create(root,"timeout"))
        {
            f.Run=(_,_,_,_)=>throw new OperationCanceledException();var result=await f.Execute();
            check(result is {State:MediaUnitState.Failed,FailureClass:nameof(OperationCanceledException)}&&result.RetryAfter==TimeSpan.FromMinutes(30),"runtime timeout is distinguished from caller cancellation");
        }
        using(var f=await Fixture.Create(root,"ordinary-failure"))
        {
            f.Run=(_,_,_,_)=>throw new IOException("synthetic decoder failure");var result=await f.Execute();
            check(result.State==MediaUnitState.Failed&&f.JobState()=="retry_wait"&&f.Sidecar.State().Documents==0,"decoder failure is isolated as a delayed retry with no false publication");
        }
        using(var f=await Fixture.Create(root,"caller-cancellation"))
        {
            using var cancellation=new CancellationTokenSource();var entered=Signal();var release=Signal();
            f.Run=async(_,_,_,ct)=>{entered.TrySetResult();await release.Task;ct.ThrowIfCancellationRequested();return true;};
            using var dispatcher=new CrossDomainDispatcher(f.Graph,()=>new(1,long.MaxValue,long.MaxValue,long.MaxValue,long.MaxValue));
            var work=new ScheduledWork("image-turn","image-source","image","fixture",10,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),new());
            using var turn=await dispatcher.EnterAsync(new(work,WorkDispatchRoute.Media));
            var running=f.Execute(cancellation.Token);await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));cancellation.Cancel();
            check(!running.IsCompleted&&dispatcher.Snapshot.Active==1,"cancellation retains the media turn until a cancellation-insensitive runtime physically returns");
            release.TrySetResult();bool stopped=false;try{await running;}catch(OperationCanceledException){stopped=true;}
            check(stopped&&f.Sidecar.State().Documents==0&&f.JobState()=="retry_wait","late cancelled runtime cannot publish and its cleanup completes before return");
            f.Run=null;check((await f.Execute()).PublishedNow,"caller interruption preserves an immediate resumable image job");
        }
        using(var f=await Fixture.Create(root,"changed-source"))
        {
            f.Run=async(_,_,_,_)=>{File.WriteAllBytes(f.Doc.Path,new byte[17]);await f.Store.UpdatePathsAsync([f.Doc.Path],[f.Doc.Root]);throw new SemanticSourceChangedException("changed");};
            check((await f.Execute()).State==MediaUnitState.Changed&&f.Sidecar.State().Documents==0,"source change is classified separately from runtime failure");
            int before=f.RunCalls;check((await f.Execute()).State==MediaUnitState.Changed&&f.RunCalls==before,"stale source snapshot is rejected before claiming another runtime job");
        }
        using(var f=await Fixture.Create(root,"unsupported",".txt"))
            check((await f.Execute()).State==MediaUnitState.Deferred&&f.JobState()=="absent","unsupported source format does not acquire a media job");
        using(var f=await Fixture.Create(root,"scheduler-paused"))
        {
            f.Jobs.Paused=true;check((await f.Execute()).State==MediaUnitState.Deferred&&f.RunCalls==0,"paused durable scheduler defers media without invoking a runtime");
        }
        foreach(var extension in new[]{".pdf",".mp4"})
        {
            using var f=await Fixture.Create(root,"kind-"+extension[1..],extension);MediaQuantumKind? observed=null;
            f.Run=(kind,lease,checkpoint,ct)=>
            {
                observed=kind;checkpoint();var state=new MediaDocumentState(f.Doc.Path,f.Doc.Title,f.Doc.Root,f.Doc.Stamp,f.Doc.Bytes,f.Definition.Profile,"complete","fixture",f.Doc.RevisionEpoch);
                f.Jobs.Checkpoint(lease,1,()=>f.Store.IsMediaCurrent(f.Doc),()=>
                {
                    if(kind==MediaQuantumKind.Pdf)f.Sidecar.PublishPdfPage(state,1,1,[new("visual","pdf_visual",1,null,null,Fixture.Vector())],()=>true,f.Definition.PdfContract);
                    else f.Sidecar.PublishTimeline(state,0,30,30,[],()=>true,f.Definition.TimelineContract);
                },commit:true);return Task.FromResult(true);
            };
            var result=await f.Execute();
            check(observed==(extension==".pdf"?MediaQuantumKind.Pdf:MediaQuantumKind.Timeline)&&result.PublishedNow,"same core lifecycle routes and confirms the "+extension+" processor contract");
        }
        // OCR 30-min backoff alignment across PdfMediaProcessor, MediaUnitExecutor and DurableWorkGraph.
        using(var f=await Fixture.Create(root,"ocr-backoff",".pdf"))
        {
            var pages=new PdfPageTextStore(f.Store.PdfTextPath);
            string source=DerivedWorkSession.Prepare(f.Store,f.Doc,f.Definition.WorkProfile(f.Doc),graph:f.Graph);
            var dispatcher=new DurableWorkDispatcher(f.Graph);
            dispatcher.Register(source,WorkDispatchRoute.Media);
            static async IAsyncEnumerable<PdfVisualPage> OnePage(int first,int total,int count,[System.Runtime.CompilerServices.EnumeratorCancellation]CancellationToken ct)
            {ct.ThrowIfCancellationRequested();await Task.Yield();yield return new(1,[1,2,3]);}
            f.Run=async(_,lease,_,ct)=>
            {
                pages.Commit(f.Doc,0,new(1,[new(1,"native",NeedsOcr:true)]),()=>f.Store.IsMediaCurrent(f.Doc));
                var proc=new PdfMediaProcessor(f.Sidecar,pages,f.Jobs,f.Store.IsMediaCurrent,f.Clock);
                var r=await proc.RunAsync(f.Doc,"text",f.Definition.Profile,f.Definition.CopyOptions(),lease,new()
                {
                    Read=OnePage,EnsureText=(_,_)=>Task.FromResult(pages.Progress(f.Doc)),
                    EncodeVisual=(_,_)=>Task.FromResult(new PdfEncodedVector(f.Definition.Profile,Fixture.Vector(),1)),
                    EncodeText=(_,_)=>Task.FromResult(new PdfEncodedVector("text",Fixture.Vector(),1)),
                    Ocr=(_,_,_,_)=>Task.FromException<ContentExtraction>(new TimeoutException("ocr-timeout")),
                    Wait=(_,renew)=>{renew();return Task.CompletedTask;},CheckBudget=_=>Task.CompletedTask
                },ct);
                return r.Complete;
            };
            var outcome=await f.Execute();
            check(outcome.State==MediaUnitState.Deferred&&outcome.RetryAfter>TimeSpan.FromMinutes(29),"pending OCR backoff defers the unit instead of looping as partial");
            check(dispatcher.NextForDispatch(ResourceGovernor.Process.WorkBudget) is null,"aligned OCR backoff keeps DurableWorkGraph node out of immediate hot dispatch");
        }
        using(var f=await Fixture.Create(root,"backend-budget"))
        {
            f.Run=(_,_,_,_)=>throw new BackendResourceBudgetException();
            bool raised=false;try{await f.Execute();}catch(BackendResourceBudgetException){raised=true;}
            check(raised&&f.JobState()=="retry_wait","backend budget exhaustion propagates without 30-minute failure penalty");
        }
        using(var f=await Fixture.Create(root,"failure-graph-backoff"))
        {
            string source=DerivedWorkSession.Prepare(f.Store,f.Doc,f.Definition.WorkProfile(f.Doc),graph:f.Graph);
            var dispatcher=new DurableWorkDispatcher(f.Graph);dispatcher.Register(source,WorkDispatchRoute.Media);
            f.Run=(_,_,_,_)=>throw new IOException("decoder-io");
            var outcome=await f.Execute();
            check(outcome.State==MediaUnitState.Failed&&dispatcher.NextForDispatch(ResourceGovernor.Process.WorkBudget) is null,"failed media unit aligns DurableWorkGraph retry deadline with 30-min job backoff");
        }
        {
            string asrDir=Path.Combine(root,"asr-session");Directory.CreateDirectory(asrDir);
            string exe=Path.Combine(asrDir,"whisper.exe"),model=Path.Combine(asrDir,"model.gguf"),wav=Path.Combine(asrDir,"clip.wav");
            File.WriteAllBytes(exe,new byte[64]);File.WriteAllBytes(wav,new byte[64]);
            var modelBytes=new byte[1_100_000];new Random(7).NextBytes(modelBytes);File.WriteAllBytes(model,modelBytes);
            string exeHash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(exe)));
            string modelHash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(modelBytes));
            var asrOptions=new MediaOptions{AsrEnabled=true,AllowExternalProcesses=true,
                Whisper=new(){Path=exe,Sha256=exeHash,License="test",Build="test"},
                WhisperModel=new(){Path=model,Sha256=modelHash,License="test",Build="test"}};
            await using(var s1=await WhisperWindowSession.CreateAsync(asrOptions,default))check(s1 is not null,"WhisperWindowSession verifies >1MiB model initially");
            await using(var s2=await WhisperWindowSession.CreateAsync(asrOptions,default))check(s2 is not null,"WhisperWindowSession reuses verified >1MiB model across 60s windows without re-hashing");
            File.AppendAllBytes(model,[1]);
            bool tampered=false;try{await WhisperWindowSession.CreateAsync(asrOptions,default);}catch(InvalidDataException){tampered=true;}
            check(tampered,"WhisperWindowSession still detects modified >1MiB model");
            var invalidAsrOptions=new MediaOptions{AsrEnabled=true,AllowExternalProcesses=true,
                Ffmpeg=new(){Path=exe,Sha256=exeHash,License="test",Build="test"},
                Whisper=new(){Path=exe,Sha256=exeHash,License="test",Build="test"},
                WhisperModel=new(){Path=model,Sha256=modelHash,License="test",Build="test"}};
            var invalidAsr=await MediaLocalAsr.ExtractAsync(wav,invalidAsrOptions,default);
            check(invalidAsr.Coverage==ExtractionCoverage.Skipped&&invalidAsr.Reason=="media_engine_failed","MediaLocalAsr classifies InvalidDataException from mismatched model cleanly");
        }
        {
            // A GPU speech decoder that fails is not retried on the GPU: the window is read
            // again on CPU and later windows of the session go straight to CPU.
            string gpuDir=Path.Combine(root,"asr-gpu");Directory.CreateDirectory(gpuDir);
            string fake=Path.Combine(gpuDir,"whisper.cmd"),model=Path.Combine(gpuDir,"model.bin"),calls=Path.Combine(gpuDir,"calls.txt");
            File.WriteAllText(fake,string.Join("\r\n",
                "@echo off","set OUT=",":loop","if \"%~1\"==\"\" goto done",">> \"%~dp0calls.txt\" echo %~1",
                "if \"%~1\"==\"-dev\" exit /b 3","if \"%~1\"==\"-of\" set OUT=%~2","shift","goto loop",":done",
                ">\"%OUT%.json\" echo {\"transcription\":[{\"offsets\":{\"from\":0,\"to\":1000},\"text\":\" hola\"}]}","exit /b 0"));
            File.WriteAllBytes(model,new byte[32]);
            string Hash(string path)=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));
            var gpuOptions=new MediaOptions{AsrEnabled=true,AllowExternalProcesses=true,AsrDevice="Vulkan1",
                Whisper=new(){Path=fake,Sha256=Hash(fake),License="test",Build="test"},
                WhisperModel=new(){Path=model,Sha256=Hash(model),License="test",Build="test"}};
            var wave=new byte[64];
            await using(var session=(await WhisperWindowSession.CreateAsync(gpuOptions,default))!)
            {
                var first=await session.TranscribeAsync(wave,10,30,default);
                int afterFirst=File.ReadAllLines(calls).Count(l=>l.Trim()=="-m");
                var second=await session.TranscribeAsync(wave,40,30,default);
                var lines=File.ReadAllLines(calls).Select(l=>l.Trim()).ToArray();
                check(first.Text=="hola\n"&&first.Evidence[0].StartSeconds==10&&second.Text=="hola\n"&&afterFirst==2&&lines.Count(l=>l=="-m")==3&&lines.Count(l=>l=="-dev")==1,
                    $"a failed GPU speech decoder reads the window again on CPU and the session stays on CPU ({afterFirst}, {string.Join(' ',lines)})");
            }
        }
        {
            // Each whisper process loads its own copy of the model: four files at once must
            // still start one process after another.
            string turnDir=Path.Combine(root,"asr-turn");Directory.CreateDirectory(turnDir);
            string fake=Path.Combine(turnDir,"whisper.cmd"),model=Path.Combine(turnDir,"model.bin"),log=Path.Combine(turnDir,"log.txt");
            File.WriteAllText(fake,string.Join("\r\n",
                "@echo off","set OUT=",">> \"%~dp0log.txt\" echo in",":loop","if \"%~1\"==\"\" goto done",
                "if \"%~1\"==\"-of\" set OUT=%~2","shift","goto loop",":done","ping -n 2 127.0.0.1 >nul",
                ">\"%OUT%.json\" echo {\"transcription\":[{\"offsets\":{\"from\":0,\"to\":1000},\"text\":\" hola\"}]}",">> \"%~dp0log.txt\" echo out","exit /b 0"));
            File.WriteAllBytes(model,new byte[32]);
            string Hash(string path)=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));
            var turnOptions=new MediaOptions{AsrEnabled=true,AllowExternalProcesses=true,
                Whisper=new(){Path=fake,Sha256=Hash(fake),License="test",Build="test"},
                WhisperModel=new(){Path=model,Sha256=Hash(model),License="test",Build="test"}};
            var texts=await Task.WhenAll(Enumerable.Range(0,4).Select(async i=>
            {
                await using var session=(await WhisperWindowSession.CreateAsync(turnOptions,default))!;
                return (await session.TranscribeAsync(new byte[64],0,30,default)).Text;
            }));
            var steps=File.ReadAllLines(log).Select(l=>l.Trim()).ToArray();
            check(texts.All(t=>t=="hola\n")&&string.Join(' ',steps)=="in out in out in out in out",$"four recordings are transcribed one after another ({string.Join(' ',steps)})");
        }
        await HeartbeatChecks.Run(root,check);
    }
}
