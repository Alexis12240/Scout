using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;

namespace Scout.Core;

public enum ScoutUpdateStage { Checking, Downloading, Verifying, Ready }
public sealed record ScoutUpdateProgress(ScoutUpdateStage Stage,long Done,long Total)
{
    /// <summary>Overall fraction: checking 0–3 %, download 3–85 %, verification 85–100 %.</summary>
    public double Fraction=>Stage switch
    {
        ScoutUpdateStage.Checking=>0.02,
        ScoutUpdateStage.Downloading=>0.03+0.82*(Total>0?Math.Clamp((double)Done/Total,0,1):0),
        ScoutUpdateStage.Verifying=>0.85+0.15*(Total>0?Math.Clamp((double)Done/Total,0,1):0),
        _=>1
    };
}
/// <summary>A downloaded release whose archive matched the signed descriptor and
/// whose package manifest matched its signed hash. The installer verifies every
/// payload file again while it installs.</summary>
public sealed record ScoutPreparedUpdate(string Version,string Directory,string SetupExecutable,string PayloadDirectory);

/// <summary>Downloads the archive a signed feed offered and prepares it for the
/// installer. Authenticity comes from the feed signature (RSA-PSS, pinned key):
/// the descriptor carries the archive length and SHA-256 and the manifest SHA-256,
/// so matching them proves this is the published package. Redirects are followed by
/// hand and only to hosts the configured source allows; the response is bounded by
/// the declared length; extraction refuses paths that leave the work folder. A download that was
/// cut leaves <see cref="PartialName"/> in the work folder, and the next call with the same folder
/// goes on from there: the hash always covers the whole archive, the part from before included.</summary>
public sealed class ScoutUpdateDownloader : IDisposable
{
    /// <summary>The archive while it downloads. The only thing a work folder may already hold.</summary>
    public const string PartialName="package.zip";
    const int MaximumRedirects=5;
    const long MaximumExtractedBytes=16L*1024*1024*1024;
    readonly ScoutUpdateSource source;readonly HttpClient client;
    public ScoutUpdateDownloader(ScoutUpdateSource source):this(source,new SocketsHttpHandler
    {
        AllowAutoRedirect=false,UseCookies=false,Credentials=null,
        AutomaticDecompression=DecompressionMethods.None,ConnectTimeout=TimeSpan.FromSeconds(15),MaxResponseHeadersLength=64
    }){}
    // Test seam only: production always owns the redirect-disabled handler above.
    internal ScoutUpdateDownloader(ScoutUpdateSource source,HttpMessageHandler handler)
    {
        ArgumentNullException.ThrowIfNull(source);this.source=source;
        client=new(handler,disposeHandler:true){Timeout=Timeout.InfiniteTimeSpan};
    }

