using Scout.Core;

int checks = 0;
void Check(bool pass, string name) { if (!pass) throw new Exception(name); checks++; Console.WriteLine("PASS " + name); }
async Task Cancelled(Task task, string name)
{
    bool cancelled = false;
    try { await task.WaitAsync(TimeSpan.FromSeconds(5)); } catch (OperationCanceledException) { cancelled = true; }
    Check(cancelled, name);
}
TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
Hit H(string name, string preview = "") => new(name + ".txt", "C:/fixture/" + name + ".txt", "fixture", preview, "Archivo");
SearchDocumentRequest Request(string query = "control de recursos", bool background = false) => new(query, "fixture", SearchQuery.Parse(query), background);
SearchDocumentOptions Options(bool semantic = true, bool launcher = false) => new(semantic, launcher, TimeSpan.Zero);

{
    var prose = Request("control");
    var code = prose with { Filter = SearchQuery.Parse("code: control") };
    Check(code.EmbeddingKind == "code" && prose.EmbeddingKind == "query" && code.QueryVectorKey("verified") != prose.QueryVectorKey("verified"),
        "identical text under code and prose intents cannot reuse an incompatible query vector");
    Check(prose.QueryVectorKey("profile-a") != prose.QueryVectorKey("profile-b")
        && prose.QueryVectorKey("verified") == (prose with { Root = "another root" }).QueryVectorKey("verified"),
        "query-vector cache isolates model profiles while eligibility filters do not trigger redundant encoding");
}

using (var coordinator = new SearchCoordinator())
{
    using var old = coordinator.Begin(); long first = old.Revision;
    int shown = 0;
    Check(old.TryPublish(SearchPublicationStage.Names, () => shown++), "current generation can publish name results");
    coordinator.Invalidate();
    Check(old.Token.IsCancellationRequested && !old.IsCurrent && !old.TryPublish(SearchPublicationStage.Complete, () => shown++),
        "input invalidates and cancels the old generation before debounce starts its replacement");
    using var next = coordinator.Begin();
    Check(next.Revision > first && next.IsCurrent && !next.Token.IsCancellationRequested, "replacement owns an independent uncancelled lifetime");
    Check(next.TryPublish(SearchPublicationStage.Lexical, () => shown++)
        && !next.TryPublish(SearchPublicationStage.LexicalFirst, () => shown++), "delayed phrase callback cannot overwrite a full lexical view");
    Check(next.TryPublish(SearchPublicationStage.Complete, () => shown++)
        && !next.TryPublish(SearchPublicationStage.SemanticText, () => shown++), "queued enrichment cannot overwrite final publication");
    next.Complete(SearchOutcome.Completed); next.Complete(SearchOutcome.Failed); old.Complete(SearchOutcome.Cancelled);
    Check(coordinator.Snapshot is { Active: 0, Completed: 1, Cancelled: 1, Failed: 0 } && shown == 3,
        "completion is idempotent and diagnostics retain counts without query text");
}

using (var coordinator = new SearchCoordinator())
{
    using var active = coordinator.Begin();
    long concurrentRevision = -1;
    bool published = active.TryPublish(SearchPublicationStage.Complete, () =>
    {
        concurrentRevision = Task.Run(() => coordinator.Invalidate()).WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
    });
    Check(published && concurrentRevision > active.Revision,
        "Publish releases coordinator lock before invoking UI callbacks so Invalidate never deadlocks");
}

using (var coordinator = new SearchCoordinator())
{
    using var old = coordinator.Begin();
    using var registration = old.Token.Register(() => throw new InvalidOperationException("old callback fixture"));
    using var next = coordinator.Begin();
    Check(next.IsCurrent && old.Token.IsCancellationRequested && coordinator.Snapshot.CancellationFaults == 1,
        "an old cancellation callback failure is observable without orphaning the new query");
}

