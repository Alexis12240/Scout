using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Scout;
using Scout.Core;

if(args.Length==0||(args.Length==1&&args[0]=="--self-checks")){await QualitySelfChecks.Run();return;}
if(args.Length==3&&args[0]=="--inspect-project") {await ProjectInspection.Run(args[1],args[2]);return;}
if(args.Length==3&&args[0]=="--refresh-extraction")
{try{await ExtractionRefresh.Run(args[1],args[2]);}catch(Exception error){Console.Error.WriteLine(error);Environment.ExitCode=1;}return;}

// Opt-in local evaluation: no document inference, no reindex, no excerpts in output.
if(args.Length!=3||args[0]!="--evaluate")
    throw new ArgumentException("Usage: --evaluate <completeBackupDirectory> <newEvaluationDirectory>");
string workspace=Path.GetFullPath(Environment.CurrentDirectory);
if(!File.Exists(Path.Combine(workspace,"src/Scout.Core/Scout.Core.csproj")))throw new InvalidOperationException("Run from Scout-dev.");
string backup=Path.GetFullPath(args[1]),output=Path.GetFullPath(args[2]);
void Require(bool ok,string code){if(!ok)throw new InvalidDataException(code);}
Require(ContentAccessPolicy.IsWithin(backup,Path.GetFullPath(Path.Combine(workspace,"../backups"))),"backup_outside_workspace_backups");
Require(ContentAccessPolicy.IsWithin(output,Path.Combine(workspace,".evaluation")),"output_outside_evaluation");
foreach(string path in new[]{backup,output})
    for(var cursor=new DirectoryInfo(path);cursor is not null;cursor=cursor.Parent)
        Require(!cursor.Exists||(cursor.Attributes&FileAttributes.ReparsePoint)==0,"reparse_directory_rejected");
