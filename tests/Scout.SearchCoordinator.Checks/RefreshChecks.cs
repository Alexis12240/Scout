using Scout.Core;
using Microsoft.Data.Sqlite;
static class RefreshChecks
{
    static TaskCompletionSource Signal()=>new(TaskCreationOptions.RunContinuationsAsynchronously);
    static Hit H(string name)=>new(name,"C:/fixture/"+name,"fixture","","Archivo");
    public static async Task Run(Action<bool,string> check)
    {
        var request=new SearchDocumentRequest("audio de prueba",null,SearchQuery.Parse("audio de prueba"));
        using var coordinator=new SearchCoordinator();using var session=coordinator.Begin();
        var sources=new Sources {Names=(_,_)=>Task.FromResult<IReadOnlyList<Hit>>([H("name")]),Lexical=(_,_,_)=>Task.FromResult<IReadOnlyList<Hit>>([H("lexical")]),Semantic=(_,_,_)=>Task.FromResult<IReadOnlyList<SemanticHit>>([new(H("media-new"),1)])};
        check(await coordinator.RefreshDocumentsAsync(session,request,sources) is null&&sources.Requests.Count==0,"refresh cannot run before the original view completes");
        session.TryPublish(SearchPublicationStage.Complete,()=>{});session.Complete(SearchOutcome.Completed);
        var refreshed=await coordinator.RefreshDocumentsAsync(session,request,sources);
        check(refreshed!.Documents.SequenceEqual(HybridSearch.Fuse(request.Query,[H("lexical")],[H("name")],[new(H("media-new"),1)]).Select(h=>h.Hit)),"completed view refresh recomputes original RRF from fresh names lexical and saved semantic retrieval");
        check(session.TryPublish(SearchPublicationStage.Complete,()=>{})&&coordinator.Snapshot is {Active:0,Completed:1},"same-session final refresh publishes without counting a second model query or completion");
        sources.Requests.Clear();var explicitView=await coordinator.RefreshDocumentsAsync(session,request,sources,true);
        check(sources.Requests.Count==1&&explicitView!.Documents.Single()==H("media-new"),"explicit semantic view refresh preserves its semantic-only ranking");
        var entered=Signal();var drain=Signal();sources.Semantic=async(_,_,_)=>{entered.TrySetResult();await drain.Task;return [new(H("late"),1)];};
        var running=coordinator.RefreshDocumentsAsync(session,request,sources,true);await entered.Task;
        check(await coordinator.RefreshDocumentsAsync(session,request,sources,true) is null,"one completed view cannot accumulate concurrent refresh tasks");
        using var next=coordinator.Begin();drain.SetResult();bool cancelled=false;try{await running;}catch(OperationCanceledException){cancelled=true;}
        check(cancelled&&!session.TryPublish(SearchPublicationStage.Complete,()=>throw new Exception("stale view")),"late refresh that ignores cancellation cannot replace the newer query");
        next.Complete(SearchOutcome.Completed);entered=Signal();drain=Signal();
        using var scope=new CancellationTokenSource();var scoped=coordinator.RefreshDocumentsAsync(next,request,sources,true,scope.Token);await entered.Task;scope.Cancel();
        check(!scoped.IsCompleted,"scope cancellation does not pretend that an admitted saved-source read has drained");
        drain.SetResult();cancelled=false;try{await scoped;}catch(OperationCanceledException){cancelled=true;}
        check(cancelled&&next.IsCurrent&&coordinator.Health.Snapshot.Components.Single(c=>c.Component==ScoutComponent.SearchSemantic).State==ComponentHealthState.Healthy,"scope cancellation drains saved retrieval without cancelling unrelated query ownership or faulting source health");
        sources.Semantic=(_,_,_)=>throw new IOException("synthetic store outage");bool failed=false;try{await coordinator.RefreshDocumentsAsync(next,request,sources,true);}catch(IOException){failed=true;}
        check(failed&&coordinator.Health.Snapshot.Components.Single(c=>c.Component==ScoutComponent.SearchSemantic).State==ComponentHealthState.Degraded,"failed saved retrieval is supervised and leaves publication to the caller");
        sources.Semantic=(_,_,_)=>Task.FromResult<IReadOnlyList<SemanticHit>>([new(H("recovered"),1)]);
        check((await coordinator.RefreshDocumentsAsync(next,request,sources,true))!.Documents.Single()==H("recovered"),"failed refresh releases its lane and permits a later verified recovery");
        await Saved(check);
    }
    static float[] V(){var v=new float[256];v[0]=1;return v;}
    static async Task Saved(Action<bool,string> check)
    {
        string folder=Path.Combine(Path.GetTempPath(),"scout-saved-query-"+Guid.NewGuid().ToString("N")),root=Path.Combine(folder,"files");Directory.CreateDirectory(root);
        try
        {
            string textFile=Path.Combine(root,"manual.txt"),image=Path.Combine(root,"after.png");File.WriteAllText(textFile,"audio de prueba y herramientas");File.WriteAllText(image,"synthetic published image");
            var index=new IndexStore(Path.Combine(folder,"catalog.sqlite"));index.ConfigureAccess([root]);await index.IndexMetadataAsync([root],null,default);while(await index.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256)>0){}
            var text=index.Documents().Single(d=>d.Path==textFile);var picture=index.MediaDocuments().Single();
            var vectors=new SemanticStore(Path.Combine(folder,"vectors.sqlite"));vectors.Put(text,"profile",[index.DocumentBody(textFile)],[V()],256);
            var media=new MultimodalStore(Path.Combine(folder,"media.sqlite"));var vector=V();var filters=new List<SearchFilter>();
            var request=new SearchDocumentRequest("prueba",null,new("prueba",filters));var saved=new SavedSemanticQuery(request,"profile",256,vector,"media-profile",vector);
            vector[0]=0;filters.Add(new("ext",".doesnotexist"));
            var before=await saved.SearchAsync(index,vectors,media,_=>true,default);
            check(before.Count==1&&before[0].Hit.Path==textFile,"saved query owns its vectors and filters even if encoder output or caller lists are mutated");
            media.Publish(new(picture.Path,picture.Title,picture.Root,picture.Stamp,picture.Bytes,"media-profile","complete","synthetic publication",picture.RevisionEpoch),[new("unit","image",null,null,null,V())],()=>index.IsMediaCurrent(picture));
            var after=await saved.SearchAsync(index,vectors,media,_=>true,default);
            check(after.Count==2&&after.Any(h=>h.Hit.Path==picture.Path),"same saved representation sees newly committed media without an encoder interface or a model session");
            check((await saved.SearchAsync(index,vectors,media,p=>p!=picture.Path,default)).All(h=>h.Hit.Path!=picture.Path),"saved retrieval rechecks the current semantic scope rather than cached eligibility");
            index.ConfigureAccess([root],[image]);
            check((await saved.SearchAsync(index,vectors,media,_=>true,default)).All(h=>h.Hit.Path!=image),"new exclusions immediately suppress previously published media during saved retrieval");
            index.ConfigureAccess([root],[]);
            using(var db=new SqliteConnection("Data Source="+index.DatabasePath)){db.Open();using var c=db.CreateCommand();c.CommandText="UPDATE files SET content_epoch=content_epoch+1 WHERE path=$p";c.Parameters.AddWithValue("$p",image);c.ExecuteNonQuery();}
            check((await saved.SearchAsync(index,vectors,media,_=>true,default)).All(h=>h.Hit.Path!=image),"revision-epoch change rejects a stale media unit even though size date and vector are unchanged");
            var other=new SavedSemanticQuery(request with{Filter=SearchQuery.Parse("prueba")},"other-profile",256,V(),"other-media",V());
            check((await other.SearchAsync(index,vectors,media,_=>true,default)).Count==0,"saved text and multimedia representations remain isolated by verified profiles");
            bool rejected=false;try{_ = new SavedSemanticQuery(request,"profile",256,new float[256],"media",V());}catch(ArgumentException){rejected=true;}
            check(rejected,"invalid zero query vectors cannot become a saved representation");
            rejected=false;try{_ = new SavedSemanticQuery(request,"profile",384,new float[384],"media",V());}catch(ArgumentOutOfRangeException){rejected=true;}
            check(rejected,"native multimedia replay rejects incompatible dimensions instead of changing a profile contract");
            using var stop=new CancellationTokenSource();stop.Cancel();bool cancelled=false;try{await saved.SearchAsync(index,vectors,media,_=>true,stop.Token);}catch(OperationCanceledException){cancelled=true;}
            check(cancelled,"cancelled saved retrieval does not acquire a query admission or publish cached results");
        }
        finally{SqliteConnection.ClearAllPools();Directory.Delete(folder,true);}
    }
}
