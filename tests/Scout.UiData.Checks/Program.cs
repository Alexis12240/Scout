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
var disk=DiskStorageUsage.Measure(new[]{root,media,app,scout},new[]{app},new[]{scout});
Check(disk.Categories.Single(c=>c.Key=="Video").Bytes==101&&disk.Categories.Single(c=>c.Key=="Images").Bytes==103&&disk.Categories.Single(c=>c.Key=="Audio").Bytes==107,"Media categories are measured separately");
Check(disk.Categories.Single(c=>c.Key=="Programs").Bytes==127,"Program resources stay in Programs rather than inflating personal photos");
Check(disk.Categories.Single(c=>c.Key=="Scout").Bytes==131&&disk.Categories.Single(c=>c.Key=="Archives").Bytes==113,"Scout and archives have distinct measured totals");
Check(disk.Categories.Single(c=>c.Key=="Data").Bytes==117,"Engineering datasets have a distinct category");
Check(disk.Files==9,"Overlapping roots do not count files twice");
Check(DiskStorageUsage.Measure(new[]{root},[],[],maxEntries:2).Limited,"Disk scan enforces a bounded entry budget");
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
