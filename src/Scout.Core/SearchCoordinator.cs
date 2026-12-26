using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Text.RegularExpressions;

namespace Scout.Core;

public enum SearchPublicationStage { Launcher, Names, LexicalFirst, Lexical, SemanticText, Semantic, Complete }
public sealed record SearchDocumentRequest(string Query, string? Root, SearchQuery Filter, bool Background = false)
{
    public int ResultLimit {get;init;}=100;
    public bool? ShouldUseSemantic { get; init; }
    public IReadOnlyDictionary<string, double>? ContextBoosts { get; init; }
    public string EmbeddingKind => Filter.CodeOnly ? "code" : "query";
    // Code uses a different native prompt. Root/extension restrictions select
    // documents, but do not change the query representation within that prompt.
    public string QueryVectorKey(string verifiedProfile) => verifiedProfile + "\n" + EmbeddingKind + "\n" + Query;
}
public sealed record SearchDocumentOptions(bool SemanticEnabled, bool LauncherMatched, TimeSpan SemanticDelay)
{
    public TimeSpan DocumentDelay { get; init; }
}
public sealed record SearchDocumentSnapshot(SearchPublicationStage Stage, IReadOnlyList<Hit> Documents, bool Semantic);
public sealed record SearchDocumentResult(IReadOnlyList<Hit> Documents, bool Semantic, Exception? SemanticError = null);
public sealed record SearchCoordinatorSnapshot(long Revision, int Active, long Completed, long Cancelled, long Failed,
    long Publications, long RejectedPublications, long CancellationFaults);

/// <summary>Sources own eligibility and storage/model contracts. The coordinator owns request
/// lifetime, bounded source admission and progressive publication. No WPF dependency or query cache.</summary>
public interface ISearchDocumentSources
{
    Task<IReadOnlyList<Hit>> NamesAsync(SearchDocumentRequest request, CancellationToken token);
    Task<IReadOnlyList<Hit>> LexicalAsync(SearchDocumentRequest request, Action<IReadOnlyList<Hit>> phraseReady, CancellationToken token);
    Task<IReadOnlyList<SemanticHit>> SemanticAsync(SearchDocumentRequest request, Action<IReadOnlyList<SemanticHit>> textReady, CancellationToken token);
}

public sealed partial class SearchCoordinator : IDisposable
{
    [GeneratedRegex(@"[\p{L}\p{N}]+", RegexOptions.CultureInvariant)]
    private static partial Regex WordRegex();

    static bool HasMultipleWords(string text)
    {
        int count = 0;
        foreach (var _ in WordRegex().EnumerateMatches(text.AsSpan()))
        {
            if (++count > 1)
            {
                return true;
            }
        }
        return false;
    }

    readonly object sync = new();
    // A cancelled SQLite/native call may still be draining. Do not admit another
    // operation in its lane until its actual task has returned.
    readonly SemaphoreSlim namesGate = new(1), lexicalGate = new(1), semanticGate = new(1);
    SearchSession? current;
    long revision, completed, cancelled, failed, publications, rejected, cancellationFaults;
    int active;
    bool disposed;

    public CoordinatorHealthSupervisor Health {get;}
    public SearchCoordinator():this(null){}
    public SearchCoordinator(CoordinatorHealthSupervisor? health){Health=health??new();}

    public SearchCoordinatorSnapshot Snapshot
    {
        get { lock (sync) return new(revision, active, completed, cancelled, failed, publications, rejected, cancellationFaults); }
    }

