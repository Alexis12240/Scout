using System.Diagnostics;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Scout.Core;

if(args.Length!=1)throw new ArgumentException("Supply a JSON measurement output path.");
string root=Path.Combine(Path.GetTempPath(),"scout-benchmark-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
try
{
    string corpus=Path.Combine(root,"corpus");Directory.CreateDirectory(corpus);
    for(int i=0;i<1000;i++)File.WriteAllText(Path.Combine(corpus,$"informe_{i:D4}.txt"),$"Informe {i}. Control de sensores y firmware. Un error en la simulación. "+new string('x',500));
    string database=Path.Combine(root,"index.sqlite");var store=new IndexStore(database);
    var watch=Stopwatch.StartNew();long before=GC.GetTotalAllocatedBytes(true);await store.IndexMetadataAsync([corpus],null,CancellationToken.None);while(await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256,CancellationToken.None)>0){}
    double indexMs=watch.Elapsed.TotalMilliseconds;long indexBytes=GC.GetTotalAllocatedBytes(true)-before;
    if(store.Count()!=1000||store.SearchNames(".txt",limit:80).Count!=80||store.SearchContent("un error").Count!=100)throw new Exception("Benchmark completeness failed.");
    object Measure(Func<object> action,int samples)
    {
        action();var times=new List<double>();long allocated=GC.GetTotalAllocatedBytes(true);
        for(int i=0;i<samples;i++){watch.Restart();action();times.Add(watch.Elapsed.TotalMilliseconds);}
        times.Sort();return new{samples,medianMs=times[times.Count/2],p95Ms=times[(int)Math.Ceiling(times.Count*.95)-1],allocatedBytes=GC.GetTotalAllocatedBytes(true)-allocated};
    }
    var extension=Measure(()=>store.SearchNames(".txt",limit:80),15);
    var lexical=Measure(()=>store.SearchContent("sensores"),15);
    var hits=Enumerable.Range(0,300).Select(i=>new Hit($"Reporte {i%30}.txt",$"C:/fixture/{i:D4}.txt","fixture","control de sensores y firmware","Archivo")).ToArray();
    var fusion=Measure(()=>HybridSearch.Fuse("control sensores",hits,hits.Reverse().ToArray(),hits.Select(h=>new SemanticHit(h,.5f)).ToArray()),100);
    var media=new MultimodalStore(Path.Combine(root,"media.sqlite"));
    for(int document=0;document<200;document++)
    {
        var units=new List<MediaVectorUnit>();
        for(int index=0;index<20;index++)
        {
            var vector=new float[256];vector[0]=1;vector[1]=index/20f;
            units.Add(new("unit-"+index,index%2==0?"image_visual":"video_frame",null,index,index+1,vector));
        }
        media.Publish(new(Path.Combine(root,$"fixture-{document:D3}.bin"),"fixture",root,1,100,"media-fixture","complete","synthetic vectors"),units,()=>true);
    }
    var mediaQuery=new float[256];mediaQuery[0]=1;
    if(media.Search(mediaQuery,"media-fixture",root,_=>true,default).Count!=100)throw new Exception("Multimedia benchmark completeness failed.");
    var multimedia=Measure(()=>media.Search(mediaQuery,"media-fixture",root,_=>true,default),15);
    string assembly=typeof(IndexStore).Assembly.Location;
    string coreHash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(assembly)));
    var evidence=new{fixture="1000 UTF-8 files and 4000 synthetic media vectors across 200 documents; no models/personal corpus",documents=store.Count(),indexMs,indexAllocatedBytes=indexBytes,extension,lexical,fusion,multimedia,core=assembly,coreSha256=coreHash,identityBackend=FileIdentityBackend.Name,rustReads=FileIdentityBackend.RustReads,runtime=Environment.Version.ToString()};
    File.WriteAllText(args[0],JsonSerializer.Serialize(evidence,new JsonSerializerOptions{WriteIndented=true}));Console.WriteLine(JsonSerializer.Serialize(evidence));
}
finally{SqliteConnection.ClearAllPools();Directory.Delete(root,true);}