using (var coordinator = new SearchCoordinator())
{
    using var session = coordinator.Begin();
    Hit name = H("control"), phrase = H("phrase", "control de recursos") with { PhraseMatch = true }, meaning = H("semantic", "control de recursos");
    var stages = new List<SearchPublicationStage>(); var snapshots = new List<SearchDocumentSnapshot>();
    var source = new Sources
    {
        Names = (_, _) => Task.FromResult<IReadOnlyList<Hit>>([name]),
        Lexical = (_, ready, _) => { ready([phrase]); return Task.FromResult<IReadOnlyList<Hit>>([phrase, name]); },
        Semantic = (_, ready, _) => { ready([new(meaning, 1)]); return Task.FromResult<IReadOnlyList<SemanticHit>>([new(meaning, 1)]); }
    };
    var request = Request();
    var result = await coordinator.SearchDocumentsAsync(session, request, source, Options(), snapshot =>
    {
        session.TryPublish(snapshot.Stage, () => { stages.Add(snapshot.Stage); snapshots.Add(snapshot); });
    });
    Check(stages.SequenceEqual(new[] { SearchPublicationStage.Names, SearchPublicationStage.LexicalFirst,
        SearchPublicationStage.Lexical, SearchPublicationStage.SemanticText, SearchPublicationStage.Semantic }),
        "pipeline publishes names, phrase, full lexical, semantic text and final meaning progressively");
    Check(result.Semantic && result.SemanticError is null && result.Documents.SequenceEqual(
        HybridSearch.Fuse(request.Query, [phrase, name], [name], [new(meaning, 1)]).Select(h => h.Hit)),
        "extraction preserves the existing fusion, evidence, ranks and result order");
    Check(source.Requests.All(value => ReferenceEquals(value.Filter, request.Filter)) && source.Requests.All(value => value.Root == "fixture"),
        "all sources receive one captured query/filter/root instead of rereading live UI state");
    Check(snapshots[0].Documents.Count == 1 && snapshots[0].Documents[0] == name,
        "a later phase cannot mutate a previously published document snapshot");
    session.Complete(SearchOutcome.Completed);
}

foreach (var (request, options, expected) in new[] {
    (Request(background: true), Options(), false), (Request("cua"), Options(), false),
    (Request("control"), Options(launcher: true), false), (Request(), Options(semantic: false), false),
    (Request(), Options(launcher: true), true) })
{
    using var coordinator = new SearchCoordinator(); using var session = coordinator.Begin(); int calls = 0, progress = 0;
    var source = new Sources { Semantic = (_, _, _) => { calls++; return Task.FromResult<IReadOnlyList<SemanticHit>>([]); } };
    await coordinator.SearchDocumentsAsync(session, request, source, options, _ => progress++);
    Check((calls > 0) == expected, "semantic admission preserves background/short-input/launcher/phrase policy: " + request.Query + "/" + request.Background + "/" + options.SemanticEnabled + "/" + options.LauncherMatched);
    if (request.Background) Check(progress == 0, "background refresh does not replace the visible view with partial phases");
    session.Complete(SearchOutcome.Completed);
}

using (var coordinator = new SearchCoordinator())
{
    using var session = coordinator.Begin(); var lexical = H("text", "local evidence");
    var source = new Sources
    {
        Lexical = (_, _, _) => Task.FromResult<IReadOnlyList<Hit>>([lexical]),
        Semantic = (_, _, _) => throw new IOException("model fixture unavailable")
    };
    var result = await coordinator.SearchDocumentsAsync(session, Request(), source, Options(), _ => { });
    Check(result.Documents.Single() == lexical && !result.Semantic && result.SemanticError is IOException,
        "unavailable model preserves useful lexical results and returns a separate concrete cause");
    session.Complete(SearchOutcome.Completed);
    using var next = coordinator.Begin();
    var proof = H("semantic-proof", "verified semantic text");
    source.Semantic = (_, ready, _) => { ready([new(proof, 1)]); throw new IOException("media fixture unavailable"); };
    result = await coordinator.SearchDocumentsAsync(next, Request(), source, Options(), _ => { });
    Check(result.Semantic && result.SemanticError is IOException && result.Documents.Any(hit => hit.Path == proof.Path),
        "failure after semantic text does not erase evidence already obtained before media retrieval");
    next.Complete(SearchOutcome.Completed);
}