    public SearchSession Begin(CancellationToken caller = default)
    {
        caller.ThrowIfCancellationRequested();
        SearchSession? previous;
        SearchSession next;
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            previous = current;
            next = new(this, ++revision, caller);
            current = next; active++;
        }
        Retire(previous);
        return next;
    }

    /// <summary>Invalidate immediately on input/navigation, before debounce or replacement work starts.</summary>
    public long Invalidate()
    {
        SearchSession? previous;
        long value;
        lock (sync)
        {
            if (disposed) return revision;
            previous = current; current = null; value = ++revision;
        }
        Retire(previous);
        return value;
    }

    static void Retire(SearchSession? session)
    {
        if (session is null) return;
        // Never invoke external token callbacks while holding the state lock.
        try { session.Cancel(); }
        catch (AggregateException)
        {
            // A faulty old cancellation callback cannot orphan the replacement
            // session or turn ordinary typing into an async UI exception.
            lock (session.owner.sync) session.owner.cancellationFaults++;
        }
        finally
        {
            bool finished;
            lock (session.owner.sync) finished = session.finished;
            if (finished) session.ReleaseCancellation();
        }
    }

    bool IsCurrent(SearchSession session)
    {
        lock (sync) return !disposed && ReferenceEquals(current, session) && !session.Token.IsCancellationRequested;
    }

    bool Publish(SearchSession session, SearchPublicationStage stage, Action publish)
    {
        ArgumentNullException.ThrowIfNull(publish);
        if (!Enum.IsDefined(stage)) throw new ArgumentOutOfRangeException(nameof(stage));
        lock (sync)
        {
            if (disposed || !ReferenceEquals(current, session) || session.Token.IsCancellationRequested || stage < session.lastPublication)
            { rejected++; return false; }
            // The observer invokes this at the actual UI dispatch boundary. A
            // queued phrase callback cannot replace a newer lexical/final view.
            session.lastPublication = stage;
            publications++;
        }
        // Release sync before invoking WPF/UI callbacks so new typing (Begin/Invalidate)
        // never blocks behind layout or collection updates.
        publish();
        return true;
    }

    async Task<T> RunSource<T>(SemaphoreSlim gate,ScoutComponent component, SearchSession session, Func<CancellationToken, Task<T>> run,CancellationToken additional=default)
    {
        using var linked=additional.CanBeCanceled?CancellationTokenSource.CreateLinkedTokenSource(session.Token,additional):null;var token=linked?.Token??session.Token;
        session.ThrowIfObsolete();
        await gate.WaitAsync(token).ConfigureAwait(false);
        using var health=Health.Begin(component);
        try
        {
            session.ThrowIfObsolete();
            var result = await run(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();session.ThrowIfObsolete();health.Succeed();
            return result;
        }
        catch(OperationCanceledException)when(token.IsCancellationRequested||!session.IsCurrent){health.Cancel();throw;}
        catch(Exception error){health.Fail(error);throw;}
        finally { gate.Release(); }
    }

    static readonly TimeSpan MaxSemanticDelay = TimeSpan.FromSeconds(10);

    public async Task<SearchDocumentResult> SearchDocumentsAsync(SearchSession session, SearchDocumentRequest request,
        ISearchDocumentSources sources, SearchDocumentOptions options, Action<SearchDocumentSnapshot> publish)
    {
        ArgumentNullException.ThrowIfNull(session); ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(sources); ArgumentNullException.ThrowIfNull(options); ArgumentNullException.ThrowIfNull(publish);
        if (!ReferenceEquals(session.owner, this)) throw new ArgumentException("The search session belongs to another coordinator.", nameof(session));
        if (options.SemanticDelay < TimeSpan.Zero || options.SemanticDelay > MaxSemanticDelay)
            throw new ArgumentOutOfRangeException(nameof(options));
        ArgumentNullException.ThrowIfNull(request.Query); ArgumentNullException.ThrowIfNull(request.Filter);
        if (Interlocked.Exchange(ref session.documentSearchStarted, 1) != 0)
            throw new InvalidOperationException("A search generation can own only one document pipeline.");
        var searchClock = options.SemanticDelay > TimeSpan.Zero ? Stopwatch.StartNew() : null;
        void PublishBounded(SearchPublicationStage stage, Hit[] boundedHits, bool semantic = false)
        {
            if (request.Background || !session.IsCurrent) return;
            publish(new(stage, boundedHits, semantic));
        }
        using var localPhaseCts = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
        var localPublishSync = new object();
        Hit[]? completedNames = null;
        bool lexicalFirstPublished = false;
        bool localPhaseClosed = false;
        int lexicalFinished = 0;
        void CancelLocalPhase()
        {
            try { localPhaseCts.Cancel(); }
            catch (ObjectDisposedException) { }
        }
        async Task<Hit[]> RunNamesAsync()
        {
            try
            {
                var raw = await RunSource(namesGate, ScoutComponent.SearchNames, session,
                    token => sources.NamesAsync(request, token), localPhaseCts.Token).ConfigureAwait(false);
                var result = ToBoundedArray(raw, request.ResultLimit);
                lock (localPublishSync)
                {
                    completedNames = result;
                    if (!localPhaseClosed && !lexicalFirstPublished && result.Length > 0)
                    {
                        PublishBounded(SearchPublicationStage.Names, result);
                    }
                }
                return result;
            }
            catch
            {
                CancelLocalPhase();
                throw;
            }
        }
        async Task<Hit[]> RunLexicalAsync()
        {
            try
            {
                var raw = await RunSource(lexicalGate, ScoutComponent.SearchLexical, session, token => sources.LexicalAsync(request, partial =>
                {
                    if (Volatile.Read(ref lexicalFinished) != 0 || !session.IsCurrent) return;
                    var partialSnapshot = ToBoundedArray(partial, request.ResultLimit);
                    lock (localPublishSync)
                    {
                        if (Volatile.Read(ref lexicalFinished) != 0 || localPhaseClosed || !session.IsCurrent) return;
                        lexicalFirstPublished = true;
                        var namesSnapshot = completedNames ?? [];
                        PublishBounded(SearchPublicationStage.LexicalFirst,
                            ExtractHits(HybridSearch.Fuse(request.Query, partialSnapshot, namesSnapshot, limit: request.ResultLimit, softHints: request.Filter?.SoftHints, contextBoosts: request.ContextBoosts)));
                    }
                }, token), localPhaseCts.Token).ConfigureAwait(false);
                return ToBoundedArray(raw, request.ResultLimit);
            }
            catch
            {
                CancelLocalPhase();
                throw;
            }
            finally { Volatile.Write(ref lexicalFinished, 1); }
        }
        bool extensionQuery = IndexStore.IsExtensionQuery(request.Query);
        if (!request.Background && options.DocumentDelay > TimeSpan.Zero)
        {
            await Task.Delay(options.DocumentDelay, session.Token).ConfigureAwait(false);
        }
        bool phrase = HasMultipleWords(request.Query);
        SearchQuery? reusableFilter = request.Filter.Text.Length > 0 || request.Filter.HasFilters ? request.Filter : null;
        bool shouldUseSemantic = request.ShouldUseSemantic ?? HybridSearch.ShouldUseSemantic(request.Query, reusableFilter);
        bool semantic = !request.Background && options.SemanticEnabled && shouldUseSemantic
            && (!options.LauncherMatched || phrase);

        using var semanticPhaseCts = semantic ? CancellationTokenSource.CreateLinkedTokenSource(session.Token) : null;
        using var semanticDelayCts = semantic ? CancellationTokenSource.CreateLinkedTokenSource(semanticPhaseCts!.Token) : null;
        var semanticProgressSync = new object();
        Hit[]? completedLocalNames = null;
        Hit[]? completedLocalLexical = null;
        bool localPhaseReady = false;
        SemanticHit[]? pendingSemanticText = null;
        IReadOnlyList<Hit>? semanticTextDocuments = null;
        bool semanticFinished = false;

        async Task<(IReadOnlyList<SemanticHit>? Meaning, Exception? Error, bool SessionCancelled)> RunSemanticAsync(TimeSpan initialDelay)
        {
            try
            {
                if (initialDelay > TimeSpan.Zero)
                {
                    try
                    {
                        await Task.Delay(initialDelay, semanticDelayCts!.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!semanticPhaseCts!.Token.IsCancellationRequested && session.IsCurrent)
                    {
                        // Local search finished with zero documents; start semantic immediately.
                    }
                }

                IReadOnlyList<SemanticHit> meaning;
                try
                {
                    meaning = await RunSource(semanticGate, ScoutComponent.SearchSemantic, session, token => sources.SemanticAsync(request, text =>
                    {
                        if (Volatile.Read(ref semanticFinished) || text.Count == 0 || !session.IsCurrent) return;
                        var boundedText = ToBoundedArray(text, request.ResultLimit);
                        Hit[]? localNames;
                        Hit[]? localLexical;
                        lock (semanticProgressSync)
                        {
                            if (semanticFinished) return;
                            if (!localPhaseReady)
                            {
                                pendingSemanticText = boundedText;
                                return;
                            }
                            localNames = completedLocalNames;
                            localLexical = completedLocalLexical;
                        }
                        var enriched = ExtractHits(HybridSearch.Fuse(request.Query, localLexical!, localNames!,
                            boundedText, limit: request.ResultLimit, softHints: request.Filter?.SoftHints, contextBoosts: request.ContextBoosts));
                        // A source may finish while its earlier callback is still
                        // enumerating. Commit only before phase closure; never share
                        // a variable with the immutable final result.
                        lock (semanticProgressSync)
                        {
                            if (semanticFinished) return;
                            semanticTextDocuments = enriched;
                        }
                        PublishBounded(SearchPublicationStage.SemanticText, enriched, true);
                    }, token), semanticPhaseCts!.Token).ConfigureAwait(false);
                }
                finally { lock (semanticProgressSync) Volatile.Write(ref semanticFinished, true); }
                return (meaning, null, false);
            }
            catch (OperationCanceledException) when (session.Token.IsCancellationRequested || !session.IsCurrent)
            {
                return (null, null, true);
            }
            catch (OperationCanceledException) when (semanticPhaseCts!.Token.IsCancellationRequested)
            {
                return (null, null, false);
            }
            catch (Exception error)
            {
                return (null, error, false);
            }
        }

        var namesTask = RunNamesAsync();
        var lexicalTask = extensionQuery ? Task.FromResult<Hit[]>([]) : RunLexicalAsync();
        Task<(IReadOnlyList<SemanticHit>? Meaning, Exception? Error, bool SessionCancelled)>? semanticTask = null;
        if (semantic)
        {
            var initialDelay = searchClock is not null ? options.SemanticDelay - searchClock.Elapsed : TimeSpan.Zero;
            semanticTask = RunSemanticAsync(initialDelay);
        }

        Hit[] names;
        Hit[] lexical;
        try
        {
            await Task.WhenAll(namesTask, lexicalTask).ConfigureAwait(false);
            names = namesTask.Result;
            lexical = lexicalTask.Result;
        }
        catch
        {
            if (semanticPhaseCts is not null)
            {
                try { semanticPhaseCts.Cancel(); }
                catch (ObjectDisposedException) { }
            }
            if (semanticTask is not null)
            {
                try { await semanticTask.ConfigureAwait(false); }
                catch { }
            }
            if (!session.Token.IsCancellationRequested && session.IsCurrent)
            {
                if (namesTask.IsFaulted && namesTask.Exception?.InnerException is { } namesError && namesError is not OperationCanceledException)
                {
                    ExceptionDispatchInfo.Capture(namesError).Throw();
                }
                if (lexicalTask.IsFaulted && lexicalTask.Exception?.InnerException is { } lexicalError && lexicalError is not OperationCanceledException)
                {
                    ExceptionDispatchInfo.Capture(lexicalError).Throw();
                }
            }
            throw;
        }
        finally
        {
            lock (localPublishSync) localPhaseClosed = true;
        }
        Hit[] documents = ExtractHits(HybridSearch.Fuse(request.Query, lexical, names, limit: request.ResultLimit, softHints: request.Filter?.SoftHints, contextBoosts: request.ContextBoosts));
        PublishBounded(SearchPublicationStage.Lexical, documents);
        if (!semantic) return new(documents, false);

        bool wakeSemanticEarly = documents.Length == 0
            || request.Filter?.HasSoftHints == true
            || (phrase && documents.Length <= 3 && !documents.Any(d => d.PhraseMatch));
        if (wakeSemanticEarly && semanticDelayCts is not null)
        {
            try { semanticDelayCts.Cancel(); }
            catch (ObjectDisposedException) { }
        }

        SemanticHit[]? deferredText;
        lock (semanticProgressSync)
        {
            completedLocalNames = names;
            completedLocalLexical = lexical;
            localPhaseReady = true;
            deferredText = pendingSemanticText;
            pendingSemanticText = null;
        }
        if (deferredText is not null)
        {
            var enriched = ExtractHits(HybridSearch.Fuse(request.Query, lexical, names, deferredText, limit: request.ResultLimit, softHints: request.Filter?.SoftHints, contextBoosts: request.ContextBoosts));
            lock (semanticProgressSync)
            {
                semanticTextDocuments ??= enriched;
            }
            PublishBounded(SearchPublicationStage.SemanticText, enriched, true);
        }

        var semanticOutcome = await semanticTask!.ConfigureAwait(false);
        if (semanticOutcome.SessionCancelled)
        {
            session.Token.ThrowIfCancellationRequested();
            throw new OperationCanceledException(session.Token);
        }
        if (semanticOutcome.Error is not null)
        {
            session.ThrowIfObsolete();
            // Model failure preserves the verified lexical view. It is surfaced
            // separately so the UI can show a cause without discarding useful results.
            IReadOnlyList<Hit>? accepted;
            lock (semanticProgressSync) accepted = semanticTextDocuments;
            return new(accepted ?? documents, accepted is not null, semanticOutcome.Error);
        }
        var finalDocuments = ExtractHits(HybridSearch.Fuse(request.Query, lexical, names,
            ToBoundedArray(semanticOutcome.Meaning!, request.ResultLimit), limit: request.ResultLimit, softHints: request.Filter?.SoftHints, contextBoosts: request.ContextBoosts));
        PublishBounded(SearchPublicationStage.Semantic, finalDocuments, true);
        return new(finalDocuments, true);
    }

    static T[] ToBoundedArray<T>(IReadOnlyList<T> source, int limit)
    {
        if (limit <= 0 || source.Count == 0) return [];
        if (source is T[] array)
        {
            return array.Length <= limit ? (T[])array.Clone() : array[..limit];
        }
        int count = Math.Min(source.Count, limit);
        var copy = new T[count];
        int index = 0;
        foreach (var item in source)
        {
            if (index >= count) break;
            copy[index++] = item;
        }
        return index == count ? copy : copy[..index];
    }

    static Hit[] ExtractHits(IReadOnlyList<HybridSearchHit> fused)
    {
        if (fused.Count == 0) return [];
        var hits = new Hit[fused.Count];
        for (int i = 0; i < fused.Count; i++) hits[i] = fused[i].Hit;
        return hits;
    }

    /// <summary>Refresh a completed view using saved retrieval sources. The caller
    /// supplies a model-free semantic adapter; all lanes still drain physically and
    /// publication must use the original session's Complete fence.</summary>
    public async Task<SearchDocumentResult?> RefreshDocumentsAsync(SearchSession session,SearchDocumentRequest request,
        ISearchDocumentSources sources,bool semanticOnly=false,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(session);ArgumentNullException.ThrowIfNull(request);ArgumentNullException.ThrowIfNull(sources);
        if(!ReferenceEquals(session.owner,this))throw new ArgumentException("The search session belongs to another coordinator.",nameof(session));
        lock(sync){if(session.finishedOutcome!=SearchOutcome.Completed||!IsCurrent(session))return null;}
        if(Interlocked.CompareExchange(ref session.refreshActive,1,0)!=0)return null;
        try
        {
            IReadOnlyList<Hit> names=[],lexical=[];
            if(!semanticOnly)
            {
                names=(await RunSource(namesGate,ScoutComponent.SearchNames,session,ct=>sources.NamesAsync(request,ct),token).ConfigureAwait(false)).Take(request.ResultLimit).ToArray();
                if(!IndexStore.IsExtensionQuery(request.Query))
                    lexical=(await RunSource(lexicalGate,ScoutComponent.SearchLexical,session,ct=>sources.LexicalAsync(request,_=>{},ct),token).ConfigureAwait(false)).Take(request.ResultLimit).ToArray();
            }
            var meaning=(await RunSource(semanticGate,ScoutComponent.SearchSemantic,session,ct=>sources.SemanticAsync(request,_=>{},ct),token).ConfigureAwait(false)).Take(request.ResultLimit).ToArray();
            token.ThrowIfCancellationRequested();session.ThrowIfObsolete();
            return new(semanticOnly?meaning.Select(h=>h.Hit).ToArray():HybridSearch.Fuse(request.Query,lexical,names,meaning,limit:request.ResultLimit,softHints:request.Filter?.SoftHints,contextBoosts:request.ContextBoosts).Select(h=>h.Hit).ToArray(),true);
        }
        finally{Volatile.Write(ref session.refreshActive,0);}
    }

    public void Dispose()
    {
        SearchSession? previous;
        lock (sync)
        {
            if (disposed) return;
            disposed = true; revision++; previous = current; current = null;
        }
        Retire(previous);
        // Gates are deliberately not disposed while an admitted source may be
        // draining; they create no OS wait handles in this async-only usage.
    }

    public sealed class SearchSession : IDisposable
    {
        internal readonly SearchCoordinator owner;
        CancellationTokenSource? cancellation;
        internal bool finished;
        internal SearchOutcome? finishedOutcome;
        internal int refreshActive;
        internal int documentSearchStarted;
        int cancellationCalls;
        bool releaseRequested;
        internal SearchPublicationStage lastPublication;
        public long Revision { get; }
        public CancellationToken Token { get; }
        public bool IsCurrent => owner.IsCurrent(this);
        internal SearchSession(SearchCoordinator owner, long revision, CancellationToken caller)
        {
            this.owner = owner; Revision = revision;
            cancellation = CancellationTokenSource.CreateLinkedTokenSource(caller); Token = cancellation.Token;
        }
        internal void Cancel()
        {
            CancellationTokenSource? source;
            lock (this) { source = cancellation; if (source is null) return; cancellationCalls++; }
            try { source.Cancel(); }
            finally
            {
                CancellationTokenSource? release = null;
                lock (this)
                {
                    cancellationCalls--;
                    if (releaseRequested && cancellationCalls == 0) { release = cancellation; cancellation = null; }
                }
                release?.Dispose();
            }
        }
        internal void ReleaseCancellation()
        {
            CancellationTokenSource? release = null;
            lock (this)
            {
                releaseRequested = true;
                if (cancellationCalls == 0) { release = cancellation; cancellation = null; }
            }
            // Disposing linked registrations may wait for caller callbacks. Do
            // so outside both locks: those callbacks may complete this session.
            release?.Dispose();
        }
        public void ThrowIfObsolete()
        {
            Token.ThrowIfCancellationRequested();
            if (!IsCurrent) throw new OperationCanceledException("This search was superseded.", Token);
        }
        public bool TryPublish(SearchPublicationStage stage, Action publish) => owner.Publish(this, stage, publish);
        public void Complete(SearchOutcome outcome)
        {
            if (!Enum.IsDefined(outcome)) throw new ArgumentOutOfRangeException(nameof(outcome));
            bool release;
            lock (owner.sync)
            {
                if (finished) return;
                finished = true; finishedOutcome=outcome; owner.active--;
                switch (outcome)
                {
                    case SearchOutcome.Completed: owner.completed++; break;
                    case SearchOutcome.Cancelled: owner.cancelled++; break;
                    case SearchOutcome.Failed: owner.failed++; break;
                }
                release = !ReferenceEquals(owner.current, this);
            }
            if (release) ReleaseCancellation();
        }
        public void Dispose() => Complete(SearchOutcome.Cancelled);
    }
}
