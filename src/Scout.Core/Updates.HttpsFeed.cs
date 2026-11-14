using System.Net;
using System.Net.Http.Headers;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Scout.Updates.Checks")]

namespace Scout.Core;

/// <summary>Public, credential-free descriptor transport. The checker supplies its timeout token.
/// Does not retrieve the archive or follow redirects, including redirects to an allowed host.</summary>
public sealed class ScoutHttpsUpdateFeed : IScoutUpdateFeed, IDisposable
{
    readonly ScoutUpdateSource source;
    readonly HttpClient client;
    readonly string? publisherKey;
    public ScoutHttpsUpdateFeed(ScoutUpdateSource source,string publisherKey):this(source){this.publisherKey=publisherKey;}

    public ScoutHttpsUpdateFeed(ScoutUpdateSource source) : this(source, new SocketsHttpHandler
    {
        AllowAutoRedirect=false,
        UseCookies=false,
        Credentials=null,
        AutomaticDecompression=DecompressionMethods.None,
        ConnectTimeout=TimeSpan.FromSeconds(10),
        MaxResponseHeadersLength=16
    }) { }

    // Test seam only: production always owns the redirect-disabled handler above.
    internal ScoutHttpsUpdateFeed(ScoutUpdateSource source,HttpMessageHandler handler)
    {
        ArgumentNullException.ThrowIfNull(source);
        this.source=source;
        client=new(handler,disposeHandler:true){Timeout=Timeout.InfiniteTimeSpan};
    }

    public async Task<ScoutUpdateRelease?> LatestAsync(ScoutUpdateChannel channel,CancellationToken token)
    {
        if(!Enum.IsDefined(channel))throw new ArgumentOutOfRangeException(nameof(channel));
        using var request=new HttpRequestMessage(HttpMethod.Get,source.FeedUri);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.UserAgent.ParseAdd("Scout-Update-Checker/1");
        using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
        if((int)response.StatusCode is >=300 and <=399)
            throw new InvalidDataException("Scout update feeds must not redirect.");
        if(response.RequestMessage?.RequestUri is {} finalUri&&(!source.Allows(finalUri)||finalUri!=source.FeedUri))
            throw new InvalidDataException("Scout update response origin differs from its configured source.");
        if(response.StatusCode==HttpStatusCode.NoContent){if(publisherKey is not null)throw new InvalidDataException("Signed Scout channel metadata is required.");return null;}
        response.EnsureSuccessStatusCode();
        if(response.Content.Headers.ContentLength>ScoutUpdateRelease.MaximumDescriptorBytes)
            throw new InvalidDataException("Scout update descriptor exceeds its budget.");
        // Read at most budget+1, even if Content-Length is omitted or dishonest.
        using var stream=await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        byte[] bytes=new byte[ScoutUpdateRelease.MaximumDescriptorBytes+1];
        int used=0;
        while(used<bytes.Length)
        {
            int read=await stream.ReadAsync(bytes.AsMemory(used),token).ConfigureAwait(false);
            if(read==0)break;
            used+=read;
        }
        if(used>ScoutUpdateRelease.MaximumDescriptorBytes)
            throw new InvalidDataException("Scout update descriptor exceeds its budget.");
        return publisherKey is null?ScoutUpdateRelease.Parse(bytes.AsSpan(0,used),source):ScoutSignedFeed.Decode(bytes.AsSpan(0,used),source,channel,publisherKey,DateTimeOffset.UtcNow);
    }

    public void Dispose()=>client.Dispose();
}