using (var coordinator = new SearchCoordinator())
{
    using var session = coordinator.Begin(); var local = H("local-deadline", "local evidence");
    var source = new Sources
    {
        Lexical = (_, _, _) => Task.FromResult<IReadOnlyList<Hit>>([local]),
        Semantic = (_, _, _) => throw new OperationCanceledException("independent model deadline fixture")
    };
    var result = await coordinator.SearchDocumentsAsync(session, Request(), source, Options(), _ => { });
    Check(session.IsCurrent && !session.Token.IsCancellationRequested && result.Documents.Single() == local
        && result.SemanticError is OperationCanceledException,
        "a model's independent cancellation/deadline preserves lexical results and exposes its cause");
    session.Complete(SearchOutcome.Completed);
}

// The callback starts before source completion but finishes enumerating only
// after the final semantic result has been computed. It must not erase media.
using (var coordinator = new SearchCoordinator())
{
    using var session = coordinator.Begin(); var entered = Signal(); using var release = new ManualResetEventSlim();
    var text = new SemanticHit(H("semantic-text"), 1);
    var media = new SemanticHit(H("semantic-media") with { Media = new("image_visual", 0, 0) }, 1);
    Task? callback = null; bool callbackDrained = false; int latePublications = 0;
    var source = new Sources
    {
        Semantic = async (_, ready, _) =>
        {
            callback = Task.Run(() => ready(new BlockingSemanticHits(text, entered, release)));
            await entered.Task;
            return [text, media];
        }
    };
    var result = await coordinator.SearchDocumentsAsync(session, Request(), source, Options(), snapshot =>
    {
        if (snapshot.Stage == SearchPublicationStage.SemanticText) Interlocked.Increment(ref latePublications);
        if (snapshot.Stage != SearchPublicationStage.Semantic) return;
        release.Set(); callbackDrained = callback!.Wait(TimeSpan.FromSeconds(5));
    });
    Check(callbackDrained && latePublications == 0 && result.Documents.Any(hit => hit.Path == media.Hit.Path)
        && result.Documents.Any(hit => hit.Path == text.Hit.Path),
        "a callback begun before completion cannot overwrite the final text-plus-media result after its phase closes");
    session.Complete(SearchOutcome.Completed);
}

using (var coordinator = new SearchCoordinator())
{
    using var session = coordinator.Begin(); var entered = Signal(); using var release = new ManualResetEventSlim();
    var local = H("local-retained", "local evidence"); var late = new SemanticHit(H("late-proof"), 1);
    Task? callback = null; int textPublications = 0;
    var source = new Sources
    {
        Lexical = (_, _, _) => Task.FromResult<IReadOnlyList<Hit>>([local]),
        Semantic = async (_, ready, _) =>
        {
            callback = Task.Run(() => ready(new BlockingSemanticHits(late, entered, release)));
            await entered.Task;
            throw new IOException("media failure fixture");
        }
    };
    var result = await coordinator.SearchDocumentsAsync(session, Request(), source, Options(), snapshot =>
    { if (snapshot.Stage == SearchPublicationStage.SemanticText) Interlocked.Increment(ref textPublications); });
    release.Set(); await callback!.WaitAsync(TimeSpan.FromSeconds(5));
    Check(!result.Semantic && result.SemanticError is IOException && result.Documents.Single() == local && textPublications == 0,
        "a partially enumerated callback cannot alter the fallback after source failure closes the semantic phase");
    session.Complete(SearchOutcome.Completed);
}

