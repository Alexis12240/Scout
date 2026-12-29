using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Scout.Core;

namespace Scout;

public partial class MainWindow
{
    /// <summary>The shell adapts storage and its existing model lifetime to the UI-free coordinator.
    /// Request filters are captured before awaits; workers never reread the live query control.</summary>
    sealed class WindowSearchSources(MainWindow window,SearchCoordinator.SearchSession session,SemanticViewRefresh? saved=null) : ISearchDocumentSources
    {
        internal IReadOnlyList<SemanticHit> RetainedSemanticHits {get;private set;}=[];
        public async Task<IReadOnlyList<Hit>> NamesAsync(SearchDocumentRequest request, CancellationToken token) =>
            await window.MeasureSearch(SearchStage.Names,
                () => window.Dispatcher.CheckAccess()
                    ? Task.Run(() => window.store.SearchNames(request.Query, request.Root, token, request.Filter, request.ResultLimit), token)
                    : Task.FromResult(window.store.SearchNames(request.Query, request.Root, token, request.Filter, request.ResultLimit))).ConfigureAwait(false);

        public async Task<IReadOnlyList<Hit>> LexicalAsync(SearchDocumentRequest request,
            Action<IReadOnlyList<Hit>> phraseReady, CancellationToken token)
        {
            var timer = Stopwatch.StartNew();
            (double Ms, int Count)? firstPhrase = null;
            List<Hit> Execute() => window.store.SearchContent(request.Query, request.Root, token, partial =>
            {
                firstPhrase ??= (timer.Elapsed.TotalMilliseconds, partial.Count);
                phraseReady(partial);
            }, request.Filter, request.ResultLimit);

            try
            {
                var hits = await window.MeasureSearch(SearchStage.Lexical,
                    () => window.Dispatcher.CheckAccess() ? Task.Run(Execute, token) : Task.FromResult(Execute())).ConfigureAwait(false);
                if (firstPhrase is { } recorded)
                {
                    window.searchTelemetry.Record(SearchStage.LexicalFirst, recorded.Ms, recorded.Count);
                }
                return hits;
            }
            catch (OperationCanceledException)
            {
                if (firstPhrase is { } cancelledPhrase)
                {
                    window.searchTelemetry.Record(SearchStage.LexicalFirst, cancelledPhrase.Ms, outcome: SearchOutcome.Cancelled);
                }
                throw;
            }
        }

        public async Task<IReadOnlyList<SemanticHit>> SemanticAsync(SearchDocumentRequest request,
            Action<IReadOnlyList<SemanticHit>> textReady, CancellationToken token)
        {
            Task<List<SemanticHit>> StartSemantic() => window.MeasureSearch(SearchStage.Semantic,
                () => saved is null
                    ? window.FindSemanticHitsProgressive(request.Query, request.Root, token, request.Filter, hits =>
                    {
                        RetainedSemanticHits = System.Linq.Enumerable.ToArray(hits);
                        textReady(hits);
                    }, session, request.ResultLimit)
                    : window.ReadSavedSemanticHits(saved, token));

            // Existing model status/lifetime still belongs to the WPF shell. Enter
            // it on its dispatcher only when called off the UI thread.
            var result = window.Dispatcher.CheckAccess()
                ? await StartSemantic().ConfigureAwait(false)
                : await window.Dispatcher.InvokeAsync(StartSemantic,
                    System.Windows.Threading.DispatcherPriority.Normal, token).Task.Unwrap().ConfigureAwait(false);
            RetainedSemanticHits = result;
            return result;
        }
    }

    Func<Task<bool>>? refreshCurrentDocuments;
    sealed class RetainedSearchSources(WindowSearchSources source,Func<CancellationToken,Task<IReadOnlyList<SemanticHit>>> semantics) : ISearchDocumentSources
    {
        public Task<IReadOnlyList<Hit>> NamesAsync(SearchDocumentRequest request,CancellationToken token)=>source.NamesAsync(request,token);
        public Task<IReadOnlyList<Hit>> LexicalAsync(SearchDocumentRequest request,Action<IReadOnlyList<Hit>> partial,CancellationToken token)=>source.LexicalAsync(request,partial,token);
        public Task<IReadOnlyList<SemanticHit>> SemanticAsync(SearchDocumentRequest request,Action<IReadOnlyList<SemanticHit>> partial,CancellationToken token)=>semantics(token);
    }
    void RegisterDocumentRefresh(SearchCoordinator.SearchSession session,SearchDocumentRequest request,WindowSearchSources source,bool semantic,Action<IReadOnlyList<Hit>> publish)
    {
        string input=QueryBox.Text.Trim(),selectedMode=mode,engine=ConfiguredEngineOptions.Key;
        int selectedRoot=RootFilter.SelectedIndex;
        bool Matches()=>session.IsCurrent&&QueryBox.Text.Trim()==input&&mode==selectedMode&&RootFilter.SelectedIndex==selectedRoot;
        var saved=semanticViewRefresh;
        // The coordinator asks for this after its own reads, off the window's thread, and both the check of the saved
        // query and its counters belong to the window: entering it here is what lets an open list with meaning refresh.
        async Task<IReadOnlyList<SemanticHit>> Meanings(CancellationToken token)
        {
            if(!settings.SemanticEnabled||ConfiguredEngineOptions.Key!=engine)return [];
            if(saved is not null&&SemanticRefreshMatches(saved))return await ReadSavedSemanticHits(saved,token);
            var retained=source.RetainedSemanticHits;
            if(retained.Count==0)return [];
            return await Task.Run<IReadOnlyList<SemanticHit>>(()=>
            {
                var accessible=new List<SemanticHit>(retained.Count);
                for(int i=0;i<retained.Count;i++)
                {
                    token.ThrowIfCancellationRequested();
                    var hit=retained[i];
                    if(store.CanAccessPath(hit.Hit.Path))accessible.Add(hit);
                }
                return accessible;
            },token);
        }
        var adapter=new RetainedSearchSources(source,token=>Dispatcher.CheckAccess()?Meanings(token)
            :Dispatcher.InvokeAsync(()=>Meanings(token),System.Windows.Threading.DispatcherPriority.Normal,token).Task.Unwrap());
        refreshCurrentDocuments=async()=>
        {
            if(!Matches())return false;
            var result=await searchCoordinator.RefreshDocumentsAsync(session,request,adapter);
            if(!Matches())return false;
            if(result is null)return true; // Another refresh already owns this completed session.
            var personalized=await ApplyQueryAffinityAsync(request.Query,result.Documents,session.Token);
            return session.TryPublish(SearchPublicationStage.Complete,()=>{publish(personalized);semanticResultsVisible=semantic&&settings.SemanticEnabled;});
        };
    }
}
