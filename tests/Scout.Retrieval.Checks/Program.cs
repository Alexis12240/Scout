using System.Collections;
using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using Scout.Core;

if(args.Length>0&&args[0]=="--benchmark")
{
    Benchmark.Run(args.Length>1?args[1]:null);return;
}
if(args.Length==3&&args[0]=="--probe-live"){LiveQueryProbe.Run(args[1],args[2]);return;}
int checks=0;
void Check(bool pass,string name){if(!pass)throw new Exception(name);checks++;Console.WriteLine("PASS "+name);}
void Throws<T>(Action action,string name)where T:Exception
{try{action();}catch(T){Check(true,name);return;}throw new Exception(name);}
var temp=Path.Combine(Path.GetTempPath(),"Scout.Retrieval.Checks-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(temp);
try
{
    var store=new SemanticStore(Path.Combine(temp,"fixture.sqlite"));
    const string profile="fixture-fp32";var query=new float[]{1,0};
    string P(string id)=>"C:/fixture/"+id+".txt";
    void Put(string id,string root,string p,float[][] vectors)
    {store.Put(new(P(id),id,root,1,1),p,vectors.Select((_,i)=>id+" fragment "+i).ToArray(),vectors,2);}
    // All invalid documents outrank eligible ones. Post-top20 filtering would
    // wrongly produce zero results; eligibility must precede candidate admission.
    for(int i=0;i<35;i++)Put("invalid"+i.ToString("D2"),"A",profile,[[1,0]]);
    var eligible=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    for(int i=0;i<25;i++){var id="valid"+i.ToString("D2");Put(id,"A",profile,[[0.8f,0.6f]]);eligible.Add(P(id));}
    Put("other-root","B",profile,[[1,0]]);Put("other-profile","A","other-profile",[[1,0]]);
    var filtered=store.Search(query,profile,2,"A",default,eligible,limit:20);
    var admissions=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
    var guarded=store.Search(query,profile,2,"A",default,limit:20,canAdmit:path=>{admissions[path]=admissions.GetValueOrDefault(path)+1;return eligible.Contains(path);});
    Check(guarded.SequenceEqual(filtered)&&admissions.Values.All(n=>n==1),"lazy access guard fills topk after denied winners and checks a document once");
    Check(store.Search(query,profile,2,"A",default,limit:20,canAdmit:_=>false).Count==0,"denied candidates never enter the result set");
    var scaled=store.Search(query,profile,2,"A",default,limit:60);
    // 35 files at 1.0 and 25 at 0.8: the average is 0.9167 and the deviation 0.0986.
    Check(scaled.Count==60&&Math.Abs(scaled[0].Standout!.Value-.845)<.01&&Math.Abs(scaled[^1].Standout!.Value+1.183)<.01,"each hit says how far it stands out from every document scored");
    Check(store.Search(query,profile,2,"B",default).Single().Standout is null,"a handful of documents gives no scale");
    Check(filtered.Count==20&&filtered.All(h=>eligible.Contains(h.Hit.Path)),">20 stale/out-of-scope winners cannot consume eligible slots");
    Check(filtered.Select(h=>h.Hit.Path).SequenceEqual(eligible.OrderBy(p=>p,StringComparer.OrdinalIgnoreCase).Take(20)),"equal score documents ordered by path");
    var lexicalSnapshot=Enumerable.Range(0,35).Select(i=>new IndexedDocument(P("invalid"+i.ToString("D2")),"invalid"+i.ToString("D2"),"A",2,1))
        .Concat(Enumerable.Range(0,25).Select(i=>new IndexedDocument(P("valid"+i.ToString("D2")),"valid"+i.ToString("D2"),"A",1,1)));
    var currentPaths=store.CurrentPaths(lexicalSnapshot,profile);
    Check(currentPaths.SetEquals(eligible)&&store.Search(query,profile,2,"A",default,currentPaths,limit:20).Count==20,"changed signatures excluded by actual CurrentPaths before top20");
    Check(store.Search(query,profile,2,"A",default).Count==60,"existing five argument API remains available with expanded default100");
    Check(store.Search(query,profile,2,null,default,new HashSet<string>(),limit:20).Count==0,"empty eligibility means no documents");
    Check(store.Search(query,profile,2,"B",default,limit:20).Single().Hit.Path==P("other-root"),"root filter before topk");
    Check(store.Search(query,"other-profile",2,null,default,limit:20).Single().Hit.Path==P("other-profile"),"profile filter before topk");
    Check(store.Search(query,"missing",2,null,default,limit:20).Count==0,"unknown profile yields no documents");
    var one=new HashSet<string>(StringComparer.OrdinalIgnoreCase){P("VALID00").ToUpperInvariant()};
    Check(store.Search(query,profile,2,null,default,one,limit:20).Single().Hit.Path==P("valid00"),"Windows case-insensitive eligibility snapshot");
    // A document rejected for its first chunk must still be able to enter when
    // its later chunk is better than all current winners.
    Put("late","A",profile,[[0,1],[1,0],[1,0]]);eligible.Add(P("late"));
    var late=store.Search(query,profile,2,"A",default,eligible,limit:20);
    Check(late.First().Hit.Path==P("late"),"late winning chunk enters bounded topk");
    Check(late.First().Hit.Preview=="late fragment 1","equal chunks choose lowest ordinal");
    Check(late.Select(h=>h.Hit.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count()==20,"multiple chunks produce one document");
    Check(late.Select(h=>h.Hit.Path).SequenceEqual(store.Search(query,profile,2,"A",default,eligible,limit:20).Select(h=>h.Hit.Path)),"repeated search is deterministic");
    var admissionStore=new SemanticStore(Path.Combine(temp,"admission.sqlite"));
    for(int i=0;i<200;i++)admissionStore.Put(new(P("leader"+i.ToString("D3")),"leader","A",1,1),profile,["score"],[[i+1,200-i]],2);
    int admissionCalls=0;var finalLeaders=admissionStore.Search(query,profile,2,null,default,limit:3,canAdmit:_=>{admissionCalls++;return true;});
    Check(finalLeaders.Count==3&&admissionCalls<=4,"access checks run on final ranked candidates rather than transient scan leaders");
    var updateStore=new SemanticStore(Path.Combine(temp,"updates.sqlite"));
    updateStore.Put(new(P("many"),"many","A",1,1),profile,["weak","best","weaker"],[[0.6f,0.8f],[1,0],[0,1]],2);
    Check(updateStore.Search(query,profile,2,null,default,limit:20).Single().Hit.Preview=="best","existing winner is replaced by better chunk without duplicate");
    Check(store.Search(query,profile,2,null,default,new HashSet<string>{P("missing")},limit:20).Count==0,"nonempty eligibility with no matching paths yields none");
    using(var cancel=new CancellationTokenSource())
    {
        cancel.Cancel();Throws<OperationCanceledException>(()=>store.Search(query,profile,2,null,cancel.Token,limit:20),"pre-cancelled search stops");
    }
    using(var cancel=new CancellationTokenSource())
    {
        var cancelling=new CancellingSet(eligible,cancel);
        Throws<OperationCanceledException>(()=>store.Search(query,profile,2,null,cancel.Token,cancelling,limit:20),"cancellation during scan stops");
    }
    Throws<ArgumentException>(()=>SemanticMath.Dot([1],[1,2]),"SIMD rejects mismatched dimensions");
    Throws<ArgumentException>(()=>SemanticMath.DotScalar([1],[1,2]),"scalar rejects mismatched dimensions");
    Check(SemanticMath.Dot([],[])==0,"zero length dot");
    var random=new Random(15017);float worst=0;
    foreach(int dim in new[]{1,3,7,8,15,16,31,32,255,256,257,769})
    {
        for(int n=0;n<150;n++)
        {
            float[] Make()=>SemanticMath.Normalize(Enumerable.Range(0,dim).Select(_=>(float)(random.NextDouble()*2-1)).ToArray(),dim);
            var a=Make();var b=Make();var actual=SemanticMath.Dot(a,b);var expected=SemanticMath.DotScalar(a,b);
            worst=Math.Max(worst,Math.Abs(actual-expected));
            if(Math.Abs(actual-expected)>1e-6f)throw new Exception("SIMD/scalar numeric mismatch at "+dim);
        }
    }
    Check(true,"1800 normalized pairs including SIMD tails within absolute 1e-6; max="+worst);
    var q=SemanticMath.Normalize(Enumerable.Range(0,256).Select(_=>(float)(random.NextDouble()*2-1)).ToArray(),256);
    var corpus=Enumerable.Range(0,1500).Select(i=>(Id:i,V:SemanticMath.Normalize(Enumerable.Range(0,256).Select(_=>(float)(random.NextDouble()*2-1)).ToArray(),256))).ToArray();
    var scalarOrder=corpus.OrderByDescending(x=>SemanticMath.DotScalar(q,x.V)).ThenBy(x=>x.Id).Select(x=>x.Id).ToArray();
    var simdOrder=corpus.OrderByDescending(x=>SemanticMath.Dot(q,x.V)).ThenBy(x=>x.Id).Select(x=>x.Id).ToArray();
    Check(scalarOrder.SequenceEqual(simdOrder),"1500 vector full ranking matches scalar oracle");
    var rankedStore=new SemanticStore(Path.Combine(temp,"ranking.sqlite"));
    foreach(var row in corpus.Take(70))rankedStore.Put(new(P("rank"+row.Id.ToString("D3")),"rank","A",1,1),profile,["fragment"],[row.V],256);
    Check(rankedStore.Search(q,profile,256,null,default,limit:20).Select(h=>h.Hit.Path).SequenceEqual(corpus.Take(70).OrderByDescending(x=>SemanticMath.DotScalar(q,x.V)).ThenBy(x=>x.Id).Take(20).Select(x=>P("rank"+x.Id.ToString("D3")))),"SQLite bounded top20 agrees with full scalar sort");
    var multiStore=new SemanticStore(Path.Combine(temp,"multiple.sqlite"));
    // Reverse insertion order and many chunks per document stress eviction,
    // re-entry and replacement against an independent full-group scalar sort.
    foreach(int id in Enumerable.Range(0,100).Reverse())multiStore.Put(new(P("multi"+id.ToString("D3")),"multi","A",1,1),profile,["a","b","c","d"],corpus.Skip(id*4).Take(4).Select(x=>x.V).ToArray(),256);
    var oracle=Enumerable.Range(0,100).Select(id=>(Id:id,Score:corpus.Skip(id*4).Take(4).Max(x=>SemanticMath.DotScalar(q,x.V)))).OrderByDescending(x=>x.Score).ThenBy(x=>x.Id).Take(20).Select(x=>P("multi"+x.Id.ToString("D3")));
    Check(multiStore.Search(q,profile,256,null,default,limit:20).Select(h=>h.Hit.Path).SequenceEqual(oracle),"400 chunks/100 documents reverse insertion matches grouped scalar oracle");
    // Focused snapshot tests use only generated SQLite data, never user indexes.
    var warmBefore=multiStore.SearchCacheState;
    var warm=multiStore.Search(q,profile,256,null,default,limit:100);
    var warmAfter=multiStore.SearchCacheState;
    Check(warm.Count==100&&warmAfter.SnapshotBuilds==warmBefore.SnapshotBuilds&&warmAfter.CacheHits==warmBefore.CacheHits+1&&warmAfter.SnapshotBytes>0,"warm snapshot reused; expanded top100 remains exact");
    var stream=new SemanticStore(Path.Combine(temp,"multiple.sqlite"),searchCacheBytes:0);
    var streamed=stream.Search(q,profile,256,null,default);
    Check(warm.SequenceEqual(streamed)&&stream.SearchCacheState.SnapshotBytes==0,"zero budget streams SQLite with identical scores, excerpts and order");
    var historical=new SemanticStore(Path.Combine(temp,"multiple.sqlite"),searchCacheBytes:0,readOnly:true);
    Check(historical.Search(q,profile,256,null,default).SequenceEqual(warm)&&historical.SearchCacheState.SnapshotBytes==0,"historical read-only profile streams exact results without another retained vector snapshot");
    var desktop=new SemanticStore(Path.Combine(temp,"multiple.sqlite"),searchCacheBytes:64L*1024*1024);
    Check(desktop.Search(q,profile,256,null,default).SequenceEqual(warm)&&desktop.SearchCacheState.SnapshotBytes<=64L*1024*1024,"desktop 64 MiB cache preserves ranking and stays within charged snapshot budget");
    desktop.ClearSearchCache();
    desktop.ClearConnectionPool();
    Check(desktop.SearchCacheState.SnapshotBytes==0,"desktop idle release drops retained vector ownership and clears store pool");
    var residentDefault=new SemanticStore(Path.Combine(temp,"multiple.sqlite"));
    Check(residentDefault.Search(q,profile,256,null,default).SequenceEqual(warm)&&residentDefault.SearchCacheState.SnapshotBytes>0,"default 384 MiB resident store retains snapshot and matches warm ranking");
    residentDefault.ClearSearchCache();residentDefault.ClearConnectionPool();
    var tiny=new SemanticStore(Path.Combine(temp,"multiple.sqlite"),searchCacheBytes:4096);
    Check(tiny.Search(q,profile,256,null,default).SequenceEqual(warm)&&tiny.SearchCacheState.SnapshotBytes==0,"insufficient budget falls back instead of retaining partial cache");
    var cachePath=Path.Combine(temp,"invalidation.sqlite");var cachedStore=new SemanticStore(cachePath);
    var first=new IndexedDocument(P("cache-a"),"first","A",1,1);var second=new IndexedDocument(P("cache-b"),"second","B",1,1);
    cachedStore.Put(first,profile,["old"],[[1,0]],2);cachedStore.Put(second,profile,["second"],[[0,1]],2);
    cachedStore.Search(query,profile,2,null,default);var beforePending=cachedStore.SearchCacheState;
    cachedStore.SavePending(first,profile,0,[[1,0]],2);cachedStore.Search(query,profile,2,null,default);
    Check(cachedStore.SearchCacheState.SnapshotBuilds==beforePending.SnapshotBuilds,"pending-only commits do not invalidate searchable vectors");
    var externalStore=new SemanticStore(cachePath);externalStore.Put(first,profile,["replacement"],[[0,1]],2);externalStore.Put(second,profile,["best"],[[1,0]],2);
    Check(cachedStore.Search(query,profile,2,null,default).First().Hit.Preview=="best"&&cachedStore.SearchCacheState.SnapshotBuilds==beforePending.SnapshotBuilds&&cachedStore.SearchSnapshotRefreshes==1,"other connection commit refreshes changed vectors and matching excerpts without reloading all payloads");
    using(var external=new Microsoft.Data.Sqlite.SqliteConnection("Data Source="+cachePath))
    {
        external.Open();using var change=external.CreateCommand();change.CommandText="UPDATE semantic_chunks SET vector=$v,text='external exact' WHERE path=$p";
        var bytes=new byte[8];Buffer.BlockCopy(new float[]{1,0},0,bytes,0,8);change.Parameters.AddWithValue("$v",bytes);change.Parameters.AddWithValue("$p",first.Path);change.ExecuteNonQuery();
    }
    Check(cachedStore.Search(query,profile,2,"A",default).Single().Hit.Preview=="external exact","direct external SQL mutation is detected by revision trigger");
    var reconcileCatalog=Path.Combine(temp,"reconcile-catalog.sqlite");var reconcileIndex=new IndexStore(reconcileCatalog);
    using(var catDb=new Microsoft.Data.Sqlite.SqliteConnection("Data Source="+reconcileCatalog))
    {
        catDb.Open();using var ins=catDb.CreateCommand();
        ins.CommandText="INSERT INTO files(path,name,root,stamp,bytes,body,body_stamp,extension) VALUES($p,$n,$r,$s,$b,'second',1,'.txt')";
        ins.Parameters.AddWithValue("$p",second.Path);ins.Parameters.AddWithValue("$n",second.Title);ins.Parameters.AddWithValue("$r",second.Root);ins.Parameters.AddWithValue("$s",second.Stamp);ins.Parameters.AddWithValue("$b",second.Bytes);ins.ExecuteNonQuery();
    }
    var oldBuilds=cachedStore.SearchCacheState.SnapshotBuilds;await cachedStore.ReconcileAsync(reconcileIndex);
    Check(cachedStore.Search(query,profile,2,null,default).Single().Hit.Path==second.Path&&cachedStore.SearchCacheState.SnapshotBuilds==oldBuilds,"reconcile deletion refreshes snapshot without full payload reload");
    var repaired=second with{ContentVersion=1};
    Check(!cachedStore.Current(second with{RevisionEpoch=1},profile),"content epoch invalidates vectors even when time size and extractor stay equal");
    Check(cachedStore.Current(second,profile)&&!cachedStore.Current(repaired,profile)&&!cachedStore.CurrentPaths([repaired],profile).Contains(second.Path),"extractor version0 stays compatible; repaired version invalidates old searchable signature");
    cachedStore.SavePending(second,profile,0,[[1,0]],2);
    Check(cachedStore.PendingCount([repaired],profile,2)==0,"repaired extraction does not resume an old-version checkpoint");
    cachedStore.ClearSearchCache();Check(cachedStore.SearchCacheState.SnapshotBytes==0,"explicit idle release drops snapshot ownership");
    Check(cachedStore.Search(query,profile,2,null,default).Count==1,"search rebuilds after explicit release");
    Throws<ArgumentOutOfRangeException>(()=>cachedStore.Search(query,profile,2,null,default,limit:0),"nonpositive topk rejected");
    var largeA=new float[Vector<float>.Count*2];var largeB=new float[largeA.Length];
    largeA[0]=float.MaxValue;largeA[1]=-float.MaxValue;largeB[0]=largeB[1]=float.MaxValue;
    Check(SemanticMath.Dot(largeA,largeB)==0,"widened SIMD products avoid intermediate float overflow");
    var joinPath=Path.Combine(temp,"profile-join.sqlite");var joinStore=new SemanticStore(joinPath);
    var upperAccent=new IndexedDocument(P("É"),"upper accent","A",1,1);var lowerAccent=new IndexedDocument(P("é"),"lower accent","A",1,1);
    joinStore.Put(upperAccent,"profile-upper",["upper"],[[1,0]],2);joinStore.Put(lowerAccent,"profile-lower",["lower"],[[0,1]],2);
    Check(joinStore.Search(query,"profile-upper",2,null,default).Single().Hit.Path==upperAccent.Path,"managed snapshot join preserves SQLite ASCII-only NOCASE and isolates non-ASCII profile paths");
    var joinStream=new SemanticStore(joinPath,searchCacheBytes:0);
    Check(joinStore.Search(query,"profile-upper",2,null,default).SequenceEqual(joinStream.Search(query,"profile-upper",2,null,default)),"managed profile join matches streaming SQL for Unicode case variants");
    var reservePath=Path.Combine(temp,"partial-block.sqlite");var reserve=new SemanticStore(reservePath);var negative=new IndexedDocument(P("negative"),"negative","A",1,1);var malformed=new IndexedDocument(P("malformed"),"malformed","A",1,1);
    reserve.Put(negative,profile,["negative"],[[-1,0]],2);reserve.Put(malformed,profile,["malformed"],[[0,1]],2);
    using(var external=new Microsoft.Data.Sqlite.SqliteConnection("Data Source="+reservePath))
    {external.Open();using var change=external.CreateCommand();change.CommandText="UPDATE semantic_chunks SET vector=x'0000' WHERE path=$p";change.Parameters.AddWithValue("$p",malformed.Path);change.ExecuteNonQuery();}
    var reserved=reserve.Search(query,profile,2,null,default);
    Check(reserved.Count==1&&reserved[0].Hit.Path==negative.Path&&reserved[0].Score<0,"unused snapshot reservation slots cannot create zero-score matches after malformed vectors are skipped");
    Check(reserved.SequenceEqual(new SemanticStore(reservePath,searchCacheBytes:0).Search(query,profile,2,null,default)),"malformed-length filtering preserves exact cache/stream equivalence");
    using(var external=new Microsoft.Data.Sqlite.SqliteConnection("Data Source="+reservePath))
    {external.Open();using var change=external.CreateCommand();change.CommandText="UPDATE semantic_chunks SET path=lower(path) WHERE path=$p";change.Parameters.AddWithValue("$p",negative.Path);change.ExecuteNonQuery();}
    Check(reserve.Search(query,profile,2,null,default).SequenceEqual(new SemanticStore(reservePath,searchCacheBytes:0).Search(query,profile,2,null,default)),"ASCII path aliases retain the same canonical document and excerpt as SQLite joins");
    Check(reserve.LastSearchTiming is {AccessChecks:0,DocumentsScored:1}&&reserve.LastSearchTiming.SnapshotMs>=0,"search timings expose phase costs without retaining query or document text");
    {
        // Regression (#16): two profiles sharing the same vector dimension must stay isolated in GetSearchSnapshot
        // (and semantic_documents_profile index must cover WHERE profile=$profile queries).
        var multiProfilePath=Path.Combine(temp,"multi-profile-snapshot.sqlite");
        var isolatedProfileStore=new SemanticStore(multiProfilePath);
        isolatedProfileStore.Put(new IndexedDocument(P("mp-a"),"alpha","A",1,1),"profile-a",["alpha"],[[1,0]],2);
        isolatedProfileStore.Put(new IndexedDocument(P("mp-b1"),"beta1","A",1,1),"profile-b",["b1-0","b1-1","b1-2"],[[0,1],[0,1],[0,1]],2);
        isolatedProfileStore.Put(new IndexedDocument(P("mp-b2"),"beta2","A",1,1),"profile-b",["b2-0","b2-1"],[[0,1],[0,1]],2);
        var hitsA=isolatedProfileStore.Search(query,"profile-a",2,null,default);
        Check(hitsA.Count==1&&hitsA[0].Hit.Path==P("mp-a"),"GetSearchSnapshot filters chunks by profile without exceeding reservation when multiple profiles share dimension");
        using var planConn=new Microsoft.Data.Sqlite.SqliteConnection("Data Source="+multiProfilePath);
        planConn.Open();
        using var planCmd=planConn.CreateCommand();
        planCmd.CommandText="EXPLAIN QUERY PLAN SELECT c.path,c.ordinal,c.vector FROM semantic_documents d JOIN semantic_chunks c ON c.path COLLATE NOCASE=d.path WHERE d.profile='profile-a' AND length(c.vector)=8";
        var planDetails=new List<string>();
        using(var planReader=planCmd.ExecuteReader())while(planReader.Read())planDetails.Add(planReader.GetString(3));
        string joinedPlan=string.Join(";",planDetails);
        Check(joinedPlan.Contains("semantic_documents_profile",StringComparison.Ordinal)&&joinedPlan.Contains("semantic_chunks_path_nocase_ordinal",StringComparison.Ordinal),"GetSearchSnapshot join uses semantic_documents_profile and semantic_chunks_path_nocase_ordinal ("+joinedPlan+")");
    }
    IncrementalSnapshotChecks.Run(temp,Check);
    await ReadyIndexChecks.Run(temp,Check);
    await NameVectorChecks.RunAsync(temp,Check);
    SearchPerformanceChecks.Run(temp,Check);
    Console.WriteLine($"{checks}/{checks} checks passed; SIMD={Vector.IsHardwareAccelerated}, lanes={Vector<float>.Count}");
}
finally
{
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();Directory.Delete(temp,true);
}

sealed class CancellingSet(HashSet<string> values,CancellationTokenSource cancel):IReadOnlySet<string>
{
    int calls;public int Count=>values.Count;
    public bool Contains(string item){if(++calls==5)cancel.Cancel();return values.Contains(item);}
    public bool IsProperSubsetOf(IEnumerable<string> other)=>values.IsProperSubsetOf(other);
    public bool IsProperSupersetOf(IEnumerable<string> other)=>values.IsProperSupersetOf(other);
    public bool IsSubsetOf(IEnumerable<string> other)=>values.IsSubsetOf(other);
    public bool IsSupersetOf(IEnumerable<string> other)=>values.IsSupersetOf(other);
    public bool Overlaps(IEnumerable<string> other)=>values.Overlaps(other);
    public bool SetEquals(IEnumerable<string> other)=>values.SetEquals(other);
    public IEnumerator<string> GetEnumerator()=>values.GetEnumerator();IEnumerator IEnumerable.GetEnumerator()=>GetEnumerator();
}

static class Benchmark
{
    public static void Run(string? output)
    {
        // Fixed 2 MiB reusable working set isolates arithmetic; this is explicitly
        // not a cold-I/O/database/app benchmark or a full-size resident library.
        const int dimension=256,poolSize=2048,seed=15017,repeats=7;
        var random=new Random(seed);
        float[] Make()=>SemanticMath.Normalize(Enumerable.Range(0,dimension).Select(_=>(float)(random.NextDouble()*2-1)).ToArray(),dimension);
        var query=Make();var vectors=Enumerable.Range(0,poolSize).Select(_=>Make()).ToArray();
        double Run(int count,bool simd)
        {double checksum=0;for(int i=0;i<count;i++)checksum+=simd?SemanticMath.Dot(query,vectors[i%poolSize]):SemanticMath.DotScalar(query,vectors[i%poolSize]);return checksum;}
        Run(200000,false);Run(200000,true);
        var measurements=new List<object>();
        foreach(int count in new[]{50000,200000})
        {
            var scalar=new List<double>();var simd=new List<double>();double scalarChecksum=0,simdChecksum=0;
            void Measure(bool useSimd){var watch=Stopwatch.StartNew();var sum=Run(count,useSimd);watch.Stop();if(useSimd){simd.Add(watch.Elapsed.TotalMilliseconds);simdChecksum=sum;}else{scalar.Add(watch.Elapsed.TotalMilliseconds);scalarChecksum=sum;}}
            for(int repeat=0;repeat<repeats;repeat++){Measure(repeat%2==0);Measure(repeat%2!=0);}
            double Median(List<double> x)=>x.Order().ElementAt(x.Count/2);
            measurements.Add(new{vectors=count,scalar_ms=scalar,simd_ms=simd,scalar_median_ms=Median(scalar),simd_median_ms=Median(simd),speedup=Median(scalar)/Median(simd),scalar_checksum=scalarChecksum,simd_checksum=simdChecksum});
        }
        var report=new{kind="synthetic-dot-only-warm-reused-pool",seed,dimension,pool_size=poolSize,pool_payload_bytes=poolSize*dimension*4,repeats,framework=System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,architecture=System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),logical_processors=Environment.ProcessorCount,simd=Vector.IsHardwareAccelerated,float_lanes=Vector<float>.Count,tiered_compilation=Environment.GetEnvironmentVariable("DOTNET_TieredCompilation")??"runtime-default",utc=DateTimeOffset.UtcNow,measurements,limitations="No model, GPU, SQLite, topk, cold I/O or app latency. Fixed 2048-vector pool reused; counts are dot operations. Not energy or semantic-quality evidence."};
        var json=JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true});Console.WriteLine(json);
        if(output is not null){var path=Path.GetFullPath(output);Directory.CreateDirectory(Path.GetDirectoryName(path)!);File.WriteAllText(path,json);}
    }
}