// Model/SQLite cancellation is cooperative. A stale call that ignores its token
// must drain before a new query uses that same source lane.
using (var coordinator = new SearchCoordinator())
{
    var oldEntered = Signal(); var drainOld = Signal(); var newNames = Signal(); int lexicalCalls = 0, concurrent = 0, maximum = 0;
    var source = new Sources
    {
        Names = (request, _) => { if (request.Query == "new request") newNames.TrySetResult(); return Task.FromResult<IReadOnlyList<Hit>>([]); },
        Lexical = async (request, ready, _) =>
        {
            Interlocked.Increment(ref lexicalCalls); int running = Interlocked.Increment(ref concurrent); maximum = Math.Max(maximum, running);
            try
            {
                if (request.Query == "old request") { oldEntered.SetResult(); await drainOld.Task; ready([H("stale")]); }
                return [H(request.Query)];
            }
            finally { Interlocked.Decrement(ref concurrent); }
        }
    };
    using var old = coordinator.Begin(); int stalePublications = 0;
    var oldRun = coordinator.SearchDocumentsAsync(old, Request("old request"), source, Options(false), _ => stalePublications++);
    await oldEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
    using var next = coordinator.Begin();
    var nextRun = coordinator.SearchDocumentsAsync(next, Request("new request"), source, Options(false), _ => { });
    await newNames.Task.WaitAsync(TimeSpan.FromSeconds(5));
    Check(lexicalCalls == 1 && !nextRun.IsCompleted, "replacement lexical work waits while the cancelled physical reader still drains");
    drainOld.SetResult(); await Cancelled(oldRun, "superseded query cannot return success even if its source ignores cancellation");
    var result = await nextRun.WaitAsync(TimeSpan.FromSeconds(5));
    Check(maximum == 1 && lexicalCalls == 2 && result.Documents.Single().Title == "new request.txt" && stalePublications == 0,
        "one physical reader per lane and no stale result publication survive rapid replacement");
    old.Complete(SearchOutcome.Cancelled); next.Complete(SearchOutcome.Completed);
}

using (var coordinator = new SearchCoordinator())
{
    using var session = coordinator.Begin(); Action<IReadOnlyList<Hit>>? late = null;
    var source = new Sources { Lexical = (_, ready, _) => { late = ready; return Task.FromResult<IReadOnlyList<Hit>>([H("current")]); } };
    int count = 0;
    await coordinator.SearchDocumentsAsync(session, Request(), source, Options(false), _ => count++);
    late!([H("late phrase")]);
    Check(count == 1, "a source callback retained past its phase cannot publish after lexical completion");
    bool duplicate = false;
    try { await coordinator.SearchDocumentsAsync(session, Request(), source, Options(false), _ => { }); }
    catch (InvalidOperationException) { duplicate = true; }
    Check(duplicate, "one generation cannot enqueue multiple document pipelines into the bounded source lanes");
    session.Complete(SearchOutcome.Completed);
}

using (var coordinator = new SearchCoordinator())
{
    using var caller = new CancellationTokenSource(); using var session = coordinator.Begin(caller.Token);
    var entered = Signal();
    var source = new Sources { Names = async (_, token) => { entered.SetResult(); await Task.Delay(Timeout.Infinite, token); return []; } };
    var run = coordinator.SearchDocumentsAsync(session, Request(), source, Options(false), _ => { });
    await entered.Task; caller.Cancel(); await Cancelled(run, "caller cancellation reaches the actual source operation");
    Check(!session.TryPublish(SearchPublicationStage.Complete, () => throw new Exception("must not publish")), "caller-cancelled generation loses publication authority");
}

using (var coordinator = new SearchCoordinator())
{
    using var caller = new CancellationTokenSource(); using var old = coordinator.Begin(caller.Token);
    var entered = Signal(); using var release = new ManualResetEventSlim();
    using var registration = old.Token.Register(() =>
    {
        entered.TrySetResult();
        if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("caller callback release fixture");
        old.Complete(SearchOutcome.Cancelled);
    });
    var cancelCaller = Task.Run(() => caller.Cancel());
    await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
    using var next = coordinator.Begin();
    var finish = Task.Run(() => old.Complete(SearchOutcome.Cancelled));
    try
    {
        await Task.Run(() => SpinWait.SpinUntil(() => coordinator.Snapshot.Active == 1, TimeSpan.FromSeconds(5)))
            .WaitAsync(TimeSpan.FromSeconds(6));
        Check(coordinator.Snapshot.Active == 1, "linked-token disposal cannot hold state locks while another caller callback is still running");
    }
    finally { release.Set(); }
    await Task.WhenAll(cancelCaller, finish).WaitAsync(TimeSpan.FromSeconds(5));
    next.Complete(SearchOutcome.Completed);
}