    public async Task<ScoutPreparedUpdate> PrepareAsync(ScoutUpdateRelease release,string workDirectory,IProgress<ScoutUpdateProgress>? progress=null,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(release);
        progress?.Report(new(ScoutUpdateStage.Checking,0,0));
        release=release.Validated(source);
        if(release.RequiresDataMigration)throw new InvalidDataException("This release needs a data migration flow that Scout does not offer yet.");
        string work=Path.GetFullPath(workDirectory);
        if(Directory.Exists(work)&&Directory.EnumerateFileSystemEntries(work).Any(entry=>Path.GetFileName(entry)!=PartialName))throw new IOException("The update work folder must be new, or hold only an unfinished download.");
        Directory.CreateDirectory(work);
        string archive=Path.Combine(work,PartialName);
        // Bytes that cannot be the published package are of no use to a retry; a cut connection or a full disk leaves good ones.
        try{await DownloadAsync(release,archive,progress,token).ConfigureAwait(false);}
        catch(InvalidDataException){File.Delete(archive);throw;}
        string extracted=Path.Combine(work,"package");
        try{await Task.Run(()=>Extract(archive,extracted,release,progress,token),token).ConfigureAwait(false);}
        catch(Exception error)
        {
            if(error is InvalidDataException)File.Delete(archive);
            if(Directory.Exists(extracted))Directory.Delete(extracted,true);
            throw;
        }
        File.Delete(archive);
        var (root,setup,payload)=Locate(extracted);
        string manifest=Path.Combine(payload,"scout-package.json");
        string manifestHash=Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(manifest,token).ConfigureAwait(false)));
        if(!manifestHash.Equals(release.ManifestSha256,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("The package manifest does not match the signed release.");
        progress?.Report(new(ScoutUpdateStage.Ready,1,1));
        return new(release.Version,root,setup,payload);
    }

    async Task DownloadAsync(ScoutUpdateRelease release,string target,IProgress<ScoutUpdateProgress>? progress,CancellationToken token)
    {
        await using var output=new FileStream(target,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None,1<<16,FileOptions.Asynchronous);
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer=new byte[1<<16];long done=0;long reported=0;int read;
        void Report(){if(done-reported>=1<<20||done==release.ArchiveBytes){reported=done;progress?.Report(new(ScoutUpdateStage.Downloading,done,release.ArchiveBytes));}}
        // What an earlier attempt left. It is read again, never trusted.
        if(output.Length>release.ArchiveBytes)output.SetLength(0);
        while((read=await output.ReadAsync(buffer,token).ConfigureAwait(false))>0){hash.AppendData(buffer,0,read);done+=read;}
        if(done>0){reported=done;progress?.Report(new(ScoutUpdateStage.Downloading,done,release.ArchiveBytes));}
        if(done<release.ArchiveBytes)
        {
            using var response=await OpenAsync(release,done,token).ConfigureAwait(false);
            if(done>0&&response.StatusCode!=HttpStatusCode.PartialContent)
            {
                // The server sends it whole again.
                output.SetLength(0);hash.GetHashAndReset();done=reported=0;
            }
            else if(done>0&&(response.Content.Headers.ContentRange is not {From:long from}||from!=done))throw new InvalidDataException("The update download resumed at another place.");
            if(response.Content.Headers.ContentLength is long declared&&declared!=release.ArchiveBytes-done)throw new InvalidDataException("The update download has an unexpected length.");
            using var input=await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            while((read=await input.ReadAsync(buffer,token).ConfigureAwait(false))>0)
            {
                if(done+read>release.ArchiveBytes)throw new InvalidDataException("The update download is larger than the signed release.");
                hash.AppendData(buffer,0,read);await output.WriteAsync(buffer.AsMemory(0,read),token).ConfigureAwait(false);
                done+=read;Report();
            }
            if(done!=release.ArchiveBytes)throw new HttpIOException(HttpRequestError.ResponseEnded,"The update download is incomplete.");
        }
        if(!Convert.ToHexString(hash.GetHashAndReset()).Equals(release.ArchiveSha256,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The update download does not match the signed release.");
    }

    async Task<HttpResponseMessage> OpenAsync(ScoutUpdateRelease release,long from,CancellationToken token)
    {
        Uri uri=release.ArchiveUri;
        for(int hop=0;;hop++)
        {
            using var request=new HttpRequestMessage(HttpMethod.Get,uri);
            request.Headers.UserAgent.ParseAdd("Scout-Updater/1");
            if(from>0)request.Headers.Range=new(from,null);
            var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
            if((int)response.StatusCode is not (>=300 and <=399))
            {
                try{return response.EnsureSuccessStatusCode();}catch{response.Dispose();throw;}
            }
            var next=response.Headers.Location is {} location?(location.IsAbsoluteUri?location:new Uri(uri,location)):null;
            response.Dispose();
            if(next is null||hop>=MaximumRedirects||!source.Allows(next))throw new InvalidDataException("The update download redirected outside its allowed hosts.");
            uri=next;
        }
    }

    static void Extract(string archive,string target,ScoutUpdateRelease release,IProgress<ScoutUpdateProgress>? progress,CancellationToken token)
    {
        string root=Path.GetFullPath(target)+Path.DirectorySeparatorChar;Directory.CreateDirectory(root);
        using var zip=ZipFile.OpenRead(archive);
        long total=zip.Entries.Sum(e=>e.Length);if(total>MaximumExtractedBytes)throw new InvalidDataException("The update package expands beyond its budget.");
        long done=0;
        foreach(var entry in zip.Entries)
        {
            token.ThrowIfCancellationRequested();
            string destination=Path.GetFullPath(Path.Combine(root,entry.FullName));
            if(!destination.StartsWith(root,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("The update package contains a path outside its folder.");
            if(entry.FullName.EndsWith('/')||entry.FullName.EndsWith('\\')){Directory.CreateDirectory(destination);continue;}
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            entry.ExtractToFile(destination,overwrite:false);
            done+=entry.Length;progress?.Report(new(ScoutUpdateStage.Verifying,done,Math.Max(1,total)));
        }
    }

    /// <summary>The release archive holds the installer (`setup/Scout.Setup.exe` or
    /// `Scout.Setup.exe` beside `payload/`), either at its root or inside one top-level folder.</summary>
    static (string Root,string Setup,string Payload) Locate(string extracted)
    {
        foreach(string candidate in new[]{extracted}.Concat(Directory.EnumerateDirectories(extracted)))
        {
            string payload=Path.Combine(candidate,"payload");
            if(!File.Exists(Path.Combine(payload,"scout-package.json")))continue;
            foreach(string setup in new[]{Path.Combine(candidate,"setup","Scout.Setup.exe"),Path.Combine(candidate,"Scout.Setup.exe")})
                if(File.Exists(setup))return(candidate,setup,payload);
        }
        throw new InvalidDataException("The update package does not contain Scout's installer.");
    }
    public void Dispose()=>client.Dispose();
}
