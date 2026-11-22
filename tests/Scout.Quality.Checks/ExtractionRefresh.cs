using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Scout;
using Scout.Core;

// Explicit maintenance command, separate from the read-only quality inspector.
// Only legacy PDF extraction signatures are candidates; never relabel old vectors.
static class ExtractionRefresh
{
    internal static async Task Run(string directory,string backupDirectory)
    {
        directory=Path.GetFullPath(directory);backupDirectory=Path.GetFullPath(backupDirectory);
        void Closed(){if(Process.GetProcessesByName("Scout").Length!=0)throw new InvalidOperationException("Close Scout before maintenance.");}
        Closed();
        if(!ContentAccessPolicy.IsWithin(backupDirectory,Path.GetFullPath("../backups"))||Directory.Exists(backupDirectory))
            throw new InvalidOperationException("A new backup directory under ../backups is required.");
        using var settings=JsonDocument.Parse(File.ReadAllText(Path.Combine(directory,"settings.json")));
        string Setting(string key)=>settings.RootElement.GetProperty(key).GetString()??"";
        string[] List(string key)=>settings.RootElement.GetProperty(key).EnumerateArray().Select(v=>v.GetString()!).ToArray();
        var options=new SemanticEngineOptions(Setting("SemanticBackend"),Setting("SemanticDevice"),Setting("SemanticNativeDevice"),Setting("SemanticNativeRuntimePath"),Setting("SemanticNativeModelPath"),Setting("SemanticMode"));
        if(!options.Native)throw new InvalidOperationException("Native backend required.");
        var paths=NativeSemanticEngineAdapter.ResolveRuntimePaths(options,Path.Combine(Environment.CurrentDirectory,"app"));
        using var session=new SemanticEngineSession(options with{NativeRuntimePath=paths.RuntimePath,NativeModelPath=paths.ModelPath},Path.GetTempPath());
        using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(30));var token=deadline.Token;
        var info=await session.Info(token);var native=SemanticEngineSession.NativeStorePath(directory,info.Profile);
        var index=new IndexStore(Path.Combine(directory,"index.sqlite"),readOnly:true);index.ConfigureAccess(List("Roots"),List("ExcludedFolders"));
        var documents=index.Documents();
        var signatures=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        using(var db=Open(native,true))using(var c=db.CreateCommand())
        {c.CommandText="SELECT path,signature FROM semantic_documents WHERE profile=$profile";c.Parameters.AddWithValue("$profile",info.Profile);using var r=c.ExecuteReader();while(r.Read())signatures.Add(r.GetString(0),r.GetString(1));}
        var plan=documents.Where(d=>d.ContentVersion>0&&Path.GetExtension(d.Path).Equals(".pdf",StringComparison.OrdinalIgnoreCase)&&signatures.TryGetValue(d.Path,out var old)&&old==$"{d.Stamp}:{d.Bytes}:{d.Title}:{d.Root}"+(d.RevisionEpoch==0?"":$":epoch:{d.RevisionEpoch}")).ToList();
        if(plan.Count==0){Console.WriteLine("No legacy PDF extraction signatures remain.");return;}
        Closed();Directory.CreateDirectory(backupDirectory);
        var manifest=new List<object>();
        foreach(var source in new[]{native,Path.Combine(directory,"semantic-jobs.sqlite"),Path.Combine(directory,"index.sqlite"),Path.Combine(directory,"settings.json")}.Where(File.Exists))
        {
            Closed();var target=Path.Combine(backupDirectory,Path.GetFileName(source));
            if(source.EndsWith(".sqlite",StringComparison.OrdinalIgnoreCase))
            {
                using var original=Open(source,true);using var copy=Open(target,false);original.BackupDatabase(copy);
                using var check=copy.CreateCommand();check.CommandText="PRAGMA integrity_check";if(check.ExecuteScalar() as string!="ok")throw new InvalidDataException("Backup integrity failed.");
                check.CommandText="PRAGMA foreign_key_check";using var rows=check.ExecuteReader();if(rows.Read())throw new InvalidDataException("Backup foreign keys failed.");
            }
            else File.Copy(source,target);
            using var stream=File.OpenRead(target);manifest.Add(new{name=Path.GetFileName(target),bytes=stream.Length,sha256=Convert.ToHexString(SHA256.HashData(stream))});
        }
        File.WriteAllText(Path.Combine(backupDirectory,"manifest.json"),JsonSerializer.Serialize(manifest,new JsonSerializerOptions{WriteIndented=true}));
        var report=Path.Combine(Environment.CurrentDirectory,".evaluation/section1-relevance-current/extraction-refresh.json");
        var completed=new List<object>();
        void Save(string state,string? error=null)=>File.WriteAllText(report,JsonSerializer.Serialize(new{state,error,profile=info.Profile,backup=backupDirectory,planned=plan.Select(d=>new{d.Path,d.Title,d.ContentVersion}),completed},new JsonSerializerOptions{WriteIndented=true}));
        Save("running");
        var vectors=new SemanticStore(native);var cache=new SemanticEmbeddingCache(native);
        using var jobs=new SemanticJobStore(Path.Combine(directory,"semantic-jobs.sqlite"));
        if(jobs.Paused)throw new InvalidOperationException("The durable indexing queue is paused.");
        var budget=SemanticResourceBudget.FromEnvironment();
        try
        {
            foreach(var doc in plan)
            {
                token.ThrowIfCancellationRequested();Closed();
                var body=index.DocumentBodySnapshot(doc)??throw new InvalidOperationException("Unavailable current body: "+doc.Path);
                SemanticResourceBudget.ValidateBody(body);
                var chunks=SemanticMath.Chunks(body);var title=vectors.InputTitle(doc,info.Profile);
                var pending=vectors.PendingVerified(doc,info.Profile,info.Dimension,chunks,title);var reuse=vectors.Reusable(doc,info.Profile,info.Dimension);
                var key=jobs.Enqueue(doc,info.Profile,rebuildMissing:true);var lease=jobs.Claim(key)??throw new InvalidOperationException("Document lease unavailable.");
                await using var job=new SemanticJobSession(jobs,lease);
                var result=new List<float[]>();int encoded=0,reused=0;
                for(int offset=0;offset<chunks.Count;)
                {
                    job.Check();token.ThrowIfCancellationRequested();Closed();if(!index.IsCurrent(doc))throw new InvalidOperationException("Document changed: "+doc.Path);
                    int count=budget.BatchCount(title,chunks,offset,8);var batch=new float[count][];
                    var missing=new List<int>();
                    for(int i=0;i<count;i++)
                    {
                        if(pending.TryGetValue(offset+i,out var saved)){batch[i]=saved;reused++;}
                        else if(reuse.TryGetValue(chunks[offset+i],out var exact)){batch[i]=exact;reused++;}
                        else missing.Add(i);
                    }
                    if(missing.Count>0)
                    {
                        var inputs=missing.Select(i=>"title: "+title+" | text: "+chunks[offset+i]).ToArray();
                        budget.ValidateBatch(inputs,info.Dimension,out _,out _);
                        var fresh=await SemanticBatchEncoder.EncodeAsync(cache,info.Profile,info.Dimension,inputs,(texts,ct)=>session.Embed(texts,"document",ct),token);
                        for(int i=0;i<missing.Count;i++)batch[missing[i]]=fresh.Vectors[i];
                        encoded+=fresh.EncodedInputs;reused+=fresh.CacheHits+fresh.DuplicateHits;
                    }
                    var texts=chunks.Skip(offset).Take(count).ToArray();
                    job.Check();Closed();
                    jobs.Checkpoint(lease,offset+count,()=>index.IsCurrent(doc),()=>
                    {
                        cache.Put(info.Profile,info.Dimension,texts.Select(t=>"title: "+title+" | text: "+t).ToArray(),batch,token);
                        if(!index.IsCurrent(doc))throw new InvalidOperationException("Document changed before checkpoint.");
                        vectors.SavePending(doc,info.Profile,offset,batch,info.Dimension,texts,title);
                    });
                    result.AddRange(batch);offset+=count;
                }
                Closed();jobs.Checkpoint(lease,chunks.Count,()=>index.IsCurrent(doc),()=>vectors.Put(doc,info.Profile,chunks,result,info.Dimension,title),commit:true);
                if(!vectors.Current(doc,info.Profile))throw new InvalidDataException("Current signature not published.");
                completed.Add(new{doc.Path,doc.Title,chunks=chunks.Count,encoded,reused,current=true});Save("running");
                Console.WriteLine($"{completed.Count}/{plan.Count} {doc.Title}: {chunks.Count} chunks, {encoded} encoded, {reused} exact reuse");
            }
            Save("complete");
        }
        catch(Exception ex){Save("failed",ex.ToString());throw;}
    }
    static SqliteConnection Open(string path,bool readOnly)
    {var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Mode=readOnly?SqliteOpenMode.ReadOnly:SqliteOpenMode.ReadWriteCreate,DefaultTimeout=30,Pooling=false}.ToString());db.Open();return db;}
}
