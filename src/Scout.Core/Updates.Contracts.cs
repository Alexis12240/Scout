using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Scout.Core;

public enum ScoutUpdateChannel { Stable, Preview }
public enum ScoutUpdateCheckMode { Notify, Manual }
public enum ScoutUpdateState { SourceNotConfigured, Idle, Checking, UpToDate, Available, Failed }

public static class ScoutPublicUpdateDefaults
{
    public const string PublisherKey = "MIIBojANBgkqhkiG9w0BAQEFAAOCAY8AMIIBigKCAYEAtm0YY06Wc3+8ljl7/FqEB/J8ioNPgMasNRolOp4KBwkZVqBzuD/AYjTZz5toQmWIo4EDHE6Ttj7az7fvVh9ivEJxqWrxSgWphXyG0q+P/yPGl3MEUAXYRBS/1NsRr1fDwKovXx08CMzBjyTjx4CkXI5cekcl487fzKw+K4ByeqfPotOK9IhUl+pOjRQwHEAOQnORtcqgDiMRQAVHqqQcpelADEd2Jf5JkMfC/ScLd/LJsor7wdKSTHVtQ0qC80eNx2BPlvIuDpvsZUahUDLaIPLFz82+H4bvZS5s7/l12rSz0H6GcRlqncAC2PJmM7thv1ImN1zBAK+JtR/NTzEIEl2Resp2A7dkIFLWGVwQE9VrcqVK2M7Mu3NUZ2OkLlf5lgv+uGgjZTr/oJnPXRKxnAWxaJNXPThRv+Gcz2WLjjNoVZJCV48h6pNVi/9gR2VjVEz2dMoTlSWTHCqugYDCsOAXaaRt64/kL2Rb/8hMbvApGcPVttkkm+vp2WYPxqyhAgMBAAE=";
    public static readonly string[] AllowedHosts = ["raw.githubusercontent.com", "github.com", "release-assets.githubusercontent.com"];
    public static Uri ChannelUri(ScoutUpdateChannel channel) => new("https://raw.githubusercontent.com/Alexis12240/Scout-releases/main/channels/" + channel.ToString().ToLowerInvariant() + ".json");
    public static ScoutUpdateSource Source(ScoutUpdateChannel channel) => new(ChannelUri(channel), AllowedHosts);
}

/// <summary>Metadata only. A feed response is never executable authority.</summary>
public sealed record ScoutUpdateRelease(int SchemaVersion,string Product,string Platform,string Version,
    Uri ArchiveUri,long ArchiveBytes,string ArchiveSha256,string ManifestSha256,Uri ReleasePage,
    DateTimeOffset PublishedAt,string Notes,string MinimumInstalledVersion="0.0.0",bool RequiresDataMigration=false)
{
    public const int MaximumDescriptorBytes=64*1024;
    public string OfferId=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n",Version,ArchiveUri.AbsoluteUri,ArchiveBytes.ToString(System.Globalization.CultureInfo.InvariantCulture),ArchiveSha256.ToUpperInvariant(),ManifestSha256.ToUpperInvariant(),MinimumInstalledVersion,RequiresDataMigration))));
    public ScoutUpdateRelease Validated(ScoutUpdateSource source)
    {
        if(SchemaVersion!=1||Product!="Scout"||Platform!="win-x64"||!ScoutUpdateVersion.TryParse(Version,out _)
            ||!ScoutUpdateVersion.TryParse(MinimumInstalledVersion,out _)||ArchiveBytes is <1 or >8L*1024*1024*1024
            ||!Hash(ArchiveSha256)||!Hash(ManifestSha256)||PublishedAt==default||Notes is null||Notes.Length>16000
            ||!source.Allows(ArchiveUri)||!source.Allows(ReleasePage))throw new InvalidDataException("Invalid Scout update descriptor.");
        return this with{ArchiveSha256=ArchiveSha256.ToUpperInvariant(),ManifestSha256=ManifestSha256.ToUpperInvariant()};
    }
    public static ScoutUpdateRelease Parse(ReadOnlySpan<byte> json,ScoutUpdateSource source)
    {
        if(json.Length>MaximumDescriptorBytes)throw new InvalidDataException("Scout update descriptor exceeds its budget.");
        return (JsonSerializer.Deserialize<ScoutUpdateRelease>(json)??throw new InvalidDataException("Empty Scout update descriptor.")).Validated(source);
    }
    internal static bool Hash(string? value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);
}

/// <summary>Configured transport boundary. No credentials are stored in this value.</summary>
public sealed class ScoutUpdateSource
{
    readonly HashSet<string> hosts;
    public Uri FeedUri {get;}
    public ScoutUpdateSource(Uri feedUri,IEnumerable<string> allowedHosts)
    {
        hosts=new(allowedHosts,StringComparer.OrdinalIgnoreCase);
        if(hosts.Count is <1 or >16||hosts.Any(h=>Uri.CheckHostName(h)==UriHostNameType.Unknown||h.Contains('*'))||!Allows(feedUri))throw new ArgumentException("A Scout update source needs explicit HTTPS hosts.");
        FeedUri=feedUri;
    }
    public bool Allows(Uri? uri)=>uri is {IsAbsoluteUri:true}&&uri.OriginalString.Length<=4096&&uri.Scheme==Uri.UriSchemeHttps&&uri.UserInfo.Length==0&&uri.Fragment.Length==0&&hosts.Contains(uri.IdnHost);
}

