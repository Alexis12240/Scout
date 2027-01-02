using System.IO;
using System.Reflection;
using System.Windows.Controls;
using System.Windows.Threading;
using Scout.Core;

internal static partial class Program
{
    static async Task RunCatalogLiveChecks(Scout.MainWindow window,IndexStore store,string library,string root)
    {
        var settings=(ScoutSettings)Get(window,"settings")!;
        settings.SemanticEnabled=false;
        var query=(TextBox)Get(window,"QueryBox")!;
        query.Text="zoomit";((DispatcherTimer)Get(window,"searchTimer")!).Stop();
        var folder=Path.Combine(library,"ZoomIt");Directory.CreateDirectory(folder);
        var zip=Path.Combine(library,"ZoomIt.zip");File.WriteAllText(zip,"fixture zip name");
        await store.UpdatePathsAsync([folder,zip],[library]);
        await ((Task)Call(window,"RefreshResults",false)!).WaitAsync(TimeSpan.FromSeconds(20));
        Check(Hits(window).Any(h=>h.Path==folder&&h.Kind=="Carpeta"),"production UI shows extracted folder alongside archive");
        Check(Hits(window).Any(h=>h.Path==zip&&h.Kind=="Archivo"),"folder result preserves archive result");
        var refresh=(Func<Task<bool>>)Get(window,"refreshCurrentDocuments")!;
        Check(await refresh(),"completed view refreshes without starting another foreground search");
        Check(Hits(window).Count(h=>h.Path==folder)==1,"repeated publications do not duplicate folders");

        var retainedFile=Path.Combine(library,"guia-preservada.txt");File.WriteAllText(retainedFile,"contenido independiente");
        await store.UpdatePathsAsync([retainedFile],[library]);
        settings.SemanticEnabled=true;
        var coordinator=(SearchCoordinator)Get(window,"searchCoordinator")!;
        var session=coordinator.Begin();session.Complete(SearchOutcome.Completed);
        var sourceType=typeof(Scout.MainWindow).GetNestedType("WindowSearchSources",BindingFlags.NonPublic)!;
        var source=Activator.CreateInstance(sourceType,BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic,null,[window,session,null],null)!;
        sourceType.GetProperty("RetainedSemanticHits",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(source,new SemanticHit[]{new(new("Guía",retainedFile,"fixture","evidencia semántica guardada","Archivo"),0.8f)});
        IReadOnlyList<Hit> published=[];
        // As after a real search by meaning: the window keeps the query, and looks at its own controls to know if it still applies.
        var request=new SearchDocumentRequest("zoomit",null,SearchQuery.Parse("zoomit"));var vector=new float[256];vector[0]=1;
        var engine=Get(window,"ConfiguredEngineOptions")!;var viewType=typeof(Scout.MainWindow).GetNestedType("SemanticViewRefresh",BindingFlags.NonPublic)!;
        Set(window,"semanticViewRefresh",Activator.CreateInstance(viewType,BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic,null,
            [session,new SavedSemanticQuery(request,"perfil",256,vector,"medios",vector),new SemanticStore(Path.Combine(root,"vista-guardada.sqlite")),
            (string)engine.GetType().GetProperty("Key",BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic)!.GetValue(engine)!,"otra consulta","",0,0L,null,null],null));
        Call(window,"RegisterDocumentRefresh",session,new SearchDocumentRequest("zoomit",null,SearchQuery.Parse("zoomit")),source,true,new Action<IReadOnlyList<Hit>>(hits=>published=hits));
        Set(window,"semanticResultsVisible",true);
        refresh=(Func<Task<bool>>)Get(window,"refreshCurrentDocuments")!;
        var moved=folder+" actualizado";Directory.Move(folder,moved);
        await store.UpdatePathsAsync([folder,moved],[library]);
        Check(await refresh(),"catalog updates refresh a view that already contains semantic results");
        Check(published.Any(h=>h.Path==moved)&&published.All(h=>h.Path!=folder),"renamed folder replaces old path in the same query");
        Check(published.Any(h=>h.Path==retainedFile),"refresh preserves prior semantic evidence without model inference");
        File.Delete(retainedFile);await store.UpdatePathsAsync([retainedFile],[library]);
        Check(await refresh()&&published.All(h=>h.Path!=retainedFile),"removed files cannot survive in retained semantic candidates");
        query.Text="otra consulta";((DispatcherTimer)Get(window,"searchTimer")!).Stop();
        Check(!await refresh(),"old query refresh cannot publish over new user input");
        settings.SemanticEnabled=false;
    }
}
