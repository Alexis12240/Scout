using Scout.Core;
static class SearchChecks
{
    public static async Task Run(Action<bool,string> check)
    {
        var health=new CoordinatorHealthSupervisor();using var search=new SearchCoordinator(health);var sources=new Sources();
        ComponentHealthSnapshot Read(ScoutComponent kind)=>health.Snapshot.Components.Single(c=>c.Component==kind);
        async Task<SearchDocumentResult> Run(bool semantic)
        {
            using var session=search.Begin();
            try
            {
                var result=await search.SearchDocumentsAsync(session,new("control de recursos",null,SearchQuery.Parse("control de recursos")),sources,new(semantic,false,TimeSpan.Zero),_=>{});
                session.Complete(SearchOutcome.Completed);return result;
            }
            catch{session.Complete(SearchOutcome.Failed);throw;}
        }
        sources.SemanticFailure=true;var failed=await Run(true);
        check(failed.SemanticError is IOException&&failed.Documents.Count>0&&Read(ScoutComponent.SearchSemantic).State==ComponentHealthState.Degraded,"real search coordinator retains useful lexical results while reporting semantic degradation");
        check(Read(ScoutComponent.SearchNames).State==ComponentHealthState.Healthy&&Read(ScoutComponent.SearchLexical).State==ComponentHealthState.Healthy,"semantic failure leaves name and lexical health independent");
        await Run(false);
        check(Read(ScoutComponent.SearchSemantic).CurrentFailureClass==nameof(IOException),"successful lexical-only search cannot falsely recover the semantic component");
        sources.SemanticFailure=false;await Run(true);
        check(Read(ScoutComponent.SearchSemantic) is {State:ComponentHealthState.Healthy,Failed:1,Recovered:1},"successful semantic source recovers its own current health while retaining historical failure");
        sources.BlockNames=true;using var stop=new CancellationTokenSource();using var cancelled=search.Begin(stop.Token);
        var pending=search.SearchDocumentsAsync(cancelled,new("control de recursos",null,SearchQuery.Parse("control de recursos")),sources,new(false,false,TimeSpan.Zero),_=>{});
        await sources.Entered.Task;stop.Cancel();try{await pending;}catch(OperationCanceledException){}
        check(Read(ScoutComponent.SearchNames) is {Cancelled:1,Failed:0,Active:0},"cancelled query drains its source and cannot become a search health fault");
    }
    sealed class Sources:ISearchDocumentSources
    {
        public bool SemanticFailure,BlockNames;
        public readonly TaskCompletionSource Entered=new(TaskCreationOptions.RunContinuationsAsynchronously);
        readonly Hit hit=new("control.txt","C:/synthetic/control.txt","synthetic","control de recursos","Archivo");
        public async Task<IReadOnlyList<Hit>> NamesAsync(SearchDocumentRequest request,CancellationToken token)
        {if(BlockNames){Entered.TrySetResult();await Task.Delay(Timeout.Infinite,token);}return new[]{hit};}
        public Task<IReadOnlyList<Hit>> LexicalAsync(SearchDocumentRequest request,Action<IReadOnlyList<Hit>> ready,CancellationToken token)=>Task.FromResult<IReadOnlyList<Hit>>([hit]);
        public Task<IReadOnlyList<SemanticHit>> SemanticAsync(SearchDocumentRequest request,Action<IReadOnlyList<SemanticHit>> ready,CancellationToken token)
            =>SemanticFailure?throw new IOException("private semantic details"):Task.FromResult<IReadOnlyList<SemanticHit>>([]);
    }
}
