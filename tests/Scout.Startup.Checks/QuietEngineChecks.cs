using System.IO;
using Scout.Core;

internal static partial class Program
{
    sealed class QuietEngineAdapter(string profile) : Scout.ISemanticEngineAdapter
    {
        public Action<string>? Progress {set{}}
        public string DeviceDescription=>"controlled index fixture; no model process";
        public Task<Scout.SemanticEngineInfo> Info(CancellationToken token)=>Task.FromResult(new Scout.SemanticEngineInfo(profile,256));
        public Task<float[][]> Embed(string[] texts,string kind,CancellationToken token)=>
            Task.FromResult(texts.Select(_=>{var vector=new float[256];vector[0]=1;return vector;}).ToArray());
        public void Dispose(){}
    }
    /// <summary>A pass that finds nothing to read must not load the model, one that does must, and a model
    /// that changed while it was away must not write under the old profile.</summary>
    static async Task RunQuietEngineChecks(Scout.MainWindow window,IndexStore store,string library)
    {
        var settings=(ScoutSettings)Get(window,"settings")!;
        settings.SemanticEnabled=true;settings.SemanticAutomaticPaused=false;settings.Media.NativeMultimodalEnabled=false;
        settings.SemanticBackend="LlamaCpp";settings.SemanticDevice="CPU";settings.SemanticNativeDevice="CPU";settings.SemanticMode="Economico";
        settings.SemanticNativeRuntimePath="";settings.SemanticNativeModelPath="";
        if(Get(window,"modelSessions") is IAsyncDisposable previous)await previous.DisposeAsync();
        int loads=0;string profile="quiet-engine-a";
        var owner=new InferenceSessionOwner<Scout.SemanticEngineOptions,Scout.SemanticEngineSession>(options=>
        {loads++;return new(options,ScoutSettings.DataDirectory,new QuietEngineAdapter(profile));},options=>options.Key);
        Set(window,"modelSessions",owner);
        async Task Pass()
        {
            Set(window,"automaticSemanticRunning",true);
            try{await ((Task)Call(window,"IndexSemantic")!).WaitAsync(TimeSpan.FromMinutes(2));}
            finally{Set(window,"automaticSemanticRunning",false);}
        }
        async Task Add(string name)
        {
            var path=Path.Combine(library,name);File.WriteAllText(path,"texto de prueba para "+name);await store.UpdatePathsAsync([path],[library]);
            while(await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256)>0){}
        }
        bool Saved(string name,string under)
        {
            var path=Path.Combine(library,name);
            return new SemanticStore(Scout.SemanticEngineSession.NativeStorePath(ScoutSettings.DataDirectory,under)).CurrentPaths(store.Documents(),under).Contains(path);
        }
        string Error()=>(string)Get(window,"semanticError")!;

        await Add("primero.txt");await Pass();
        Check(loads==1&&Saved("primero.txt","quiet-engine-a"),"the first pass loads the model and saves the document "+Error());
        await owner.RetireAsync();
        var idleSince=Get(window,"semanticLastUse");
        await Pass();
        Check(loads==1&&owner.Current is null,"a pass with nothing to read leaves the model unloaded "+Error());
        Check(Equals(idleSince,Get(window,"semanticLastUse")),"and it does not count as using it, so a loaded model can leave on time");
        await Add("segundo.txt");await Pass();
        Check(loads==2&&Saved("segundo.txt","quiet-engine-a"),"a document to read loads the model again and is saved "+Error());

        await owner.RetireAsync();profile="quiet-engine-b";
        await Add("tercero.txt");await Pass();
        Check(!Saved("tercero.txt","quiet-engine-a"),"a model that changed while it was away saves nothing under the old profile");
        await Pass();
        Check(Saved("tercero.txt","quiet-engine-b")&&!(bool)Get(window,"semanticPassFailed")!,"the next pass plans again with the new model and saves it "+Error());

        // Hidden, with nobody searching, the model leaves as soon as the pass ends and new files are gathered.
        Set(window,"windowVisible",false);Set(window,"lastInteractiveSemanticUse",DateTime.MinValue);
        try
        {
            int before;
            await Add("cuarto.txt");await Pass();
            Check(Saved("cuarto.txt","quiet-engine-b")&&owner.Current is null,"with Scout hidden the model leaves when the pass ends "+Error());
            Check((bool)Call(window,"EngineRests")!,"the next file waits to be read together with others");
            Set(window,"windowVisible",true);
            Check(!(bool)Call(window,"EngineRests")!,"opening Scout ends the wait");
            Set(window,"windowVisible",false);Set(window,"enginePassEnded",DateTime.UtcNow-HiddenEngineRest.OnBattery);
            Check(!(bool)Call(window,"EngineRests")!,"and so does the time agreed");
            before=loads;await Pass();
            Check(loads==before,"a hidden pass with nothing to read still loads nothing "+Error());
            Set(window,"lastInteractiveSemanticUse",DateTime.UtcNow);
            await Add("quinto.txt");await Pass();
            Check(Saved("quinto.txt","quiet-engine-b")&&owner.Current is not null,"after a recent search the model stays for its usual time "+Error());
        }
        finally{Set(window,"windowVisible",window.IsVisible);}
        settings.SemanticEnabled=false;
    }
}
