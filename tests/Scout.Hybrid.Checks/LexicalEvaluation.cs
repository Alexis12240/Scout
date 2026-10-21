using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Scout.Core;

static class LexicalEvaluation
{
    public static void Run(string[] args)
    {
        if(args.Length!=4||args[0]!="--lexical-only")throw new ArgumentException("--lexical-only <evaluationIndex> <backupSettings> <newOutputDirectory>");
        string source=Path.GetFullPath(args[1]),settingsPath=Path.GetFullPath(args[2]),output=Path.GetFullPath(args[3]);
        var workspace=Path.GetFullPath(Environment.CurrentDirectory);
        void Require(bool pass,string code){if(!pass)throw new InvalidOperationException(code);}
        Require(ContentAccessPolicy.IsWithin(source,Path.Combine(workspace,".evaluation")),"source_outside_evaluation");
        Require(ContentAccessPolicy.IsWithin(settingsPath,Path.GetFullPath(Path.Combine(workspace,"../backups"))),"settings_outside_backup");
        Require(ContentAccessPolicy.IsWithin(output,Path.Combine(workspace,".evaluation"))&&!Directory.Exists(output),"new_evaluation_output_required");
        foreach(string item in new[]{source,settingsPath,output})
            for(var cursor=new DirectoryInfo(Path.GetDirectoryName(item)!);cursor is not null;cursor=cursor.Parent)
                Require(!cursor.Exists||(cursor.Attributes&FileAttributes.ReparsePoint)==0,"reparse_directory_rejected");
        Require(!File.Exists(source+"-wal")||new FileInfo(source+"-wal").Length==0,"uncheckpointed_source_rejected");
        string Hash(string path){using var stream=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(stream));}
        var originalHash=Hash(source);var settingsHash=Hash(settingsPath);
        Directory.CreateDirectory(output);var copy=Path.Combine(output,"index.sqlite");File.Copy(source,copy);
        Require(Hash(copy)==originalHash,"copy_hash_mismatch");
        using var settings=JsonDocument.Parse(File.ReadAllText(settingsPath));
        string[] List(string key)=>settings.RootElement.GetProperty(key).EnumerateArray().Select(e=>e.GetString()!).ToArray();
        var store=new IndexStore(copy);store.ConfigureAccess(List("Roots"),List("ExcludedFolders"));
        string[] targets=["Reporte_Practica_01_Mamdani.pdf","2da versión PDS II Unidad 1.pdf"];
        int? Rank(IEnumerable<Hit> hits,string target){int i=0;foreach(var hit in hits){i++;if(Path.GetFileName(hit.Path).Equals(target,StringComparison.OrdinalIgnoreCase))return i;}return null;}
        var rows=new List<object>();
        using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(3));
        foreach(var query in new[]{"un error","contraseña de ignis"})
        for(int pass=0;pass<2;pass++)
        {
            var watch=Stopwatch.StartNew();var names=store.SearchNames(query,token:deadline.Token);double namesMs=watch.Elapsed.TotalMilliseconds;
            watch.Restart();var hits=store.SearchContent(query,token:deadline.Token);double contentMs=watch.Elapsed.TotalMilliseconds;
            var fused=HybridSearch.Fuse(query,hits,names);
            var ranks=query=="un error"?targets.Select(target=>(object)new{document=target,lexical_rank=Rank(hits,target),fused_without_semantic_rank=Rank(fused.Select(h=>h.Hit),target),exact_phrase=hits.Any(h=>Path.GetFileName(h.Path).Equals(target,StringComparison.OrdinalIgnoreCase)&&h.PhraseMatch)}).ToArray():[];
            rows.Add(new{query,pass=pass==0?"first":"repeat",names_ms=namesMs,content_ms=contentMs,names_count=names.Count,content_count=hits.Count,exact_phrase_count=hits.Count(h=>h.PhraseMatch),known_ranks=ranks});
        }
        SqliteConnection.ClearAllPools();bool preserved=Hash(source)==originalHash&&Hash(settingsPath)==settingsHash;
        var report=new{completed=preserved,scope="Lexical-only candidate retrieval and fusion without semantic evidence; no cold-cache claim or credential relevance labels.",query_embeddings=0,document_embeddings=0,snippet_logging=false,source_and_settings_unchanged=preserved,measurements=rows};
        File.WriteAllText(Path.Combine(output,"lexical-report.json"),JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));
        Require(preserved,"source_changed");Console.WriteLine(JsonSerializer.Serialize(report));
    }
}