using (var coordinator = new SearchCoordinator())
{
    using var session = coordinator.Begin();
    using var registration = session.Token.Register(() => session.Complete(SearchOutcome.Cancelled));
    await Task.Run(coordinator.Invalidate).WaitAsync(TimeSpan.FromSeconds(5));
    Check(coordinator.Snapshot.Active == 0, "cancellation callbacks may complete a session without deadlocking coordinator state");
    using var next = coordinator.Begin(); int publications = 0;
    var many = Enumerable.Range(0, 150).Select(i => H("document-" + i)).ToArray();
    var source = new Sources { Names = (_, _) => Task.FromResult<IReadOnlyList<Hit>>(many), Lexical = (_, _, _) => Task.FromResult<IReadOnlyList<Hit>>(many) };
    var result = await coordinator.SearchDocumentsAsync(next, Request(), source, Options(false), snapshot =>
    { Check(snapshot.Documents.Count <= HybridSearch.MaximumResults, "source publication is bounded to the document result contract"); publications++; });
    Check(result.Documents.Count == 100 && publications == 2, "an oversized source cannot produce an unbounded visible snapshot");
    next.Complete(SearchOutcome.Completed);
}

{
    var coordinator = new SearchCoordinator(); using var session = coordinator.Begin();
    var entered = Signal(); var drain = Signal();
    var source = new Sources { Names = async (_, _) => { entered.SetResult(); await drain.Task; return [H("retired")]; } };
    var run = coordinator.SearchDocumentsAsync(session, Request(), source, Options(false), _ => throw new Exception("must not publish"));
    await entered.Task; coordinator.Dispose(); drain.SetResult();
    await Cancelled(run, "shutdown cancels and safely drains an already admitted source without disposing its gate early");
    bool rejected = false; try { coordinator.Begin(); } catch (ObjectDisposedException) { rejected = true; }
    Check(rejected && !session.IsCurrent, "disposed coordinator cannot admit a new query or retain publication authority");
}

// Expanded pages must survive every fusion/publication boundary, including saved refresh.
using (var coordinator = new SearchCoordinator())
{
    var many = Enumerable.Range(0, 245).Select(i => H("expanded-" + i)).ToArray();
    var meaning = many.Select((hit,i) => new SemanticHit(hit, 1.0f-i/1000.0f)).ToArray();
    var source = new Sources {
        Names = (_, _) => Task.FromResult<IReadOnlyList<Hit>>(many),
        Lexical = (_, ready, _) => { ready(many); return Task.FromResult<IReadOnlyList<Hit>>(many); },
        Semantic = (_, ready, _) => { ready(meaning); return Task.FromResult<IReadOnlyList<SemanticHit>>(meaning); }
    };
    foreach (int limit in new[] { 100, 200, 300 })
    {
        using var session = coordinator.Begin();
        var request = Request() with { ResultLimit = limit };
        var result = await coordinator.SearchDocumentsAsync(session,request,source,Options(),snapshot =>
            Check(snapshot.Documents.Count <= limit,"expanded publication respects requested page size"));
        Check(result.Documents.Count == Math.Min(limit,245),"semantic fusion retains the expanded page: " + limit);
        session.Complete(SearchOutcome.Completed);
        var refreshed = await coordinator.RefreshDocumentsAsync(session,request,source);
        Check(refreshed?.Documents.Count == Math.Min(limit,245),"saved refresh retains the expanded page: " + limit);
        var semanticOnly = await coordinator.RefreshDocumentsAsync(session,request,source,true);
        Check(semanticOnly?.Documents.Count == Math.Min(limit,245),"semantic-only refresh retains the expanded page: " + limit);
        session.Complete(SearchOutcome.Completed);
    }
}

