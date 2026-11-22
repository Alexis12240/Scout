using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Scout;
using Scout.Core;

internal static partial class Program
{
    sealed record CorpusFragment(string SourceId,string Title,string Text,string Input,string InputHash,string Snapshot,int OriginalOrdinal,long? Bytes);
    static bool IsWithin(string path,string parent)=>path.StartsWith(Path.TrimEndingDirectorySeparator(parent)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
    static void Require(bool condition,string reason){if(!condition)throw new InvalidDataException(reason);}
    static string FindWorkspace()
    {
        foreach(var start in new[]{Environment.CurrentDirectory,AppContext.BaseDirectory})
            for(var location=new DirectoryInfo(start);location is not null;location=location.Parent)
                if(File.Exists(Path.Combine(location.FullName,"src","Scout.App","Scout.App.csproj")))return location.FullName;
        throw new InvalidOperationException("No se encontró el workspace de Scout.");
    }
    static async Task<bool> ProcessGone(int pid)
    {
        try{using var process=Process.GetProcessById(pid);if(!process.HasExited)await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));return process.HasExited;}
        catch(ArgumentException){return true;}catch(TimeoutException){return false;}
    }
    static async Task RunRealCorpus(string[] args)
    {
        if(args.Length!=6||args[0]!="--real-corpus")throw new ArgumentException("Uso: --real-corpus <corpusAbs> <outputDirectoryAbs> <nativeDevice> <runtimeAbs> <modelAbs>");
        foreach(int position in new[]{1,2,4,5})if(!Path.IsPathFullyQualified(args[position]))throw new ArgumentException("Corpus, salida, runtime y modelo requieren rutas absolutas.");
        string corpusPath=Path.GetFullPath(args[1]),output=Path.GetFullPath(args[2]),workspace=FindWorkspace();
        Require(IsWithin(output,workspace)&&!IsWithin(output,ScoutSettings.DataDirectory),"La salida debe estar dentro del workspace y fuera de los datos de Scout.");
        for(var parent=new DirectoryInfo(output);parent is not null&&IsWithin(parent.FullName,workspace);parent=parent.Parent)
            if(parent.Exists&&(parent.Attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("La salida no admite redirecciones mediante enlaces o junctions.");
        Require(!Directory.Exists(output)||!Directory.EnumerateFileSystemEntries(output).Any(),"La salida debe ser nueva o estar vacía; no se modifica una revisión anterior.");
        Directory.CreateDirectory(output);
        var report=new Dictionary<string,object?>{{"purpose","Native application facade/index orchestration sanity; partial sample fixture, no relevance or quality validation"},{"success",false},{"output_directory",output},{"requested_native_device",args[3]},{"started_utc",DateTimeOffset.UtcNow}};
        SemanticEngineSession? session=null,reopenedSession=null;var ownedPids=new HashSet<int>();string stage="corpus-validation";var elapsed=Stopwatch.StartNew();
        using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(20));var token=deadline.Token;
        try
        {
            Require(new FileInfo(corpusPath).Length<=32*1024*1024,"El corpus excede el límite de lectura de esta prueba.");
            var encoded=await File.ReadAllBytesAsync(corpusPath,token);using var parsed=JsonDocument.Parse(encoded);var corpus=parsed.RootElement;
            Require(corpus.GetProperty("schema_version").GetInt32()==1,"Versión de corpus no admitida.");
            var rows=corpus.GetProperty("fragments").EnumerateArray().Select(row=>new CorpusFragment(row.GetProperty("source_id").GetString()!,row.GetProperty("title").GetString()!,row.GetProperty("text").GetString()!,row.GetProperty("input").GetString()!,row.GetProperty("input_sha256").GetString()!,row.GetProperty("source_signature_sha256").GetString()!,row.GetProperty("ordinal").GetInt32(),row.GetProperty("source_bytes").ValueKind==JsonValueKind.Number?row.GetProperty("source_bytes").GetInt64():null)).ToArray();
            Require(rows.Length is >=1 and <=96,"Cantidad de fragmentos fuera del alcance de la prueba.");
            foreach(var row in rows)
            {
                Require(Regex.IsMatch(row.SourceId,"\\A[0-9a-fA-F]{64}\\z")&&Regex.IsMatch(row.Snapshot,"\\A[0-9a-fA-F]{64}\\z")&&row.OriginalOrdinal>=0,"ID o snapshot de corpus inválido.");
                Require(row.Input==EmbeddingText.Document(row.Title,row.Text)&&Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(row.Input))).Equals(row.InputHash,StringComparison.OrdinalIgnoreCase),"Un fragmento no coincide con su entrada preparada o su huella.");
            }
            stage="sample-selection";
            var firstIds=rows.Select(r=>r.SourceId).Distinct(StringComparer.Ordinal).Take(3).ToArray();
            var candidates=rows.Where(r=>firstIds.Contains(r.SourceId,StringComparer.Ordinal)).ToArray();report["available_fragments_first_three_documents"]=candidates.Length;
            string selectionRule="First three opaque document IDs, capped at twelve sampled fragments.";
            if(candidates.Length<8){firstIds=rows.Select(r=>r.SourceId).Distinct(StringComparer.Ordinal).Take(6).ToArray();candidates=rows.Where(r=>firstIds.Contains(r.SourceId,StringComparer.Ordinal)).ToArray();selectionRule="First six opaque document IDs because three IDs had fewer than eight sampled fragments.";}
            if(candidates.Length<8){candidates=rows;selectionRule="First twelve corpus items because the first six IDs had fewer than eight sampled fragments.";}
            // Preserve real sample inputs; fixture-local ordinals never assert
            // that these are complete production documents.
            var limited=candidates.Take(12).GroupBy(r=>r.SourceId,StringComparer.Ordinal).Select(group=>group.OrderBy(r=>r.OriginalOrdinal).ToArray()).ToArray();
            int total=limited.Sum(group=>group.Length);Require(total is >=8 and <=12&&limited.Length>=2,"La prueba requiere 8–12 fragmentos reales de al menos dos documentos.");
            foreach(var group in limited)Require(group.Select(r=>r.Title).Distinct().Count()==1&&group.Select(r=>r.Snapshot).Distinct().Count()==1&&group.Select(r=>r.OriginalOrdinal).Distinct().Count()==group.Length,"Un documento combina snapshots o fragmentos duplicados.");
            report["corpus_sha256"]=corpus.TryGetProperty("corpus_sha256",out var digest)?digest.GetString():null;report["corpus_file_sha256"]=Convert.ToHexString(SHA256.HashData(encoded)).ToLowerInvariant();report["fragments"]=total;report["documents"]=limited.Length;report["selection_rule"]=selectionRule;
            report["fixture_ordinals"]=limited.Select(group=>new{source_id=group[0].SourceId,original_ordinals=group.Select(r=>r.OriginalOrdinal).ToArray(),fixture_ordinals=Enumerable.Range(0,group.Length).ToArray()}).ToArray();
            report["snapshot_semantics"]="Corpus snapshot hash preserved in fixture root; sample-local document ordinals; not a complete production document.";
            var options=new SemanticEngineOptions("LlamaCpp","Auto",args[3],Path.GetFullPath(args[4]),Path.GetFullPath(args[5]),"Equilibrado");
            stage="native-session-initialize";session=new SemanticEngineSession(options,output);var info=await session.Info(token);if(session.ProcessId is int pid)ownedPids.Add(pid);
            var path=session.StorePath!;Require(Path.GetDirectoryName(path)==output&&Path.GetFileName(path).StartsWith("semantic-native-",StringComparison.Ordinal)&&Path.GetFileName(path)!="semantic.sqlite"&&!IsWithin(path,ScoutSettings.DataDirectory),"El índice no está aislado en la salida de prueba.");
            Require(info.Profile.StartsWith("llama.cpp-experimental|",StringComparison.Ordinal)&&info.Dimension==SemanticModelContract.Dimension,"El motor no devuelve el perfil nativo esperado.");
            report["profile"]=info.Profile;report["database"]=path;report["device"]=session.DeviceDescription;report["dimension"]=info.Dimension;
            var store=new SemanticStore(path);Require(store.Count()==0,"La base de prueba ya contiene documentos.");stage="native-index-checkpoint-commit";
            var fixtureDocuments=new List<IndexedDocument>();var embeddingCache=new SemanticEmbeddingCache(path);int computedInputs=0,cacheHits=0,duplicateHits=0;
            foreach(var group in limited)
            {
                var first=group[0];string fixturePath=Path.Combine(output,"fixture-documents",first.SourceId+".sample");long stamp=BitConverter.ToInt64(Convert.FromHexString(first.Snapshot),0)&long.MaxValue;
                var doc=new IndexedDocument(fixturePath,first.Title,"sample-snapshot:"+first.Snapshot,stamp,first.Bytes??group.Sum(r=>(long)Encoding.UTF8.GetByteCount(r.Text)),group.Sum(r=>r.Text.Length));fixtureDocuments.Add(doc);
                var vectors=new List<float[]>();
                await SemanticBatchPipeline.RunAsync(async pipeline=>
                {
                    for(int offset=0;offset<group.Length;offset+=8)
                    {
                        pipeline.ThrowIfFailed();var inputs=group.Skip(offset).Take(8).Select(r=>r.Input).ToArray();
                        var resolved=await SemanticBatchEncoder.EncodeAsync(embeddingCache,info.Profile,info.Dimension,inputs,(missing,ct)=>session.Embed(missing,"document",ct),token);
                        computedInputs+=resolved.EncodedInputs;cacheHits+=resolved.CacheHits;duplicateHits+=resolved.DuplicateHits;
                        if(session.ProcessId is int batchPid)ownedPids.Add(batchPid);int start=offset;
                        await pipeline.QueueSaveAsync(ct=>{ct.ThrowIfCancellationRequested();embeddingCache.Put(info.Profile,info.Dimension,inputs,resolved.Vectors,ct);ct.ThrowIfCancellationRequested();store.SavePending(doc,info.Profile,start,resolved.Vectors,info.Dimension);return Task.CompletedTask;},token);
                        vectors.AddRange(resolved.Vectors);
                    }
                    await pipeline.FlushAsync();
                });
                Require(store.PendingCount([doc],info.Profile,info.Dimension)==group.Length,"El checkpoint no conserva todos los fragmentos de la muestra.");
                store.Put(doc,info.Profile,group.Select(r=>r.Text).ToArray(),vectors,info.Dimension);Require(store.Current(doc,info.Profile),"El documento parcial de prueba no quedó confirmado bajo el perfil correcto.");
            }
            Require(store.Count()==limited.Length&&store.State().Chunks==total,"El índice parcial de prueba no contiene el número esperado de documentos y fragmentos.");
            stage="reopened-cache-reuse";var reopenedCache=new SemanticEmbeddingCache(path);int warmedHits=0;
            foreach(var inputs in limited.SelectMany(group=>group).Select(row=>row.Input).Chunk(8))
            {
                var warmed=await SemanticBatchEncoder.EncodeAsync(reopenedCache,info.Profile,info.Dimension,inputs,(_,_)=>throw new InvalidOperationException("La repetición de caché no debe ejecutar el modelo."),token);
                warmedHits+=warmed.CacheHits;Require(warmed.EncodedInputs==0,"La caché persistida no recuperó todas las entradas de prueba.");
            }
            Require(warmedHits==total,"La repetición no recuperó todos los inputs idénticos.");
            report["batch_cache_pipeline"]=new{initial_encoded_inputs=computedInputs,initial_cache_hits=cacheHits,within_batch_duplicate_hits=duplicateHits,reopened_cache_hits=warmedHits,reopened_encoder_calls=0,logical_cache_bytes=reopenedCache.EstimatedBytes,max_logical_cache_bytes=reopenedCache.MaxBytes};
            stage="native-query";var query=(await session.Embed(new[]{"¿Qué información contienen estos documentos?"},"query",token))[0];if(session.ProcessId is int queryPid)ownedPids.Add(queryPid);Require(session.ActiveProfile==info.Profile,"La consulta cambió el perfil del índice.");
            var hits=store.Search(query,info.Profile,info.Dimension,null,token);Require(hits.Count>0&&hits.All(hit=>fixtureDocuments.Any(doc=>doc.Path==hit.Hit.Path)&&float.IsFinite(hit.Score)),"La consulta no devolvió IDs válidos de la muestra.");
            report["query_sanity"]=new{query_language="es",qrels=false,relevance_validated=false,returned_documents=hits.Count,opaque_ids=hits.Select(hit=>Path.GetFileNameWithoutExtension(hit.Hit.Path)).ToArray()};var state=store.State();report["database_state"]=new{documents=state.Documents,chunks=state.Chunks,pending=state.Pending};
            session.Dispose();session=null;foreach(int processId in ownedPids)Require(await ProcessGone(processId),"El primer servidor nativo no terminó antes de reabrir la sesión.");
            stage="reopen-profile-store";var reopenedStore=new SemanticStore(path);Require(reopenedStore.Count()==limited.Length&&reopenedStore.CurrentPaths(fixtureDocuments,info.Profile).Count==limited.Length,"La base no conserva los documentos al reabrir.");
            reopenedSession=new SemanticEngineSession(options,output);var reopenedInfo=await reopenedSession.Info(token);if(reopenedSession.ProcessId is int secondPid)ownedPids.Add(secondPid);
            Require(reopenedInfo.Profile==info.Profile&&reopenedSession.StorePath==path,"Una nueva sesión no reutiliza exactamente el mismo perfil y base de prueba.");
            report["reopened_same_profile_and_path"]=true;report["success"]=true;stage="complete";
        }
        catch(Exception error){report["error_type"]=error.GetType().Name;report["error_stage"]=stage;report["failure_reason"]="No se completó la comprobación estructural de corpus, sesión o índice. No se valida relevancia.";Environment.ExitCode=1;}
        finally
        {
            session?.Dispose();reopenedSession?.Dispose();bool cleaned=true;foreach(int pid in ownedPids)cleaned&=await ProcessGone(pid);
            report["owned_process_ids"]=ownedPids.ToArray();report["owned_processes_cleaned"]=cleaned;report["elapsed_seconds"]=elapsed.Elapsed.TotalSeconds;report["stage"]=stage;
            if(!cleaned){report["success"]=false;Environment.ExitCode=1;}
            await using var outputStream=new FileStream(Path.Combine(output,"engine-real-corpus-report.json"),FileMode.CreateNew,FileAccess.Write,FileShare.Read);
            await JsonSerializer.SerializeAsync(outputStream,report,new JsonSerializerOptions{WriteIndented=true});
            Console.WriteLine(JsonSerializer.Serialize(new{success=report["success"],report=Path.Combine(output,"engine-real-corpus-report.json"),stage,owned_processes_cleaned=cleaned}));
        }
    }
}
