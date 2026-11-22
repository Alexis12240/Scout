using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Scout;
using Scout.Core;

// Explicit opt-in, two known names only. All writes stay in a new evaluation directory.
if(args.Length!=3||args[0] is not ("--diagnose" or "--repair"))throw new ArgumentException("Usage: --diagnose|--repair <evaluation-source> <new-evaluation-output>");
var workspace=Path.GetFullPath(Environment.CurrentDirectory);
var source=Path.GetFullPath(args[1]);var output=Path.GetFullPath(args[2]);bool repair=args[0]=="--repair";
void Require(bool ok,string code){if(!ok)throw new InvalidDataException(code);}
foreach(var path in new[]{source,output})
{
    Require(ContentAccessPolicy.IsWithin(path,Path.Combine(workspace,".evaluation")),"outside_evaluation");
    for(var cursor=new DirectoryInfo(path);cursor is not null;cursor=cursor.Parent)Require(!cursor.Exists||(cursor.Attributes&FileAttributes.ReparsePoint)==0,"reparse_rejected");
}
Require(!Directory.Exists(output),"new_directory_required");
Require(!Process.GetProcessesByName("Scout").Any()&&!Process.GetProcessesByName("llama-server").Any(),"active_process_guard");
Directory.CreateDirectory(output);
string[] names=["Reporte_Practica_01_Mamdani.pdf","2da versión PDS II Unidad 1.pdf"];
string semanticName=Directory.GetFiles(source,"semantic-native-*.sqlite").Select(Path.GetFileName).Single()!;
var sourceFiles=new[]{"index.sqlite",semanticName}.SelectMany(n=>new[]{n,n+"-wal",n+"-shm"}).Where(n=>File.Exists(Path.Combine(source,n))).ToArray();
string HashFile(string file){using var stream=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite);return Convert.ToHexString(SHA256.HashData(stream));}
var hashes=sourceFiles.ToDictionary(n=>n,n=>HashFile(Path.Combine(source,n)));
var report=new Dictionary<string,object?>{{"completed",false},{"repair_requested",repair},{"scope","Two known PDFs; isolated copy only; no global quality claim"},{"document_embeddings",0},{"query_embeddings",0},{"snippet_logging",false}};
string stage="snapshot";SemanticEngineSession? session=null;int? ownedPid=null;
using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(15));var token=deadline.Token;
SqliteConnection Open(string path,bool readOnly=false){var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Mode=readOnly?SqliteOpenMode.ReadOnly:SqliteOpenMode.ReadWriteCreate,Pooling=false}.ToString());db.Open();return db;}
int? Rank(IEnumerable<Hit> hits,string name){int rank=0;foreach(var hit in hits){rank++;if(Path.GetFileName(hit.Path).Equals(name,StringComparison.OrdinalIgnoreCase))return rank;}return null;}
var paths=new List<string>();
Dictionary<string,object> Fingerprints(string lexical,string semantic)
{
    var result=new Dictionary<string,object>();
    foreach(var spec in new[]{(lexical,"files"),(semantic,"semantic_documents"),(semantic,"semantic_chunks"),(semantic,"semantic_pending")})
    {
        using var db=Open(spec.Item1,true);using var c=db.CreateCommand();
        c.CommandText=$"SELECT * FROM {spec.Item2} WHERE path NOT IN ($a,$b) ORDER BY path"+(spec.Item2 is "semantic_chunks" or "semantic_pending"?",ordinal":"");
        c.Parameters.AddWithValue("$a",paths[0]);c.Parameters.AddWithValue("$b",paths[1]);using var rows=c.ExecuteReader();using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);long count=0;
        while(rows.Read()){count++;for(int i=0;i<rows.FieldCount;i++){var value=rows.GetValue(i);var bytes=value is byte[] blob?blob:Encoding.UTF8.GetBytes(Convert.ToString(value,System.Globalization.CultureInfo.InvariantCulture)??"");hash.AppendData(BitConverter.GetBytes(bytes.Length));hash.AppendData(bytes);}}
        result[spec.Item2]=new{count,sha256=Convert.ToHexString(hash.GetHashAndReset())};
    }
    return result;
}
try
{
    foreach(string name in new[]{"index.sqlite",semanticName})
    {
        using var original=Open(Path.Combine(source,name),true);using var copy=Open(Path.Combine(output,name));original.BackupDatabase(copy);
    }
    string indexPath=Path.Combine(output,"index.sqlite"),semanticPath=Path.Combine(output,semanticName);
    using var settings=JsonDocument.Parse(File.ReadAllText(Path.Combine(workspace,"../backups/2026-10-18_113536/settings.json")));
    string Setting(string name)=>settings.RootElement.GetProperty(name).GetString()!;
    string[] List(string name)=>settings.RootElement.GetProperty(name).EnumerateArray().Select(v=>v.GetString()!).ToArray();
    Require(Setting("SemanticBackend")=="LlamaCpp","wrong_backend");
    var store=new IndexStore(indexPath);store.ConfigureAccess(List("Roots"),List("ExcludedFolders"));
    var semantic=new SemanticStore(semanticPath);var all=store.Documents();
    var docs=names.Select(n=>all.Single(d=>Path.GetFileName(d.Path).Equals(n,StringComparison.OrdinalIgnoreCase))).ToArray();paths.AddRange(docs.Select(d=>d.Path));
    var before=Fingerprints(indexPath,semanticPath);report["unrelated_rows_before"]=before;
    using var originalReport=JsonDocument.Parse(File.ReadAllText(Path.Combine(source,"quality-report.json")));
    string profile=originalReport.RootElement.GetProperty("profile").GetString()!;int dimension=originalReport.RootElement.GetProperty("dimension").GetInt32();
    var diagnostics=new List<object>();
    foreach(var doc in docs)
    {
        using var db=Open(semanticPath,true);using var c=db.CreateCommand();c.CommandText="SELECT signature,profile,(SELECT count(*) FROM semantic_chunks WHERE path=$p) FROM semantic_documents WHERE path=$p";c.Parameters.AddWithValue("$p",doc.Path);using var row=c.ExecuteReader();bool exists=row.Read();string? sig=exists?row.GetString(0):null;
        using var lex=Open(indexPath,true);using var lc=lex.CreateCommand();lc.CommandText="SELECT body_stamp=stamp FROM files WHERE path=$p";lc.Parameters.AddWithValue("$p",doc.Path);
        diagnostics.Add(new{document=doc.Title,lexical_current=store.IsCurrent(doc),body_stamp_current=Convert.ToBoolean(lc.ExecuteScalar()),body_version=doc.ContentVersion,expected_body_version=ContentReader.CurrentVersion(doc.Path),epoch=doc.RevisionEpoch,semantic_exists=exists,semantic_current=semantic.Current(doc,profile),profile_match=exists&&row.GetString(1)==profile,stamp_match=sig?.StartsWith(doc.Stamp+":",StringComparison.Ordinal)==true,bytes_match=sig?.StartsWith($"{doc.Stamp}:{doc.Bytes}:",StringComparison.Ordinal)==true,extract_suffix_match=doc.ContentVersion==0?sig?.Contains(":extract:")==false:sig?.Contains($":extract:{doc.ContentVersion}")==true,epoch_suffix_match=doc.RevisionEpoch==0?sig?.Contains(":epoch:")==false:sig?.EndsWith($":epoch:{doc.RevisionEpoch}")==true,chunks=exists?row.GetInt32(2):0});
        Require(!exists||row.GetString(1)==profile,"incompatible_document_profile");
    }
    report["diagnostics"]=diagnostics;
    if(repair)
    {
        stage="profile-verification";
        session=new SemanticEngineSession(new SemanticEngineOptions("LlamaCpp",Setting("SemanticDevice"),Setting("SemanticNativeDevice"),Path.Combine(workspace,".evaluation/llama-b11671-vulkan/llama-server.exe"),Path.Combine(workspace,".evaluation/embeddinggemma-2-Q8_0.gguf"),Setting("SemanticMode")),output);
        var info=await session.Info(token);ownedPid=session.ProcessId;Require(info.Profile==profile&&info.Dimension==dimension&&session.StorePath==semanticPath,"profile_mismatch");
        var cache=new SemanticEmbeddingCache(semanticPath);var changes=new List<object>();int encoded=0,reused=0;
        foreach(var initial in docs)
        {
            stage="selective-pdf-refresh";var doc=initial;Require(store.CanAccessPath(doc.Path),"document_inaccessible");var file=new FileInfo(doc.Path);Require(file.Exists&&file.LastWriteTimeUtc.Ticks==doc.Stamp&&file.Length==doc.Bytes,"document_changed_stop");
            bool extracted=false;string? body=store.DocumentBodySnapshot(doc);
            if(body is null||doc.ContentVersion!=ContentReader.CurrentVersion(doc.Path))
            {
                var extraction=ContentReader.ReadDetailed(doc.Path,token);Require(!string.IsNullOrWhiteSpace(extraction.Text),"pdf_extraction_unavailable");file.Refresh();Require(file.LastWriteTimeUtc.Ticks==doc.Stamp&&file.Length==doc.Bytes,"document_changed_during_read");
                using var db=Open(indexPath);using var tx=db.BeginTransaction();using var c=db.CreateCommand();c.Transaction=tx;
                c.CommandText="UPDATE files SET body=$body,body_stamp=stamp,body_version=$v WHERE path=$p AND stamp=$s AND bytes=$b AND content_epoch=$epoch";
                c.Parameters.AddWithValue("$body",extraction.Text);c.Parameters.AddWithValue("$v",extraction.BodyVersion);c.Parameters.AddWithValue("$p",doc.Path);c.Parameters.AddWithValue("$s",doc.Stamp);c.Parameters.AddWithValue("$b",doc.Bytes);c.Parameters.AddWithValue("$epoch",doc.RevisionEpoch);Require(c.ExecuteNonQuery()==1,"lexical_snapshot_changed");
                c.Parameters.Clear();c.CommandText="INSERT INTO catalog_extraction(path,stamp,bytes,body_version,profile,coverage,reason,units_json,media_json) VALUES($p,$s,$b,$v,$profile,$coverage,$reason,$units,$media) ON CONFLICT(path) DO UPDATE SET stamp=excluded.stamp,bytes=excluded.bytes,body_version=excluded.body_version,profile=excluded.profile,coverage=excluded.coverage,reason=excluded.reason,units_json=excluded.units_json,media_json=excluded.media_json";
                foreach(var pair in new Dictionary<string,object>{{"$p",doc.Path},{"$s",doc.Stamp},{"$b",doc.Bytes},{"$v",extraction.BodyVersion},{"$profile",extraction.ExtractorProfile},{"$coverage",extraction.Coverage.ToString()},{"$reason",extraction.Reason},{"$units",JsonSerializer.Serialize(extraction.Units)},{"$media",JsonSerializer.Serialize(extraction.Media??[])}})c.Parameters.AddWithValue(pair.Key,pair.Value);
                c.ExecuteNonQuery();tx.Commit();doc=store.Documents().Single(d=>d.Path==initial.Path);body=store.DocumentBodySnapshot(doc);extracted=true;
            }
            Require(body is not null&&store.IsCurrent(doc),"body_not_current");var chunks=SemanticMath.Chunks(body!);var inputTitle=semantic.InputTitle(doc,profile);var pending=semantic.PendingVerified(doc,profile,dimension,chunks,inputTitle);var reusable=semantic.Reusable(doc,profile,dimension);var vectors=new List<float[]>();
            for(int offset=0;offset<chunks.Count;offset++)
            {
                float[] vector;
                if(pending.TryGetValue(offset,out var p)){vector=p;reused++;}
                else if(reusable.TryGetValue(chunks[offset],out var old)){vector=old;reused++;}
                else {string[] inputs=[EmbeddingText.Document(doc.Title,chunks[offset])];var batch=await SemanticBatchEncoder.EncodeAsync(cache,profile,dimension,inputs,(missing,ct)=>session.Embed(missing,"document",ct),token);vector=batch.Vectors[0];encoded+=batch.EncodedInputs;reused+=batch.CacheHits+batch.DuplicateHits;Require(store.IsCurrent(doc),"document_changed_during_embedding");cache.Put(profile,dimension,inputs,batch.Vectors,token);}
                Require(store.IsCurrent(doc),"document_changed_before_checkpoint");semantic.SavePending(doc,profile,offset,[vector],dimension,[chunks[offset]],inputTitle);vectors.Add(vector);
            }
            Require(store.IsCurrent(doc),"document_changed_before_commit");semantic.Put(doc,profile,chunks,vectors,dimension,inputTitle);Require(semantic.Current(doc,profile),"semantic_not_current_after_commit");
            changes.Add(new{document=doc.Title,original_pdf_read=extracted,chunks=chunks.Count,current_after=true});
        }
        report["changes"]=changes;report["document_embeddings"]=encoded;report["reused_vectors"]=reused;
        stage="post-repair-two-query-measurement";var measurements=new List<object>();
        foreach(string query in new[]{"un error","contraseña de ignis"})
        {
            var watch=Stopwatch.StartNew();var vector=(await session.Embed([query],"query",token))[0];report["query_embeddings"]=(int)report["query_embeddings"]!+1;var eligibility=store.CreateSemanticEligibility(token);var live=eligibility.Documents.ToDictionary(d=>d.Path,StringComparer.OrdinalIgnoreCase);var eligible=semantic.CurrentPaths(live.Values,profile);
            var namesHits=store.SearchNames(query,null,token);var lexical=store.SearchContent(query,null,token);var semanticHits=semantic.Search(vector,profile,dimension,null,token,eligible,100,eligibility.CanAdmit).Where(h=>live.TryGetValue(h.Hit.Path,out var d)&&store.IsCurrent(d)).ToList();var fused=HybridSearch.Fuse(query,lexical,namesHits,semanticHits);
            measurements.Add(new{query_id=measurements.Count+1,total_ms=watch.Elapsed.TotalMilliseconds,known_ranks=names.Select(n=>new{document=n,lexical_rank=Rank(lexical,n),semantic_rank=Rank(semanticHits.Select(h=>h.Hit),n),fused_rank=Rank(fused.Select(h=>h.Hit),n)}).ToArray()});
        }
        report["measurements"]=measurements;
    }
    var after=Fingerprints(indexPath,semanticPath);report["unrelated_rows_after"]=after;Require(JsonSerializer.Serialize(before)==JsonSerializer.Serialize(after),"unrelated_rows_changed");report["unrelated_rows_preserved"]=true;report["completed"]=true;stage="complete";
}
catch(Exception error){report["failure_stage"]=stage;report["error_type"]=error.GetType().Name;report["failure_code"]=error is InvalidDataException&&System.Text.RegularExpressions.Regex.IsMatch(error.Message,"^[a-z_]+$")?error.Message:"stage_failed_no_private_details";Environment.ExitCode=1;}
finally
{
    session?.Dispose();bool cleaned=true;if(ownedPid is int pid){try{using var process=Process.GetProcessById(pid);await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));cleaned=process.HasExited;}catch(ArgumentException){}catch(TimeoutException){cleaned=false;}}
    SqliteConnection.ClearAllPools();bool unchanged=hashes.All(p=>File.Exists(Path.Combine(source,p.Key))&&HashFile(Path.Combine(source,p.Key))==p.Value);report["source_files_unchanged"]=unchanged;report["source_sha256"]=hashes;report["owned_process_cleaned"]=cleaned;report["stage"]=stage;
    if(!unchanged||!cleaned){report["completed"]=false;Environment.ExitCode=1;}
    await File.WriteAllTextAsync(Path.Combine(output,"pdf-selective-report.json"),JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));
    Console.WriteLine(JsonSerializer.Serialize(new{completed=report["completed"],stage,source_files_unchanged=unchanged,owned_process_cleaned=cleaned}));
}