await RefreshChecks.Run(Check);

// Concurrent names + lexical execution, monotonic phase ordering, sibling cancellation on fault, and precomputed ShouldUseSemantic.
using (var coordinator = new SearchCoordinator())
{
    using var session = coordinator.Begin();
    var namesEntered = Signal();
    var lexicalEntered = Signal();
    var releaseBoth = Signal();
    var source = new Sources
    {
        Names = async (_, _) =>
        {
            namesEntered.TrySetResult();
            await releaseBoth.Task;
            return [H("parallel-name")];
        },
        Lexical = async (_, _, _) =>
        {
            lexicalEntered.TrySetResult();
            await releaseBoth.Task;
            return [H("parallel-lexical", "control de recursos")];
        }
    };
    var run = coordinator.SearchDocumentsAsync(session, Request(), source, Options(false), _ => { });
    await Task.WhenAll(namesEntered.Task, lexicalEntered.Task).WaitAsync(TimeSpan.FromSeconds(5));
    releaseBoth.SetResult();
    var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
    Check(result.Documents.Count == 2, "names and lexical lanes run concurrently before final fusion");
    session.Complete(SearchOutcome.Completed);
}

using (var coordinator = new SearchCoordinator())
{
    using var session = coordinator.Begin();
    var releaseNames = Signal();
    var phrasePublished = Signal();
    var stages = new List<SearchPublicationStage>();
    var nameHit = H("late-name");
    var phraseHit = H("early-phrase", "control de recursos") with { PhraseMatch = true };
    var source = new Sources
    {
        Names = async (_, _) =>
        {
            await releaseNames.Task;
            return [nameHit];
        },
        Lexical = async (_, ready, _) =>
        {
            ready([phraseHit]);
            phrasePublished.TrySetResult();
            await Task.Delay(20);
            return [phraseHit];
        }
    };
    var run = coordinator.SearchDocumentsAsync(session, Request(), source, Options(false), snapshot =>
    {
        session.TryPublish(snapshot.Stage, () => stages.Add(snapshot.Stage));
    });
    await phrasePublished.Task.WaitAsync(TimeSpan.FromSeconds(5));
    releaseNames.SetResult();
    var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
    Check(stages.SequenceEqual(new[] { SearchPublicationStage.LexicalFirst, SearchPublicationStage.Lexical })
        && coordinator.Snapshot.RejectedPublications == 0
        && result.Documents.Any(h => h.Path == nameHit.Path)
        && result.Documents.Any(h => h.Path == phraseHit.Path),
        "slow names completion after early phrase keeps monotonic stages and still merges into final lexical view");
    session.Complete(SearchOutcome.Completed);
}

using (var coordinator = new SearchCoordinator())
{
    using var session = coordinator.Begin();
    var lexicalEntered = Signal();
    var lexicalCancelled = Signal();
    var source = new Sources
    {
        Names = async (_, _) =>
        {
            await lexicalEntered.Task;
            throw new IOException("names failure fixture");
        },
        Lexical = async (_, _, token) =>
        {
            lexicalEntered.TrySetResult();
            try { await Task.Delay(Timeout.Infinite, token); }
            catch (OperationCanceledException) { lexicalCancelled.TrySetResult(); throw; }
            return [];
        }
    };
    bool threwIo = false;
    try { await coordinator.SearchDocumentsAsync(session, Request(), source, Options(false), _ => { }); }
    catch (IOException) { threwIo = true; }
    Check(threwIo && lexicalCancelled.Task.IsCompletedSuccessfully
        && coordinator.Health.Snapshot.Components.Single(c => c.Component == ScoutComponent.SearchLexical) is { Cancelled: 1, Failed: 0, Active: 0 },
        "names fault cancels sibling lexical lane cleanly and propagates the real fault");
    session.Complete(SearchOutcome.Failed);
}