public interface IScoutUpdateFeed
{
    /// <summary>Adapter must enforce bounded response/time, redirect origin and cancellation.</summary>
    Task<ScoutUpdateRelease?> LatestAsync(ScoutUpdateChannel channel,CancellationToken token);
}
public sealed record ScoutUpdateTarget(ScoutUpdateChannel Channel,ScoutUpdateSource Source,IScoutUpdateFeed Feed);
public sealed record ScoutUpdateSnapshot(ScoutUpdateState State,DateTimeOffset? LastCheckedAt,
    DateTimeOffset? NextAutomaticCheckAt,ScoutUpdateRelease? Release,string? FailureClass=null,ScoutUpdateSource? Source=null);

public sealed record ScoutInstalledUpdateIdentity(string Product,string Platform,string Version,string InstallationId,string Directory,string ManifestSha256);
/// <summary>Created by the adapter only after Setup.PackageManifest validation and full payload verification.</summary>
public sealed record ScoutVerifiedUpdatePayload(string Directory,string Version,string ManifestSha256);
public sealed record ScoutUpdateConsent(string OfferId,DateTimeOffset ApprovedAt);
public interface IScoutUpdateAuthenticityVerifier
{
    /// <summary>Validate publisher authenticity (e.g. pinned signature/key), not merely self-reported SHA256.</summary>
    Task<bool> VerifyAsync(ScoutUpdateRelease release,ScoutVerifiedUpdatePayload payload,CancellationToken token);
}
/// <summary>Adapter maps to Setup.Core.InstallationPlan and rechecks expected installed identity before commit.</summary>
public sealed record ScoutUpdateApplyPlan(string PayloadDirectory,string DestinationDirectory,string Version,
    string ExpectedInstallationId,string ExpectedPreviousManifestSha256,string ExpectedNewManifestSha256)
{
    public bool RequiresNormalShutdown=>true;
    public bool PreserveProfileAndModels=>true;
    public bool ApplySetupPreferences=>false;
}

public static class ScoutUpdateApplyPlanner
{
    public static async Task<ScoutUpdateApplyPlan> CreateAsync(ScoutUpdateRelease release,ScoutUpdateSource source,
        ScoutUpdateConsent consent,ScoutInstalledUpdateIdentity installed,ScoutVerifiedUpdatePayload payload,
        IScoutUpdateAuthenticityVerifier authenticity,DateTimeOffset now,CancellationToken token=default)
    {
        release=release.Validated(source);ArgumentNullException.ThrowIfNull(authenticity);token.ThrowIfCancellationRequested();
        if(consent.OfferId!=release.OfferId||consent.ApprovedAt>now||now-consent.ApprovedAt>TimeSpan.FromDays(1))throw new InvalidOperationException("Scout update needs current consent for this exact offer.");
        if(installed.Product!="Scout"||installed.Platform!="win-x64"||!Guid.TryParseExact(installed.InstallationId,"N",out _)
            ||!ScoutUpdateRelease.Hash(installed.ManifestSha256)||!Path.IsPathFullyQualified(installed.Directory)||!Path.IsPathFullyQualified(payload.Directory))throw new InvalidDataException("Existing Scout installation identity is required.");
        var current=ScoutUpdateVersion.Parse(installed.Version);var next=ScoutUpdateVersion.Parse(release.Version);
        if(next.CompareTo(current)<=0||current.CompareTo(ScoutUpdateVersion.Parse(release.MinimumInstalledVersion))<0)throw new InvalidOperationException("Scout update cannot downgrade or bypass its compatibility floor.");
        if(release.RequiresDataMigration)throw new InvalidOperationException("This release requires an explicit data-migration workflow.");
        if(payload.Version!=release.Version||!string.Equals(payload.ManifestSha256,release.ManifestSha256,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Verified package differs from the approved release.");
        string target=Path.TrimEndingDirectorySeparator(Path.GetFullPath(installed.Directory)),staged=Path.TrimEndingDirectorySeparator(Path.GetFullPath(payload.Directory));
        if(target==Path.GetPathRoot(target)||staged==Path.GetPathRoot(staged))throw new InvalidDataException("An update cannot use a volume root.");
        bool Inside(string a,string b)=>a.Equals(b,StringComparison.OrdinalIgnoreCase)||a.StartsWith(b+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
        if(Inside(target,staged)||Inside(staged,target))throw new InvalidDataException("Update staging must be separate from the installed application.");
        if(!await Task.Run(()=>authenticity.VerifyAsync(release,payload,token),token).ConfigureAwait(false))throw new InvalidDataException("Update publisher authenticity is not configured or verified.");
        token.ThrowIfCancellationRequested();return new(staged,target,release.Version,installed.InstallationId,installed.ManifestSha256.ToUpperInvariant(),release.ManifestSha256);
    }
}
