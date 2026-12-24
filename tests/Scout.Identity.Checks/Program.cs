using Scout.Core;
using Microsoft.Data.Sqlite;
using System.Runtime.InteropServices;

var fixture=CheckScratch.New("ScoutIdentity-");
Directory.CreateDirectory(fixture);var root=Path.Combine(fixture,"library");Directory.CreateDirectory(root);
var database=Path.Combine(fixture,"index.sqlite");var store=new IndexStore(database);int checks=0;
void Check(bool condition,string label){if(!condition)throw new Exception(label);Console.WriteLine("PASS "+label);checks++;}
async Task Scan(){await store.IndexMetadataAsync([root],null,CancellationToken.None);while(await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256,CancellationToken.None)>0){}}
var first=Path.Combine(root,"first.txt");File.WriteAllText(first,"galaxia catalogo original");await Scan();
var initial=store.CatalogEntries().Single();Check(store.SearchContent("galaxia").Count==1,"legacy FTS populated");
if(args.Contains("--require-rust"))Check(FileIdentityBackend.Name.StartsWith("Rust")&&FileIdentityBackend.RustReads>0,"catalog and FTS admission actually invoke Rust identity");
if(OperatingSystem.IsWindows()&&NativeIdentity.IsRmsAvailable)
{
    var samples=new float[16000];
    double sumSq=0;
    for(int i=0;i<samples.Length;i++){float v=(float)Math.Sin(i*0.017)*0.5f;samples[i]=v;sumSq+=(double)v*v;}
    float expectedRms=(float)Math.Sqrt(sumSq/samples.Length);
    Check(NativeIdentity.TryComputeRms(samples,out float nativeRms)&&MathF.Abs(nativeRms-expectedRms)<=1e-6f,$"NativeIdentity.TryComputeRms matches f64 oracle (diff={MathF.Abs(nativeRms-expectedRms):E2})");
    Check(NativeIdentity.TryComputeRms(ReadOnlySpan<float>.Empty,out float emptyRms)&&emptyRms==0f,"NativeIdentity.TryComputeRms handles empty span");
}
await Scan();Check(store.CatalogEntries().Single().RevisionId==initial.RevisionId,"unchanged scan idempotent revision");
var renamed=Path.Combine(root,"renamed.txt");File.Move(first,renamed);
await store.UpdatePathsAsync([first,renamed],[root]);await Scan();
var current=store.CatalogEntries().Single(x=>x.Path==renamed);
if(OperatingSystem.IsWindows())
{
    Check(current.Provider=="win32_file_id","ordinary Win32 identity available");
    Check(current.FileId==initial.FileId,"rename preserves physical instance after old path event");
    Check(current.RevisionId==initial.RevisionId,"rename preserves metadata revision");
}
Check(store.CatalogEntries().Single(x=>x.Path==first).Availability=="missing","old location tombstone retained");
Check(store.Count()==1&&store.SearchContent("galaxia").Single().Path==renamed,"legacy publishes current path only");
var copied=Path.Combine(root,"copy.txt");File.Copy(renamed,copied);await Scan();
Check(store.CatalogEntries().Single(x=>x.Path==copied).FileId!=current.FileId,"independent copy keeps independent instance");
var hash=await store.VerifyContentAsync(renamed,"fixture",1024);
Check(hash.State=="verified","bounded full hash verified");
var copyHash=await store.VerifyContentAsync(copied,"fixture",1024);
Check(copyHash.ContentId==hash.ContentId,"identical copies share content identity within scope");
Check((await store.VerifyContentAsync(copied,"other-scope",1024)).ContentId!=hash.ContentId,"security scopes isolate content keys");
Check((await store.VerifyContentAsync(copied,"fixture",1)).State=="unverified_or_budget","budget rejects oversized full read");
if(OperatingSystem.IsWindows())
{
    var linked=Path.Combine(root,"linked.txt");
    Check(Native.CreateHardLinkW(linked,renamed,IntPtr.Zero),"hard link fixture created");await Scan();
    Check(store.CatalogEntries().Single(x=>x.Path==linked).FileId==current.FileId,"hard link adds location to same instance");
    Check(store.CatalogEntries().Single(x=>x.Path==linked).RevisionId==current.RevisionId,"hard link shares metadata revision");
}
var stamp=File.GetLastWriteTimeUtc(renamed);var replacement=Path.Combine(root,"temp.txt");
File.WriteAllText(replacement,"estrella catalogo nuevoxx");
// Exactly equal byte length and mtime: replacement must still invalidate legacy text.
Check(new FileInfo(replacement).Length==new FileInfo(renamed).Length,"replacement fixture equal length");
File.SetLastWriteTimeUtc(replacement,stamp);File.Move(replacement,renamed,true);await store.UpdatePathsAsync([renamed],[root]);
Check(store.DocumentBody(renamed)=="","same-metadata replacement clears stale body");await Scan();
Check(store.CatalogEntries().Single(x=>x.Path==renamed).FileId!=current.FileId,"atomic replacement creates new instance");
Check(store.DocumentBody(renamed).StartsWith("estrella"),"replacement content extracted correctly");
var copiedStamp=File.GetLastWriteTimeUtc(copied);File.WriteAllText(copied,"otra galaxia modificadaxx");File.SetLastWriteTimeUtc(copied,copiedStamp);
Check((await store.VerifyContentAsync(copied,"fixture",1024)).State=="verified","strong audit publishes new revision for deceptive same-metadata content");
var count=store.Count();var parked=Path.Combine(fixture,"parked");Directory.Move(root,parked);await Scan();
Check(store.Count()==count,"offline sweep preserves all legacy rows");
Check(store.CatalogEntries().Where(x=>x.Availability!="missing").All(x=>x.Availability=="offline"),"offline availability recorded");
Directory.Move(parked,root);await Scan();Check(store.Count()==count,"reentry keeps row count");
Check(store.CatalogEntries().Where(x=>x.Path!=first).All(x=>x.Availability=="available"),"reentry restores availability");
var reopened=new IndexStore(database);Check(reopened.Count()==count,"additive migration idempotent");
for(int i=0;i<105;i++)File.WriteAllText(Path.Combine(root,$"bulk{i}.txt"),"fixture");
await Scan();var beforeCancel=store.Count();File.Delete(copied);
using(var cancel=new CancellationTokenSource())
{
    try{await store.IndexMetadataAsync([root],new CallbackProgress(p=>{if(p.Scanned>=100)cancel.Cancel();}),cancel.Token);throw new Exception("Expected cancellation");}
    catch(OperationCanceledException) { Check(store.Count()==beforeCancel,"cancelled incomplete sweep does not prune missing rows"); }
}
await Scan();Check(store.Count()==beforeCancel-1,"later complete sweep reconciles confirmed deletion");
using(var db=new SqliteConnection("Data Source="+database))
{
    db.Open();using var c=db.CreateCommand();c.CommandText="PRAGMA integrity_check";Check((string)c.ExecuteScalar()! =="ok","fixture integrity_check");
    c.CommandText="PRAGMA foreign_key_check";using var r=c.ExecuteReader();Check(!r.Read(),"fixture foreign_key_check");
}
Console.WriteLine($"{checks} checks passed. Fixture: {fixture}");
static class Native
{
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]public static extern bool CreateHardLinkW(string name,string existing,IntPtr security);
}
sealed class CallbackProgress(Action<IndexProgress> callback):IProgress<IndexProgress>
{
    public void Report(IndexProgress value)=>callback(value);
}
