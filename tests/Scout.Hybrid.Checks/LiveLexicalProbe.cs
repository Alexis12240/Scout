using System.Diagnostics;
using System.Text.Json;
using Scout.Core;

internal static class LiveLexicalProbe
{
    internal static void RunName(string[] args)
    {
        if(args.Length!=4)throw new ArgumentException("--live-name-readonly <Scout data> <query> <new report.json>");
        string data=Path.GetFullPath(args[1]),report=Path.GetFullPath(args[3]);
        string expected=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Scout");
        if(!data.Equals(expected,StringComparison.OrdinalIgnoreCase)||File.Exists(report))throw new InvalidOperationException("Existing Scout data and new report required.");
        var settings=JsonSerializer.Deserialize<ScoutSettings>(File.ReadAllText(Path.Combine(data,"settings.json")))!;
        var store=new IndexStore(Path.Combine(data,"index.sqlite"),readOnly:true);store.ConfigureAccess(settings.Roots,settings.ExcludedFolders);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var clock=Stopwatch.StartNew();var names=store.SearchNames(args[2],token:deadline.Token);clock.Stop();
        var result=new{scope="Live read-only filename retrieval; no document bodies, model or UI",query=args[2],elapsed_ms=clock.Elapsed.TotalMilliseconds,
            results=names.Take(5).Select((hit,i)=>new{rank=i+1,hit.Title,hit.Path,exact=DocumentNameRanking.Exact(hit.Title,args[2])})};
        File.WriteAllText(report,JsonSerializer.Serialize(result,new JsonSerializerOptions{WriteIndented=true}));Console.WriteLine(File.ReadAllText(report));
    }
    internal static void Run(string[] args)
    {
        if(args.Length!=3)throw new ArgumentException("--live-lexical-readonly <Scout data> <new report.json>");
        string data=Path.GetFullPath(args[1]),report=Path.GetFullPath(args[2]);
        string expected=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Scout");
        if(!data.Equals(expected,StringComparison.OrdinalIgnoreCase)||File.Exists(report))throw new InvalidOperationException("Existing Scout data and new report required.");
        var settings=JsonSerializer.Deserialize<ScoutSettings>(File.ReadAllText(Path.Combine(data,"settings.json")))!;
        var store=new IndexStore(Path.Combine(data,"index.sqlite"),readOnly:true);store.ConfigureAccess(settings.Roots,settings.ExcludedFolders);
        string[] targets=["2da versión PDS II Unidad 1.pdf","Reporte_Practica_01_Mamdani.pdf"];
        int? Rank(IEnumerable<Hit> hits,string title){int rank=0;foreach(var hit in hits){rank++;if(hit.Title.Equals(title,StringComparison.OrdinalIgnoreCase))return rank;}return null;}
        var records=new List<object>();
        foreach(string query in new[]{"un error","edge","network","sonidos"})
        {
            var clock=Stopwatch.StartNew();var names=store.SearchNames(query);double namesMs=clock.Elapsed.TotalMilliseconds;clock.Restart();
            double? phraseMs=null;IReadOnlyList<Hit>? initial=null;
            var content=store.SearchContent(query,phraseReady:h=>{phraseMs=clock.Elapsed.TotalMilliseconds;initial=h;});double contentMs=clock.Elapsed.TotalMilliseconds;
            var combined=HybridSearch.Fuse(query,content,names).Select(h=>h.Hit).ToArray();
            records.Add(new{query,names_ms=namesMs,content_ms=contentMs,phrase_ms=phraseMs,names_count=names.Count,content_count=content.Count,known_pdfs=query=="un error"?targets.Select(t=>new{document=t,initial_rank=Rank(initial??[],t),content_rank=Rank(content,t),fused_without_model_rank=Rank(combined,t),page=content.FirstOrDefault(h=>h.Title==t)?.Media?.Page}).ToArray():null});
        }
        File.WriteAllText(report,JsonSerializer.Serialize(new{scope="Live read-only lexical stores; known PDF ranks only; no model, UI or relevance claim for other queries",core_sha256=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(typeof(IndexStore).Assembly.Location))),records},new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine(File.ReadAllText(report));
    }
}
