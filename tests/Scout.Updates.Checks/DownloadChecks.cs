using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using Scout.Core;

/// <summary>Updater download/preparation against simulated HTTP only.</summary>
static class DownloadChecks
{
    internal static async Task Run(Action<bool,string> check)
    {
        string root=Path.Combine(Path.GetTempPath(),"scout-update-download-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        try
        {
            var source=new ScoutUpdateSource(new("https://raw.githubusercontent.com/o/r/main/channels/preview.json"),["raw.githubusercontent.com","github.com","release-assets.githubusercontent.com"]);
            byte[] manifest="{\"Product\":\"Scout\"}"u8.ToArray();
            byte[] Zip(params (string Name,byte[] Data)[] entries)
            {
                using var memory=new MemoryStream();
                using(var zip=new ZipArchive(memory,ZipArchiveMode.Create,true))foreach(var entry in entries){using var stream=zip.CreateEntry(entry.Name).Open();stream.Write(entry.Data);}
                return memory.ToArray();
            }
            byte[] good=Zip(("Scout-0.14/setup/Scout.Setup.exe","setup"u8.ToArray()),("Scout-0.14/payload/scout-package.json",manifest),("Scout-0.14/payload/Scout.exe","app"u8.ToArray()));
            string Hash(byte[] data)=>Convert.ToHexString(SHA256.HashData(data));
            ScoutUpdateRelease Release(byte[] archive,string? manifestHash=null)=>new(1,"Scout","win-x64","0.14.0",new("https://github.com/o/r/releases/download/v0.14.0/Scout.zip"),archive.Length,Hash(archive),manifestHash??Hash(manifest),new("https://github.com/o/r/releases/tag/v0.14.0"),DateTimeOffset.UtcNow,"notes");
            // GitHub answers the release URL with a redirect to its asset host.
            ScoutUpdateDownloader Server(byte[] body,string redirect="https://release-assets.githubusercontent.com/asset/Scout.zip")=>new(source,new Fixture((request,_)=>
            {
                if(request.RequestUri!.Host=="github.com")return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Found){Headers={Location=new Uri(redirect)}});
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(body)});
            }));
            string Work()=>Path.Combine(root,Guid.NewGuid().ToString("N"));

            using(var downloader=Server(good))
            {
                var steps=new List<ScoutUpdateProgress>();
                var prepared=await downloader.PrepareAsync(Release(good),Work(),new Inline(steps.Add));
                check(File.Exists(prepared.SetupExecutable)&&File.Exists(Path.Combine(prepared.PayloadDirectory,"Scout.exe"))&&prepared.Version=="0.14.0","a signed archive is downloaded through an allowed redirect and prepared for the installer");
                check(steps.First().Stage==ScoutUpdateStage.Checking&&steps.Any(s=>s.Stage==ScoutUpdateStage.Downloading)&&steps.Last().Stage==ScoutUpdateStage.Ready&&steps.Zip(steps.Skip(1)).All(p=>p.Second.Fraction>=p.First.Fraction),"updater progress moves forward through checking, download and verification to ready");
            }
            async Task Refused(Func<Task> action,string label){bool refused=false;try{await action();}catch(InvalidDataException){refused=true;}check(refused,label);}
            using(var downloader=Server(good,"https://evil.example.test/Scout.zip"))
                await Refused(()=>downloader.PrepareAsync(Release(good),Work()),"a redirect to a host outside the signed source is refused");
            byte[] tampered=(byte[])good.Clone();tampered[^1]^=0x5A;
            using(var downloader=Server(tampered))
                await Refused(()=>downloader.PrepareAsync(Release(good),Work()),"an archive whose SHA-256 differs from the signed release is refused");
            using(var downloader=Server(good.Concat(new byte[64]).ToArray()))
                await Refused(()=>downloader.PrepareAsync(Release(good),Work()),"an archive longer than the signed length is refused");
            byte[] escape=Zip(("../escaped.txt","x"u8.ToArray()),("setup/Scout.Setup.exe","s"u8.ToArray()),("payload/scout-package.json",manifest));
            string escapeWork=Work();
            using(var downloader=Server(escape))
                await Refused(()=>downloader.PrepareAsync(Release(escape),escapeWork),"an archive entry that leaves the work folder is refused");
            check(!File.Exists(Path.Combine(escapeWork,"escaped.txt"))&&!File.Exists(Path.Combine(root,"escaped.txt")),"the escaping entry is never written");
            using(var downloader=Server(good))
                await Refused(()=>downloader.PrepareAsync(Release(good,new string('C',64)),Work()),"a package manifest that differs from the signed manifest hash is refused");

            byte[] rootSetup=Zip(("Scout.Setup.exe","setup"u8.ToArray()),("payload/scout-package.json",manifest),("payload/Scout.exe","app"u8.ToArray()));
            using(var downloader=Server(rootSetup))
            {
                var prepared=await downloader.PrepareAsync(Release(rootSetup),Work());
                check(Path.GetFileName(prepared.SetupExecutable)=="Scout.Setup.exe"&&File.Exists(prepared.SetupExecutable)&&File.Exists(Path.Combine(prepared.PayloadDirectory,"Scout.exe")),
                    "a signed archive with Scout.Setup.exe at the root beside payload/ is also accepted");
            }
            byte[] missingSetup=Zip(("payload/scout-package.json",manifest),("payload/uninstall/Scout.Setup.exe","uninstall"u8.ToArray()));
            using(var downloader=Server(missingSetup))
                await Refused(()=>downloader.PrepareAsync(Release(missingSetup),Work()),"an archive without a top-level or setup/ installer is refused even when uninstall exists");

            // A cut download goes on from where it was. The asset host is asked only for the rest.
            byte[] big=Zip(("setup/Scout.Setup.exe","setup"u8.ToArray()),("payload/scout-package.json",manifest),("payload/Scout.exe",RandomNumberGenerator.GetBytes(300_000)));
            int half=big.Length/2;
            var asked=new List<long?>();
            ScoutUpdateDownloader Resuming(byte[] body,bool ranges=true,long shift=0,int cutAt=0)=>new(source,new Fixture((request,_)=>
            {
                if(request.RequestUri!.Host=="github.com")return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Found){Headers={Location=new Uri("https://release-assets.githubusercontent.com/asset/Scout.zip")}});
                long? from=request.Headers.Range?.Ranges.Single().From;asked.Add(from);
                if(cutAt>0)return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StreamContent(new Cut(body[..cutAt])){Headers={ContentLength=body.Length}}});
                if(from is not long start||!ranges)return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(body)});
                var rest=new ByteArrayContent(body[(int)start..]);rest.Headers.ContentRange=new(start+shift,body.Length-1+shift,body.Length+shift);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent){Content=rest});
            }));
            async Task<string> CutWork()
            {
                string work=Work();bool cut=false;
                using(var downloader=Resuming(big,cutAt:half))try{await downloader.PrepareAsync(Release(big),work);}catch(IOException){cut=true;}
                check(cut&&new FileInfo(Path.Combine(work,ScoutUpdateDownloader.PartialName)).Length==half,"a cut download keeps what had arrived");
                asked.Clear();return work;
            }
            string resumed=await CutWork();
            using(var downloader=Resuming(big))
            {
                var steps=new List<ScoutUpdateProgress>();var prepared=await downloader.PrepareAsync(Release(big),resumed,new Inline(steps.Add));
                check(asked.SequenceEqual([(long)half])&&steps.First(s=>s.Stage==ScoutUpdateStage.Downloading).Done==half&&File.Exists(prepared.SetupExecutable),"a retry asks only for what is missing and ends prepared");
            }
            resumed=await CutWork();
            using(var downloader=Resuming(big,ranges:false))
                check(File.Exists((await downloader.PrepareAsync(Release(big),resumed)).SetupExecutable),"a server that sends the whole archive again starts over and is accepted");
            resumed=await CutWork();
            using(var downloader=Resuming(big,shift:7))
                await Refused(()=>downloader.PrepareAsync(Release(big),resumed),"an answer that resumes at another place is refused");
            check(!File.Exists(Path.Combine(resumed,ScoutUpdateDownloader.PartialName)),"nothing of a refused archive is kept");
            resumed=await CutWork();
            using(var part=File.OpenWrite(Path.Combine(resumed,ScoutUpdateDownloader.PartialName)))part.WriteByte(0xFF);
            using(var downloader=Resuming(big))
            {
                await Refused(()=>downloader.PrepareAsync(Release(big),resumed),"a part changed on the disk fails the hash of the whole archive");
                check(File.Exists((await downloader.PrepareAsync(Release(big),resumed)).SetupExecutable),"and the next try starts clean");
            }
            string full=Work();Directory.CreateDirectory(full);File.WriteAllBytes(Path.Combine(full,ScoutUpdateDownloader.PartialName),big);asked.Clear();
            using(var downloader=Resuming(big))
                check(File.Exists((await downloader.PrepareAsync(Release(big),full)).SetupExecutable)&&asked.Count==0,"an archive that had arrived whole is verified without downloading it again");
            string foreign=Work();Directory.CreateDirectory(foreign);File.WriteAllText(Path.Combine(foreign,"other.txt"),"x");bool strange=false;
            using(var downloader=Resuming(big))try{await downloader.PrepareAsync(Release(big),foreign);}catch(IOException){strange=true;}
            check(strange,"a work folder with anything else is refused");
        }
        finally{try{Directory.Delete(root,true);}catch(IOException){}}
    }
    sealed class Fixture(Func<HttpRequestMessage,CancellationToken,Task<HttpResponseMessage>> send):HttpMessageHandler
    {protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)=>send(request,token);}
    /// <summary>A connection that breaks after its last byte.</summary>
    sealed class Cut(byte[] data):MemoryStream(data)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken token=default)=>Position<Length?base.ReadAsync(buffer,token):throw new HttpIOException(HttpRequestError.ResponseEnded);
    }
    sealed class Inline(Action<ScoutUpdateProgress> action):IProgress<ScoutUpdateProgress>{public void Report(ScoutUpdateProgress value)=>action(value);}
}
