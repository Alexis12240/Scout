using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Scout.Core;

int checks=0;
void Check(bool ok,string label){if(!ok)throw new Exception(label);checks++;Console.WriteLine("PASS "+label);}
const string profile="synthetic-exact-input-v1";
var output=Path.Combine(Environment.CurrentDirectory,".evaluation","relocation-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(output);
async Task<Fixture> New(string name)
{
    var f=new Fixture(Path.Combine(output,name));await f.Scan();f.Before=f.Index.Documents().Single();
    f.Chunks=SemanticMath.Chunks(f.Index.DocumentBody(f.Old));
    f.Vectors.Put(f.Before,profile,f.Chunks,f.Chunks.Select((_,i)=>new float[]{1,(i+1)*0.1f,0,0}).ToArray(),4);
    return f;
}
var basic=await New("basic");
Check(basic.Vectors.RelocateExactMoves(basic.Index,profile,4).MovedDocuments==0,"no relocation before move");
Check(basic.Vectors.RelocateExactMoves(basic.Index,profile,4).Cached,"unchanged generation uses cached no-op");
await basic.Scan();
Check(basic.Vectors.RelocateExactMoves(basic.Index,profile,4).Cached,"observation timestamps alone do not invalidate no-op cache");
var beforeBlob=basic.VectorHash(basic.Old);
var oldHits=basic.Vectors.Search([1,0,0,0],profile,4,null,default,new HashSet<string>{basic.Old});
Check(oldHits.Count==1,"old searchable snapshot warmed");
await basic.Move();var after=basic.Index.Documents().Single();
var report=basic.Vectors.RelocateExactMoves(basic.Index,profile,4);
Check(report.MovedDocuments==1&&report.ReusedChunks==basic.Chunks.Count,"same-name physical move reuses every completed chunk");
Check(basic.Vectors.Current(after,profile),"new root and path become current under unchanged profile");
Check(!basic.Vectors.Current(basic.Before,profile)&&basic.Vectors.Count()==1,"old ownership removed without duplicate document");
Check(basic.VectorHash(basic.New)==beforeBlob,"vector blobs retained byte-for-byte");
var live=basic.Vectors.CurrentPaths(basic.Index.Documents(),profile);
var newHits=basic.Vectors.Search([1,0,0,0],profile,4,basic.B,default,live);
Check(newHits.Count==1&&newHits[0].Hit.Path==basic.New,"retrieval invalidates old snapshot and returns new location");
Check(basic.Vectors.Search([1,0,0,0],profile,4,basic.A,default,live).Count==0,"old root filter no longer serves moved document");
await basic.Vectors.ReconcileAsync(basic.Index);Check(basic.Vectors.Current(after,profile),"reconciliation preserves relocated vectors");
Check(basic.Vectors.RelocateExactMoves(basic.Index,profile,4).MovedDocuments==0,"repeat relocation is idempotent");
var hot=Stopwatch.StartNew();for(int i=0;i<100;i++)basic.Vectors.RelocateExactMoves(basic.Index,profile,4);hot.Stop();

var renamed=await New("renamed");await renamed.Move("different.txt");
var renamedHash=renamed.VectorHash(renamed.Old);
Check(renamed.Vectors.RelocateExactMoves(renamed.Index,profile,4).MovedDocuments==1,"physical rename reuses completed vectors");
var renamedDoc=renamed.Index.Documents().Single();
Check(renamed.Vectors.Current(renamedDoc,profile)&&renamed.VectorHash(renamed.New)==renamedHash,"renamed document current with byte-identical vectors");
Check(renamed.Vectors.InputTitle(renamedDoc,profile)==renamed.Before.Title,"original model input title retained as provenance");
var reopened=new SemanticStore(renamed.Database);
Check(reopened.InputTitle(renamedDoc,profile)==renamed.Before.Title&&reopened.Reusable(renamedDoc,profile,4).Count>0,"provenance and exact input reuse survive reopen");
var renameHits=reopened.Search([1,0,0,0],profile,4,null,default);
Check(renameHits.Single().Hit.Title==renamedDoc.Title&&renameHits.Single().Hit.Path==renamed.New,"semantic results display current filename and path");
renamed.Old=renamed.New;await renamed.Move("third.txt");
Check(reopened.RelocateExactMoves(renamed.Index,profile,4).MovedDocuments==1,"repeated physical rename works");
renamedDoc=renamed.Index.Documents().Single();
Check(reopened.InputTitle(renamedDoc,profile)==renamed.Before.Title,"repeated rename retains first model title");
reopened.Put(renamedDoc,profile,renamed.Chunks,renamed.Chunks.Select(_=>new float[]{1,0,0,0}).ToArray(),4,reopened.InputTitle(renamedDoc,profile));
Check(reopened.InputTitle(renamedDoc,profile)==renamed.Before.Title,"later content commit retains explicit model input provenance");

var changed=await New("changed");await changed.Move(changeText:true);
Check(changed.Vectors.RelocateExactMoves(changed.Index,profile,4).MovedDocuments==0,"same-instance same-stamp same-size edited text cannot reuse old chunks");
Check(changed.Vectors.Count()==1,"rejected content mismatch leaves source intact");

var copied=await New("copied");File.Copy(copied.Old,copied.New);File.Delete(copied.Old);await copied.Scan();
Check(copied.Vectors.RelocateExactMoves(copied.Index,profile,4).MovedDocuments==0,"identical independent copy is not treated as physical rename");

var scoped=await New("profile");await scoped.Move();
Check(scoped.Vectors.RelocateExactMoves(scoped.Index,"other-profile",4).MovedDocuments==0,"profile boundary preserved");
Check(scoped.Vectors.RelocateExactMoves(scoped.Index,profile,8).MovedDocuments==0,"dimension mismatch rejected");
Check(scoped.Vectors.RelocateExactMoves(scoped.Index,profile,4).MovedDocuments==1,"rejected profile or dimension does not poison correct retry");

var excluded=await New("excluded");await excluded.Move();excluded.Index.ConfigureAccess([excluded.A,excluded.B],[excluded.B]);
Check(excluded.Vectors.RelocateExactMoves(excluded.Index,profile,4).MovedDocuments==0,"excluded destination blocks relocation");
excluded.Index.ConfigureAccess([excluded.A,excluded.B],[]);
Check(excluded.Vectors.RelocateExactMoves(excluded.Index,profile,4).MovedDocuments==1,"access configuration change permits later authorized relocation");

var locked=await New("locked");await locked.Move();
using(var handle=new FileStream(locked.New,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
    Check(locked.Vectors.RelocateExactMoves(locked.Index,profile,4).MovedDocuments==0,"unavailable permission handle prevents publication");
Check(locked.Vectors.RelocateExactMoves(locked.Index,profile,4).MovedDocuments==1,"transient access denial is not cached as permanent");

var destination=await New("destination");await destination.Move();var destinationDoc=destination.Index.Documents().Single();
destination.Vectors.Put(destinationDoc,profile,destination.Chunks,destination.Chunks.Select(_=>new float[]{0,1,0,0}).ToArray(),4);
var destinationHash=destination.VectorHash(destination.New);
Check(destination.Vectors.RelocateExactMoves(destination.Index,profile,4).MovedDocuments==0&&destination.VectorHash(destination.New)==destinationHash,"existing destination vectors never overwritten");

var broken=await New("broken");await broken.Move();broken.Exec("UPDATE semantic_chunks SET vector=zeroblob(16) WHERE ordinal=0");
Check(broken.Vectors.RelocateExactMoves(broken.Index,profile,4).MovedDocuments==0,"invalid zero vector rejects entire relocation");
broken.Vectors.Put(broken.Before,profile,broken.Chunks,broken.Chunks.Select(_=>new float[]{1,0,0,0}).ToArray(),4);
Check(broken.Vectors.RelocateExactMoves(broken.Index,profile,4).MovedDocuments==1,"semantic revision invalidates previously rejected source");

var incomplete=await New("incomplete");await incomplete.Move();incomplete.Exec("DELETE FROM semantic_chunks WHERE ordinal=1");
Check(incomplete.Vectors.RelocateExactMoves(incomplete.Index,profile,4).MovedDocuments==0,"incomplete chunk sequence cannot become current at destination");

var cancelled=await New("cancelled");await cancelled.Move();using(var token=new CancellationTokenSource())
{
    token.Cancel();bool rejected=false;try{cancelled.Vectors.RelocateExactMoves(cancelled.Index,profile,4,token.Token);}catch(OperationCanceledException){rejected=true;}
    Check(rejected&&cancelled.Vectors.Current(cancelled.Before,profile),"cancellation before admission preserves original ownership");
}
Check(cancelled.Vectors.RelocateExactMoves(cancelled.Index,profile,4).MovedDocuments==1,"cancelled admission can retry");

async Task<Fixture> Partial(string name,bool proof=true)
{
    var f=await New(name);f.Exec("DELETE FROM semantic_documents");
    f.Vectors.SavePending(f.Before,profile,0,[new float[]{1,0.2f,0,0}],4,proof?f.Chunks.Take(1).ToArray():null,f.Before.Title);
    return f;
}
var partial=await Partial("partial");await partial.Move("renamed-partial.txt");
var partialDoc=partial.Index.Documents().Single();
var partialReport=partial.Vectors.RelocateExactMoves(partial.Index,profile,4);
Check(partialReport.PendingDocuments==1&&partialReport.PendingChunks==1,"physical rename relocates proven checkpoint");
Check(partial.Vectors.Count()==0&&partial.Vectors.Search([1,0,0,0],profile,4,null,default).Count==0,"partial checkpoint remains unsearchable");
Check(partial.Vectors.PendingCount([partial.Before],profile,4)==0&&partial.Vectors.PendingCount([partialDoc],profile,4)==1,"checkpoint ownership transferred without duplication");
await partial.Vectors.ReconcileAsync(partial.Index);
var partialReopen=new SemanticStore(partial.Database);
Check(partialReopen.PendingVerified(partialDoc,profile,4,partial.Chunks,partial.Before.Title).ContainsKey(0)&&partialReopen.InputTitle(partialDoc,profile)==partial.Before.Title,"checkpoint and original input survive reconciliation and reopen");
partial.Old=partial.New;await partial.Move("twice-partial.txt");partialDoc=partial.Index.Documents().Single();
Check(partialReopen.RelocateExactMoves(partial.Index,profile,4).PendingChunks==1&&partialReopen.InputTitle(partialDoc,profile)==partial.Before.Title,"partial checkpoint survives repeated rename");
var resume=partialReopen.PendingVerified(partialDoc,profile,4,partial.Chunks,partialReopen.InputTitle(partialDoc,profile));
var completed=partial.Chunks.Select((_,i)=>resume.TryGetValue(i,out var vector)?vector:new float[]{0,1,0,0}).ToArray();
Check(completed.Length-resume.Count==partial.Chunks.Count-1,"resume computes only unfinished chunk positions");
partialReopen.Put(partialDoc,profile,partial.Chunks,completed,4,partialReopen.InputTitle(partialDoc,profile));
Check(partialReopen.Current(partialDoc,profile)&&partialReopen.State().Pending==0&&partialReopen.Search([1,0,0,0],profile,4,null,default).Single().Hit.Title==partialDoc.Title,"completed resumed document published with current display name");
var legacy=await Partial("legacy",false);await legacy.Move("legacy-renamed.txt");
Check(legacy.Vectors.RelocateExactMoves(legacy.Index,profile,4).PendingChunks==0&&legacy.Vectors.PendingCount([legacy.Before],profile,4)==1,"legacy checkpoint without prepared text is never guessed");
var mismatched=await Partial("partial-text");mismatched.Exec("UPDATE semantic_pending_input SET text='incorrect text'");await mismatched.Move();
Check(mismatched.Vectors.RelocateExactMoves(mismatched.Index,profile,4).PendingChunks==0,"mismatched checkpoint text blocks relocation");
var invalidPartial=await Partial("partial-vector");invalidPartial.Exec("UPDATE semantic_pending SET vector=zeroblob(16)");await invalidPartial.Move();
Check(invalidPartial.Vectors.RelocateExactMoves(invalidPartial.Index,profile,4).PendingChunks==0,"corrupted partial vector blocks relocation");
var partialDestination=await Partial("partial-destination");await partialDestination.Move();
var targetDoc=partialDestination.Index.Documents().Single();partialDestination.Vectors.SavePending(targetDoc,profile,0,[new float[]{0,1,0,0}],4,partialDestination.Chunks.Take(1).ToArray());
Check(partialDestination.Vectors.RelocateExactMoves(partialDestination.Index,profile,4).PendingChunks==0&&partialDestination.Vectors.PendingVerified(targetDoc,profile,4,partialDestination.Chunks,targetDoc.Title)[0][1]==1,"existing destination checkpoint never overwritten");
var late=await New("late-checkpoint");late.Exec("DELETE FROM semantic_documents");await late.Move();
Check(late.Vectors.RelocateExactMoves(late.Index,profile,4).MovedDocuments==0,"no checkpoint before late save");
Check(late.Vectors.RelocateExactMoves(late.Index,profile,4).Cached,"empty checkpoint scan cached");
late.Vectors.SavePending(late.Before,profile,0,[new float[]{1,0,0,0}],4,late.Chunks.Take(1).ToArray());
Check(late.Vectors.RelocateExactMoves(late.Index,profile,4).PendingChunks==1,"checkpoint mutation invalidates move cache without searchable rows");

var partialScoped=await Partial("partial-scoped");await partialScoped.Move();
Check(partialScoped.Vectors.RelocateExactMoves(partialScoped.Index,"other",4).PendingChunks==0&&partialScoped.Vectors.RelocateExactMoves(partialScoped.Index,profile,8).PendingChunks==0,"partial profile and dimension boundaries preserved");
partialScoped.Index.ConfigureAccess([partialScoped.A,partialScoped.B],[partialScoped.B]);
Check(partialScoped.Vectors.RelocateExactMoves(partialScoped.Index,profile,4).PendingChunks==0,"partial relocation respects exclusions");
partialScoped.Index.ConfigureAccess([partialScoped.A,partialScoped.B],[]);
Check(partialScoped.Vectors.RelocateExactMoves(partialScoped.Index,profile,4).PendingChunks==1,"partial relocation can retry after exclusion removed");
var replaced=await Partial("proof-replaced");
replaced.Vectors.SavePending(replaced.Before,profile,0,[new float[]{0,1,0,0}],4);
await replaced.Move();
Check(replaced.Vectors.RelocateExactMoves(replaced.Index,profile,4).PendingChunks==0,"overwriting checkpoint without proof cascades obsolete proof");
var ambiguous=await Partial("partial-mixed-title");
ambiguous.Vectors.SavePending(ambiguous.Before,profile,1,[new float[]{0,1,0,0}],4,ambiguous.Chunks.Skip(1).Take(1).ToArray(),"different-title");await ambiguous.Move();
Check(ambiguous.Vectors.RelocateExactMoves(ambiguous.Index,profile,4).PendingChunks==0,"mixed original input titles are not combined");
var partialCancelled=await Partial("partial-cancelled");await partialCancelled.Move();
using(var stop=new CancellationTokenSource())
{
    stop.Cancel();bool stopped=false;
    try{partialCancelled.Vectors.RelocateExactMoves(partialCancelled.Index,profile,4,stop.Token);}catch(OperationCanceledException){stopped=true;}
    Check(stopped&&partialCancelled.Vectors.PendingCount([partialCancelled.Before],profile,4)==1,"partial cancellation preserves source checkpoint");
}
Check(partialCancelled.Vectors.RelocateExactMoves(partialCancelled.Index,profile,4).PendingChunks==1,"partial relocation retries after cancellation");

// Move a whole directory between two selected roots on the same volume.
// Equal basenames in nested folders and a prefix sibling expose broad deletes.
var batchRoot=Path.Combine(output,"directory-batch");
var rootA=Path.Combine(batchRoot,"Origen con espacios");var rootB=Path.Combine(batchRoot,"Destino");
var oldFolder=Path.Combine(rootA,"Lote");var newFolder=Path.Combine(rootB,"Lote movido");
Directory.CreateDirectory(Path.Combine(oldFolder,"subcarpeta"));Directory.CreateDirectory(rootB);Directory.CreateDirectory(Path.Combine(rootA,"Lote-otro"));
var batchPaths=new[]{Path.Combine(oldFolder,"document.txt"),Path.Combine(oldFolder,"subcarpeta","document.txt"),Path.Combine(oldFolder,"parcial.txt")};
var sibling=Path.Combine(rootA,"Lote-otro","intacto.txt");
foreach(var path in batchPaths.Append(sibling))File.WriteAllText(path,string.Concat(Enumerable.Repeat("galaxia "+Path.GetFileName(path)+" texto estable ",150)));
var batchIndex=new IndexStore(Path.Combine(batchRoot,"index.sqlite"));batchIndex.ConfigureAccess([rootA,rootB]);await batchIndex.IndexMetadataAsync([rootA,rootB],null,default);while(await batchIndex.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256)>0){}
var batchVectors=new SemanticStore(Path.Combine(batchRoot,"vectors.sqlite"));
var batchBefore=batchIndex.Documents().ToDictionary(d=>d.Path,StringComparer.OrdinalIgnoreCase);
var batchIds=batchIndex.CatalogEntries().Where(e=>batchBefore.ContainsKey(e.Path)).ToDictionary(e=>e.Path,e=>e.FileId,StringComparer.OrdinalIgnoreCase);
foreach(var doc in batchBefore.Values)
{
    var chunks=SemanticMath.Chunks(batchIndex.DocumentBody(doc.Path));
    if(doc.Path==batchPaths[2])batchVectors.SavePending(doc,profile,0,[[1,0,0,0]],4,chunks.Take(1).ToArray());
    else batchVectors.Put(doc,profile,chunks,chunks.Select(_=>new float[]{1,0,0,0}).ToArray(),4);
}
Directory.Move(oldFolder,newFolder);
await batchIndex.UpdatePathsAsync([oldFolder,newFolder],[rootA,rootB]);
Check(batchIndex.Count()==4&&batchIndex.CatalogEntries().Where(e=>e.Path.StartsWith(oldFolder+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)).All(e=>e.Availability=="missing"),"directory event updates descendants and removes only old subtree");
Check(batchIndex.Documents().Any(d=>d.Path==sibling),"prefix sibling folder remains indexed");
await batchIndex.IndexMetadataAsync([rootA,rootB],null,default);while(await batchIndex.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256)>0){}
var batchReport=batchVectors.RelocateExactMoves(batchIndex,profile,4);
Check(batchReport.MovedDocuments==3&&batchReport.PendingDocuments==1,"whole directory move transfers two complete documents and one partial");
var batchAfter=batchIndex.Documents();
Check(batchIndex.SearchContent("galaxia").Count==4,"lexical content follows whole folder move");
Check(batchIndex.CatalogEntries().Where(e=>e.Path.StartsWith(newFolder+Path.DirectorySeparatorChar)).All(e=>e.FileId==batchIds[Path.Combine(oldFolder,Path.GetRelativePath(newFolder,e.Path))]),"each descendant retains its own physical identity");
await batchVectors.ReconcileAsync(batchIndex);
Check(batchVectors.Count()==3&&batchVectors.CurrentPaths(batchAfter,profile).Count==3,"complete membership and untouched sibling survive reconciliation");
Check(batchVectors.Search([1,0,0,0],profile,4,rootB,default).Count==2,"new root filter includes only two completed moved documents");
Check(batchVectors.Search([1,0,0,0],profile,4,rootA,default).Single().Hit.Path==sibling,"old root contains only untouched sibling");
var movedPartial=batchAfter.Single(d=>d.Path==Path.Combine(newFolder,"parcial.txt"));
Check(batchVectors.PendingCount([movedPartial],profile,4)==1,"partial descendant checkpoint follows directory move");
Check(batchVectors.RelocateExactMoves(batchIndex,profile,4).MovedDocuments==0,"repeated folder reconciliation creates no duplicate relocation");
Directory.Move(newFolder,oldFolder);await batchIndex.UpdatePathsAsync([newFolder,oldFolder],[rootA,rootB]);await batchIndex.IndexMetadataAsync([rootA,rootB],null,default);while(await batchIndex.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256)>0){}
var returnReport=batchVectors.RelocateExactMoves(batchIndex,profile,4);
Check(returnReport.MovedDocuments==3&&returnReport.PendingChunks==1,"directory and partial work can move back to original paths");
await batchVectors.ReconcileAsync(batchIndex);
Check(batchVectors.Count()==3&&batchVectors.CurrentPaths(batchIndex.Documents(),profile).Count==3,"round-trip folder move leaves one membership per complete file");

