using System.Text.Json;
using Scout;
using Scout.Core;

static class ProjectInspection
{
    internal static async Task Run(string directory,string label)
    {
        if(label is not ("before" or "after" or "expanded" or "versions"))throw new ArgumentException("before, after, expanded or versions");
        directory=Path.GetFullPath(directory);
        using var settings=JsonDocument.Parse(File.ReadAllText(Path.Combine(directory,"settings.json")));
        string Setting(string key)=>settings.RootElement.GetProperty(key).GetString()??"";
        string[] List(string key)=>settings.RootElement.GetProperty(key).EnumerateArray().Select(v=>v.GetString()!).ToArray();
        var options=new SemanticEngineOptions(Setting("SemanticBackend"),Setting("SemanticDevice"),Setting("SemanticNativeDevice"),Setting("SemanticNativeRuntimePath"),Setting("SemanticNativeModelPath"),Setting("SemanticMode"));
        if(!options.Native)throw new InvalidOperationException("Native backend required");
        var paths=NativeSemanticEngineAdapter.ResolveRuntimePaths(options,Path.Combine(Environment.CurrentDirectory,"app"));
        using var session=new SemanticEngineSession(options with{NativeRuntimePath=paths.RuntimePath,NativeModelPath=paths.ModelPath},Path.GetTempPath());
        using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(5));var token=deadline.Token;
        var info=await session.Info(token);
        var store=new IndexStore(Path.Combine(directory,"index.sqlite"),readOnly:true);store.ConfigureAccess(List("Roots"),List("ExcludedFolders"));
        var vectors=new SemanticStore(SemanticEngineSession.NativeStorePath(directory,info.Profile),readOnly:true);
        var live=store.Documents().Where(d=>Setting("SemanticScope")!="Documentos"||new[]{".pdf",".docx",".odt",".txt",".md",".rst",".tex"}.Contains(Path.GetExtension(d.Path).ToLowerInvariant())).ToDictionary(d=>d.Path,StringComparer.OrdinalIgnoreCase);
        var eligible=vectors.CurrentPaths(live.Values,info.Profile);
        var observations=new List<object>();
        // Keep titles and paths for exact local reproduction; never serialize bodies or snippets.
        object Row(Hit hit)=>new{hit.Title,hit.Path,hit.PhraseMatch};
        var evidence=Path.Combine(Environment.CurrentDirectory,".evaluation/section1-relevance-current");
        var queries=JsonSerializer.Deserialize<string[]>(File.ReadAllText(Path.Combine(evidence,label=="versions"?"version-queries.json":label=="expanded"?"expanded-queries.json":"queries.json")))??throw new InvalidDataException("Missing case queries");
        int embedded=0;
        foreach(var query in queries)
        {
            var names=store.SearchNames(query,token:token);var lexical=store.SearchContent(query,token:token);List<SemanticHit> semantic=[];
            if(HybridSearch.ShouldUseSemantic(query))
            {
                var vector=(await session.Embed([query],"query",token))[0];
                embedded++;
                semantic=vectors.Search(vector,info.Profile,info.Dimension,null,token,eligible,100,path=>live.TryGetValue(path,out var doc)&&store.IsCurrent(doc));
            }
            var fused=HybridSearch.Fuse(query,lexical,names,semantic);
            observations.Add(new{query,names=names.Select(Row).ToArray(),lexical=lexical.Select(Row).ToArray(),semantic=semantic.Select(h=>Row(h.Hit)).ToArray(),fused=fused.Select(h=>new{h.Hit.Title,h.Hit.Path,h.Score,h.LexicalRank,h.NameRank,h.SemanticRank,h.Hit.PhraseMatch}).ToArray()});
            Console.WriteLine(query+": "+string.Join(" | ",fused.Take(10).Select(h=>h.Hit.Title)));
        }
        var output=Path.Combine(evidence,"project-"+label+".json");
        File.WriteAllText(output,JsonSerializer.Serialize(new{read_only=true,document_embeddings=0,query_embeddings=embedded,profile=info.Profile,observations,scope="Live local case inspections; registered signatures and access validated. Evaluation artifacts live under the normally excluded .evaluation directory. No statistical quality benchmark or global relevance claim."},new JsonSerializerOptions{WriteIndented=true}));
    }
}
