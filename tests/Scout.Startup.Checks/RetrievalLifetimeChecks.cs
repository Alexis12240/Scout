using System.IO;
using System.Reflection;
using Scout.Core;

internal static partial class Program
{
    static async Task RunRetrievalLifetime(Scout.MainWindow window,IndexStore store,string root)
    {
        var previousStore=Get(window,"semanticStore");
        try
        {
            var doc=store.Documents().First();var vectors=new SemanticStore(Path.Combine(root,"retrieval-lifetime.sqlite"));
            vectors.Put(doc,"retrieval-fixture",["controlled passage"],[new float[]{1,0}],2);
            vectors.Search([1,0],"retrieval-fixture",2,null,default);
            Check(vectors.SearchCacheState.SnapshotBytes>0,"retrieval lifetime fixture has a resident bounded vector snapshot");
            Set(window,"semanticStore",vectors);
            var assembly=typeof(Scout.App).Assembly;
            var optionsType=assembly.GetType("Scout.SemanticEngineOptions")!;
            var options=Activator.CreateInstance(optionsType,BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic,null,new object[]{"LlamaCpp","CPU","CPU","","","Economico"},null)!;
            var session=Activator.CreateInstance(assembly.GetType("Scout.SemanticEngineSession")!,BindingFlags.Instance|BindingFlags.NonPublic,null,new[]{options,Path.Combine(root,"unstarted-model")},null)!;
            await InstallSession(window,session);
            Set(window,"semanticLastUse",DateTime.UtcNow);
            await (Task)Call(window,"FinishSemanticPassModel")!;
            Check(ReferenceEquals(Get(window,"semanticWorker"),session),"successful index completion preserves the model session through idle grace");
            Set(window,"semanticLastUse",DateTime.UtcNow-TimeSpan.FromSeconds(20));Call(window,"ReleaseIdleModel");
            Check(ReferenceEquals(Get(window,"semanticWorker"),session),"recently used model is not unloaded between index completion and the next query");
            Set(window,"semanticPassFailed",true);await (Task)Call(window,"FinishSemanticPassModel")!;Set(window,"semanticPassFailed",false);
            Check(Get(window,"semanticWorker") is null,"failed index pass still retires the owned engine safely");
            await (Task)Get(window,"semanticRelease")!;
            Check(Get(window,"semanticWorker") is null&&vectors.SearchCacheState.SnapshotBytes>0,"model retirement preserves the independent retrieval snapshot without starting inference");
            vectors.Search([1,0],"retrieval-fixture",2,null,default);
            Check(vectors.SearchCacheState.SnapshotBuilds==1&&vectors.SearchCacheState.CacheHits==1,"query after model retirement reuses vectors instead of reloading SQLite");
            Set(window,"semanticLastUse",DateTime.UtcNow-TimeSpan.FromMinutes(6));
            Set(window,"backgroundSearchReads",1);Call(window,"ReleaseIdleModel");
            Check(vectors.SearchCacheState.SnapshotBytes>0,"idle release never clears resident vectors under an in-flight background view refresh");
            Set(window,"backgroundSearchReads",0);Set(window,"backgroundSearchLastUse",DateTime.UtcNow);Call(window,"ReleaseIdleModel");
            Check(vectors.SearchCacheState.SnapshotBytes>0,"a background view refresh restarts the cache idle window");
            Set(window,"backgroundSearchLastUse",DateTime.UtcNow-TimeSpan.FromMinutes(6));Call(window,"ReleaseIdleModel");
            Check(vectors.SearchCacheState.SnapshotBytes==0,"five-minute idle policy releases cached vectors even after the model is already retired");
        }
        finally
        {
            Set(window,"semanticLastUse",DateTime.UtcNow);
            Set(window,"backgroundSearchReads",0);Set(window,"backgroundSearchLastUse",DateTime.MinValue);
            Set(window,"semanticStore",previousStore!);
        }
    }
}