foreach(var database in Directory.EnumerateFiles(output,"*.sqlite",SearchOption.AllDirectories))
{
    using var db=new SqliteConnection("Data Source="+database);db.Open();using var c=db.CreateCommand();c.CommandText="PRAGMA integrity_check";
    if((string)c.ExecuteScalar()! != "ok")throw new Exception("integrity_check failed");c.CommandText="PRAGMA foreign_key_check";using var r=c.ExecuteReader();if(r.Read())throw new Exception("foreign_key_check failed");
}
Check(true,"all isolated lexical and semantic databases pass integrity and foreign keys");
File.WriteAllText(Path.Combine(output,"result.json"),JsonSerializer.Serialize(new{checks,success=true,cached_100_calls_ms=hot.Elapsed.TotalMilliseconds,
    directory_move=new{same_volume=true,selected_roots=2,moved_documents=batchReport.MovedDocuments,partial_documents=batchReport.PendingDocuments,returned_documents=returnReport.MovedDocuments,sibling_preserved=true},
    scope="Real filesystem moves with synthetic vectors. Completed moves and renames with original model input provenance; proven partial checkpoints; no global latency claim."},new JsonSerializerOptions{WriteIndented=true}));
await MediaMaintenanceChecks.Run(output,Check);
Console.WriteLine($"{checks} checks passed; fixture={output}");

