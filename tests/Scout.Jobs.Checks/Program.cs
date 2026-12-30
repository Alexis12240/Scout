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
        var earlier=jobs.Sessions().Select(s=>s.Id).ToHashSet();
        await using(var busySession=new SemanticResourceSession(jobs))
        {
            // A session is written in the background: without waiting, this could take the previous one.
            waitUntil=DateTime.UtcNow.AddSeconds(5);
            while(jobs.Sessions().All(s=>earlier.Contains(s.Id))&&DateTime.UtcNow<waitUntil)await Task.Delay(10);
            var started=jobs.Sessions().Single(s=>!earlier.Contains(s.Id));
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
        // Microsoft.Data.Sqlite retries a busy lock every 150 ms, which would count any brief collision
        // as a 150 ms hold; SQLite's own busy handler wakes up within milliseconds.
        using(var busy=probe.CreateCommand()){busy.CommandText="PRAGMA busy_timeout=60000";busy.ExecuteNonQuery();}
        using var begin=probe.CreateCommand();
        // One pause of the disk or of the machine looks the same as holding the writer, but it does not
        // come back in every pass; a search inside the write transaction does. Each pass has its own expired jobs.
        long longest=0,passMs=0;int pruned=0;
        for(int pass=0;pass<4;pass++)
        {
        if(pass>0)
        {
            begin.CommandText=$"UPDATE semantic_job SET state='committed',updated_ms={oldMs} WHERE key>='job-{pass*16:D5}' AND key<'job-{pass*16+16:D5}'";
            if(begin.ExecuteNonQuery()!=16)throw new Exception("The next pass has its own expired jobs");
        }
        longest=0;var elapsed=System.Diagnostics.Stopwatch.StartNew();
        // Production path (idle retention). PruneTerminalJobs ends with a forced TRUNCATE
        // checkpoint, which legitimately holds the writer and is measured elsewhere.
        var prune=Task.Run(()=>DerivedRetention.PruneStaleDerivedArtifacts(lockPath,TimeSpan.FromDays(7),512));
        while(!prune.IsCompleted)
        {
            var wait=System.Diagnostics.Stopwatch.StartNew();
            begin.CommandText="BEGIN IMMEDIATE";begin.ExecuteNonQuery();longest=Math.Max(longest,wait.ElapsedMilliseconds);
            begin.CommandText="ROLLBACK";begin.ExecuteNonQuery();await Task.Delay(5);
        }
        pruned=await prune;
        // The search dominates the pass (I/O-bound on a real 340 MB store); the writer may only
        // be held for the deletions, a small fraction of it.
        passMs=elapsed.ElapsedMilliseconds;
        if(pruned<16||longest<Math.Max(50,passMs/3))break;
        Console.WriteLine($"  pass {pass+1}: longest wait {longest} ms of {passMs} ms, measured again");
        }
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

        // Exact-profile ActivitySummary & RetireInactiveProfilePending exclude retired profiles sharing a common prefix.
        {
            var exactNow = new DateTimeOffset(2026, 4, 20, 12, 0, 0, TimeSpan.Zero);
            using var exactJobs = new SemanticJobStore(Path.Combine(folder, "exact-profiles.sqlite"), () => exactNow, TimeSpan.FromSeconds(10));
            string activeText = "model-v2|ipc-b11671-v2|chunk=1600-256|title=document-name";
            string activeMedia = "model-v2|media-v1";
            string legacySamePrefix1 = "model-v2";
            string legacySamePrefix2 = "model-v2|ipc-b11671-v1";
            string activeTextKey = exactJobs.Enqueue(baseDoc with { Path = "C:/retire/exact-active.txt", Stamp = 1 }, activeText);
            string activeMediaKey = exactJobs.Enqueue(baseDoc with { Path = "C:/retire/exact-media.png", Stamp = 1 }, activeMedia);
            string legacyKey1 = exactJobs.Enqueue(baseDoc with { Path = "C:/retire/legacy-1.txt", Stamp = 1 }, legacySamePrefix1);
            string legacyKey2 = exactJobs.Enqueue(baseDoc with { Path = "C:/retire/legacy-2.txt", Stamp = 1 }, legacySamePrefix2);
            string legacyCommittedKey = exactJobs.Enqueue(baseDoc with { Path = "C:/retire/legacy-done.txt", Stamp = 1 }, legacySamePrefix1);
            exactJobs.Checkpoint(exactJobs.Claim(legacyCommittedKey)!, 1, () => true, () => { }, commit: true);
            string legacyRunningKey = exactJobs.Enqueue(baseDoc with { Path = "C:/retire/legacy-running.txt", Stamp = 1 }, legacySamePrefix2);
            var legacyLiveLease = exactJobs.Claim(legacyRunningKey)!;

            var exactBefore = exactJobs.ActivitySummary(DateTimeOffset.FromUnixTimeMilliseconds(0), new[] { activeText, activeMedia });
            var prefixBefore = exactJobs.ActivitySummary(DateTimeOffset.FromUnixTimeMilliseconds(0), "model-v2");
            Check(exactBefore == (2, 0) && prefixBefore == (5, 1),
                $"ActivitySummary(exact activeProfiles) counts only active text+media ({exactBefore}) and ignores retired same-prefix profiles ({prefixBefore})");

            int retiredInactive = exactJobs.RetireInactiveProfilePending(new[] { activeText, activeMedia }, batchLimit: 50);
            Check(retiredInactive == 2
                && exactJobs.Claim(legacyKey1) is null
                && exactJobs.Claim(legacyKey2) is null
                && exactJobs.Claim(activeTextKey) is not null
                && exactJobs.Claim(activeMediaKey) is not null,
                "RetireInactiveProfilePending retires stale pending rows of retired profiles while preserving active profiles");
            Check(exactJobs.RetireInactiveProfilePending(new[] { activeText, activeMedia }, batchLimit: 50) == 0,
                "RetireInactiveProfilePending preserves live running leases and committed historical jobs");
            exactNow += TimeSpan.FromSeconds(15);
            Check(exactJobs.RetireInactiveProfilePending(new[] { activeText, activeMedia }, batchLimit: 50) == 1
                && exactJobs.Claim(legacyRunningKey) is null
                && exactJobs.RetireInactiveProfilePending(new[] { activeText, activeMedia }, batchLimit: 50) == 0,
                "RetireInactiveProfilePending retires an expired running job on an inactive profile and becomes idempotent");
        }
    }

    await DiagnosticEventLogChecks.Run(Check);

    // 1. EmbeddingCoalescer dynamic UTF-16 byte budget + single oversized request fallback.
    {
        var dispatchedBatches = new System.Collections.Concurrent.ConcurrentQueue<string[]>();
        const long byteBudget = 2048;
        await using var coalescer = new EmbeddingCoalescer(
            async (texts, _) =>
            {
                dispatchedBatches.Enqueue(texts.ToArray());
                await Task.Delay(10);
                return texts.Select(_ => new float[256]).ToArray();
            },
            maxBatchInputs: 16,
            channelCapacity: 32,
            maxBatchBytes: byteBudget);

        // Each request has 4 texts of 128 chars = 4 * 256 = 1024 UTF-16 bytes.
        // 2 requests (8 texts, 2048 bytes) fit together; 4 concurrent requests must split cleanly <= 2048 bytes.
        string[] MakeReq(char ch, int count, int charsEach) =>
            Enumerable.Range(0, count).Select(i => new string(ch, charsEach)).ToArray();

        {
            using var p1 = coalescer.EnterProducer();
            using var p2 = coalescer.EnterProducer();
            using var p3 = coalescer.EnterProducer();
            using var p4 = coalescer.EnterProducer();
            Task<float[][]> t1, t2, t3, t4;
            using (coalescer.BeginFilling())
            {
                t1 = coalescer.SubmitAsync(MakeReq('a', 4, 128));
                t2 = coalescer.SubmitAsync(MakeReq('b', 4, 128));
                t3 = coalescer.SubmitAsync(MakeReq('c', 4, 128));
                t4 = coalescer.SubmitAsync(MakeReq('d', 4, 128));
            }
            var results = await Task.WhenAll(t1, t2, t3, t4).WaitAsync(TimeSpan.FromSeconds(5));
            var batches = dispatchedBatches.ToArray();
            Check(results.All(r => r.Length == 4)
                && batches.Length == 2
                && batches.All(b => b.Length == 8 && b.Sum(SemanticResourceBudget.TextBytes) <= byteBudget),
                $"EmbeddingCoalescer packs within MaxBatchBytes={byteBudget} ({batches.Length} batches of [{string.Join(",", batches.Select(b => b.Length))}])");
        }

        // Single request exceeding MaxBatchBytes (3000 UTF-16 bytes) must still dispatch alone without deadlocking or merging with a neighbor.
        dispatchedBatches.Clear();
        {
            var p1 = coalescer.EnterProducer();
            var p2 = coalescer.EnterProducer();
            Task<float[][]> bigTask, smallTask;
            using (coalescer.BeginFilling())
            {
                bigTask = coalescer.SubmitAsync(MakeReq('x', 1, 1500)); // 3000 bytes > 2048
                smallTask = coalescer.SubmitAsync(MakeReq('y', 1, 100)); // 200 bytes
            }
            var d1 = bigTask.ContinueWith(_ => p1.Dispose(), TaskScheduler.Default);
            var d2 = smallTask.ContinueWith(_ => p2.Dispose(), TaskScheduler.Default);
            var pair = await Task.WhenAll(bigTask, smallTask).WaitAsync(TimeSpan.FromSeconds(5));
            await Task.WhenAll(d1, d2);
            var batches = dispatchedBatches.ToArray();
            Check(pair[0].Length == 1 && pair[1].Length == 1
                && batches.Length == 2 && batches[0].Length == 1 && batches[1].Length == 1,
                "EmbeddingCoalescer dispatches an oversized single request alone without deadlocking or merging");
        }

        // Regression: two concurrent identical documents in SemanticBatchEncoder + EmbeddingCoalescer must NOT deadlock.
        // Tested with flushDelay = InfiniteTimeSpan to prove PauseProducer breaks the cycle immediately (0 ms).
        {
            string dedupCachePath = Path.Combine(folder, "dedup-cache.sqlite");
            var dedupCache = new SemanticEmbeddingCache(dedupCachePath);
            int encodeCalls = 0;
            await using var noTimerCoalescer = new EmbeddingCoalescer(
                async (texts, _) =>
                {
                    Interlocked.Increment(ref encodeCalls);
                    await Task.Yield();
                    return texts.Select((_, idx) => Enumerable.Repeat((float)(idx + 1), 4).ToArray()).ToArray();
                },
                maxBatchInputs: 16,
                channelCapacity: 16,
                flushDelay: Timeout.InfiniteTimeSpan);

            string[] sharedChunks = ["dup-chunk-1", "dup-chunk-2", "dup-chunk-3", "dup-chunk-4"];
            using (noTimerCoalescer.EnterProducer())
            using (noTimerCoalescer.EnterProducer())
            {
                var doc1 = SemanticBatchEncoder.EncodeAsync(
                    dedupCache, "dedup-profile", 4, sharedChunks,
                    (missing, ct) => noTimerCoalescer.SubmitAsync(missing, ct),
                    CancellationToken.None,
                    noTimerCoalescer.PauseProducer);
                var doc2 = SemanticBatchEncoder.EncodeAsync(
                    dedupCache, "dedup-profile", 4, sharedChunks,
                    (missing, ct) => noTimerCoalescer.SubmitAsync(missing, ct),
                    CancellationToken.None,
                    noTimerCoalescer.PauseProducer);
                var both = await Task.WhenAll(doc1, doc2).WaitAsync(TimeSpan.FromSeconds(5));
                Check(encodeCalls == 1
                    && both[0].Vectors.Length == 4
                    && both[1].Vectors.Length == 4
                    && (both[0].DuplicateHits == 4 || both[1].DuplicateHits == 4),
                    "SemanticBatchEncoder + EmbeddingCoalescer.PauseProducer completes concurrent identical documents without deadlock");
            }

            // Partial overlap: docA owns [a,b,c], docB owns [d] and joins [b,c].
            using (noTimerCoalescer.EnterProducer())
            using (noTimerCoalescer.EnterProducer())
            {
                var docA = SemanticBatchEncoder.EncodeAsync(
                    dedupCache, "dedup-profile-2", 4, ["ov-a", "ov-b", "ov-c"],
                    (missing, ct) => noTimerCoalescer.SubmitAsync(missing, ct),
                    CancellationToken.None,
                    noTimerCoalescer.PauseProducer);
                var docB = SemanticBatchEncoder.EncodeAsync(
                    dedupCache, "dedup-profile-2", 4, ["ov-b", "ov-c", "ov-d"],
                    (missing, ct) => noTimerCoalescer.SubmitAsync(missing, ct),
                    CancellationToken.None,
                    noTimerCoalescer.PauseProducer);
                var overlap = await Task.WhenAll(docA, docB).WaitAsync(TimeSpan.FromSeconds(5));
                Check(overlap[0].Vectors.Length == 3 && overlap[1].Vectors.Length == 3,
                    "SemanticBatchEncoder + EmbeddingCoalescer handles partially overlapping concurrent batches cleanly");
            }
        }

        // Bounded flushDelay safety net: a queued partial batch flushes even when another active producer is busy elsewhere.
        {
            await using var timedCoalescer = new EmbeddingCoalescer(
                async (texts, _) =>
                {
                    await Task.Yield();
                    return texts.Select(_ => new float[4]).ToArray();
                },
                maxBatchInputs: 16,
                channelCapacity: 16,
                flushDelay: TimeSpan.FromMilliseconds(20));

            using var busyProducer = timedCoalescer.EnterProducer();
            using var queuedProducer = timedCoalescer.EnterProducer();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var flushed = await timedCoalescer.SubmitAsync(["solo-delayed-1", "solo-delayed-2"]).WaitAsync(TimeSpan.FromSeconds(3));
            sw.Stop();
            Check(flushed.Length == 2 && timedCoalescer.BatchesDispatched == 1,
                $"EmbeddingCoalescer bounded flushDelay flushed partial batch despite idle peer producer in {sw.ElapsedMilliseconds} ms");
        }
    }

    // 2. DurableWorkGraph.RearmRecoverableDeadLetters: version-stamped once per build in work_scheduler_meta.
    {
        string rearmDb = Path.Combine(folder, "rearm-graph.sqlite");
        var rearmGraph = new DurableWorkGraph(rearmDb);
        string[] stages = ["embedding", "media", "extract", "embedding", "extract", "extract", "media"];
        string[] errors = ["resume-at-checkpoint", "media-unit-failed", "repair-failed", "repair-failed", "access-denied", "extraction-failed:IOException", "io-fault"];
        var nodeIds = new string[stages.Length];
        for (int i = 0; i < stages.Length; i++)
        {
            string src = $"rearm-src-{i}";
            nodeIds[i] = rearmGraph.Enqueue(src, stages[i]);
            var lease = rearmGraph.Claim(nodeIds[i])!;
            rearmGraph.Checkpoint(lease, 3);
            rearmGraph.Yield(lease, errors[i], TimeSpan.FromMinutes(1));
        }
        using (var db = new SqliteConnection("Data Source=" + rearmDb + ";Pooling=False"))
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "UPDATE work_node SET state='dead_letter', attempts=$max, retry_at=0";
            cmd.Parameters.AddWithValue("$max", DurableWorkGraph.MaxFailedAttempts);
            cmd.ExecuteNonQuery();
        }

        int firstRearm = rearmGraph.RearmRecoverableDeadLetters("scout-test-build-1");
        Check(firstRearm == 4, $"RearmRecoverableDeadLetters re-arms exactly 4 recoverable dead_letter nodes (got {firstRearm})");

        using (var db = new SqliteConnection("Data Source=" + rearmDb + ";Pooling=False"))
        {
            db.Open();
            (string State, int Attempts, int Checkpoint, string? Error) Inspect(string id)
            {
                using var cmd = db.CreateCommand();
                cmd.CommandText = "SELECT state, attempts, checkpoint, error FROM work_node WHERE id=$id";
                cmd.Parameters.AddWithValue("$id", id);
                using var r = cmd.ExecuteReader();
                r.Read();
                return (r.GetString(0), r.GetInt32(1), r.GetInt32(2), r.IsDBNull(3) ? null : r.GetString(3));
            }
            bool recoveredOk = Enumerable.Range(0, 4).All(i => Inspect(nodeIds[i]) == ("ready", 0, 3, null));
            bool unrecoverablePreserved = Enumerable.Range(4, 3).All(i => Inspect(nodeIds[i]).State == "dead_letter" && Inspect(nodeIds[i]).Attempts == DurableWorkGraph.MaxFailedAttempts);
            Check(recoveredOk && unrecoverablePreserved,
                "RearmRecoverableDeadLetters resets recoverable nodes to ready/attempts=0 preserving checkpoints and leaves IO/access dead letters untouched");

            // Force node 0 back into dead_letter to verify idempotence within the same build stamp and re-arm on a newer build stamp.
            using var reset = db.CreateCommand();
            reset.CommandText = "UPDATE work_node SET state='dead_letter', attempts=$max, error='resume-at-checkpoint' WHERE id=$id";
            reset.Parameters.AddWithValue("$max", DurableWorkGraph.MaxFailedAttempts);
            reset.Parameters.AddWithValue("$id", nodeIds[0]);
            reset.ExecuteNonQuery();
        }
        Check(rearmGraph.RearmRecoverableDeadLetters("scout-test-build-1") == 0
            && new DurableWorkGraph(rearmDb).RearmRecoverableDeadLetters("scout-test-build-1") == 0,
            "RearmRecoverableDeadLetters is strictly once per build stamp across restarts");
        Check(new DurableWorkGraph(rearmDb).RearmRecoverableDeadLetters("scout-test-build-2") == 1
            && rearmGraph.Claim(nodeIds[0]) is not null,
            "RearmRecoverableDeadLetters runs once again on a new Scout build stamp");
    }

    // 3. TextWorkPlanner re-arms a dead-lettered code file on a fresh build so it becomes dispatchable.
    {
        string plannerRoot = Path.Combine(folder, "planner-rearm");
        string codeLib = Path.Combine(plannerRoot, "src");
        Directory.CreateDirectory(codeLib);
        string codeFile = Path.Combine(codeLib, "Worker.cs");
        File.WriteAllText(codeFile, "namespace Demo;\npublic sealed class Worker { public int Run() => 42; }\n");

        var codeIndex = new IndexStore(Path.Combine(plannerRoot, "index.sqlite"));
        codeIndex.ConfigureAccess([codeLib]);
        await codeIndex.IndexMetadataAsync([codeLib], null, default);
        while (await codeIndex.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 64) > 0) { }
        var codeDoc = codeIndex.Documents().Single(d => d.Path == codeFile);

        string codeVecPath = Path.Combine(plannerRoot, "vectors.sqlite");
        var codeVectors = new SemanticStore(codeVecPath);
        var codeCache = new SemanticEmbeddingCache(codeVecPath);
        using var codeJobs = new SemanticJobStore(Path.Combine(plannerRoot, "jobs.sqlite"));
        var codeGraph = new DurableWorkGraph(codeIndex.WorkGraphPath);
        const string codeProfile = "rearm-code-profile|ipc-b11671-v2";
        var codeProcessor = new SemanticDocumentProcessor(codeIndex, codeVectors, codeJobs, codeCache, codeProfile, 256);
        string codeSource = codeProcessor.PreparePlan(codeDoc, codeIndex.DocumentBodySnapshot(codeDoc), new(Automatic: true, BoundedQuantum: true), new(), codeGraph);

        // Complete prerequisites and simulate dead_letter on embedding due to resume-at-checkpoint, removing current build marker.
        using (var db = new SqliteConnection("Data Source=" + codeIndex.WorkGraphPath + ";Pooling=False"))
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = """
                UPDATE work_node SET state='completed' WHERE source=$src AND stage IN ('observe','verify','extract','fts');
                UPDATE work_node SET state='dead_letter', attempts=$max, retry_at=0, error='resume-at-checkpoint' WHERE id=$emb;
                DELETE FROM work_scheduler_meta WHERE key LIKE 'dead-letter-rearm:%';
                """;
            cmd.Parameters.AddWithValue("$src", codeSource);
            cmd.Parameters.AddWithValue("$emb", codeSource + "/embedding");
            cmd.Parameters.AddWithValue("$max", DurableWorkGraph.MaxFailedAttempts);
            cmd.ExecuteNonQuery();
        }

        var freshGraph = new DurableWorkGraph(codeIndex.WorkGraphPath);
        var codeDispatcher = new DurableWorkDispatcher(freshGraph);
        var codePlanner = new TextWorkPlanner(codeIndex, codeVectors, codeJobs, codeCache, freshGraph);
        await codePlanner.PrepareAsync(new(codeProfile, 256, DocumentsOnly: false, new(Automatic: true, BoundedQuantum: true), new()), codeDispatcher);
        var nextWork = codeDispatcher.NextForDispatch(ResourceGovernor.Process.WorkBudget);
        Check(nextWork is not null && nextWork.Work.Id == codeSource + "/embedding",
            "TextWorkPlanner re-arms recoverable dead_letter embedding stage for code file and makes it dispatchable");
    }

    // 4. Silent .mp4 extraction repair retention + backoff StateDetails classification + blockedExtractionSkips cache (no spin loop).
    {
        string mediaWorkspace = Path.Combine(folder, "silent-mp4-repair");
        string mediaLib = Path.Combine(mediaWorkspace, "videos");
        Directory.CreateDirectory(mediaLib);
        string silentMp4 = Path.Combine(mediaLib, "silent.mp4");
        string disabledMp4 = Path.Combine(mediaLib, "disabled.mp4");
        string noAudioMp4 = Path.Combine(mediaLib, "no-audio.mp4");
        string timeoutMp4 = Path.Combine(mediaLib, "timeout.mp4");
        foreach (string p in new[] { silentMp4, disabledMp4, noAudioMp4, timeoutMp4 })
        {
            File.WriteAllBytes(p, [0x00, 0x00, 0x00, 0x18, 0x66, 0x74, 0x79, 0x70]);
        }

        int readCalls = 0;
        var callsByFile = new System.Collections.Concurrent.ConcurrentDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        ContentReader.ConfigureMedia((filePath, _) =>
        {
            Interlocked.Increment(ref readCalls);
            callsByFile.AddOrUpdate(Path.GetFileName(filePath), 1, (_, n) => n + 1);
            return Path.GetFileName(filePath) switch
            {
                "silent.mp4" => new ContentExtraction("", "whisper-local-v1:test", 2002, ExtractionCoverage.Empty, "no_speech_or_no_text", []),
                "disabled.mp4" => new ContentExtraction("", "whisper-local-v1:test", 2002, ExtractionCoverage.Skipped, "asr_disabled", []),
                "no-audio.mp4" => new ContentExtraction("", "whisper-local-v1:test", 2002, ExtractionCoverage.Skipped, "no_audio_stream", []),
                _ => new ContentExtraction("", "whisper-local-v1:test", 2002, ExtractionCoverage.Skipped, "media_timeout", [])
            };
        }, _ => 2002);
        try
        {
            string silentDb = Path.Combine(mediaWorkspace, "index.sqlite");
            var mediaIndex = new IndexStore(silentDb);
            mediaIndex.ConfigureAccess([mediaLib]);
            await mediaIndex.IndexMetadataAsync([mediaLib], null, default);
            // Seed legacy hallucinated body text at old version 1001 so repair=true is triggered.
            using (var db = new SqliteConnection("Data Source=" + silentDb + ";Pooling=False"))
            {
                db.Open();
                using var cmd = db.CreateCommand();
                cmd.CommandText = "UPDATE files SET body='legacy transcript', body_stamp=stamp, body_version=1001";
                cmd.ExecuteNonQuery();
            }

            int pass1 = await mediaIndex.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 64);
            var details1 = mediaIndex.StateDetails();
            var pendingItems = mediaIndex.PendingExtractionDetails();
            Check(mediaIndex.RetainedRepairCount() == 3
                && details1 == new ExtractionProgressState(4, 4, 0, 3, 1)
                && pendingItems.Any(i => i.Path == silentMp4 && i.Classification == "RetainedRepair" && i.Reason == "no_speech_or_no_text")
                && pendingItems.Any(i => i.Path == disabledMp4 && i.Classification == "RetainedRepair" && i.Reason == "asr_disabled")
                && pendingItems.Any(i => i.Path == noAudioMp4 && i.Classification == "RetainedRepair" && i.Reason == "no_audio_stream")
                && pendingItems.Any(i => i.Path == timeoutMp4 && i.Classification == "RetryBackoff"),
                $"silent/disabled/no-audio mp4 repairs retain cleanly and retry-backoff failure does not inflate Pending (got {details1}, pass1={pass1})");

            int callsAfterFirst = Volatile.Read(ref readCalls);
            int pass2 = await mediaIndex.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 64);
            int pass3 = await mediaIndex.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 64);
            Check(pass2 == 0 && pass3 == 0 && Volatile.Read(ref readCalls) == callsAfterFirst,
                "subsequent extraction turns cache blocked/backoff skips and do not spin or re-read videos");

            // Reopen IndexStore (empty in-memory cache): first turn observes work_node retry backoff and caches it;
            // second turn must do 0 work and emit no new turn_completed diagnostic event.
            var reopenedMediaIndex = new IndexStore(silentDb);
            reopenedMediaIndex.ConfigureAccess([mediaLib]);
            var reopenedDetails = reopenedMediaIndex.StateDetails();
            Check(reopenedDetails == new ExtractionProgressState(4, 4, 0, 3, 1),
                $"reopened StateDetails excludes work_node retry backoff (retry_at > now) from Pending (got {reopenedDetails})");

            int reopenPass1 = await reopenedMediaIndex.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 64);
            await Task.Delay(100);
            int eventsBeforeIdleTurn = DiagnosticEventLog.Recent(mediaWorkspace, 128).Count;
            int reopenPass2 = await reopenedMediaIndex.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 64);
            await Task.Delay(100);
            int eventsAfterIdleTurn = DiagnosticEventLog.Recent(mediaWorkspace, 128).Count;
            Check(reopenPass1 == 0 && reopenPass2 == 0 && eventsAfterIdleTurn == eventsBeforeIdleTurn
                && Volatile.Read(ref readCalls) == callsAfterFirst,
                "reopened ContinueExtractionAsync caches Deferred retry backoff and stops spinning diagnostic events");

            // Initial extraction (!repair) where OCR worker crashes must leave body_stamp pending (recoverable RetryBackoff),
            // never stamp empty body as finished, and allow healthy siblings in the same turn to succeed.
            string crashImg = Path.Combine(mediaLib, "crash.png");
            string healthyImg = Path.Combine(mediaLib, "healthy.png");
            File.WriteAllBytes(crashImg, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
            File.WriteAllBytes(healthyImg, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
            ContentReader.ConfigureMedia((filePath, _) => Path.GetFileName(filePath) switch
            {
                "crash.png" => new ContentExtraction("", "windows-ocr-isolated-v1", 2002, ExtractionCoverage.Skipped, "ocr_worker_unavailable_or_invalid", []),
                "healthy.png" => new ContentExtraction("recovered healthy ocr text", "windows-ocr-v2:en-US", 2002, ExtractionCoverage.Complete, "", []),
                _ => new ContentExtraction("", "whisper-local-v1:test", 2002, ExtractionCoverage.Skipped, "no_audio_stream", [])
            }, _ => 2002);
            await reopenedMediaIndex.IndexMetadataAsync([mediaLib], null, default);
            int crashTurn = await reopenedMediaIndex.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 64);
            long crashBodyStamp = -1;
            string healthyBody = "";
            using (var db = new SqliteConnection("Data Source=" + silentDb + ";Mode=ReadOnly;Pooling=False"))
            {
                db.Open();
                using (var q1 = db.CreateCommand()) { q1.CommandText = "SELECT coalesce(body_stamp, -1) FROM files WHERE name='crash.png'"; crashBodyStamp = Convert.ToInt64(q1.ExecuteScalar()); }
                using (var q2 = db.CreateCommand()) { q2.CommandText = "SELECT body FROM files WHERE name='healthy.png'"; healthyBody = q2.ExecuteScalar() as string ?? ""; }
            }
            int crashSpinTurn = await reopenedMediaIndex.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 64);
            Check(crashTurn >= 1
                && crashBodyStamp < 0
                && healthyBody == "recovered healthy ocr text"
                && crashSpinTurn == 0
                && reopenedMediaIndex.PendingExtractionDetails().Any(i => i.Path == crashImg && i.Classification == "RetryBackoff"),
                $"OCR worker crash on initial extraction leaves entry recoverable in RetryBackoff without stalling healthy files (crashBodyStamp={crashBodyStamp})");
        }
        finally
        {
            ContentReader.ConfigureMedia(null, null);
        }
    }

    // 5. Bloated work_outbox / terminal work_node pruning + WAL truncation (<= 8 MB) without blocking readers.
    {
        string bloatDir = Path.Combine(folder, "wal-bloat");
        Directory.CreateDirectory(bloatDir);
        string bloatGraphPath = Path.Combine(bloatDir, "work-graph.sqlite");
        var bloatClock = new RegressionClock(DateTimeOffset.UtcNow);
        var bloatGraph = new DurableWorkGraph(bloatGraphPath, bloatClock);
        long oldMs = bloatClock.GetUtcNow().AddDays(-10).ToUnixTimeMilliseconds();
        long recentMs = bloatClock.GetUtcNow().AddHours(-2).ToUnixTimeMilliseconds();
        string bigReceipt = new('r', 2048);

        // Hold a snapshot reader open while seeding so SQLite cannot auto-truncate the WAL past 8 MB.
        using (var reader = new SqliteConnection("Data Source=" + bloatGraphPath + ";Mode=ReadOnly;Pooling=False"))
        {
            reader.Open();
            using var readTx = reader.BeginTransaction(deferred: true);
            using var readCmd = reader.CreateCommand();
            readCmd.Transaction = readTx;
            readCmd.CommandText = "SELECT count(*) FROM work_node";
            readCmd.ExecuteScalar();

            using (var seed = new SqliteConnection("Data Source=" + bloatGraphPath + ";Pooling=False"))
            {
                seed.Open();
                using var tx = seed.BeginTransaction();
                using var cmd = seed.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO work_node(id,source,stage,state) VALUES($id,$src,'publish',$state);
                    INSERT INTO work_schedule(node,family,queued_at) VALUES($id,'publish',$ts);
                    INSERT INTO work_outbox(node,receipt,confirmed) VALUES($id,$receipt,$conf);
                    """;
                var pId = cmd.Parameters.Add("$id", SqliteType.Text);
                var pSrc = cmd.Parameters.Add("$src", SqliteType.Text);
                var pState = cmd.Parameters.Add("$state", SqliteType.Text);
                var pTs = cmd.Parameters.Add("$ts", SqliteType.Integer);
                var pReceipt = cmd.Parameters.Add("$receipt", SqliteType.Text);
                var pConf = cmd.Parameters.Add("$conf", SqliteType.Integer);

                for (int i = 0; i < 5000; i++)
                {
                    pId.Value = $"old-{i:D5}/publish";
                    pSrc.Value = $"old-{i:D5}";
                    pState.Value = "completed";
                    pTs.Value = oldMs;
                    pReceipt.Value = bigReceipt;
                    pConf.Value = oldMs;
                    cmd.ExecuteNonQuery();
                }
                for (int i = 0; i < 1000; i++)
                {
                    pId.Value = $"rec-{i:D5}/publish";
                    pSrc.Value = $"rec-{i:D5}";
                    pState.Value = "completed";
                    pTs.Value = recentMs;
                    pReceipt.Value = bigReceipt;
                    pConf.Value = recentMs;
                    cmd.ExecuteNonQuery();
                }
                pId.Value = "unc-00000/publish";
                pSrc.Value = "unc-00000";
                pState.Value = "completed";
                pTs.Value = oldMs;
                pReceipt.Value = "pending";
                pConf.Value = 0L;
                cmd.ExecuteNonQuery();
                tx.Commit();
            }

            long walWhileHeld = new FileInfo(bloatGraphPath + "-wal").Length;
            Check(walWhileHeld > 8L * 1024 * 1024, $"WAL bloat fixture exceeds 8 MB ({walWhileHeld / (1024.0 * 1024.0):F2} MB)");

            var busyWatch = System.Diagnostics.Stopwatch.StartNew();
            var busyProbe = DerivedRetention.CheckpointWalIfNeeded(bloatGraphPath, 8L * 1024 * 1024);
            busyWatch.Stop();
            Check(!busyProbe.WalTruncated && busyWatch.ElapsedMilliseconds < 2000,
                $"CheckpointWalIfNeeded falls back to PASSIVE without blocking under active reader ({busyWatch.ElapsedMilliseconds} ms)");
            readTx.Commit();
        }

        var bloatResult = bloatGraph.CompactBloatedWorkGraph(
            nodeMinAge: TimeSpan.FromDays(7),
            outboxMinAge: TimeSpan.FromHours(1),
            maxNodes: 8192,
            maxOutboxRows: 16384,
            walThresholdBytes: 8L * 1024 * 1024,
            maxVacuumPages: 16384);
        long walAfterCompact = File.Exists(bloatGraphPath + "-wal") ? new FileInfo(bloatGraphPath + "-wal").Length : 0;
        long remainingNodes, remainingConfirmedOutbox, remainingUnconfirmedOutbox;
        using (var verify = new SqliteConnection("Data Source=" + bloatGraphPath + ";Pooling=False"))
        {
            verify.Open();
            using var cmd = verify.CreateCommand();
            cmd.CommandText = "SELECT count(*) FROM work_node";
            remainingNodes = Convert.ToInt64(cmd.ExecuteScalar());
            cmd.CommandText = "SELECT count(*) FROM work_outbox WHERE confirmed > 0";
            remainingConfirmedOutbox = Convert.ToInt64(cmd.ExecuteScalar());
            cmd.CommandText = "SELECT count(*) FROM work_outbox WHERE confirmed = 0";
            remainingUnconfirmedOutbox = Convert.ToInt64(cmd.ExecuteScalar());
        }
        Check(bloatResult.DeletedNodes == 5000
            && remainingNodes == 1001
            && remainingConfirmedOutbox == 0
            && remainingUnconfirmedOutbox == 1
            && bloatResult.WalTruncated
            && walAfterCompact <= 8L * 1024 * 1024,
            $"CompactBloatedWorkGraph prunes old nodes + confirmed work_outbox while preserving recent/unconfirmed rows and truncating WAL <= 8 MB (deletedNodes={bloatResult.DeletedNodes}, outbox={bloatResult.DeletedOutbox}, walAfter={walAfterCompact})");

        // Verify standalone WAL truncation helper on another DB > 8 MB (e.g., semantic-jobs.sqlite).
        string jobsBloatDb = Path.Combine(bloatDir, "semantic-jobs.sqlite");
        using (var reader = new SqliteConnection("Data Source=" + jobsBloatDb + ";Mode=ReadOnly;Pooling=False"))
        {
            using (var init = new SqliteConnection("Data Source=" + jobsBloatDb + ";Pooling=False"))
            {
                init.Open();
                using var c = init.CreateCommand();
                c.CommandText = "PRAGMA journal_mode=WAL; CREATE TABLE IF NOT EXISTS pad(id INTEGER PRIMARY KEY, data TEXT);";
                c.ExecuteNonQuery();
            }
            reader.Open();
            using var rtx = reader.BeginTransaction(deferred: true);
            using var rc = reader.CreateCommand();
            rc.Transaction = rtx;
            rc.CommandText = "SELECT count(*) FROM pad";
            rc.ExecuteScalar();
            using (var w = new SqliteConnection("Data Source=" + jobsBloatDb + ";Pooling=False"))
            {
                w.Open();
                using var wtx = w.BeginTransaction();
                using var wc = w.CreateCommand();
                wc.Transaction = wtx;
                wc.CommandText = "INSERT INTO pad(data) VALUES($d)";
                var pd = wc.Parameters.Add("$d", SqliteType.Text);
                pd.Value = new string('p', 4096);
                for (int i = 0; i < 2500; i++) wc.ExecuteNonQuery();
                wtx.Commit();
            }
            rtx.Commit();
        }
        long jobsWalBefore = new FileInfo(jobsBloatDb + "-wal").Length;
        var jobsWalResult = DerivedRetention.CheckpointWalIfNeeded(jobsBloatDb, 8L * 1024 * 1024);
        Check(jobsWalBefore > 8L * 1024 * 1024 && jobsWalResult.WalTruncated && jobsWalResult.WalBytesAfter <= 8L * 1024 * 1024,
            $"CheckpointWalIfNeeded truncates > 8 MB WAL on sidecar DB ({jobsWalBefore} -> {jobsWalResult.WalBytesAfter})");
    }

    // 6. Empty extraction turn backoff (60 s -> 5 min), IOException exponential retry backoff, and blockedExtractionSkips caching.
    {
        var backoffClock = new RegressionClock(DateTimeOffset.UtcNow);
        var idleBackoff = new ExtractionIdleBackoffPolicy(backoffClock);
        Check(idleBackoff.ShouldRun(), "ExtractionIdleBackoffPolicy allows initial run");
        idleBackoff.RecordEmptyOrFailure();
        backoffClock.Advance(TimeSpan.FromSeconds(59));
        bool wait60 = !idleBackoff.ShouldRun();
        backoffClock.Advance(TimeSpan.FromSeconds(1));
        bool allow60 = idleBackoff.ShouldRun();
        idleBackoff.RecordEmptyOrFailure();
        backoffClock.Advance(TimeSpan.FromSeconds(119));
        bool wait120 = !idleBackoff.ShouldRun();
        backoffClock.Advance(TimeSpan.FromSeconds(1));
        bool allow120 = idleBackoff.ShouldRun();
        idleBackoff.RecordEmptyOrFailure();
        backoffClock.Advance(TimeSpan.FromSeconds(240));
        bool allow240 = idleBackoff.ShouldRun();
        idleBackoff.RecordEmptyOrFailure();
        backoffClock.Advance(TimeSpan.FromSeconds(299));
        bool wait300 = !idleBackoff.ShouldRun();
        backoffClock.Advance(TimeSpan.FromSeconds(1));
        bool allow300 = idleBackoff.ShouldRun();
        idleBackoff.RecordEmptyOrFailure();
        idleBackoff.RecordAdvanced();
        Check(wait60 && allow60 && wait120 && allow120 && allow240 && wait300 && allow300 && idleBackoff.ShouldRun() && idleBackoff.EmptyStreak == 0,
            "ExtractionIdleBackoffPolicy scales 60 s -> 120 s -> 240 s -> 300 s (5 min) on empty/failed turns and resets on advance");

        Check(IndexStore.ComputeIoRetryBackoff(1) == TimeSpan.FromMinutes(5)
            && IndexStore.ComputeIoRetryBackoff(2) == TimeSpan.FromMinutes(10)
            && IndexStore.ComputeIoRetryBackoff(3) == TimeSpan.FromMinutes(20)
            && IndexStore.ComputeIoRetryBackoff(4) == TimeSpan.FromMinutes(40)
            && IndexStore.ComputeIoRetryBackoff(10) == TimeSpan.FromHours(4),
            "ComputeIoRetryBackoff scales exponentially from 5 min up to 4 hours");

        string ioDir = Path.Combine(folder, "io-lock-skip");
        string ioLib = Path.Combine(ioDir, "docs");
        Directory.CreateDirectory(ioLib);
        string lockedFile = Path.Combine(ioLib, "a-locked.txt");
        string okFile = Path.Combine(ioLib, "b-readable.txt");
        File.WriteAllText(lockedFile, "locked payload");
        File.WriteAllText(okFile, "readable payload content");
        var ioIndex = new IndexStore(Path.Combine(ioDir, "index.sqlite"));
        ioIndex.ConfigureAccess([ioLib]);
        await ioIndex.IndexMetadataAsync([ioLib], null, default);

        using (var lockHandle = new FileStream(lockedFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            bool threwIo = false;
            try { await ioIndex.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 64); }
            catch (IOException) { threwIo = true; }
            var stateAfterIo = ioIndex.StateDetails();
            int pass2 = await ioIndex.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 64);
            int pass3 = await ioIndex.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 64);
            var finalState = ioIndex.StateDetails();
            // The readable file is read once: beside the locked one when files are read at once, or in the next turn.
            Check(threwIo && stateAfterIo.Blocked >= 1 && stateAfterIo.ContentReady + pass2 == 1 && pass3 == 0 && finalState.ContentReady == 1 && finalState.Pending == 0 && finalState.Blocked == 1,
                $"IOException caches locked file in blockedExtractionSkips until retry_at so subsequent turns extract readable files and stop spinning (surfaced={threwIo}, first={stateAfterIo}, pass2={pass2}, pass3={pass3}, state={finalState})");
        }
    }

    // 7. Deferred Windows boot grace policy (45 s window on --background, cancelled immediately on user interaction).
    {
        var bootClock = new RegressionClock(DateTimeOffset.UtcNow);
        var bootGrace = new BackgroundBootGracePolicy(bootClock);
        Check(!bootGrace.IsActive, "BackgroundBootGracePolicy is inactive for ordinary interactive startup");
        bootGrace.Arm();
        bool activeAtStart = bootGrace.IsActive;
        bootClock.Advance(TimeSpan.FromSeconds(44));
        bool activeAt44s = bootGrace.IsActive;
        bootClock.Advance(TimeSpan.FromSeconds(1));
        bool inactiveAt45s = !bootGrace.IsActive;
        bootGrace.Arm();
        bootClock.Advance(TimeSpan.FromSeconds(5));
        bool activeBeforeCancel = bootGrace.IsActive;
        bootGrace.Cancel();
        Check(activeAtStart && activeAt44s && inactiveAt45s && activeBeforeCancel && !bootGrace.IsActive,
            "BackgroundBootGracePolicy defers heavy loops for 45 s after background start and cancels immediately on user action");
    }

    // 8. System suspend/resume grace policy (defers background storms on resume and invalidates beats crossing power transitions).
    {
        var powerClock = new RegressionClock(DateTimeOffset.UtcNow);
        var resumeGrace = new SystemResumeGracePolicy(powerClock);
        long idleEpoch = resumeGrace.Epoch;
        Check(!resumeGrace.IsSuspended && !resumeGrace.IsGraceActive && !resumeGrace.ShouldDeferBackgroundWork && resumeGrace.ShouldObserveBeat(idleEpoch),
            "SystemResumeGracePolicy starts inactive and allows UI stall beats in the current epoch");
        long suspendEpoch = resumeGrace.OnSuspend();
        bool duringSuspend = resumeGrace.IsSuspended && !resumeGrace.IsGraceActive && resumeGrace.ShouldDeferBackgroundWork
            && !resumeGrace.ShouldObserveBeat(idleEpoch) && !resumeGrace.ShouldObserveBeat(suspendEpoch);
        long resumedEpoch = resumeGrace.OnResume();
        bool atResume = !resumeGrace.IsSuspended && resumeGrace.IsGraceActive && resumeGrace.ShouldDeferBackgroundWork
            && !resumeGrace.ShouldObserveBeat(idleEpoch) && !resumeGrace.ShouldObserveBeat(suspendEpoch) && resumeGrace.ShouldObserveBeat(resumedEpoch);
        powerClock.Advance(TimeSpan.FromSeconds(14));
        bool at14s = resumeGrace.IsGraceActive && resumeGrace.ShouldDeferBackgroundWork;
        powerClock.Advance(TimeSpan.FromSeconds(1));
        bool at15s = !resumeGrace.IsGraceActive && !resumeGrace.ShouldDeferBackgroundWork && resumeGrace.ShouldObserveBeat(resumedEpoch);
        Check(duringSuspend && atResume && at14s && at15s,
            "SystemResumeGracePolicy defers background work during suspend + 15 s after resume and drops beats spanning power transitions");
    }

    Console.WriteLine($"{passed} checks passed");
}
finally{SqliteConnection.ClearAllPools();Directory.Delete(folder,true);}

sealed class RegressionClock(DateTimeOffset start) : TimeProvider
{
    DateTimeOffset current = start;
    public override DateTimeOffset GetUtcNow() => current;
    public void Advance(TimeSpan delta) => current += delta;
}
