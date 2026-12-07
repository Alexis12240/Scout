using Microsoft.Data.Sqlite;
using Scout.Core;
using System.Diagnostics;

int checks=0;
void Check(bool ok,string name){if(!ok)throw new Exception(name);checks++;Console.WriteLine("PASS "+name);}
async Task Reject<T>(Func<Task> action,string name) where T:Exception
{try{await action();}catch(T){Check(true,name);return;}throw new Exception(name);}
var folder=Path.Combine(Path.GetTempPath(),"Scout-documents-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
try
{
    string library=Path.Combine(folder,"library");Directory.CreateDirectory(library);
    var source=new IndexStore(Path.Combine(folder,"index.sqlite"));
    string vectorPath=Path.Combine(folder,"vectors.sqlite"),jobPath=Path.Combine(folder,"jobs.sqlite");
    var vectors=new SemanticStore(vectorPath);var cache=new SemanticEmbeddingCache(vectorPath);
    const string profile="documents-fixture-v1";var inputs=new List<string>();
    float[] Unit(){var v=new float[256];v[0]=1;return v;}
    SemanticDocumentHost Host(Action<SemanticDocumentProgress>? progress=null,Func<CancellationToken,Action,Task>? wait=null,Func<string[],CancellationToken,Task<SemanticDocumentEncoding>>? encode=null,Func<bool>? shouldYield=null,Action<string[]>? observeBatch=null)=>new()
    {
        Budget=new(),Wait=wait??((ct,check)=>{ct.ThrowIfCancellationRequested();check();return Task.CompletedTask;}),
        CheckBudget=ct=>Task.CompletedTask,ObserveBatch=observeBatch??(_=>{}),Progress=progress,ShouldYield=shouldYield??(()=>false),
        Encode=encode??((texts,ct)=>{ct.ThrowIfCancellationRequested();inputs.AddRange(texts);return Task.FromResult(new SemanticDocumentEncoding(new(texts.Select(_=>Unit()).ToArray(),0,0,texts.Length)));})
    };
    async Task<IndexedDocument> Document(string name,string text)
    {
        string file=Path.Combine(library,name);File.WriteAllText(file,text);await source.IndexMetadataAsync([library],null,default);while(await source.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256)>0){}
        return source.Documents().Single(d=>d.Path==file);
    }
    SemanticDocumentProcessor Processor(SemanticJobStore jobs)=>new(source,vectors,jobs,cache,profile,256);

    var strictUtf8=new System.Text.UTF8Encoding(false,true);
    foreach(int boundary in new[]{1343,1599})
    {
        string unicode=new string('a',boundary)+"😀"+new string('b',4000);
        var parts=SemanticMath.Chunks(unicode);
        Check(parts.All(p=>strictUtf8.GetByteCount(p)>0)&&parts[0].Length<=1600,"valid surrogate pairs survive chunk edge and overlap boundary "+boundary);
    }
    Check(SemanticMath.Chunks("😀a",1,0).SequenceEqual(new[]{"😀","a"}),"one-unit chunk configuration still advances over a surrogate pair");
    Check(SemanticMath.Chunks(new string('a',5000)).Select(c=>c.Length).SequenceEqual(new[]{1600,1600,1600,968}),"compact ASCII chunk boundaries and overlap remain bounded");
    string prose=string.Join(" ",Enumerable.Range(0,220).Select(i=>$"palabra{i:D3}"));
    var proseChunks=SemanticMath.Chunks(prose);
    Check(proseChunks.Count>=2&&proseChunks.All(c=>c.Length<=1600)&&!proseChunks[0].EndsWith("palabra",StringComparison.Ordinal),"boundary-aware chunking snaps to word boundaries");
    string denseJson="{"+string.Join(",",Enumerable.Range(0,500).Select(i=>$"\"k{i:D3}\":\"v{i:D3}\""))+"}";
    var jsonChunks=SemanticMath.Chunks(denseJson);
    Check(jsonChunks.Count>=4&&jsonChunks.All(c=>c.Length<=1600&&strictUtf8.GetByteCount(c)<=3600),"dense JSON respects compact char and UTF-8 token-safety limits");
    string cjkDense=new string('中',2000);
    var cjkChunks=SemanticMath.Chunks(cjkDense);
    Check(cjkChunks.Count>=2&&cjkChunks.All(c=>strictUtf8.GetByteCount(c)<=3600),"dense multi-byte text stays bounded under 4088 tokens");

    string xamlPath=Path.Combine(library,"MainWindow.xaml");
    File.WriteAllText(xamlPath,"<Window Title=\"ScoutXAML\"><TextBlock Text=\"Hola\" /></Window>");
    Check(ContentReader.ReadDetailed(xamlPath).Text.Contains("ScoutXAML",StringComparison.Ordinal),"ContentReader extracts .xaml as text");

    string ipynbPath=Path.Combine(library,"notebook.ipynb");
    string bigBase64=new string('A',600_000);
    File.WriteAllText(ipynbPath,$$$"""
    {"cells":[{"cell_type":"markdown","metadata":{"collapsed":true},"attachments":{"x":{"image/png":"{{{bigBase64}}}"}},"source":["# Titulo\n","Notas de celda"]},{"cell_type":"code","execution_count":1,"metadata":{},"outputs":[{"output_type":"display_data","data":{"image/png":"{{{bigBase64}}}"}}],"source":["import math\n","print(math.pi)"]}],"metadata":{},"nbformat":4,"nbformat_minor":5}
    """);
    var ipynbRead=ContentReader.ReadDetailed(ipynbPath);
    Check(ipynbRead.Coverage==ExtractionCoverage.Complete&&ipynbRead.Text.Contains("# Titulo",StringComparison.Ordinal)&&ipynbRead.Text.Contains("print(math.pi)",StringComparison.Ordinal)&&!ipynbRead.Text.Contains("AAAA",StringComparison.Ordinal),"ContentReader strips .ipynb base64 blobs and noisy metadata while keeping code/markdown cells");

    string win1252Path=Path.Combine(library,"legacy-1252.txt");
    System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
    File.WriteAllBytes(win1252Path,System.Text.Encoding.GetEncoding(1252).GetBytes("café € España"));
    Check(ContentReader.ReadDetailed(win1252Path).Text=="café € España","ContentReader falls back to Windows-1252 on BOMless invalid UTF-8");

    string docxPath=Path.Combine(library,"fields-and-deletions.docx");
    using(var docxZip=System.IO.Compression.ZipFile.Open(docxPath,System.IO.Compression.ZipArchiveMode.Create))
    {
        var docEntry=docxZip.CreateEntry("word/document.xml");
        using var sw=new StreamWriter(docEntry.Open(),System.Text.Encoding.UTF8);
        sw.Write("""<?xml version="1.0" encoding="utf-8"?><w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body><w:p><w:r><w:t>Texto </w:t></w:r><w:r><w:instrText>HYPERLINK "http://noise.invalid"</w:instrText></w:r><w:del><w:r><w:delText>borrado</w:delText></w:r></w:del><w:r><w:t>vigente</w:t></w:r></w:p></w:body></w:document>""");
    }
    var docxText=ContentReader.ReadDetailed(docxPath).Text;
    Check(docxText=="Texto vigente","ContentReader skips Word instrText and delText nodes in .docx");

    var codeDoc=await Document("Sample.cs","namespace A {\npublic class B {\n"+string.Concat(Enumerable.Range(0,80).Select(i=>$"public void M{i}() {{ int x = {i}; }}\n"))+"}\n}\n");
    Check(vectors.InputTitle(codeDoc,"model|ipc-b11671-v2")=="Sample.cs"&&vectors.InputTitle(codeDoc,"model|ipc-b11671-v1")=="document","InputTitle uses doc.Title for v2 while retaining legacy v1 compatibility");
    using(var jobs=new SemanticJobStore(jobPath))
    {
        inputs.Clear();
        var codeProcessor=new SemanticDocumentProcessor(source,vectors,jobs,cache,"model|ipc-b11671-v2",256);
        var codeRes=await codeProcessor.ProcessAsync(codeDoc,source.DocumentBodySnapshot(codeDoc),new(),Host(),default);
        Check(codeRes.State==SemanticDocumentState.Committed&&inputs.Count>=2&&inputs[0].StartsWith("title: Sample.cs | text: ",StringComparison.Ordinal)&&inputs[1].Contains("// context:",StringComparison.Ordinal),"CodeEvidence.Chunks and doc.Title InputTitle run end-to-end regardless of |ipc-b11671-v1");
    }
    Check(SemanticInputPlan.ForText("ab",new[]{"c"}).InputDigest!=SemanticInputPlan.ForText("a",new[]{"bc"}).InputDigest,"input plan hash uses length framing rather than ambiguous concatenation");

    var small=await Document("short.txt","documento corto para comprobar publicación durable");
    using(var jobs=new SemanticJobStore(jobPath))
    {
        var result=await Processor(jobs).ProcessAsync(small,source.DocumentBodySnapshot(small),new(),Host(),default);
        Check(result.State==SemanticDocumentState.Committed&&vectors.Current(small,profile),"headless document processor publishes a current document");
        var stages=jobs.Stages(jobs.Enqueue(small,profile));
        Check(stages.Count==3&&stages.All(s=>s.State=="completed"),"all durable stages complete only after publication");
        Check(stages[0].Dependency is null&&stages[1].Dependency==stages[0].Id&&stages[2].Dependency==stages[1].Id,"durable graph encodes ordered dependencies under the document job");
        Check(jobs.InputPlan(jobs.Enqueue(small,profile)) is {Transform:"text-chunks-v2-utf16-safe",Inputs:1},"prepared input plan is durable and identifies its transform");
    }
    using(var jobs=new SemanticJobStore(jobPath))Check(jobs.Stages(jobs.Enqueue(small,profile)).All(s=>s.State=="completed"),"stage graph survives reopening the database");

    string longBody=string.Join(" ",Enumerable.Range(0,18000).Select(i=>$"fragment-{i:D5}"));
    var large=await Document("long.txt",longBody);longBody=source.DocumentBodySnapshot(large)!;var chunks=SemanticMath.Chunks(longBody);
    using(var jobs=new SemanticJobStore(jobPath))
    {
        inputs.Clear();var first=await Processor(jobs).ProcessAsync(large,longBody,new(),Host(),default);
        Check(first is {State:SemanticDocumentState.Partial,Completed:30}&&!vectors.Current(large,profile),"initial document slice saves thirty chunks without searchable publication");
        Check(vectors.PendingVerified(large,profile,256,chunks,large.Title).Count==30,"all initial checkpoints carry exact input proofs");
        var stages=jobs.Stages(jobs.Enqueue(large,profile));
        Check(stages[0].State=="completed"&&stages[1].State=="pending"&&stages[1].Checkpoint==30&&stages[2].State=="pending","yield retains confirmed process progress and a pending publish dependency");
    }
    using(var jobs=new SemanticJobStore(jobPath))
    {
        inputs.Clear();var resumed=await Processor(jobs).ProcessAsync(large,longBody,new(Continuing:true),Host(),default);
        Check(resumed.State==SemanticDocumentState.Committed&&vectors.Current(large,profile),"restart resumes and publishes the complete long document");
        Check(inputs.Count==chunks.Count-30&&inputs[0]=="title: "+large.Title+" | text: "+chunks[30],"restart encodes only missing exact inputs in their original order");
        Check(vectors.PendingCount([large],profile,256)==0&&jobs.Stages(jobs.Enqueue(large,profile)).All(s=>s.State=="completed"),"full publication removes pending vectors and completes the graph");
    }

    var untrusted=await Document("proof.txt",new string('x',16000));var proofBody=source.DocumentBodySnapshot(untrusted)!;var proofChunks=SemanticMath.Chunks(proofBody);
    vectors.SavePending(untrusted,profile,0,[Unit()],256,["wrong chunk"],untrusted.Title);
    vectors.SavePending(untrusted,profile,1,[Unit()],256);
    vectors.SavePending(untrusted,profile,2,[Unit()],256,[proofChunks[2]],"wrong title");
    vectors.SavePending(untrusted,profile,3,[Unit()],256,[proofChunks[3]],untrusted.Title);
    using(var db=new SqliteConnection($"Data Source={vectorPath}"))
    {db.Open();using var c=db.CreateCommand();c.CommandText="UPDATE semantic_pending SET vector=zeroblob(1024) WHERE path=$p AND ordinal=3";c.Parameters.AddWithValue("$p",untrusted.Path);c.ExecuteNonQuery();}
    Check(vectors.PendingVerified(untrusted,profile,256,proofChunks,untrusted.Title).Count==0,"wrong text, proofless, wrong title and corrupt vector checkpoints are excluded");
    using(var jobs=new SemanticJobStore(jobPath))
    {
        inputs.Clear();var result=await Processor(jobs).ProcessAsync(untrusted,proofBody,new(),Host(),default);
        Check(result.State==SemanticDocumentState.Committed&&inputs.Contains("title: "+untrusted.Title+" | text: "+proofChunks[0]),"untrusted ordinal zero is recomputed before publication");
    }

    var interrupted=await Document("cancelled.txt",string.Join(" ",Enumerable.Range(0,6000).Select(i=>$"cancel-{i:D5}")));var interruptedBody=source.DocumentBodySnapshot(interrupted)!;
    using(var jobs=new SemanticJobStore(jobPath))
    using(var cancel=new CancellationTokenSource())
    {
        int turns=0;
        var host=Host(wait:async(ct,check)=>
        {
            check();if(++turns==2)
            {
                var wait=Stopwatch.StartNew();
                while(vectors.PendingCount([interrupted],profile,256)==0){check();if(wait.Elapsed>TimeSpan.FromSeconds(10))throw new TimeoutException("checkpoint");await Task.Delay(5);}
                cancel.Cancel();
            }
            ct.ThrowIfCancellationRequested();
        });
        await Reject<OperationCanceledException>(()=>Processor(jobs).ProcessAsync(interrupted,interruptedBody,new(),host,cancel.Token),"cancellation is observed after draining the in-flight checkpoint");
        Check(vectors.PendingCount([interrupted],profile,256)>0&&!vectors.Current(interrupted,profile),"cancellation preserves saved fragments without exposing a partial document");
        var stages=jobs.Stages(jobs.Enqueue(interrupted,profile));Check(stages[1].State=="pending"&&stages[2].State=="pending","cancelled execution releases stages for immediate retry");
        var resumed=await Processor(jobs).ProcessAsync(interrupted,interruptedBody,new(Continuing:true),Host(),default);
        Check(resumed.State==SemanticDocumentState.Committed,"cancelled lease is immediately resumable after asynchronous cleanup");
    }

    // An edited file keeps most of its chunks; their stored vectors are reused in runs
    // of up to 64 without reaching the backend. Those runs were validated as an encode
    // request (16 inputs, 64 KiB), so every edited source file of more than 16 unchanged
    // chunks failed with "El lote excede el presupuesto de payloads".
    string reusedBody=string.Join(" ",Enumerable.Range(0,9000).Select(i=>$"segmento-{i:D5}"));
    var reusedDoc=await Document("reused.txt",reusedBody);
    var payloadBudget=new SemanticResourceBudget();
    void Validate(string[] texts)=>payloadBudget.ValidateBatch(texts,256,out _,out _);
    using(var jobs=new SemanticJobStore(jobPath))
    {
        var first=await Processor(jobs).ProcessAsync(reusedDoc,source.DocumentBodySnapshot(reusedDoc),new(Continuing:true),Host(observeBatch:Validate),default);
        var appended=await Document("reused.txt",reusedBody+" cola nueva añadida al final del archivo");
        inputs.Clear();
        var again=await Processor(jobs).ProcessAsync(appended,source.DocumentBodySnapshot(appended),new(Continuing:true),Host(observeBatch:Validate),default);
        Check(first.State==SemanticDocumentState.Committed&&SemanticMath.Chunks(reusedBody).Count>MaxReuseRun()
            &&again.State==SemanticDocumentState.Committed&&vectors.Current(appended,profile)&&inputs.Count<=2,
            $"an edited document reuses more unchanged chunks than one encode batch without failing the payload budget ({first.State}, {again.State}, {SemanticMath.Chunks(reusedBody).Count} chunks, {inputs.Count} encoded)");
    }
    static int MaxReuseRun()=>SemanticResourceBudget.MaxBatchInputs;

    var edited=await Document("edited.txt","source before edit");var editedBody=source.DocumentBodySnapshot(edited)!;
    using(var jobs=new SemanticJobStore(jobPath))
    {
        var host=Host(encode:async(texts,ct)=>
        {
            File.WriteAllText(edited.Path,"new source which must invalidate an in-flight old embedding");await source.UpdatePathsAsync([edited.Path],[library],ct);
            return new(new(texts.Select(_=>Unit()).ToArray(),0,0,texts.Length));
        });
        var result=await Processor(jobs).ProcessAsync(edited,editedBody,new(),host,default);
        Check(result.State==SemanticDocumentState.Changed&&!vectors.Current(edited,profile),"editing a document during inference prevents stale publication");
    }
    using(var jobs=new SemanticJobStore(jobPath))
    {
        var changed=await Processor(jobs).ProcessAsync(edited,editedBody,new(),Host(),default);
        Check(changed.State==SemanticDocumentState.Changed,"an edit before input preparation is deferred without aborting the whole pass");
        var next=await Document("after-edit.txt","next healthy document");
        var result=await Processor(jobs).ProcessAsync(next,source.DocumentBodySnapshot(next),new(),Host(),default);
        Check(result.State==SemanticDocumentState.Committed,"a healthy document still publishes after a stale snapshot is deferred");
    }

    var failed=await Document("failure.txt","document for backend failure");
    using(var jobs=new SemanticJobStore(jobPath))
    {
        await Reject<IOException>(()=>Processor(jobs).ProcessAsync(failed,source.DocumentBodySnapshot(failed),new(),Host(encode:(_,_)=>throw new IOException("backend fixture failure")),default),"backend failure remains visible to the coordinator");
        Check(jobs.Claim(jobs.Enqueue(failed,profile)) is not null,"backend failure does not strand the durable lease");
    }
    var rematerialized=await Document("rematerialize.txt","unique sidecar loss fixture for durable ownership");
    using(var jobs=new SemanticJobStore(jobPath))
    {
        var body=source.DocumentBodySnapshot(rematerialized)!;
        var first=await Processor(jobs).ProcessAsync(rematerialized,body,new(),Host(),default);
        Check(first.State==SemanticDocumentState.Committed,"materialization fixture publishes before sidecar loss");
        var withoutRematerialized=new IndexStore(Path.Combine(folder,"without-rematerialized.sqlite"));
        withoutRematerialized.ConfigureAccess([library],[rematerialized.Path]);
        await withoutRematerialized.IndexMetadataAsync([library],null,default);
        await vectors.ReconcileAsync(withoutRematerialized);
        Check(!vectors.Current(rematerialized,profile),"sidecar-loss fixture retains source while removing its vectors");
        bool owned=false;
        var host=Host(encode:(texts,ct)=>
        {
            using var db=new SqliteConnection("Data Source="+source.WorkGraphPath);db.Open();using var command=db.CreateCommand();
            command.CommandText="SELECT count(*) FROM work_node n JOIN work_source s ON s.source=n.source WHERE s.path=$path AND n.stage='embedding' AND n.state='running'";
            command.Parameters.AddWithValue("$path",rematerialized.Path);owned=Convert.ToInt32(command.ExecuteScalar())==1;
            return Task.FromResult(new SemanticDocumentEncoding(new(texts.Select(_=>Unit()).ToArray(),0,0,texts.Length)));
        });
        var repaired=await Processor(jobs).ProcessAsync(rematerialized,body,new(),host,default);
        Check(repaired.State==SemanticDocumentState.Committed&&vectors.Current(rematerialized,profile)&&owned,
            "missing materialization reopens its completed graph boundary and recomputes under a fenced owner");
        var graph=new DurableWorkGraph(source.WorkGraphPath);
        Check(graph.CostEstimate("text/embedding") is {Milliseconds:>=0,MemoryBytes:>0,ReadBytes:0},
            "completed work learns elapsed execution and bounded payload without inventing physical I/O");
        using(var db=new SqliteConnection("Data Source="+source.WorkGraphPath))
        {
            db.Open();using var command=db.CreateCommand();
            command.CommandText="UPDATE work_node SET state='ready' WHERE stage='publish' AND source IN (SELECT source FROM work_source WHERE path=$path)";
            command.Parameters.AddWithValue("$path",rematerialized.Path);command.ExecuteNonQuery();
        }
        SemanticDocumentProcessor.ReconcilePublished(source,vectors,profile,default);
        Check(!graph.PendingBindings(profile).Any(binding=>binding.Document.Path==rematerialized.Path),
            "committed sidecar reconciles an interrupted publication receipt after coordinator recreation");
    }
    var quantum = await Document("quantum.txt", longBody);
    var quantumBody = source.DocumentBodySnapshot(quantum)!;
    var quantumChunks = SemanticMath.Chunks(quantumBody);
    using (var jobs = new SemanticJobStore(jobPath))
    {
        var processor = Processor(jobs);
        var graph = new DurableWorkGraph(source.WorkGraphPath);
        string planned = processor.PreparePlan(quantum, quantumBody, new(BoundedQuantum: true, InitialBudget: 5), new(), graph);
        var dispatcher = new DurableWorkDispatcher(graph);
        dispatcher.Register(planned, WorkDispatchRoute.Text);
        var selected = dispatcher.Next(ResourceGovernor.Process.WorkBudget);
        Check(selected is { Route: WorkDispatchRoute.Text } && selected.Work.Binding!.Document.Path == quantum.Path,
            "durable dispatcher selects a production document plan before its processor claims a stage");
        inputs.Clear();
        var first = await processor.ProcessAsync(quantum, quantumBody, new(BoundedQuantum: true, InitialBudget: 5), Host(), default);
        Check(first is { State: SemanticDocumentState.Partial, Completed: 5 } && inputs.Count == 5,
            "dispatcher text quantum checkpoints exactly its bounded new inputs");
        dispatcher.Yield(planned);
    }
    using (var jobs = new SemanticJobStore(jobPath))
    {
        inputs.Clear(); int advanced = 0;
        var resumed = await Processor(jobs).ProcessAsync(quantum, quantumBody,
            new(Continuing: true, BoundedQuantum: true, InitialBudget: 5), Host(p => advanced = p.Advanced), default);
        Check(resumed is { State: SemanticDocumentState.Partial, Completed: 10 } && inputs.Count == 5,
            "coordinator recreation retains bounded continuation instead of monopolizing the rest of a document");
        Check(advanced == 5 && vectors.PendingVerified(quantum, profile, 256, quantumChunks, quantum.Title).Count == 10,
            "restored chunks do not inflate progress across repeated dispatch turns");
    }
    var sparse = await Document("quantum-sparse.txt", longBody);
    var sparseBody = source.DocumentBodySnapshot(sparse)!;
    var sparseChunks = SemanticMath.Chunks(sparseBody);
    for (int ordinal = 8; ordinal < 13; ordinal++)
        vectors.SavePending(sparse, profile, ordinal, [Unit()], 256, [sparseChunks[ordinal]], sparse.Title);
    using (var jobs = new SemanticJobStore(jobPath))
    {
        inputs.Clear();
        var result = await Processor(jobs).ProcessAsync(sparse, sparseBody,
            new(Continuing: true, BoundedQuantum: true, InitialBudget: 3), Host(), default);
        Check(result is { State: SemanticDocumentState.Partial, Completed: 3 } && inputs.Count == 3,
            "sparse recovery proofs cannot enlarge a three-input dispatch quantum");
        Check(vectors.PendingVerified(sparse, profile, 256, sparseChunks, sparse.Title).Count == 8,
            "bounded sparse recovery preserves higher valid checkpoints and adds only the allowed inputs");
    }
    using (var jobs = new SemanticJobStore(jobPath))
    {
        var processor = Processor(jobs); var graph = new DurableWorkGraph(source.WorkGraphPath);
        string? body = source.DocumentBodySnapshot(small);
        string planned = processor.PreparePlan(small, body, new(), new(), graph);
        graph.InvalidateMaterialization(planned + "/embedding");
        string receiptKey=jobs.Enqueue(small,profile,rebuildMissing:true);var receiptLease=jobs.Claim(receiptKey)!;
        jobs.Retry(receiptLease,"sidecar published before crash",TimeSpan.FromMinutes(30));
        inputs.Clear();
        var recovered = await processor.ProcessAsync(small, body, new(BoundedQuantum: true), Host(), default);
        Check(jobs.Stages(receiptKey).All(s=>s.State=="completed"),"production text fast path repairs a delayed job receipt from existing vectors");
        jobs.Enqueue(small,profile,rebuildMissing:true);receiptLease=jobs.Claim(receiptKey)!;jobs.Retry(receiptLease,"second crash",TimeSpan.FromMinutes(30));
        SemanticDocumentProcessor.ReconcilePublished(source,vectors,profile,default,jobs);
        Check(jobs.Stages(receiptKey).All(s=>s.State=="completed"),"bounded production text recovery sweep also reconciles its job receipt");
        Check(recovered.State == SemanticDocumentState.Committed && inputs.Count == 0 && graph.Completed(planned + "/publish"),
            "late dispatcher selection reconciles a committed sidecar without reopening inference");
        long OwnerCount()
        {
            using var db = new SqliteConnection("Data Source=" + source.WorkGraphPath); db.Open();
            using var command = db.CreateCommand(); command.CommandText = "SELECT count(*) FROM work_owner";
            return Convert.ToInt64(command.ExecuteScalar());
        }
        long before = OwnerCount();
        for (int i = 0; i < 5; i++) processor.PreparePlan(quantum, quantumBody, new(), new(), graph);
        Check(OwnerCount() == before, "shared planning graph does not create another process owner per candidate");
    }
    var fairTextA = await Document("fair-a.txt", longBody);
    var fairTextB = await Document("fair-b.txt", longBody);
    var fairMedia = await Document("fair-media.txt", "media scheduling fixture uses a real catalog binding");
    using (var jobs = new SemanticJobStore(jobPath))
    {
        var graph = new DurableWorkGraph(source.WorkGraphPath);
        var dispatcher = new DurableWorkDispatcher(graph); var processor = Processor(jobs);
        var quantumOptions = new SemanticDocumentOptions(BoundedQuantum: true, InitialBudget: 1);
        string firstSource = processor.PreparePlan(fairTextA, source.DocumentBodySnapshot(fairTextA), quantumOptions, new(), graph);
        string secondSource = processor.PreparePlan(fairTextB, source.DocumentBodySnapshot(fairTextB), quantumOptions, new(), graph);
        string mediaSource = DerivedWorkSession.Prepare(source, fairMedia, profile + "|media-fixture", graph: graph);
        dispatcher.Register(firstSource, WorkDispatchRoute.Text); dispatcher.Register(secondSource, WorkDispatchRoute.Text);
        dispatcher.Register(mediaSource, WorkDispatchRoute.Media);
        foreach (string stage in new[] { "observe", "verify" })
        {
            var lease = graph.ClaimScheduled(mediaSource + "/" + stage, ResourceGovernor.Process.WorkBudget)!;
            graph.Complete(lease, "media-stage-fixture", () => true);
        }
        await processor.ProcessAsync(fairTextA, source.DocumentBodySnapshot(fairTextA), quantumOptions, Host(), default);
        dispatcher.Yield(firstSource);
        await processor.ProcessAsync(fairTextB, source.DocumentBodySnapshot(fairTextB), quantumOptions, Host(), default);
        dispatcher.Yield(secondSource);
        var selected = dispatcher.Next(ResourceGovernor.Process.WorkBudget);
        Check(selected is { Route: WorkDispatchRoute.Media, Work.Stage: "media" },
            "production media continuation competes with text quanta at the same priority after two text turns");
        // A fresh document must not hide the already-started media unit behind an
        // inflated observe/verify priority when a unit executes several stages.
        string fresh = processor.PreparePlan(quantum, quantumBody, quantumOptions, new(), graph);
        dispatcher.Register(fresh, WorkDispatchRoute.Text);
        Check(dispatcher.Next(ResourceGovernor.Process.WorkBudget)?.Route == WorkDispatchRoute.Media,
            "metadata entry priority does not bypass the cross-route burst policy");
    }
    var timeoutDocument = await Document("local-timeout.txt", "model timeout does not cancel independent sources");
    using (var jobs = new SemanticJobStore(jobPath))
    {
        await Reject<OperationCanceledException>(() => Processor(jobs).ProcessAsync(timeoutDocument,
            source.DocumentBodySnapshot(timeoutDocument), new(BoundedQuantum: true),
            Host(encode: (_, _) => throw new OperationCanceledException("internal model deadline")), default),
            "model-local cancellation remains a source failure for the dispatcher's failure boundary");
        var healthy = await Document("after-local-timeout.txt", "healthy dispatch after an unrelated timeout");
        var result = await Processor(jobs).ProcessAsync(healthy, source.DocumentBodySnapshot(healthy),
            new(BoundedQuantum: true), Host(), default);
        Check(result.State == SemanticDocumentState.Committed,
            "a failed unit releases its leases so another source can publish after a model-local timeout");
    }
    var pausedDocument=await Document("paused-quantum.txt",string.Join(" ",Enumerable.Range(0,900).Select(i=>"pause-"+i)));
    var pausedBody=source.DocumentBodySnapshot(pausedDocument)!;
    using(var jobs=new SemanticJobStore(jobPath))
    {
        var processor=Processor(jobs);inputs.Clear();
        var paused=await processor.ProcessAsync(pausedDocument,pausedBody,new(BoundedQuantum:true),Host(shouldYield:()=>true),default);
        Check(paused is {State:SemanticDocumentState.Partial,Completed:0}&&inputs.Count==0,"cooperative pause yields the quantum without invoking the model");
        string group=processor.PreparePlan(pausedDocument,pausedBody,new(),new());
        var graph=new DurableWorkGraph(source.WorkGraphPath);
        Check(graph.ClaimScheduled(group+"/embedding",ResourceGovernor.Process.WorkBudget) is {} released&&Release(released,graph),"paused quantum releases its actual graph reservation for other domains");
        var resumed=await processor.ProcessAsync(pausedDocument,pausedBody,new(Continuing:true),Host(),default);
        Check(resumed.State==SemanticDocumentState.Committed&&vectors.Current(pausedDocument,profile),"paused source resumes and publishes under the same immutable profile");
    }
    var cachedOnly=await Document("cache-only.txt","cache-only document skips redundant cache writes");
    var cachedOnlyBody=source.DocumentBodySnapshot(cachedOnly)!;
    string cachedInput="title: "+cachedOnly.Title+" | text: "+SemanticMath.Chunks(cachedOnlyBody)[0];
    cache.Put(profile,256,[cachedInput],[Unit()],default);
    long cacheClockBefore;
    using(var db=new SqliteConnection("Data Source="+vectorPath))
    {
        db.Open();using var cmd=db.CreateCommand();
        cmd.CommandText="SELECT clock FROM semantic_embedding_cache_state WHERE id=1";
        cacheClockBefore=Convert.ToInt64(cmd.ExecuteScalar());
    }
    long cacheWritesBefore=cache.Writes;
    using(var jobs=new SemanticJobStore(jobPath))
    {
        var processor=Processor(jobs);
        var graph=new DurableWorkGraph(source.WorkGraphPath);
        string src=processor.PreparePlan(cachedOnly,cachedOnlyBody,new(BoundedQuantum:true),new(),graph);
        var dispatcher=new DurableWorkDispatcher(graph);
        dispatcher.Register(src,WorkDispatchRoute.Text);
        var executor=new TextUnitExecutor(source,processor,graph);
        int backendCalls=0;
        var host=Host(encode:async(texts,ct)=>new(await SemanticBatchEncoder.EncodeAsync(cache,profile,256,texts,(missing,_)=>{backendCalls+=missing.Length;return Task.FromResult(missing.Select(_=>Unit()).ToArray());},ct)));
        var outcome=await executor.RunAsync(dispatcher.NextForDispatch(ResourceGovernor.Process.WorkBudget)!,false,new(BoundedQuantum:true),host,default);
        long cacheClockAfter;
        using(var db=new SqliteConnection("Data Source="+vectorPath))
        {
            db.Open();using var cmd=db.CreateCommand();
            cmd.CommandText="SELECT clock FROM semantic_embedding_cache_state WHERE id=1";
            cacheClockAfter=Convert.ToInt64(cmd.ExecuteScalar());
        }
        Check(outcome.Outcome.State==WorkUnitState.Committed&&vectors.Current(cachedOnly,profile)&&backendCalls==0
            &&cache.Writes==cacheWritesBefore&&cacheClockAfter==cacheClockBefore,
            "TextUnitExecutor reuses prepared plan and ProcessCoreAsync skips cache.Put when EncodedInputs is zero");
    }
    string large180Body=string.Join(" ",Enumerable.Range(0,22000).Select(i=>$"largo-{i:D5}"));
    var large180=await Document("large-180.txt",large180Body);
    large180Body=source.DocumentBodySnapshot(large180)!;
    var large180Chunks=SemanticMath.Chunks(large180Body);
    using(var jobs=new SemanticJobStore(jobPath))
    {
        inputs.Clear();
        var part=await Processor(jobs).ProcessAsync(large180,large180Body,new(BoundedQuantum:true,InitialBudget:70),Host(),default);
        Check(large180Chunks.Count>140&&part is {State:SemanticDocumentState.Partial,Completed:70}
            &&vectors.PendingVerified(large180,profile,256,large180Chunks,large180.Title).Count==70,
            $"large document (>64 chunks) flushes buffered partial checkpoints cleanly ({part.Completed}/{large180Chunks.Count})");
        var done=await Processor(jobs).ProcessAsync(large180,large180Body,new(Continuing:true),Host(),default);
        Check(done.State==SemanticDocumentState.Committed&&vectors.Current(large180,profile)&&vectors.PendingCount([large180],profile,256)==0,
            "large document (>64 chunks) resumes from buffered checkpoint and commits cleanly");
    }
    var bulkReuseDoc=await Document("bulk-reuse.txt",string.Join(" ",Enumerable.Range(0,320).Select(i=>$"reuse-{i:D3}")));
    var bulkReuseBody1=source.DocumentBodySnapshot(bulkReuseDoc)!;
    var bulkReuseChunks1=SemanticMath.Chunks(bulkReuseBody1);
    Check(bulkReuseChunks1.Count>=2,$"bulk reuse fixture produces multiple chunks ({bulkReuseChunks1.Count})");
    vectors.Put(bulkReuseDoc,profile,bulkReuseChunks1,bulkReuseChunks1.Select(_=>Unit()).ToArray(),256,bulkReuseDoc.Title);
    var bulkReuseBody2=bulkReuseBody1.Replace("reuse-319","changed-319",StringComparison.Ordinal);
    File.WriteAllText(bulkReuseDoc.Path,bulkReuseBody2);
    File.SetLastWriteTimeUtc(bulkReuseDoc.Path,DateTime.UtcNow.AddSeconds(5));
    await source.UpdatePathsAsync([bulkReuseDoc.Path],[folder]);
    while(await source.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256)>0){}
    var bulkReuseUpdated=source.Documents().First(d=>string.Equals(d.Path,bulkReuseDoc.Path,StringComparison.OrdinalIgnoreCase));
    var bulkReuseUpdatedBody=source.DocumentBodySnapshot(bulkReuseUpdated)!;
    using(var jobs=new SemanticJobStore(jobPath))
    {
        var bulkGraph=new DurableWorkGraph(source.WorkGraphPath);
        await using var committer=new SemanticEpochCommitter(source,vectors,jobs,cache,bulkGraph);
        var processor=Processor(jobs);
        string src=processor.PreparePlan(bulkReuseUpdated,bulkReuseUpdatedBody,new(BoundedQuantum:true),new(),bulkGraph);
        int encodedInputs=0;
        var host=Host(encode:(texts,_)=>{encodedInputs+=texts.Length;return Task.FromResult(new SemanticDocumentEncoding(new(texts.Select(_=>Unit()).ToArray(),texts.Length,0,0)));});
        var res=await processor.ProcessAsync(bulkReuseUpdated,bulkReuseUpdatedBody,new(EpochCommitter:committer),host,default);
        await committer.FlushAsync();
        Check(res.State==SemanticDocumentState.Committed&&encodedInputs==1&&vectors.Current(bulkReuseUpdated,profile),
            $"ProcessBulkEpochAsync reuses unchanged chunks and encodes only modified chunks (encoded={encodedInputs})");
    }
    static bool Release(WorkLease lease,DurableWorkGraph graph){graph.Yield(lease,"fixture",TimeSpan.Zero);return true;}
    Console.WriteLine($"{checks} document pipeline checks passed");
}
finally{SqliteConnection.ClearAllPools();Directory.Delete(folder,true);}