sealed class Fixture
{
    public string A,B,Old,New,Database;public IndexStore Index;public SemanticStore Vectors;public IndexedDocument Before=null!;public IReadOnlyList<string> Chunks=[];
    public Fixture(string directory)
    {
        Directory.CreateDirectory(directory);A=Path.Combine(directory,"a");B=Path.Combine(directory,"b");Directory.CreateDirectory(A);Directory.CreateDirectory(B);
        Old=Path.Combine(A,"document.txt");New=Path.Combine(B,"document.txt");File.WriteAllText(Old,string.Concat(Enumerable.Repeat("galaxia contenido exacto ",300)));
        Index=new(Path.Combine(directory,"index.sqlite"));Index.ConfigureAccess([A,B]);Database=Path.Combine(directory,"vectors.sqlite");Vectors=new(Database);
    }
    public async Task Scan(){await Index.IndexMetadataAsync([A,B],null,default);while(await Index.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256)>0){}}
    public async Task Move(string? name=null,bool changeText=false)
    {
        if(name is not null)New=Path.Combine(B,name);var stamp=File.GetLastWriteTimeUtc(Old);File.Move(Old,New);
        if(changeText){var text=File.ReadAllText(New);File.WriteAllText(New,"X"+text[1..]);File.SetLastWriteTimeUtc(New,stamp);}
        await Index.UpdatePathsAsync([Old,New],[A,B]);await Scan();
    }
    public string VectorHash(string path)
    {
        using var db=new SqliteConnection("Data Source="+Database);db.Open();using var c=db.CreateCommand();c.CommandText="SELECT vector FROM semantic_chunks WHERE path=$p ORDER BY ordinal";c.Parameters.AddWithValue("$p",path);
        using var r=c.ExecuteReader();using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);while(r.Read())hash.AppendData((byte[])r.GetValue(0));return Convert.ToHexString(hash.GetHashAndReset());
    }
    public void Exec(string sql){using var db=new SqliteConnection("Data Source="+Database);db.Open();using var c=db.CreateCommand();c.CommandText=sql;c.ExecuteNonQuery();}
}
