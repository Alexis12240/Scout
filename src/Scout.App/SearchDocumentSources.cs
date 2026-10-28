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
        public async Task<IReadOnlyList<Hit>> NamesAsync(SearchDocumentRequest request, CancellationToken token) =>
            await window.MeasureSearch(SearchStage.Names,
                () => Task.Run(() => window.store.SearchNames(request.Query, request.Root, token, request.Filter), token)).ConfigureAwait(false);

        public async Task<IReadOnlyList<Hit>> LexicalAsync(SearchDocumentRequest request,
            Action<IReadOnlyList<Hit>> phraseReady, CancellationToken token)
        {
            var timer = Stopwatch.StartNew();
            return await window.MeasureSearch(SearchStage.Lexical, () => Task.Run(() =>
                window.store.SearchContent(request.Query, request.Root, token, partial =>
                {
                    window.searchTelemetry.Record(SearchStage.LexicalFirst, timer.Elapsed.TotalMilliseconds, partial.Count);
                    phraseReady(partial);
                }, request.Filter), token)).ConfigureAwait(false);
        }

        public async Task<IReadOnlyList<SemanticHit>> SemanticAsync(SearchDocumentRequest request,
            Action<IReadOnlyList<SemanticHit>> textReady, CancellationToken token)
        {
            // Existing model status/lifetime still belongs to the WPF shell. Enter
            // it on its dispatcher; the coordinator itself has no control dependency.
            return await window.Dispatcher.InvokeAsync(() => window.MeasureSearch(SearchStage.Semantic,
                () => saved is null ? window.FindSemanticHitsProgressive(request.Query, request.Root, token, request.Filter, textReady,session) : window.ReadSavedSemanticHits(saved,token)),
                System.Windows.Threading.DispatcherPriority.Normal, token)
                .Task.Unwrap().ConfigureAwait(false);
        }
    }
}
