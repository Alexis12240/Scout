using Scout.Core;
using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text;
string root=Path.Combine(Path.GetTempPath(),"Scout-hash-checks-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
string dbPath=Path.Combine(root,"hashes.sqlite");int checks=0;
void Check(bool ok,string label){if(!ok)throw new Exception(label);checks++;Console.WriteLine("PASS "+label);}
FileHashProgress Finish(string name,byte[] data,string marker="revision",int quantum=1024)
{
    FileHashProgress result;do{using var stream=new MemoryStream(data,false);result=new ResumableFileHashStore(dbPath).Advance(Path.Combine(root,name),"scope",stream,()=>marker,quantum);}while(result.State=="partial");return result;
}
try
{
    foreach(int length in new[]{0,1,3,55,56,57,63,64,65,127,128,129,511,512,513,4096,1000000})
    {
        var data=new byte[length];new Random(17+length).NextBytes(data);
        var result=Finish("vector-"+length,data,quantum:8192);
        Check(result.State=="complete"&&result.Sha256==Convert.ToHexString(SHA256.HashData(data)),"resumable SHA-256 matches .NET across padding/block boundary "+length);
    }
    Check(Finish("nist-abc",Encoding.ASCII.GetBytes("abc")).Sha256=="BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD","NIST abc known-answer vector preserved");
    Check(Finish("nist-million-a",Enumerable.Repeat((byte)'a',1000000).ToArray(),quantum:65536).Sha256=="CDC76E5C9914FB9281A1C7E284D73E67F1809A48A497200E046D39CCC7112CD0","NIST million-a known-answer vector preserved");
    var bytes=new byte[8193];new Random(42).NextBytes(bytes);string path=Path.Combine(root,"resume");
    using(var first=new MemoryStream(bytes,false))Check(new ResumableFileHashStore(dbPath).Advance(path,"scope",first,()=>"r1",512) is {State:"partial",Completed:512,BytesRead:512,Sha256:null},"partial checkpoint never exposes a final digest");
    using(var next=new Probe(bytes))
    {
        var progress=new ResumableFileHashStore(dbPath).Advance(path,"scope",next,()=>"r1",512);
        Check(next.FirstRead==512&&progress.Completed==1024&&progress.BytesRead==512,"new store instance resumes at the durable offset without rereading the prefix");
    }
    using(var pendingOnly=new Probe(bytes))Check(new ResumableFileHashStore(dbPath).Advance(path,"scope",pendingOnly,()=>"r1",512,completedOnly:true) is {State:"partial",Completed:1024,BytesRead:0,Sha256:null}&&pendingOnly.FirstRead is null,"completed-only lookup never reads another quantum for unfinished work");
    using(var changedOnly=new Probe(bytes))Check(new ResumableFileHashStore(dbPath).Advance(path,"scope",changedOnly,()=>"different",512,completedOnly:true) is {State:"partial",Completed:0,BytesRead:0}&&changedOnly.FirstRead is null,"completed-only lookup refuses a changed revision without resetting durable progress");
    using(var otherScope=new Probe(bytes))
        Check(new ResumableFileHashStore(dbPath).Advance(path,"different-scope",otherScope,()=>"r1",512).Completed==512&&otherScope.FirstRead==0,"security scopes cannot share an unfinished fingerprint state");
    bytes[0]^=0xff;
    using(var changed=new Probe(bytes))Check(new ResumableFileHashStore(dbPath).Advance(path,"scope",changed,()=>"r2",512).Completed==512&&changed.FirstRead==0,"same size with a changed native revision restarts from byte zero");
    Check(Finish("resume",bytes,"r2",512).Sha256==Convert.ToHexString(SHA256.HashData(bytes)),"changed revision cannot produce a mixed-prefix digest");
    using(var complete=new Probe(bytes))Check(new ResumableFileHashStore(dbPath).Advance(path,"scope",complete,()=>"r2",512) is {State:"complete",BytesRead:0}&&complete.FirstRead is null,"completed hash is reused only for the same revision token");
    using(var completeOnly=new Probe(bytes))Check(new ResumableFileHashStore(dbPath).Advance(path,"scope",completeOnly,()=>"r2",512,completedOnly:true) is {State:"complete",BytesRead:0}&&completeOnly.FirstRead is null,"completed-only publication uses the verified digest without rereading content");
    string corruptPath=Path.Combine(root,"corrupt");using(var stream=new MemoryStream(bytes,false))new ResumableFileHashStore(dbPath).Advance(corruptPath,"scope",stream,()=>"r1",512);
    // The store keeps Windows paths uppercased; the fixture must hit that row or it corrupts nothing.
    string storedCorruptPath=OperatingSystem.IsWindows()?Path.GetFullPath(corruptPath).ToUpperInvariant():Path.GetFullPath(corruptPath);
    using(var db=new SqliteConnection("Data Source="+dbPath)){db.Open();using var c=db.CreateCommand();c.CommandText="UPDATE file_hash_checkpoint SET state=zeroblob(80) WHERE path=$path";c.Parameters.AddWithValue("$path",storedCorruptPath);Check(c.ExecuteNonQuery()==1,"corrupt-checkpoint fixture overwrites the stored checkpoint row");}
    using(var corrupt=new Probe(bytes))Check(new ResumableFileHashStore(dbPath).Advance(corruptPath,"scope",corrupt,()=>"r1",512).Completed==512&&corrupt.FirstRead==0,"corrupt checkpoint resets instead of certifying arbitrary hash state");
    using(var cancel=new CancellationTokenSource())
    using(var interrupted=new Probe(bytes))
    {
        bool stopped=false;try{new ResumableFileHashStore(dbPath).Advance(corruptPath,"scope",interrupted,()=>"r1",512,cancel.Token,(_,ct)=>{cancel.Cancel();ct.ThrowIfCancellationRequested();});}catch(OperationCanceledException){stopped=true;}
        Check(stopped,"cancellation interrupts a hash quantum before committing its progress");
    }
    using(var resumed=new Probe(bytes))Check(new ResumableFileHashStore(dbPath).Advance(corruptPath,"scope",resumed,()=>"r1",512).Completed==1024&&resumed.FirstRead==512,"cancelled quantum preserves the preceding durable checkpoint");
    string racePath=Path.Combine(root,"race");int calls=0;
    using(var raced=new MemoryStream(bytes,false))
    {
        string Revision(){if(++calls==2){using var competing=new MemoryStream(bytes,false);new ResumableFileHashStore(dbPath).Advance(racePath,"scope",competing,()=>"same",512);}return "same";}
        Check(new ResumableFileHashStore(dbPath).Advance(racePath,"scope",raced,Revision,512).State=="superseded","concurrent hash workers cannot overwrite a newer durable offset");
    }
    using(var unavailable=new Probe(bytes))Check(new ResumableFileHashStore(dbPath).Advance(Path.Combine(root,"unsupported"),"scope",unavailable,()=>null,512).State=="unsupported_revision"&&unavailable.FirstRead is null,"unsupported revision source never reads or reuses a partial fingerprint");
    using(var changedDuringRead=new MemoryStream(bytes,false))
    {
        string marker="before";
        var progress=new ResumableFileHashStore(dbPath).Advance(Path.Combine(root,"changed-during-read"),"scope",changedDuringRead,()=>marker,512,pace:(_,_)=>marker="after");
        Check(progress.State=="revision_changed"&&progress.Sha256 is null,"revision change during a quantum prevents checkpoint publication");
    }
    string shortPath=Path.Combine(root,"short-reads");FileHashProgress shortProgress;
    do{using var shortStream=new ShortReads(bytes);shortProgress=new ResumableFileHashStore(dbPath).Advance(shortPath,"scope",shortStream,()=>"r1",512);}while(shortProgress.State=="partial");
    Check(shortProgress.Sha256==Convert.ToHexString(SHA256.HashData(bytes)),"short unaligned stream reads still produce standard block-aligned checkpoints");
    string queueDb=Path.Combine(root,"queue.sqlite");var queue=new ResumableFileHashStore(queueDb);
    string queueA=Path.Combine(root,"queue-a"),queueB=Path.Combine(root,"queue-b");
    using(var a=new MemoryStream(bytes,false))queue.Advance(queueA,"scope",a,()=>"a",512);
    using(var b=new MemoryStream(bytes,false))queue.Advance(queueB,"scope",b,()=>"b",512);
    var oldest=queue.NextPending()!;queue.Defer(oldest);
    Check(queue.NextPending()!.Key!=oldest.Key,"unavailable pending hash rotates behind other work without deleting progress");
    using(var a=new Probe(bytes))Check(queue.Advance(queueA,"scope",a,()=>"a",512).Completed==1024&&a.FirstRead==512,"deferral preserves confirmed source offset");
    string receiptDb=Path.Combine(root,"receipts.sqlite"),receiptPath=Path.Combine(root,"receipt");
    var receipts=new ResumableFileHashStore(receiptDb);
    using(var stream=new MemoryStream(bytes,false))receipts.Advance(receiptPath,"local-user",stream,()=>"before",512);
    var staleReceipt=receipts.NextPending()!;FileHashProgress receiptProgress;
    do{using var stream=new MemoryStream(bytes,false);receiptProgress=receipts.Advance(receiptPath,"local-user",stream,()=>"after",512);}while(receiptProgress.State=="partial");
    Check(new ResumableFileHashStore(receiptDb).NextPending() is not null,"crash after final hash retains a durable catalog-publication obligation");
    Check(!receipts.ConfirmPublished(staleReceipt,receiptProgress.Sha256!),"old revision cannot acknowledge a newer completed hash");
    var currentReceipt=receipts.NextPending()!;
    Check(receipts.ConfirmPublished(currentReceipt,receiptProgress.Sha256!)&&receipts.NextPending() is null,"catalog publication acknowledgment removes only the matching completed obligation");
    using(var stream=new MemoryStream(bytes,false))receipts.Advance(receiptPath,"local-user",stream,()=>"changed-again",512);
    Check(receipts.NextPending() is not null,"new source revision reopens hashing despite a preceding publication receipt");
    // Production adapter must consult access policy before opening a pending file.
    string catalogDb=Path.Combine(root,"catalog.sqlite"),sourcePath=Path.Combine(root,"source.txt");File.WriteAllText(sourcePath,"a source");
    var catalogStore=new IndexStore(catalogDb);
    await using(var catalog=new CatalogCoordinator(catalogStore))
    {
        await catalog.ConfigureAccessAsync([root],[]);
        await catalog.UpdatePathsAsync([sourcePath],[root]);
        var productionQueue=new ResumableFileHashStore(catalogStore.ContentHashesPath);
        using(var source=new MemoryStream(bytes,false))productionQueue.Advance(sourcePath,"scope",source,()=>"synthetic",512);
        await catalog.ConfigureAccessAsync([root],[sourcePath]);
        Check(await catalogStore.ContinueContentHashAsync() is {State:"access_denied",BytesRead:0},"production continuation refuses excluded sources before content I/O");
        Check(productionQueue.NextPending() is not null,"excluded source keeps its resumable state");
        await catalog.ConfigureAccessAsync([root],[]);
        if(!OperatingSystem.IsWindows())Check(await catalogStore.ContinueContentHashAsync() is {State:"unsupported_revision",BytesRead:0},"portable adapter never promotes synthetic markers to native verified identity");
    }
    var resetStore=new ResumableFileHashStore(Path.Combine(root,"reset-fence.sqlite"));string resetPath=Path.Combine(root,"reset-source");
    using(var entered=new ManualResetEventSlim())using(var release=new ManualResetEventSlim())
    {
        var oldHash=Task.Run(()=>{using var stream=new MemoryStream(Encoding.UTF8.GetBytes("old"));return resetStore.Advance(resetPath,"scope",stream,()=>"recycled-native-number",pace:(_,_)=>{entered.Set();if(!release.Wait(TimeSpan.FromSeconds(10)))throw new TimeoutException();});});
        if(!entered.Wait(TimeSpan.FromSeconds(10)))throw new TimeoutException("hash reset fixture");
        try
        {
            resetStore.InvalidateRevisions([resetPath]);release.Set();
            Check((await oldHash).State=="superseded","in-flight SHA quantum from the retired domain cannot refill its reset checkpoint even with the same native number");
            using var currentStream=new MemoryStream(Encoding.UTF8.GetBytes("new"));var current=resetStore.Advance(resetPath,"scope",currentStream,()=>"recycled-native-number");
            Check(current.State=="complete"&&current.Sha256==Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("new"))),"journal-domain invalidation recomputes the digest even when the native revision value is recycled");
        }
        finally{release.Set();}
        using var finalStream=new MemoryStream(Encoding.UTF8.GetBytes("new"));var final=resetStore.Advance(resetPath,"scope",finalStream,()=>"recycled-native-number",completedOnly:true);
        Check(final.Sha256==Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("new")))&&final.BytesRead==0,"new digest remains reusable after the stale writer drains");
    }
    string bodyDigest = NativeHashing.BodyDigest128("hello scout simd");
    Span<byte> managedTest = stackalloc byte[16];
    NativeHashing.ManagedXxHash128(System.Runtime.InteropServices.MemoryMarshal.AsBytes("hello scout simd".AsSpan()), managedTest);
    Check(bodyDigest == "xxh3:" + Convert.ToHexString(managedTest),
        "BodyDigest128 uses canonical xxh3: digest identically with native SIMD and managed fallback");

    (int Len, ulong Lo, ulong Hi)[] xxhVectors =
    [
        (0, 0x6001_c324_468d_497fUL, 0x99aa_06d3_0147_98d8UL),
        (1, 0xc44b_dff4_074e_ecdbUL, 0xa6cd_5e93_9200_0f6aUL),
        (3, 0x5f42_99fc_161c_9cbbUL, 0xe3b5_5f57_945a_17cfUL),
        (4, 0xa611_1d53_e80a_3db5UL, 0xeb70_bf5f_c779_e9e6UL),
        (8, 0xcfd5_0c61_c8bb_98c1UL, 0xe1e4_432a_6221_7fe4UL),
        (9, 0x9079_3197_9dca_3746UL, 0x16c7_69d8_3e4a_ebceUL),
        (16, 0x8428_12cc_870d_cae2UL, 0x7295_0631_8276_07e2UL),
        (17, 0xc06e_233d_f772_9217UL, 0x685b_c458_b37d_057fUL),
        (128, 0x0532_1a0b_64d6_7b41UL, 0x1479_2fc3_af88_dc6cUL),
        (129, 0xbc30_b633_82b0_9a3bUL, 0xdd5e_74ac_6b45_f54eUL),
        (240, 0xc92b_68e1_6f83_bbb6UL, 0x65b5_be86_da55_40e7UL),
        (241, 0x02e8_cd95_421c_6d02UL, 0x1da1_cb61_bcb8_a2a1UL),
        (1024, 0xe5d7_8baf_a45b_2aa5UL, 0xd0ac_1f7b_93bf_57b9UL),
        (10240, 0xbcd6_3266_df6e_2244UL, 0x4f63_75cc_a7ec_e1e1UL),
    ];
    Span<byte> managedOut = stackalloc byte[16];
    Span<byte> nativeOut = stackalloc byte[16];
    foreach (var (len, expectedLo, expectedHi) in xxhVectors)
    {
        byte[] payload = Enumerable.Range(0, len).Select(i => (byte)(i % 251)).ToArray();
        NativeHashing.ManagedXxHash128(payload, managedOut);
        Check(System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(managedOut) == expectedLo
            && System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(managedOut[8..]) == expectedHi,
            $"managed XXH3-128 vector len={len} matches official digest");
        if (NativeHashing.IsNativeAvailable)
        {
            Check(NativeHashing.TryXxHash128(payload, nativeOut) && nativeOut.SequenceEqual(managedOut),
                $"native SIMD XXH3-128 len={len} matches managed fallback bit-for-bit");
        }
    }
    if(args.Contains("--native-windows"))await NativeWindowsChecks.Run(root,Check);
    else Console.WriteLine("EXCLUDED native Windows/NTFS/USN hash checks; use --native-windows on the acceptance machine.");
    Console.WriteLine($"{checks} hash checks passed; synthetic revision tokens do not certify Windows identity.");
}
finally{SqliteConnection.ClearAllPools();Directory.Delete(root,true);}
sealed class Probe(byte[] bytes):MemoryStream(bytes,false)
{
    public long? FirstRead;
    public override int Read(byte[] buffer,int offset,int count){FirstRead??=Position;return base.Read(buffer,offset,count);}
}
sealed class ShortReads(byte[] bytes):MemoryStream(bytes,false)
{
    public override int Read(byte[] buffer,int offset,int count)=>base.Read(buffer,offset,Math.Min(7,count));
}