using (var coordinator = new SearchCoordinator())
{
    using var session = coordinator.Begin();
    int semanticCalls = 0;
    var source = new Sources { Semantic = (_, _, _) => { semanticCalls++; return Task.FromResult<IReadOnlyList<SemanticHit>>([]); } };
    var skipped = Request("control de recursos") with { ShouldUseSemantic = false };
    var result = await coordinator.SearchDocumentsAsync(session, skipped, source, Options(semantic: true), _ => { });
    Check(!result.Semantic && semanticCalls == 0, "precomputed ShouldUseSemantic=false skips semantic retrieval without reparsing");
    session.Complete(SearchOutcome.Completed);
}

using (var coordinator = new SearchCoordinator())
{
    using var session = coordinator.Begin();
    int namesCalls = 0, lexicalCalls = 0;
    Hit pdfA = new("a.pdf", "C:/fixture/a.pdf", "fixture", "", "Archivo");
    Hit pdfB = new("b.pdf", "C:/fixture/b.pdf", "fixture", "", "Archivo");
    var source = new Sources
    {
        Names = (_, _) => { namesCalls++; return Task.FromResult<IReadOnlyList<Hit>>([pdfA, pdfB]); },
        Lexical = (_, _, _) => { lexicalCalls++; return Task.FromResult<IReadOnlyList<Hit>>([pdfA, pdfB]); }
    };
    var extRequest = Request(".pdf");
    var result = await coordinator.SearchDocumentsAsync(session, extRequest, source, Options(semantic: false), _ => { });
    Check(namesCalls == 1 && lexicalCalls == 0 && result.Documents.SequenceEqual([pdfA, pdfB]),
        "extension query avoids duplicate LexicalAsync SearchExtension when NamesAsync already ran it");
    session.Complete(SearchOutcome.Completed);
    var refreshed = await coordinator.RefreshDocumentsAsync(session, extRequest, source);
    Check(namesCalls == 2 && lexicalCalls == 0 && refreshed is not null && refreshed.Documents.SequenceEqual([pdfA, pdfB]),
        "extension query refresh also skips duplicate LexicalAsync");
}

// Parallel semantic + lexical execution when SemanticDelay == 0, preserving monotonic publication stages.
using (var coordinator = new SearchCoordinator())
{
    using var session = coordinator.Begin();
    var lexicalEntered = Signal();
    var semanticEntered = Signal();
    var releaseLexical = Signal();
    var stages = new List<SearchPublicationStage>();
    var lexicalHit = H("parallel-lex", "control de recursos");
    var semanticHit = H("parallel-sem", "control de recursos");
    var source = new Sources
    {
        Lexical = async (_, _, _) =>
        {
            lexicalEntered.TrySetResult();
            await releaseLexical.Task;
            return [lexicalHit];
        },
        Semantic = async (_, ready, _) =>
        {
            semanticEntered.TrySetResult();
            await lexicalEntered.Task;
            ready([new(semanticHit, 0.9f)]);
            return [new(semanticHit, 0.95f)];
        }
    };
    var run = coordinator.SearchDocumentsAsync(session, Request(), source, Options(semantic: true), snapshot =>
    {
        session.TryPublish(snapshot.Stage, () => stages.Add(snapshot.Stage));
    });
    await Task.WhenAll(lexicalEntered.Task, semanticEntered.Task).WaitAsync(TimeSpan.FromSeconds(5));
    releaseLexical.SetResult();
    var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
    Check(stages.SequenceEqual(new[] { SearchPublicationStage.Lexical, SearchPublicationStage.SemanticText, SearchPublicationStage.Semantic })
        && coordinator.Snapshot.RejectedPublications == 0
        && result.Semantic
        && result.Documents.Any(h => h.Path == lexicalHit.Path)
        && result.Documents.Any(h => h.Path == semanticHit.Path),
        "semantic runs in parallel with lexical when SemanticDelay is zero while keeping monotonic publication stages");
    session.Complete(SearchOutcome.Completed);
}

