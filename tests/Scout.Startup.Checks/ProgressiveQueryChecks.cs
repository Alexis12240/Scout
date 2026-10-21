using System.IO;
using System.Windows.Controls;
using System.Windows.Threading;
using Scout.Core;

internal static partial class Program
{
    sealed class ProgressiveQueryAdapter : Scout.ISemanticEngineAdapter
    {
        internal readonly TaskCompletionSource MediaEntered=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource ContinueMedia=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Action<string>? Progress {set{}}
        public string DeviceDescription=>"controlled query fixture; no model process";
        public Task<Scout.SemanticEngineInfo> Info(CancellationToken token)=>Task.FromResult(new Scout.SemanticEngineInfo("progressive-query-fixture",256));
        public async Task<float[][]> Embed(string[] texts,string kind,CancellationToken token)
        {
            if(kind=="similarity"){MediaEntered.TrySetResult();await ContinueMedia.Task.WaitAsync(token);}
            return texts.Select(_=>{var vector=new float[256];vector[0]=1;return vector;}).ToArray();
        }
        public void Dispose()=>ContinueMedia.TrySetResult();
    }
    static async Task RunProgressiveQuery(Scout.MainWindow window,IndexStore store,string root)
    {
        var settings=(ScoutSettings)Get(window,"settings")!;bool enabled=settings.SemanticEnabled;
        var previousStore=Get(window,"semanticStore");var previousPath=Get(window,"semanticStorePath");var previousKey=Get(window,"semanticStoreKey");var previousProfile=Get(window,"semanticVerifiedProfile");
        var adapter=new ProgressiveQueryAdapter();Task? refresh=null;
        try
        {
            settings.SemanticEnabled=true;settings.Media.NativeMultimodalEnabled=true;
            var options=new Scout.SemanticEngineOptions("LlamaCpp","CPU","CPU","","","Economico");
            // Use the window's exact option key; no actual artifacts or model are opened.
            settings.SemanticBackend=options.Backend;settings.SemanticDevice=options.Device;settings.SemanticNativeDevice=options.NativeDevice;settings.SemanticMode=options.Mode;
            settings.SemanticNativeRuntimePath="";settings.SemanticNativeModelPath="";
            var session=new Scout.SemanticEngineSession(options,ScoutSettings.DataDirectory,adapter);
            var info=await session.Info(default);var vectors=new SemanticStore(session.StorePath!);var doc=store.Documents().First();var vector=new float[256];vector[0]=1;
            vectors.Put(doc,info.Profile,["controlled semantic passage"],[vector],256);
            Set(window,"semanticWorker",session);
            var box=(TextBox)Get(window,"QueryBox")!;box.Text="observatorio desierto";((DispatcherTimer)Get(window,"searchTimer")!).Stop();
            refresh=(Task)Call(window,"RefreshResults",false)!;
            await adapter.MediaEntered.Task.WaitAsync(TimeSpan.FromSeconds(15));
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{fixture="progressive-query",refresh_complete=refresh.IsCompleted,query_busy=Get(window,"queryBusy"),semantic_visible=Get(window,"semanticResultsVisible"),eligible=store.CreateSemanticEligibility().Documents.Count,current=vectors.CurrentPaths(store.Documents(),info.Profile).Count,visible=Hits(window).Count,fixture_visible=Hits(window).Any(h=>h.Path==doc.Path),stages=Get(window,"semanticQueryStages")}));
            Check(!refresh.IsCompleted&&Hits(window).Any(h=>h.Path==doc.Path),"actual WPF search publishes semantic text while multimedia completion is held");
            bool responsive=false;await Dispatcher.CurrentDispatcher.InvokeAsync(()=>responsive=true,DispatcherPriority.Background);
            Check(responsive&&!refresh.IsCompleted,"dispatcher remains available between text publication and final multimedia results");
            adapter.ContinueMedia.TrySetResult();await refresh.WaitAsync(TimeSpan.FromSeconds(15));
            Check(Hits(window).Any(h=>h.Path==doc.Path)&&!(bool)Get(window,"queryBusy")!,"final combined search preserves published text and releases its query admission");
        }
        finally
        {
            adapter.ContinueMedia.TrySetResult();if(refresh is not null)try{await refresh.WaitAsync(TimeSpan.FromSeconds(15));}catch{}
            Call(window,"ReleaseWorker");await (Task)Get(window,"semanticRelease")!;
            settings.SemanticEnabled=enabled;Set(window,"semanticStore",previousStore!);Set(window,"semanticStorePath",previousPath!);Set(window,"semanticStoreKey",previousKey!);Set(window,"semanticVerifiedProfile",previousProfile!);
        }
    }
}