Require(!Directory.Exists(output),"output_must_be_new");
Require(!Process.GetProcessesByName("Scout").Any()&&!Process.GetProcessesByName("llama-server").Any(),"active_scout_or_native_process");
Directory.CreateDirectory(output);
string stage="snapshot-verification";
var report=new Dictionary<string,object?>{{"schema",1},{"completed",false},{"relevance_validated",false},{"document_embeddings",0},{"query_embeddings",0},{"snippet_logging",false},{"scope","Two fixed user queries only; no gold labels for the credential query; no UI latency or statistical benchmark."}};
var hashes=new Dictionary<string,string>();
SemanticEngineSession? session=null;int? ownedPid=null;
using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(12));var token=deadline.Token;
string Digest(string path){using var stream=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(stream));}
double Milliseconds(Action action){var watch=Stopwatch.StartNew();action();return watch.Elapsed.TotalMilliseconds;}
int? Rank(IEnumerable<Hit> hits,string name){int rank=0;foreach(var hit in hits){rank++;if(Path.GetFileName(hit.Path).Equals(name,StringComparison.OrdinalIgnoreCase))return rank;}return null;}
string[] targets=["Reporte_Practica_01_Mamdani.pdf","2da versión PDS II Unidad 1.pdf"];
try
{
    using var manifest=JsonDocument.Parse(File.ReadAllText(Path.Combine(backup,"manifest.json")));
    string semanticName=Directory.GetFiles(backup,"semantic-native-*.sqlite").Select(Path.GetFileName).Single()!;
    foreach(string name in manifest.RootElement.EnumerateArray().Select(r=>r.GetProperty("Name").GetString()!))
    {
        token.ThrowIfCancellationRequested();string source=Path.Combine(backup,name);
        Require(!File.Exists(source+"-wal")||new FileInfo(source+"-wal").Length==0,"backup_has_wal");
        string hash=Digest(source);hashes[name]=hash;
        var row=manifest.RootElement.EnumerateArray().Single(r=>r.GetProperty("Name").GetString()==name);
        Require(hash.Equals(row.GetProperty("SHA256").GetString(),StringComparison.OrdinalIgnoreCase),"backup_manifest_mismatch");
    }
    using var settings=JsonDocument.Parse(File.ReadAllText(Path.Combine(backup,"settings.json")));
    string Setting(string name)=>settings.RootElement.GetProperty(name).GetString()!;
    string[] List(string name)=>settings.RootElement.GetProperty(name).EnumerateArray().Select(x=>x.GetString()!).ToArray();
    Require(Setting("SemanticBackend")=="LlamaCpp","configured_backend_not_native");
    var options=new SemanticEngineOptions("LlamaCpp",Setting("SemanticDevice"),Setting("SemanticNativeDevice"),Path.Combine(workspace,".evaluation/llama-b11671-vulkan/llama-server.exe"),Path.Combine(workspace,".evaluation/embeddinggemma-2-Q8_0.gguf"),Setting("SemanticMode"));
    stage="native-profile-load";session=new SemanticEngineSession(options,output);
    var loadWatch=Stopwatch.StartNew();var info=await session.Info(token);ownedPid=session.ProcessId;
    report["cold_model_and_artifact_verification_ms"]=loadWatch.Elapsed.TotalMilliseconds;
    Require(session.StorePath==Path.Combine(output,semanticName),"verified_profile_does_not_match_snapshot");
    report["profile"]=info.Profile;report["dimension"]=info.Dimension;report["device"]=session.DeviceDescription;report["power_policy"]=session.PowerDescription;
    stage="readonly-backup-stores-open";var store=new IndexStore(Path.Combine(backup,"index.sqlite"),readOnly:true);store.ConfigureAccess(List("Roots"),List("ExcludedFolders"));
    var semantic=new SemanticStore(Path.Combine(backup,semanticName),readOnly:true);
    report["database_mode"]="read-only backup; no duplicate personal indices";
    bool InScope(string path)=>Setting("SemanticScope")!="Documentos"||new[]{".pdf",".docx",".odt",".txt",".md",".rst",".tex"}.Contains(Path.GetExtension(path).ToLowerInvariant());
    report["lexical_documents"]=store.Count();var semanticState=semantic.State();report["semantic_state"]=new{semanticState.Documents,semanticState.Chunks,semanticState.Pending};
    var measurements=new List<object>();int queryCount=0;
    foreach(string query in new[]{"un error","contraseña de ignis"})
    {
        queryCount++;float[]? vector=null;
        for(int repetition=0;repetition<2;repetition++)
        {
            stage=$"query-{queryCount}-"+(repetition==0?"first":"cached");var total=Stopwatch.StartNew();
            List<Hit> names=[],lexical=[];List<SemanticHit> semanticHits=[];
            double namesMs=Milliseconds(()=>names=store.SearchNames(query,null,token));
            double lexicalMs=Milliseconds(()=>lexical=store.SearchContent(query,null,token));
            var encode=Stopwatch.StartNew();bool cacheHit=vector is not null;
            if(vector is null){vector=(await session.Embed([query],"query",token))[0];report["query_embeddings"]=queryCount;}
            double embeddingMs=encode.Elapsed.TotalMilliseconds;ownedPid=session.ProcessId;
            var eligibility=Stopwatch.StartNew();var live=store.Documents().Where(d=>InScope(d.Path)).ToDictionary(d=>d.Path,StringComparer.OrdinalIgnoreCase);
            var eligible=semantic.CurrentPaths(live.Values,info.Profile);double eligibilityMs=eligibility.Elapsed.TotalMilliseconds;
            double retrievalMs=Milliseconds(()=>
            {
                semanticHits=semantic.Search(vector,info.Profile,info.Dimension,null,token,eligible,100,path=>live.TryGetValue(path,out var doc)&&store.IsCurrent(doc));
                semanticHits=semanticHits.Where(h=>live.TryGetValue(h.Hit.Path,out var doc)&&store.IsCurrent(doc)).ToList();
            });
            IReadOnlyList<HybridSearchHit> fused=[];double fusionMs=Milliseconds(()=>fused=HybridSearch.Fuse(query,lexical,names,semanticHits));
            // Only the two user-known PDF names are allowed outside memory. No paths,
            // arbitrary titles, snippets, or plaintext credential values are serialized.
            object[] knownRanks=queryCount==1?targets.Select(name=>(object)new{document=name,names_rank=Rank(names,name),lexical_rank=Rank(lexical,name),semantic_rank=Rank(semanticHits.Select(h=>h.Hit),name),fused_rank=Rank(fused.Select(h=>h.Hit),name),in_lexical_catalog=live.Values.Any(d=>Path.GetFileName(d.Path).Equals(name,StringComparison.OrdinalIgnoreCase)),current_semantic=eligible.Any(path=>Path.GetFileName(path).Equals(name,StringComparison.OrdinalIgnoreCase))}).ToArray():[];
            var cache=semantic.SearchCacheState;
            measurements.Add(new{query_id=queryCount,query,pass=repetition==0?"first":"cached",names_ms=namesMs,lexical_ms=lexicalMs,query_embedding_ms=embeddingMs,query_embedding_cache_hit=cacheHit,eligibility_ms=eligibilityMs,retrieval_and_access_filter_ms=retrievalMs,fusion_ms=fusionMs,total_ms=total.Elapsed.TotalMilliseconds,names_candidates=names.Count,lexical_candidates=lexical.Count,semantic_candidates=semanticHits.Count,fused_candidates=fused.Count,eligible_documents=eligible.Count,known_ranks=knownRanks,snapshot_builds=cache.SnapshotBuilds,snapshot_hits=cache.CacheHits,snapshot_bytes=cache.SnapshotBytes});
        }
    }
    report["measurements"]=measurements;report["completed"]=true;stage="complete";
}
catch(Exception error)
{
    report["failure_stage"]=stage;report["error_type"]=error.GetType().Name;
    // Exception messages can include document paths or native responses. Omit them.
    report["failure_reason"]="Evaluation incomplete; inspect this stage locally. No backend substitution or reindex attempted.";
    Environment.ExitCode=1;
}
finally
{
    session?.Dispose();bool cleaned=true;
    if(ownedPid is int pid){try{using var process=Process.GetProcessById(pid);await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));cleaned=process.HasExited;}catch(ArgumentException){}catch(TimeoutException){cleaned=false;}}
    SqliteConnection.ClearAllPools();report["owned_process_cleaned"]=cleaned;
    report["source_snapshots_unchanged"]=hashes.All(pair=>Digest(Path.Combine(backup,pair.Key))==pair.Value);
    if(!cleaned||!(bool)report["source_snapshots_unchanged"]!){report["completed"]=false;Environment.ExitCode=1;}
    report["stage"]=stage;report["source_snapshot_sha256"]=hashes;
    await File.WriteAllTextAsync(Path.Combine(output,"quality-report.json"),JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));
    Console.WriteLine(JsonSerializer.Serialize(new{completed=report["completed"],stage,query_embeddings=report["query_embeddings"],owned_process_cleaned=cleaned}));
}
