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
                () => Task.Run(() => window.store.SearchNames(request.Query, request.Root, token, request.Filter,request.ResultLimit), token)).ConfigureAwait(false);

        public async Task<IReadOnlyList<Hit>> LexicalAsync(SearchDocumentRequest request,
            Action<IReadOnlyList<Hit>> phraseReady, CancellationToken token)
        {
            var timer = Stopwatch.StartNew();
            return await window.MeasureSearch(SearchStage.Lexical, () => Task.Run(() =>
                window.store.SearchContent(request.Query, request.Root, token, partial =>
                {
                    window.searchTelemetry.Record(SearchStage.LexicalFirst, timer.Elapsed.TotalMilliseconds, partial.Count);
                    phraseReady(partial);
                }, request.Filter,request.ResultLimit), token)).ConfigureAwait(false);
        }

        public async Task<IReadOnlyList<SemanticHit>> SemanticAsync(SearchDocumentRequest request,
            Action<IReadOnlyList<SemanticHit>> textReady, CancellationToken token)
        {
            // Existing model status/lifetime still belongs to the WPF shell. Enter
            // it on its dispatcher; the coordinator itself has no control dependency.
            var result=await window.Dispatcher.InvokeAsync(() => window.MeasureSearch(SearchStage.Semantic,
                () => saved is null ? window.FindSemanticHitsProgressive(request.Query, request.Root, token, request.Filter, hits=>{RetainedSemanticHits=System.Linq.Enumerable.ToArray(hits);textReady(hits);},session,request.ResultLimit) : window.ReadSavedSemanticHits(saved,token)),
                System.Windows.Threading.DispatcherPriority.Normal, token)
                .Task.Unwrap().ConfigureAwait(false);
            RetainedSemanticHits=System.Linq.Enumerable.ToArray(result);return result;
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
        var adapter=new RetainedSearchSources(source,async token=>
        {
            if(!settings.SemanticEnabled||ConfiguredEngineOptions.Key!=engine)return [];
            if(saved is not null&&SemanticRefreshMatches(saved))return await ReadSavedSemanticHits(saved,token);
            return await Task.Run<IReadOnlyList<SemanticHit>>(()=>System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Where(source.RetainedSemanticHits,h=>store.CanAccessPath(h.Hit.Path))),token);
        });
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
