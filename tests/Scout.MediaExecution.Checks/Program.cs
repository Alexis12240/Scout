using Scout.Core;
using Microsoft.Data.Sqlite;

if (WorkerPipeChecks.TryRunSyntheticServer(args) is int syntheticExit)
{
    return syntheticExit;
}

int checks=0;
void Check(bool ok,string name){if(!ok)throw new Exception(name);checks++;Console.WriteLine("PASS "+name);}
async Task Reject<T>(Func<Task> action,string name) where T:Exception
{try{await action().WaitAsync(TimeSpan.FromSeconds(15));throw new Exception("Expected "+typeof(T).Name+": "+name);}catch(T){Check(true,name);}}
string root=Path.Combine(Path.GetTempPath(),"Scout-media-execution-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
try
{
    using(var f=await Fixture.Create(root,"image"))
    {
        await f.Direct();
        Check(f.Encoded==1&&f.Sidecar.State().Units==1&&f.JobState()=="committed","image processor publishes one image under the real job fence");
        Check(f.ReadDisposed&&f.Sidecar.IsCurrent(f.Doc,f.Definition.Profile),"native reader enumerator drains before confirmed image coverage returns");
        Check(f.Sidecar.Cached(f.Key,f.Definition.Profile) is {Length:256},"image payload preserves the legacy SHA-256/profile cache identity");
        await f.Direct();Check(f.Encoded==1&&f.Sidecar.State().Units==1,"repeated image quantum reuses exact inference without duplicating links");
        f.MediaSql("DELETE FROM media_cache");await f.Direct();
        Check(f.Encoded==1,"published image vector remains reusable after cache eviction");
        f.Definition=new("text","other-profile",new(),10,false);await f.Direct();
        Check(f.Encoded==2,"a different immutable media profile requires its own inference");
    }
    using(var f=await Fixture.Create(root,"partial"))
    {
        f.State=new("partial","only first frame");await f.Direct();
        Check(f.Sidecar.State().Partial==1&&f.Sidecar.IsCurrent(f.Doc,f.Definition.Profile),"sampled image remains partial while its supported quantum is current");
    }
    foreach(var shape in new[]{new float[255],new float[256],Enumerable.Repeat(float.NaN,256).ToArray()})
    {
        using var f=await Fixture.Create(root,"vector-"+checks);f.Encode=(_,_)=>Task.FromResult(new ImageEncodedVector(f.Definition.Profile,shape,1));
        await Reject<InvalidDataException>(()=>f.Direct(),"invalid image vector is refused "+checks);
        Check(f.Sidecar.Cached(f.Key,f.Definition.Profile) is null&&f.Sidecar.State().Documents==0,"invalid vector reaches neither cache nor published image "+checks);
    }
    using(var f=await Fixture.Create(root,"profile"))
    {
        f.Encode=(_,_)=>Task.FromResult(new ImageEncodedVector("wrong",Fixture.Vector(),1));
        await Reject<InvalidDataException>(()=>f.Direct(),"wrong model/profile cannot enter the image cache");
        Check(f.Sidecar.Cached(f.Key,f.Definition.Profile) is null,"wrong-profile image leaves no reusable vector");
    }
    foreach(var pieces in new[]{Array.Empty<ImagePiece>(),new[]{new ImagePiece([1]),new ImagePiece([2])},new[]{new ImagePiece([])},new[]{new ImagePiece([1],"pdf_visual")}})
    {
        using var f=await Fixture.Create(root,"reader-"+checks);f.Pieces=pieces;
        await Reject<InvalidDataException>(()=>f.Direct(),"missing/excess/malformed image unit cannot claim coverage "+checks);
        Check(f.ReadDisposed&&f.Sidecar.State().Documents==0,"invalid image output drains and preserves absent publication "+checks);
    }
    using(var f=await Fixture.Create(root,"coverage"))
    {
        f.State=new("empty","incorrect");await Reject<InvalidDataException>(()=>f.Direct(),"nonempty image payload cannot advertise empty coverage");
        Check(f.Sidecar.State().Documents==0,"contradictory image coverage has no publication receipt");
    }
    using(var f=await Fixture.Create(root,"cancel"))
    {
        using var cts=new CancellationTokenSource();f.OnProgress=_=>cts.Cancel();
        await Reject<OperationCanceledException>(()=>f.Direct(cts.Token),"cancel after cache checkpoint refuses final image publication");
        Check(f.ReadDisposed&&f.Sidecar.Cached(f.Key,f.Definition.Profile) is not null&&f.Sidecar.State().Documents==0,"cancelled image preserves confirmed cache while draining its reader");
        f.OnProgress=null;await f.Direct();Check(f.Encoded==1&&f.Sidecar.State().Units==1,"retry uses the saved image vector without redoing inference");
    }
    using(var f=await Fixture.Create(root,"changed"))
    {
        f.Encode=async(_,_)=>{File.WriteAllBytes(f.Doc.Path,new byte[17]);await f.Store.UpdatePathsAsync([f.Doc.Path],[f.Doc.Root]);return new(f.Definition.Profile,Fixture.Vector(),1);};
        await Reject<SemanticSourceChangedException>(()=>f.Direct(),"source replacement after inference rejects late image output");
        Check(f.Sidecar.Cached(f.Key,f.Definition.Profile) is null&&f.Sidecar.State().Units==0,"changed revision seeds neither image cache nor output links");
    }
    using(var f=await Fixture.Create(root,"fence"))
    {
        f.Encode=(_,_)=>{f.Jobs.Yield(f.Lease!);return Task.FromResult(new ImageEncodedVector(f.Definition.Profile,Fixture.Vector(),1));};
        await Reject<InvalidOperationException>(()=>f.Direct(),"superseded image job cannot save a cache checkpoint");
        Check(f.Sidecar.Cached(f.Key,f.Definition.Profile) is null,"lost lease leaves no new image cache entry");
    }
    using(var f=await Fixture.Create(root,"rollback"))
    {
        int afterCache=0;f.OnProgress=_=>f.CurrentOverride=()=>++afterCache<4;
        await Reject<IOException>(()=>f.Direct(),"revision loss inside image publication rolls back its transaction");
        Check(f.Sidecar.State().Documents==0&&f.Sidecar.State().Units==0,"rolled-back image transaction retains neither metadata nor links");
    }
    await LifecycleChecks.Run(root,Check);
    await WorkerPipeChecks.Run(root,Check);
    Console.WriteLine($"{checks} media execution checks passed; image decoder/model and native identity acceptance remain excluded.");
    return 0;
}
finally{SqliteConnection.ClearAllPools();Directory.Delete(root,true);}
