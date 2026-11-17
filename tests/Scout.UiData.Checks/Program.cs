using System.Security.Cryptography;
using System.Text.Json;
using Scout.Core;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
int checks=0;void Check(bool condition,string reason){if(!condition)throw new Exception(reason);checks++;Console.WriteLine("PASS "+reason);}
string root=Path.GetFullPath(Path.Combine(".evaluation","ui-data-"+Guid.NewGuid().ToString("N")));Directory.CreateDirectory(root);
if(OperatingSystem.IsWindows())
{
    string cleanupRoot=Path.Combine(Path.GetTempPath(),"CodexCleanupFixture-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(cleanupRoot);
    string old=Path.Combine(cleanupRoot,"old.tmp"),recent=Path.Combine(cleanupRoot,"recent.tmp"),model=Path.Combine(cleanupRoot,"model.gguf"),protectedRoot=Path.Combine(cleanupRoot,"protected");
    Directory.CreateDirectory(protectedRoot);File.WriteAllText(old,"old fixture");File.SetLastWriteTimeUtc(old,DateTime.UtcNow.AddDays(-10));File.WriteAllText(recent,"recent fixture");File.WriteAllText(model,"model fixture");
    var policy=new StorageCleanupPolicy([cleanupRoot],[protectedRoot]);var captured=policy.Capture(old)??throw new Exception("Fixture file must be eligible for review.");
    Check(policy.Unchanged(captured),"cleanup review captures and revalidates actual local file identity and stamp");
    Check(policy.Capture(cleanupRoot) is null&&policy.Capture(model) is null&&policy.Capture(old+":stream") is null,"cleanup excludes folders models and alternate streams");
    string protectedFile=Path.Combine(protectedRoot,"keep.txt");File.WriteAllText(protectedFile,"keep");
    Check(policy.Capture(protectedFile) is null,"cleanup protected roots win over an allowed parent");
    var temporary=policy.TemporaryFiles(cleanupRoot,DateTime.UtcNow,CancellationToken.None);
    Check(temporary.Files.Count==1&&temporary.Files[0].Path==old,"temporary cleanup offers only aged eligible files, never recent temporary files or models");
    Check(policy.Review([old,old],CancellationToken.None).Files.Count==1,"cleanup review deduplicates repeated paths");
    File.AppendAllText(old," changed");Check(!policy.Unchanged(captured),"cleanup rejects a file modified after review");
    string replaced=Path.Combine(cleanupRoot,"replace.txt");File.WriteAllText(replaced,"original");var original=policy.Capture(replaced)!;
    File.Move(replaced,replaced+".old");File.WriteAllText(replaced,"original");File.SetLastWriteTimeUtc(replaced,new DateTime(original.Stamp,DateTimeKind.Utc));
    Check(!policy.Unchanged(original),"cleanup rejects replacement identity even when byte size and modified time match");
    Check(!policy.Unchanged(captured with{Path=protectedFile}),"cleanup cannot retarget a captured identity into a protected path");
    using var cancelled=new CancellationTokenSource();cancelled.Cancel();bool stopped=false;try{policy.Review([recent],cancelled.Token);}catch(OperationCanceledException){stopped=true;}
    Check(stopped,"cleanup review honors cancellation before reading selected files");
    string link=Path.Combine(cleanupRoot,"linked");
    try{Directory.CreateSymbolicLink(link,protectedRoot);Check(policy.Capture(Path.Combine(link,"keep.txt")) is null,"cleanup refuses files beneath linked directories");}
    catch(UnauthorizedAccessException){Console.WriteLine("SKIP cleanup junction fixture: symlink privilege unavailable; no elevation attempted.");}
    catch(IOException error) when((error.HResult&0xffff)==1314){Console.WriteLine("SKIP cleanup junction fixture: Windows requires symlink privilege; no elevation attempted.");}
}
var builder=new PdfDocumentBuilder();var font=builder.AddStandard14Font(Standard14Font.Helvetica);
var page=builder.AddPage(PageSize.A4);page.AddText("Scout selectable text",14,new PdfPoint(50,700),font);page.AddText("Second line copied exactly.",14,new PdfPoint(50,670),font);
builder.AddPage(PageSize.A4);string pdf=Path.Combine(root,"selection.pdf");File.WriteAllBytes(pdf,builder.Build());
string hash=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(pdf)));
var text=PdfSelectableText.Read(pdf,1);string copied=text.Selected(0,text.Glyphs.Count-1);
Check(copied=="Scout selectable text"+Environment.NewLine+"Second line copied exactly.","PDF character geometry preserves spaces and line breaks");
Check(text.Selected(text.Glyphs.Count-1,0)==copied,"Reverse drag copies the same ordered text");
var glyph=text.Glyphs[0];Check(text.Nearest(glyph.X+glyph.Width/2,glyph.Y+glyph.Height/2)==0,"Visual hit testing selects the actual PDF glyph");
Check(PdfSelectableText.Read(pdf,2).Glyphs.Count==0,"A blank/image-only page has no invented selectable text");
Check(hash==Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(pdf))),"PDF extraction never modifies the document");
string media=Path.Combine(root,"personal"),app=Path.Combine(root,"programs"),scout=Path.Combine(root,"scout");Directory.CreateDirectory(media);Directory.CreateDirectory(app);Directory.CreateDirectory(scout);
void Put(string dir,string name,int size)=>File.WriteAllBytes(Path.Combine(dir,name),new byte[size]);
Put(media,"clip.mp4",101);Put(media,"photo.jpg",103);Put(media,"track.flac",107);Put(media,"paper.pdf",109);Put(media,"archive.zip",113);Put(app,"icon.jpg",127);Put(scout,"index.sqlite",131);
Put(media,"dataset.mat",117);
var disk=DiskStorageUsage.Measure(new[]{root,media,app,scout},new[]{app},new[]{scout},footprint:path=>{long size=new FileInfo(path).Length;return new(size,size,false);});
if(OperatingSystem.IsWindows())
{
    var resident=LocalStorageFootprint.Read(Path.Combine(media,"clip.mp4"));
    Check(resident is {LogicalBytes:101}&&resident.AllocatedBytes>=101,"native footprint reads allocation metadata separately from logical length");
    var cloud=DiskStorageUsage.Measure([media],[],[],footprint:path=>Path.GetExtension(path)==".mp4"?new(9_000_000,0,true):new(new FileInfo(path).Length,new FileInfo(path).Length,false));
    Check(cloud.OnlineOnlySkipped==1&&cloud.Categories.All(category=>category.Key!="Video"),"an online-only placeholder contributes no logical cloud bytes to local storage categories");
    string sparseRoot=Path.Combine(Path.GetTempPath(),"CodexFootprintFixture-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(sparseRoot);string sparse=Path.Combine(sparseRoot,"sparse-data.mat");
    using(var stream=new FileStream(sparse,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None))
    {
        if(!FootprintNative.Sparse(stream.SafeFileHandle,0x900C4,IntPtr.Zero,0,IntPtr.Zero,0,out _,IntPtr.Zero))throw new Exception("NTFS sparse fixture could not be prepared.");
        stream.SetLength(64L*1024*1024);stream.WriteByte(42);stream.Flush(true);
    }
    var actual=LocalStorageFootprint.Read(sparse)!;
    Check(actual.LogicalBytes==64L*1024*1024&&actual.AllocatedBytes>0&&actual.AllocatedBytes<actual.LogicalBytes,$"real sparse-file metadata reports local allocation ({actual.AllocatedBytes}) instead of its 64 MiB logical length");
    string hardlink=Path.Combine(sparseRoot,"same-data.bin");
    Check(FootprintNative.HardLink(hardlink,sparse,IntPtr.Zero),"hardlink fixture created without elevation");
    var first=LocalStorageFootprint.Read(sparse)!;var second=LocalStorageFootprint.Read(hardlink)!;
    Check(first.Identity is not null&&first.Identity==second.Identity,"one metadata handle returns matching identity and allocation for hardlinks");
    var physical=DiskStorageUsage.Measure([sparseRoot],[],[]);
    Check(physical.MeasuresAllocation&&physical.Categories.Single().Bytes==actual.AllocatedBytes&&physical.Files==1,"production disk scanner uses the native allocated byte count");
}
Check(disk.Categories.Single(c=>c.Key=="Video").Bytes==101&&disk.Categories.Single(c=>c.Key=="Images").Bytes==103&&disk.Categories.Single(c=>c.Key=="Audio").Bytes==107,"Media categories are measured separately");
Check(disk.Categories.Single(c=>c.Key=="Programs").Bytes==127,"Program resources stay in Programs rather than inflating personal photos");
Check(disk.Categories.Single(c=>c.Key=="Scout").Bytes==131&&disk.Categories.Single(c=>c.Key=="Archives").Bytes==113,"Scout and archives have distinct measured totals");
Check(disk.Categories.Single(c=>c.Key=="Data").Bytes==117,"Engineering datasets have a distinct category");
Check(disk.Files==9,"Overlapping roots do not count files twice");
Check(DiskStorageUsage.Measure(new[]{root},[],[],maxEntries:2).Limited,"Disk scan enforces a bounded entry budget");
string tempExtensionRoot=Path.Combine(Path.GetTempPath(),"ScoutTempCategoryCheck-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(tempExtensionRoot);
try
{
    Put(tempExtensionRoot,"clip.mp4",101);
    Put(tempExtensionRoot,"photo.jpg",103);
    Put(tempExtensionRoot,"track.flac",107);
    Put(tempExtensionRoot,"paper.pdf",109);
    Put(tempExtensionRoot,"archive.zip",113);
    Put(tempExtensionRoot,"dataset.mat",117);
    Put(tempExtensionRoot,"scratch.tmp",59);
    var tempDisk=DiskStorageUsage.Measure([tempExtensionRoot],[],[],footprint:path=>{long size=new FileInfo(path).Length;return new(size,size,false);});
    Check(tempDisk.Categories.Single(c=>c.Key=="Video").Bytes==101
        &&tempDisk.Categories.Single(c=>c.Key=="Images").Bytes==103
        &&tempDisk.Categories.Single(c=>c.Key=="Audio").Bytes==107
        &&tempDisk.Categories.Single(c=>c.Key=="Documents").Bytes==109
        &&tempDisk.Categories.Single(c=>c.Key=="Archives").Bytes==113
        &&tempDisk.Categories.Single(c=>c.Key=="Data").Bytes==117
        &&tempDisk.Categories.Single(c=>c.Key=="Caches").Bytes==59,
        "Temp path classifies recognized extensions by type while keeping unknown temp files in Caches");
    Check(DiskStorageUsage.Category(Path.Combine(root,"Cache","blob.jpg"),[],[])=="Caches",
        "explicit Cache directory still classifies files as Caches");
}
finally{Directory.Delete(tempExtensionRoot,true);}
using(var stop=new CancellationTokenSource()){stop.Cancel();bool cancelled=false;try{DiskStorageUsage.Measure(new[]{root},[],[],stop.Token);}catch(OperationCanceledException){cancelled=true;}Check(cancelled,"Disk analysis is cancellable");}
var source=new ScoutUpdateSource(new Uri("https://example.test/feed"),new[]{"example.test"});using var signer=RSA.Create(2048);string pub=Convert.ToBase64String(signer.ExportSubjectPublicKeyInfo());var now=DateTimeOffset.UtcNow;
var channel=new ScoutSignedChannel(1,"Scout",ScoutUpdateChannel.Preview,now,now.AddDays(1),null);byte[] signed=ScoutSignedFeed.Encode(channel,signer);
Check(ScoutSignedFeed.Decode(signed,source,ScoutUpdateChannel.Preview,pub,now) is null,"Signed empty channel is a real authenticated no-offer response");
bool Rejected(byte[] bytes,ScoutUpdateChannel selected,string key){try{ScoutSignedFeed.Decode(bytes,source,selected,key,now);return false;}catch(Exception e)when(e is InvalidDataException or CryptographicException){return true;}}
var envelope=JsonSerializer.Deserialize<ScoutSignedEnvelope>(signed)!;var payload=Convert.FromBase64String(envelope.Payload);payload[0]^=1;
Check(Rejected(JsonSerializer.SerializeToUtf8Bytes(envelope with{Payload=Convert.ToBase64String(payload)}),ScoutUpdateChannel.Preview,pub),"Tampered feed rejected before payload parsing");
Check(Rejected(signed,ScoutUpdateChannel.Stable,pub),"A preview descriptor cannot masquerade as stable");
using(var other=RSA.Create(2048))Check(Rejected(signed,ScoutUpdateChannel.Preview,Convert.ToBase64String(other.ExportSubjectPublicKeyInfo())),"Wrong publisher key rejected");
Check(Rejected(ScoutSignedFeed.Encode(channel with{GeneratedAt=now.AddDays(-2),ValidUntil=now.AddDays(-1)},signer),ScoutUpdateChannel.Preview,pub),"Expired signed metadata rejected");
Console.WriteLine($"{checks} PDF, storage and signed-channel checks passed; fixture={root}");
static class FootprintNative
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll",EntryPoint="CreateHardLinkW",CharSet=System.Runtime.InteropServices.CharSet.Unicode,SetLastError=true)]
    [return:System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    internal static extern bool HardLink(string path,string existing,IntPtr security);
    [System.Runtime.InteropServices.DllImport("kernel32.dll",EntryPoint="DeviceIoControl",SetLastError=true)]
    [return:System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    internal static extern bool Sparse(Microsoft.Win32.SafeHandles.SafeFileHandle handle,uint code,IntPtr input,uint inputSize,IntPtr output,uint outputSize,out uint bytes,IntPtr overlapped);
}
