using Scout;
internal static partial class Program
{
    static void RunContextChecks()
    {
        var context=new SemanticEngineContext();var initial=Options();var edited=Options("LlamaCpp","CPU");
        using(var index=context.Begin(SemanticEngineOperation.Index,initial))
        {
            Check(context.Resolve(edited)==initial,"preference edits cannot replace the engine configuration of an active indexing pass");
            using var query=context.Begin(SemanticEngineOperation.Query,edited);
            Check(query.Options==initial,"query during indexing uses the same immutable runtime configuration");
            index.Dispose();Check(context.Resolve(edited)==initial,"query retains its pinned profile after indexing finishes");
            bool rejected=false;try{context.Begin(SemanticEngineOperation.Index,edited);}catch(InvalidOperationException){rejected=true;}
            Check(rejected,"another index pass cannot replace a runtime pinned by an active query");
        }
        Check(context.Resolve(edited)==edited,"new preferences become eligible only after the prior operations finish");
        using(var verification=context.Begin(SemanticEngineOperation.Verification,initial))
        {
            using var query=context.Begin(SemanticEngineOperation.Query,edited);verification.Dispose();
            Check(context.Resolve(edited)==initial,"verification and a concurrent query cannot swap model profiles between requests");
        }
        var old=context.Begin(SemanticEngineOperation.Query,initial);old.Dispose();
        using(var newer=context.Begin(SemanticEngineOperation.Query,edited))
        {old.Dispose();Check(context.Resolve(initial)==edited,"late disposal cannot remove a newer operation's settings snapshot");}
    }
}
