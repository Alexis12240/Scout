using Scout.Core;
using Microsoft.Data.Sqlite;

if(args is ["--crash",var crashPath])
{
    var abandoned=new SemanticJobStore(crashPath);
    var abandonedKey=abandoned.Enqueue(new IndexedDocument("crash.txt","crash","/",1,1,1),"crash-profile");
    abandoned.Checkpoint(abandoned.Claim(abandonedKey)!,7,()=>true,()=>{});
    Environment.Exit(73); // No Dispose: OS must release coordinator; durable WAL survives.
}
var folder=Path.Combine(Path.GetTempPath(),"Scout-jobs-check-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
var path=Path.Combine(folder,"jobs.sqlite");var now=DateTimeOffset.UtcNow;int passed=0;
void Check(bool ok,string name){if(!ok)throw new Exception(name);Console.WriteLine("PASS "+name);passed++;}
void Reject(Action action,string name){bool rejected=false;try{action();}catch(InvalidOperationException){rejected=true;}Check(rejected,name);}
var doc=new IndexedDocument("C:/fixture.txt","fixture","C:/",1,12,12,1);
try
{
    string key;SemanticJobLease first;
    using(var jobs=new SemanticJobStore(path,()=>now,TimeSpan.FromSeconds(10)))
    {
        key=jobs.Enqueue(doc,"profile-a");Check(key==jobs.Enqueue(doc,"profile-a"),"dedupe identical revision");
        Check(key!=jobs.Enqueue(doc,"profile-b"),"profile separation");
        Check(key!=jobs.Enqueue(doc with{Stamp=2},"profile-a"),"revision separation");
        Check(key!=jobs.Enqueue(doc with{RevisionEpoch=1},"profile-a"),"strong revision epoch separates queued work");
        // The status page's pace: work still to do and units finished in the last hour.
        var activity=jobs.Activity(DateTimeOffset.FromUnixTimeMilliseconds(0));
        Check(activity.Pending==4&&activity.Done==0,"activity counts queued work and nothing finished yet");
        var paced=jobs.Claim(jobs.Enqueue(doc with{Path="C:/fixture/paced.txt"},"profile-a"))!;jobs.Checkpoint(paced,1,()=>true,()=>{},commit:true);
        Check(jobs.Activity(DateTimeOffset.FromUnixTimeMilliseconds(0))==(4,1)&&jobs.Activity(DateTimeOffset.MaxValue)==(4,0),"a committed unit counts as done only within the asked window");
        bool locked=false;try{using var second=new SemanticJobStore(path);}catch(IOException){locked=true;}Check(locked,"exclude second coordinator");
        var image=doc with{Path="C:/fixture/large.jpg",Stamp=20};var imageKey=jobs.Enqueue(image,"image-profile");var imageLease=jobs.Claim(imageKey)!;
        jobs.Retry(imageLease,"large.jpg · El lector multimedia terminó con error 6",TimeSpan.FromMinutes(30));
        var corruptKey=jobs.Enqueue(image with{Path="C:/fixture/corrupt.png"},"image-profile");jobs.Retry(jobs.Claim(corruptKey)!,"corrupt.png · El lector multimedia terminó con error 3",TimeSpan.FromMinutes(30));
        Check(jobs.RearmImageDimensionRetries("another-profile")==0,"decoder recovery does not touch another profile");
        Check(jobs.RearmImageDimensionRetries("image-profile")==1&&jobs.Claim(corruptKey) is null,"decoder recovery rearms only old image dimension failures");
        imageLease=jobs.Claim(imageKey)!;jobs.Checkpoint(imageLease,1,()=>true,()=>{},commit:true);
        Check(!jobs.PendingIssues().Contains("large.jpg")&&jobs.PendingIssues().Contains("corrupt.png"),"committed recovery disappears from pending reasons while actual errors remain");
        Check(!jobs.PendingIssues(new[]{image with{Stamp=99}}).Contains("corrupt.png"),"pending report filters catalog revisions instead of listing obsolete jobs");
        Check(!jobs.PendingIssues().Contains("1969"),"ready retry is described without the Unix epoch date");
        var emptyDoc=doc with{Path="C:/fixture/empty.png",Bytes=0};string emptyKey=jobs.Enqueue(emptyDoc,"empty-profile");
        jobs.Retry(jobs.Claim(emptyKey)!,"old decoder failure",TimeSpan.FromMinutes(30));
        Check(jobs.ExcludeEmpty(emptyDoc,"empty-profile",()=>true),"zero-byte revision exits existing retry queue");
        now+=TimeSpan.FromDays(2);Check(jobs.Claim(emptyKey) is null&&!jobs.PendingIssues().Contains("empty.png"),"empty revision never retries as time passes");
        Check(jobs.ExcludeEmpty(emptyDoc,"empty-profile",()=>true)&&jobs.Claim(emptyKey) is null,"repeated catalog checks do not revive empty work");
        var populated=emptyDoc with{Bytes=512,Stamp=emptyDoc.Stamp+1};Check(jobs.Claim(jobs.Enqueue(populated,"empty-profile")) is not null,"writing content creates a new eligible job revision");
        var changedEmpty=emptyDoc with{Path="C:/fixture/changed-empty.png"};Check(!jobs.ExcludeEmpty(changedEmpty,"empty-profile",()=>false),"changed source cannot be marked empty from a stale snapshot");
        jobs.Paused=true;Check(jobs.Claim(key) is null,"pause admission durable");jobs.Paused=false;
        first=jobs.Claim(key)!;Check(first is not null,"claim work");Check(jobs.Claim(key) is null,"live lease cannot be claimed");
        jobs.Checkpoint(first!,3,()=>true,()=>{});Check(jobs.Report().Contains("3 fragmentos"),"checkpoint observable");
    }
    // Reopening simulates process loss. A new owner must still wait for expiration.
    using(var jobs=new SemanticJobStore(path,()=>now,TimeSpan.FromSeconds(10)))
    {
        Check(jobs.Claim(key) is null,"new epoch cannot reclaim live lease");
        now+=TimeSpan.FromSeconds(11);var reclaimed=jobs.Claim(key)!;Check(reclaimed is not null,"crash recovery after expiry");
        int effects=0;Reject(()=>jobs.Checkpoint(first!,4,()=>true,()=>effects++),"stale owner fenced");Check(effects==0,"no stale side effect");
        Reject(()=>jobs.Checkpoint(reclaimed!,4,()=>false,()=>effects++),"revision validation before publication");Check(effects==0,"no outdated revision side effect");
        var other=jobs.Enqueue(doc with{Stamp=3},"profile-a");var lease=jobs.Claim(other)!;
        jobs.Retry(lease,"transient",TimeSpan.FromSeconds(2));Check(jobs.Claim(other) is null,"retry backoff");now+=TimeSpan.FromSeconds(3);
        lease=jobs.Claim(other)!;jobs.Checkpoint(lease,5,()=>true,()=>effects++,commit:true);jobs.Retry(lease);
        Check(jobs.Claim(other) is null,"dispose retry cannot overwrite committed state");Check(effects==1,"one committed effect");
        Reject(()=>jobs.Checkpoint(lease,5,()=>true,()=>effects++,commit:true),"duplicate commit cannot repeat side effect");
        var vectorStore=new SemanticStore(Path.Combine(folder,"vectors.sqlite"));var replayDoc=doc with{Stamp=5};
        var replayKey=jobs.Enqueue(replayDoc,"profile-a");var replay=jobs.Claim(replayKey)!;
        var vector=new float[256];vector[0]=1;
        Reject(()=>jobs.Checkpoint(replay,1,()=>true,()=>{vectorStore.Put(replayDoc,"profile-a",new[]{"text"},new[]{vector},256);throw new InvalidOperationException("crash after vector commit");},commit:true),"injected failure after vector publication");
        jobs.Retry(replay);replay=jobs.Claim(replayKey)!;
        jobs.Checkpoint(replay,1,()=>true,()=>vectorStore.Put(replayDoc,"profile-a",new[]{"text"},new[]{vector},256),commit:true);
        Check(vectorStore.Count()==1,"replayed actual vector Put has single document effect");
        jobs.Paused=true;
    }
    using(var jobs=new SemanticJobStore(path,()=>now))
    {
        Check(jobs.Paused,"pause survives restart or suspend");jobs.Paused=false;
        var lease=jobs.Claim(jobs.Enqueue(doc with{Stamp=4},"profile-a"))!;
        now+=TimeSpan.FromHours(2);Reject(()=>jobs.Checkpoint(lease,1,()=>true,()=>{}),"resume rejects expired lease");
        Check(jobs.Claim(lease.Key) is not null,"resume can reclaim expired unit");
    }
    var crashDb=Path.Combine(folder,"crashed.sqlite");
    var start=new System.Diagnostics.ProcessStartInfo("dotnet"){UseShellExecute=false};
    start.ArgumentList.Add(System.Reflection.Assembly.GetExecutingAssembly().Location);start.ArgumentList.Add("--crash");start.ArgumentList.Add(crashDb);
    using(var process=System.Diagnostics.Process.Start(start)!){Check(process.WaitForExit(30000)&&process.ExitCode==73,"abrupt child process exit");}
    using(var recovered=new SemanticJobStore(crashDb,()=>DateTimeOffset.UtcNow+TimeSpan.FromMinutes(11)))
    {
        Check(recovered.Report().Contains("7 fragmentos"),"actual process exit preserves confirmed checkpoint");var k=recovered.Enqueue(new IndexedDocument("crash.txt","crash","/",1,1,1),"crash-profile");
        Check(recovered.Stages(k).Single(s=>s.Stage=="process").Checkpoint==7&&recovered.Stages(k).Single(s=>s.Stage=="publish").State=="pending","abrupt process loss preserves stages without falsely completing publication");
        Check(recovered.Claim(k) is not null,"OS releases crashed coordinator and expired lease reclaims");
    }
    using(var jobs=new SemanticJobStore(Path.Combine(folder,"stage-fault.sqlite")))
    {
        var k=jobs.Enqueue(doc,"stage-profile");var lease=jobs.Claim(k)!;
        var plan=SemanticInputPlan.ForText(doc.Title,new[]{"first input"});jobs.BindInputPlan(lease,plan,()=>true);
        jobs.Checkpoint(lease,3,()=>true,()=>{});jobs.BindInputPlan(lease,SemanticInputPlan.ForText(doc.Title,new[]{"changed input"}),()=>true);
        Check(jobs.Stages(k).All(s=>s.Checkpoint==0),"changed transform plan resets ordinal counters without deleting vector checkpoints");
        var before=jobs.InputPlan(k);Reject(()=>jobs.BindInputPlan(lease,plan,()=>false),"changed source cannot replace a prepared input plan");
        Check(jobs.InputPlan(k)==before&&jobs.Stages(k).Any(s=>s.State=="superseded"),"superseded source retains its previous input contract");
        k=jobs.Enqueue(doc with{Stamp=99},"stage-profile");lease=jobs.Claim(k)!;
        using var db=new SqliteConnection($"Data Source={Path.Combine(folder,"stage-fault.sqlite")}");db.Open();using var c=db.CreateCommand();
        c.CommandText="CREATE TRIGGER reject_stage_completion BEFORE UPDATE ON semantic_work_stage WHEN NEW.stage='publish' AND NEW.state='completed' BEGIN SELECT RAISE(ABORT,'injected stage fault'); END";c.ExecuteNonQuery();
        bool rejected=false;int effects=0;try{jobs.Checkpoint(lease,4,()=>true,()=>effects++,commit:true);}catch(SqliteException){rejected=true;}
        Check(rejected&&effects==1&&jobs.Claim(k) is null&&jobs.Stages(k).Single(s=>s.Stage=="publish").State=="running","stage completion failure rolls back parent commit after a replayable side effect");
        c.CommandText="DROP TRIGGER reject_stage_completion";c.ExecuteNonQuery();jobs.Retry(lease,"stage fault");lease=jobs.Claim(k)!;
        jobs.Checkpoint(lease,4,()=>true,()=>effects++,commit:true);
        Check(effects==2&&jobs.Claim(k) is null&&jobs.Stages(k).All(s=>s.State=="completed"),"stage failure replays the publication and completes parent and children together");
    }
    var closed=new SemanticJobStore(Path.Combine(folder,"closed.sqlite"));var closedKey=closed.Enqueue(doc,"closed-profile");closed.Dispose();
    using(var successor=new SemanticJobStore(Path.Combine(folder,"closed.sqlite")))
    {
        Reject(()=>closed.Claim(closedKey),"disposed coordinator cannot continue claiming after releasing its OS lock");
        Check(successor.Claim(closedKey) is not null,"successor coordinator retains exclusive control after disposal");
    }
    using(var db=new SqliteConnection("Data Source="+path))
    {
        db.Open();using var c=db.CreateCommand();
        c.CommandText="SELECT count(*) FROM sqlite_master WHERE type='index' AND name IN ('semantic_job_state_updated','semantic_job_profile_state','semantic_job_path')";
        Check(Convert.ToInt64(c.ExecuteScalar())==3,"semantic_job indexes for PendingIssues, decoder recovery and retention exist");
    }
    var corpus=Path.Combine(folder,"corpus");Directory.CreateDirectory(corpus);
    var textFile=Path.Combine(corpus,"budget-doc.txt");
    var partialFile=Path.Combine(corpus,"partial-doc.txt");
    File.WriteAllText(textFile,string.Concat(Enumerable.Repeat("contenido estable de prueba ",200)));
    File.WriteAllText(partialFile,string.Concat(Enumerable.Repeat("contenido parcial de prueba ",200)));
    var index=new IndexStore(Path.Combine(folder,"index.sqlite"));index.ConfigureAccess([corpus]);await index.IndexMetadataAsync([corpus],null,default);while(await index.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256)>0){}
    var docs=index.Documents().ToDictionary(d=>d.Path,StringComparer.OrdinalIgnoreCase);
    var budgetDoc=docs[textFile];
    var partialDoc=docs[partialFile];
    var vecStore=new SemanticStore(Path.Combine(folder,"budget-vectors.sqlite"));
    var cache=new SemanticEmbeddingCache(Path.Combine(folder,"budget-vectors.sqlite"));
    var graph=new DurableWorkGraph(index.WorkGraphPath);
    using(var jobs=new SemanticJobStore(Path.Combine(folder,"budget-jobs.sqlite"),()=>now))
    {
        var processor=new SemanticDocumentProcessor(index,vecStore,jobs,cache,"profile-budget",256);
        var dispatcher=new DurableWorkDispatcher(graph);
        string src=processor.PreparePlan(budgetDoc,index.DocumentBodySnapshot(budgetDoc),new(BoundedQuantum:true),new(),graph);
        dispatcher.Register(src,WorkDispatchRoute.Text);
        var executor=new TextUnitExecutor(index,processor,graph);
        var host=new SemanticDocumentHost
        {
            Wait=(_,check)=>{check();return Task.CompletedTask;},
            CheckBudget=_=>Task.CompletedTask,
            Budget=new(),
            ObserveBatch=_=>{},
            Encode=(_,_)=>throw new BackendResourceBudgetException()
        };
        var outcome=await executor.RunAsync(dispatcher.NextForDispatch(ResourceGovernor.Process.WorkBudget)!,false,new(BoundedQuantum:true),host,default);
        Check(outcome.Outcome.State==WorkUnitState.Deferred&&outcome.Failure is null&&string.IsNullOrEmpty(jobs.PendingIssues()),
            "BackendResourceBudgetException defers work without recording a 30-minute error in PendingIssues");

        var partialDispatcher=new DurableWorkDispatcher(graph);
        string partialSrc=processor.PreparePlan(partialDoc,index.DocumentBodySnapshot(partialDoc),new(BoundedQuantum:true),new(),graph);
        partialDispatcher.Register(partialSrc,WorkDispatchRoute.Text);
        var partialHost=new SemanticDocumentHost
        {
            Wait=(_,check)=>{check();return Task.CompletedTask;},
            CheckBudget=_=>Task.CompletedTask,
            Budget=new(),
            ObserveBatch=_=>{},
            ShouldYield=()=>true,
            Encode=(texts,_)=>Task.FromResult(new SemanticDocumentEncoding(new(texts.Select(_=>{var v=new float[256];v[0]=1;return v;}).ToArray(),0,0,texts.Length)))
        };
        var partialOutcome=await executor.RunAsync(partialDispatcher.NextForDispatch(ResourceGovernor.Process.WorkBudget)!,false,new(BoundedQuantum:true),partialHost,default);
        Check(partialOutcome.Outcome.State==WorkUnitState.Partial&&string.IsNullOrEmpty(jobs.PendingIssues()),
            "cooperative partial yield returns semantic_job to pending without polluting PendingIssues");

        await using var resourceSession=new SemanticResourceSession(jobs);
        resourceSession.Transition(SemanticSessionMode.Paused);
        var waitUntil=DateTime.UtcNow.AddSeconds(5);
        while(!jobs.Sessions().Any(s=>s.State=="Paused")&&DateTime.UtcNow<waitUntil)await Task.Delay(10);
        Check(jobs.Sessions().Any(s=>s.State=="Paused"),"SemanticResourceSession persists Paused transition and stops idle timer writes");

        // Every inference batch re-reports the current mode before it runs. Re-reporting
        // Active must not restart the 5 s flush timer: batches every second postponed it
        // forever, so whole passes were booked as unobserved instead of active work.
        await using(var busySession=new SemanticResourceSession(jobs))
        {
            var started=jobs.Sessions().MaxBy(s=>s.StartedMs)!;
            var until=DateTime.UtcNow.AddSeconds(7);
            while(DateTime.UtcNow<until){busySession.Transition(SemanticSessionMode.Active);await Task.Delay(300);}
            var observed=jobs.Sessions().Single(s=>s.Id==started.Id);
            Check(observed.LastWallMs-observed.StartedMs>=4000&&observed.ActiveMs>=4000,
                $"Re-reporting Active keeps the periodic session flush (observed {observed.LastWallMs-observed.StartedMs} ms, active {observed.ActiveMs:F0} ms)");
        }
    }
    string extractFile=Path.Combine(corpus,"extract-doc.txt");
    File.WriteAllText(extractFile,"extractable body for coordinator lease check");
    await index.UpdatePathsAsync([extractFile],[corpus]);
    var extractRevision=index.CaptureExtractionRevision(extractFile,0,false)!;
    await using(var extraction=new ExtractionCoordinator(index))
    {
        var published=await extraction.ExtractAsync(extractRevision);
        var already=await extraction.ExtractAsync(extractRevision);
        File.WriteAllText(extractFile,"updated body outside index");
        var changed=await extraction.ExtractAsync(extractRevision);
        Check(published.State==ExtractionCommitState.Published
            &&already.State==ExtractionCommitState.AlreadyCurrent
            &&changed.State==ExtractionCommitState.RevisionChanged
            // A measured sample would become the family estimate that dispatch filters
            // by budget (byte fields keep a high-water mark) and could make every later
            // extraction.body unit permanently non-dispatchable under load.
            &&graph.CostEstimate("extraction.body") is null,
            "ExtractionCoordinator settles AlreadyCurrent/RevisionChanged without retry loops and leaves extraction.body estimate unmeasured");
    }
    using(var db=new SqliteConnection("Data Source="+index.WorkGraphPath))
    {
        db.Open();using var c=db.CreateCommand();
        c.CommandText="SELECT count(*) FROM work_node WHERE stage='extract' AND state='retry'";
        Check(Convert.ToInt64(c.ExecuteScalar())==0,"AlreadyCurrent and RevisionChanged do not leave extraction nodes stuck in retry");
    }

    string pruneJobsPath = Path.Combine(folder, "prune-jobs.sqlite");
    var pruneNow = DateTimeOffset.FromUnixTimeMilliseconds(300_000_000_000);
    using (var pruneJobs = new SemanticJobStore(pruneJobsPath, () => pruneNow, TimeSpan.FromMinutes(10)))
    {
        string committedOld = pruneJobs.Enqueue(doc with { Path = "C:/prune/committed-old.txt" }, "p1");
        var committedLease = pruneJobs.Claim(committedOld)!;
        pruneJobs.BindInputPlan(committedLease, SemanticInputPlan.ForText("old", new[] { "chunk" }), () => true);
        pruneJobs.Checkpoint(committedLease, 1, () => true, () => { }, commit: true);

        var emptyDoc = doc with { Path = "C:/prune/empty-old.txt", Bytes = 0 };
        string emptyOld = pruneJobs.Enqueue(emptyDoc, "p1");
        pruneJobs.ExcludeEmpty(emptyDoc, "p1", () => true);

        string supersededOld = pruneJobs.Enqueue(doc with { Path = "C:/prune/superseded-old.txt" }, "p1");
        var supLease = pruneJobs.Claim(supersededOld)!;
        try { pruneJobs.Checkpoint(supLease, 1, () => false, () => { }); } catch (SemanticSourceChangedException) { }

        pruneNow += TimeSpan.FromDays(10);

        string committedRecent = pruneJobs.Enqueue(doc with { Path = "C:/prune/committed-recent.txt" }, "p1");
        pruneJobs.Checkpoint(pruneJobs.Claim(committedRecent)!, 1, () => true, () => { }, commit: true);
        string pendingKey = pruneJobs.Enqueue(doc with { Path = "C:/prune/pending.txt" }, "p1");
        string runningKey = pruneJobs.Enqueue(doc with { Path = "C:/prune/running.txt" }, "p1");
        var runningLease = pruneJobs.Claim(runningKey)!;
        string retryKey = pruneJobs.Enqueue(doc with { Path = "C:/prune/retry.txt" }, "p1");
        pruneJobs.Retry(pruneJobs.Claim(retryKey)!, "transient", TimeSpan.FromMinutes(5));
        pruneJobs.Cursor("p1", "C:/prune/cursor.txt");
        pruneJobs.Paused = true;

        using (var raw = new SqliteConnection("Data Source=" + pruneJobsPath))
        {
            raw.Open();
            using var cmd = raw.CreateCommand();
            cmd.CommandText = """
                INSERT INTO semantic_work_contract VALUES('orphan-job',1,'orphan-job','publish','{}');
                INSERT INTO semantic_work_stage VALUES('orphan-job','publish','process','completed',0,NULL,1);
                INSERT INTO semantic_input_plan VALUES('orphan-job','{}');
                """;
            cmd.ExecuteNonQuery();
        }

        using (var reader = new SqliteConnection("Data Source=" + pruneJobsPath + ";Mode=ReadOnly"))
        {
            reader.Open();
            using var readTx = reader.BeginTransaction(deferred: true);
            using var readCmd = reader.CreateCommand();
            readCmd.Transaction = readTx;
            readCmd.CommandText = "SELECT count(*) FROM semantic_job";
            long beforeCount = Convert.ToInt64(readCmd.ExecuteScalar());

            var compaction = pruneJobs.PruneTerminalJobs(
                maxAge: TimeSpan.FromDays(7),
                maxJobs: 512,
                walThresholdBytes: 0);
            long afterCount = Convert.ToInt64(readCmd.ExecuteScalar());
            Check(compaction.PrunedRows > 0 && beforeCount == afterCount,
                "SemanticJobStore.PruneTerminalJobs runs safely alongside concurrent read snapshot");
            readTx.Commit();
        }

        using (var verify = new SqliteConnection("Data Source=" + pruneJobsPath))
        {
            verify.Open();
            long CountJobs(string sql)
            {
                using var cmd = verify.CreateCommand();
                cmd.CommandText = sql;
                return Convert.ToInt64(cmd.ExecuteScalar());
            }
            Check(CountJobs($"SELECT count(*) FROM semantic_job WHERE key IN ('{committedOld}','{emptyOld}','{supersededOld}')") == 0
                && CountJobs($"SELECT count(*) FROM semantic_work_stage WHERE job_key IN ('{committedOld}','{emptyOld}','{supersededOld}','orphan-job')") == 0
                && CountJobs($"SELECT count(*) FROM semantic_work_contract WHERE job_key IN ('{committedOld}','{emptyOld}','{supersededOld}','orphan-job')") == 0
                && CountJobs($"SELECT count(*) FROM semantic_input_plan WHERE job_key IN ('{committedOld}','orphan-job')") == 0,
                "SemanticJobStore.PruneTerminalJobs removes expired terminal jobs and orphan child rows");
            Check(CountJobs($"SELECT count(*) FROM semantic_job WHERE key IN ('{committedRecent}','{pendingKey}','{runningKey}','{retryKey}')") == 4
                && pruneJobs.Cursor("p1") == "C:/prune/cursor.txt"
                && pruneJobs.Paused,
                "SemanticJobStore.PruneTerminalJobs preserves recent, pending, running, retry_wait jobs, cursors, and scheduler flags");
        }

        pruneJobs.Paused = false;
        pruneJobs.Checkpoint(runningLease, 2, () => true, () => { }, commit: true);
        var finalWal = pruneJobs.PruneTerminalJobs(maxAge: TimeSpan.FromDays(7), walThresholdBytes: 0);
        Check(finalWal.WalCheckpointed && finalWal.WalTruncated && finalWal.WalBytesAfter == 0,
            "SemanticJobStore.PruneTerminalJobs checkpoints and truncates WAL cleanly after readers close");
    }


    // Pruning searched for orphan stages and expired jobs inside its write transaction:
    // ~8 s on 297,615 stage rows while the running pass waited to save its session.
    // Searching must not hold the writer; only the short, re-validated deletions may.
    string lockPath=Path.Combine(folder,"prune-lock.sqlite");
    using(var lockJobs=new SemanticJobStore(lockPath))
    {
        long oldMs=DateTimeOffset.UtcNow.AddDays(-30).ToUnixTimeMilliseconds();
        using(var db=new SqliteConnection("Data Source="+lockPath+";Pooling=False"))
        {
            db.Open();using var tx=db.BeginTransaction();
            using var job=db.CreateCommand();job.Transaction=tx;
            job.CommandText="INSERT INTO semantic_job(key,path,profile,revision,state,created_ms,updated_ms) VALUES($k,$k,'p','r',$s,$t,$t)";
            var lockKey=job.Parameters.Add("$k",SqliteType.Text);var lockState=job.Parameters.Add("$s",SqliteType.Text);var lockAt=job.Parameters.Add("$t",SqliteType.Integer);
            using var stage=db.CreateCommand();stage.Transaction=tx;
            stage.CommandText="INSERT INTO semantic_work_stage(job_key,stage,state,updated_ms) VALUES($k,$g,'committed',$t)";
            var stageKey=stage.Parameters.Add("$k",SqliteType.Text);var stageName=stage.Parameters.Add("$g",SqliteType.Text);stage.Parameters.AddWithValue("$t",oldMs);
            for(int i=0;i<20000;i++)
            {
                // A few expired jobs to prune; the rest stay pending with many stages.
                lockKey.Value=$"job-{i:D5}";lockState.Value=i<16?"committed":"pending";lockAt.Value=i<16?oldMs:DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();job.ExecuteNonQuery();
                for(int s=0;s<15;s++){stageKey.Value=$"job-{i:D5}";stageName.Value=$"stage-{s}";stage.ExecuteNonQuery();}
            }
            tx.Commit();
        }
        using var probe=new SqliteConnection("Data Source="+lockPath+";Default Timeout=60;Pooling=False");probe.Open();
        using var begin=probe.CreateCommand();long longest=0;var elapsed=System.Diagnostics.Stopwatch.StartNew();
        // Production path (idle retention). PruneTerminalJobs ends with a forced TRUNCATE
        // checkpoint, which legitimately holds the writer and is measured elsewhere.
        var prune=Task.Run(()=>DerivedRetention.PruneStaleDerivedArtifacts(lockPath,TimeSpan.FromDays(7),512));
        while(!prune.IsCompleted)
        {
            var wait=System.Diagnostics.Stopwatch.StartNew();
            begin.CommandText="BEGIN IMMEDIATE";begin.ExecuteNonQuery();longest=Math.Max(longest,wait.ElapsedMilliseconds);
            begin.CommandText="ROLLBACK";begin.ExecuteNonQuery();await Task.Delay(5);
        }
        int pruned=await prune;
        // The search dominates the pass (I/O-bound on a real 340 MB store); the writer may only
        // be held for the deletions, a small fraction of it.
        long passMs=elapsed.ElapsedMilliseconds;
        Check(pruned>=16&&longest<Math.Max(50,passMs/3),
            $"Idle retention of semantic jobs holds the writer only for its deletions (longest wait {longest} ms of a {passMs} ms pass, {pruned} rows)");
    }

    using (var retireJobs = new SemanticJobStore(Path.Combine(folder, "retire-superseded.sqlite"), () => now, TimeSpan.FromSeconds(10)))
    {
        var baseDoc = new IndexedDocument("C:/retire/file.txt", "file", "C:/retire/", 1, 100, 100, 0);
        string r1 = retireJobs.Enqueue(baseDoc, "model-v2|ipc-b11671-v2");
        string r2 = retireJobs.Enqueue(baseDoc with { Stamp = 2 }, "model-v2|ipc-b11671-v2");
        string r3 = retireJobs.Enqueue(baseDoc with { Stamp = 3 }, "model-v2|ipc-b11671-v2");
        string otherProfile = retireJobs.Enqueue(baseDoc, "model-v2|media-v1");
        string oldProfile = retireJobs.Enqueue(baseDoc, "model-v1|ipc-b11671-v1");
        string retryOldDoc = retireJobs.Enqueue(baseDoc with { Path = "C:/retire/retry.txt", Stamp = 1 }, "model-v2|ipc-b11671-v2");
        retireJobs.Retry(retireJobs.Claim(retryOldDoc)!, "transient", TimeSpan.FromMinutes(5));
        string retryNewerDoc = retireJobs.Enqueue(baseDoc with { Path = "C:/retire/retry.txt", Stamp = 2 }, "model-v2|ipc-b11671-v2");

        // Before retiring: raw Activity counts every non-terminal row (7), while ActivitySummary deduplicates by (path, profile) (4) and scopes by prefix (3).
        Check(retireJobs.Activity(DateTimeOffset.FromUnixTimeMilliseconds(0)).Pending == 7,
            "raw Activity preserves un-deduplicated count for existing queue invariants");
        Check(retireJobs.ActivitySummary(DateTimeOffset.FromUnixTimeMilliseconds(0)).Pending == 4
            && retireJobs.ActivitySummary(DateTimeOffset.FromUnixTimeMilliseconds(0), "model-v2").Pending == 3,
            "ActivitySummary deduplicates multiple queued revisions per (path, profile) and filters activeProfilePrefix");

        // Complete r3 and verify stale r1/r2 no longer count as pending even before RetireSupersededPending runs.
        var r3Lease = retireJobs.Claim(r3)!;
        retireJobs.Checkpoint(r3Lease, 1, () => true, () => { }, commit: true);
        Check(retireJobs.ActivitySummary(DateTimeOffset.FromUnixTimeMilliseconds(0), "model-v2") == (2, 1),
            "ActivitySummary excludes older pending revisions when a newer revision is already committed");

        // RetireSupersededPending retires r1, r2, and retryOldDoc (3 rows), keeping otherProfile, oldProfile, and retryNewerDoc intact.
        int retiredBatch = retireJobs.RetireSupersededPending(batchLimit: 2);
        int retiredRest = retireJobs.RetireSupersededPending(batchLimit: 10);
        Check(retiredBatch == 2 && retiredRest == 1 && retireJobs.RetireSupersededPending() == 0,
            "RetireSupersededPending retires older revisions boundedly and becomes idempotent");
        Check(retireJobs.Claim(r1) is null && retireJobs.Claim(r2) is null && retireJobs.Claim(retryOldDoc) is null,
            "retired superseded revisions can no longer be claimed");
        Check(retireJobs.Stages(r1).All(s => s.State == "superseded"),
            "RetireSupersededPending marks non-completed child stages superseded");

        // Different profiles and the newest revision remain claimable.
        var otherLease = retireJobs.Claim(otherProfile);
        var oldLease = retireJobs.Claim(oldProfile);
        var newerLease = retireJobs.Claim(retryNewerDoc);
        Check(otherLease is not null && oldLease is not null && newerLease is not null,
            "RetireSupersededPending preserves distinct profiles and newest revisions");

        // Live running lease on an older revision is not stolen; expired running lease is retired.
        string liveDocOld = retireJobs.Enqueue(baseDoc with { Path = "C:/retire/live.txt", Stamp = 1 }, "model-v2|ipc-b11671-v2");
        var liveLease = retireJobs.Claim(liveDocOld)!;
        string liveDocNew = retireJobs.Enqueue(baseDoc with { Path = "C:/retire/live.txt", Stamp = 2 }, "model-v2|ipc-b11671-v2");
        Check(retireJobs.RetireSupersededPending() == 0,
            "RetireSupersededPending does not steal a live running lease on an older revision");
        now += TimeSpan.FromSeconds(15);
        Check(retireJobs.RetireSupersededPending() == 1 && retireJobs.Claim(liveDocOld) is null && retireJobs.Claim(liveDocNew) is not null,
            "RetireSupersededPending retires an expired running older revision once a newer revision exists");
    }

    await DiagnosticEventLogChecks.Run(Check);
    Console.WriteLine($"{passed} checks passed");
}
finally{SqliteConnection.ClearAllPools();Directory.Delete(folder,true);}