// Zero lexical hits wakes delayed semantic immediately without waiting the full SemanticDelay.
using (var coordinator = new SearchCoordinator())
{
    using var session = coordinator.Begin();
    var semanticHit = H("early-wake-sem", "control de recursos");
    var source = new Sources
    {
        Semantic = (_, _, _) => Task.FromResult<IReadOnlyList<SemanticHit>>([new(semanticHit, 0.9f)])
    };
    var sw = System.Diagnostics.Stopwatch.StartNew();
    var result = await coordinator.SearchDocumentsAsync(session, Request(), source,
        new SearchDocumentOptions(true, false, TimeSpan.FromSeconds(5)), _ => { });
    sw.Stop();
    Check(result.Semantic && result.Documents.Single().Path == semanticHit.Path && sw.Elapsed < TimeSpan.FromSeconds(2),
        "zero local hits wakes delayed semantic immediately without sleeping full SemanticDelay");
    session.Complete(SearchOutcome.Completed);
}

// Local lexical fault cancels concurrent semantic lane cleanly and propagates the real fault.
using (var coordinator = new SearchCoordinator())
{
    using var session = coordinator.Begin();
    var semanticEntered = Signal();
    var semanticCancelled = Signal();
    var source = new Sources
    {
        Lexical = async (_, _, _) =>
        {
            await semanticEntered.Task;
            throw new IOException("lexical failure with parallel semantic");
        },
        Semantic = async (_, _, token) =>
        {
            semanticEntered.TrySetResult();
            try { await Task.Delay(Timeout.Infinite, token); }
            catch (OperationCanceledException) { semanticCancelled.TrySetResult(); throw; }
            return [];
        }
    };
    bool threwIo = false;
    try { await coordinator.SearchDocumentsAsync(session, Request(), source, Options(semantic: true), _ => { }); }
    catch (IOException) { threwIo = true; }
    Check(threwIo && semanticCancelled.Task.IsCompletedSuccessfully
        && coordinator.Health.Snapshot.Components.Single(c => c.Component == ScoutComponent.SearchSemantic) is { Cancelled: 1, Failed: 0, Active: 0 },
        "lexical fault cancels parallel semantic lane cleanly and propagates the real fault");
    session.Complete(SearchOutcome.Failed);
}

Console.WriteLine($"{checks}/{checks} search coordinator checks passed; synthetic sources only, no Windows or model acceptance.");

sealed class Sources : ISearchDocumentSources
{
    internal Func<SearchDocumentRequest, CancellationToken, Task<IReadOnlyList<Hit>>> Names = (_, _) => Task.FromResult<IReadOnlyList<Hit>>([]);
    internal Func<SearchDocumentRequest, Action<IReadOnlyList<Hit>>, CancellationToken, Task<IReadOnlyList<Hit>>> Lexical = (_, _, _) => Task.FromResult<IReadOnlyList<Hit>>([]);
    internal Func<SearchDocumentRequest, Action<IReadOnlyList<SemanticHit>>, CancellationToken, Task<IReadOnlyList<SemanticHit>>> Semantic = (_, _, _) => Task.FromResult<IReadOnlyList<SemanticHit>>([]);
    internal readonly List<SearchDocumentRequest> Requests = [];
    public Task<IReadOnlyList<Hit>> NamesAsync(SearchDocumentRequest request, CancellationToken token) { Requests.Add(request); return Names(request, token); }
    public Task<IReadOnlyList<Hit>> LexicalAsync(SearchDocumentRequest request, Action<IReadOnlyList<Hit>> ready, CancellationToken token) { Requests.Add(request); return Lexical(request, ready, token); }
    public Task<IReadOnlyList<SemanticHit>> SemanticAsync(SearchDocumentRequest request, Action<IReadOnlyList<SemanticHit>> ready, CancellationToken token) { Requests.Add(request); return Semantic(request, ready, token); }
}

sealed class BlockingSemanticHits(SemanticHit value, TaskCompletionSource entered, ManualResetEventSlim release) : IReadOnlyList<SemanticHit>
{
    public int Count => 1;
    public SemanticHit this[int index] => value;
    public IEnumerator<SemanticHit> GetEnumerator()
    {
        entered.TrySetResult();
        if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("semantic callback enumeration fixture");
        yield return value;
    }
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}
