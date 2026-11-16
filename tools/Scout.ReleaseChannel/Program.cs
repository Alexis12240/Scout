using System.Security.Cryptography;
using System.Text.Json;
using Scout.Core;

const string KeyName="Scout.PublicUpdates.RSA3072.v1";
if(args.Length<2)throw new ArgumentException("Commands: verify-file <channel> <feed-file> <public-key-file> | init <public-output-directory> | sign <channel> <release-json-or-none> <output> | verify <channel> <feed-url> <public-key-file>");
if(args[0]=="verify")
{
    var channel=Enum.Parse<ScoutUpdateChannel>(args[1],true);var source=new ScoutUpdateSource(new Uri(args[2]),new[]{"raw.githubusercontent.com","github.com","release-assets.githubusercontent.com"});
    using var feed=new ScoutHttpsUpdateFeed(source,File.ReadAllText(args[3]).Trim());using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(20));
    var release=await feed.LatestAsync(channel,timeout.Token);Console.WriteLine(release is null?"VERIFIED public signed channel; no release offered.":"VERIFIED signed release "+release.Version);return;
}
if(args[0]=="verify-file")
{
    var channel=Enum.Parse<ScoutUpdateChannel>(args[1],true);
    var source=new ScoutUpdateSource(new Uri("https://raw.githubusercontent.com/Alexis12240/Scout-releases/main/channels/"+channel.ToString().ToLowerInvariant()+".json"),new[]{"raw.githubusercontent.com","github.com","release-assets.githubusercontent.com"});
    var release=ScoutSignedFeed.Decode(File.ReadAllBytes(args[2]),source,channel,File.ReadAllText(args[3]).Trim(),DateTimeOffset.UtcNow);
    Console.WriteLine(release is null?"VERIFIED signed local channel; no release offered.":"VERIFIED signed local release "+release.Version);return;
}
using var key=CngKey.Exists(KeyName,CngProvider.MicrosoftSoftwareKeyStorageProvider)?CngKey.Open(KeyName,CngProvider.MicrosoftSoftwareKeyStorageProvider):
    args[0]=="init"?CngKey.Create(CngAlgorithm.Rsa,KeyName,new CngKeyCreationParameters{Provider=CngProvider.MicrosoftSoftwareKeyStorageProvider,KeyUsage=CngKeyUsages.Signing,ExportPolicy=CngExportPolicies.None,Parameters={new CngProperty("Length",BitConverter.GetBytes(3072),CngPropertyOptions.None)}}):throw new InvalidOperationException("Initialize the publisher key on this Windows account first.");
using var rsa=new RSACng(key);
if(args[0]=="init")
{
    string output=Path.GetFullPath(args[1]);Directory.CreateDirectory(Path.Combine(output,"channels"));string publicKey=Convert.ToBase64String(rsa.ExportSubjectPublicKeyInfo());
    if(File.Exists(Path.Combine(output,"publisher-key.spki"))||File.Exists(Path.Combine(output,"channels","stable.json"))||File.Exists(Path.Combine(output,"channels","preview.json")))throw new IOException("Existing channel files must not be overwritten by init; use the explicit sign command.");
    File.WriteAllText(Path.Combine(output,"publisher-key.spki"),publicKey+"\n");
    foreach(var channel in Enum.GetValues<ScoutUpdateChannel>())
        File.WriteAllBytes(Path.Combine(output,"channels",channel.ToString().ToLowerInvariant()+".json"),ScoutSignedFeed.Encode(new(1,"Scout",channel,DateTimeOffset.UtcNow,DateTimeOffset.UtcNow.AddDays(180),null),rsa));
    Console.WriteLine("Public channels prepared. Private signing key is non-exportable in the current user's Windows CNG key store.");
}
else if(args[0]=="sign")
{
    var channel=Enum.Parse<ScoutUpdateChannel>(args[1],true);
    var release=args[2]=="none"?null:JsonSerializer.Deserialize<ScoutUpdateRelease>(File.ReadAllBytes(args[2]));
    if(release is not null)
    {
        var source=new ScoutUpdateSource(new Uri("https://raw.githubusercontent.com/Alexis12240/Scout-releases/main/channels/"+channel.ToString().ToLowerInvariant()+".json"),new[]{"raw.githubusercontent.com","github.com","release-assets.githubusercontent.com"});release.Validated(source);
        if(channel==ScoutUpdateChannel.Stable&&ScoutUpdateVersion.Parse(release.Version).IsPrerelease)throw new InvalidDataException("A preview cannot be published to Stable.");
    }
    File.WriteAllBytes(args[3],ScoutSignedFeed.Encode(new(1,"Scout",channel,DateTimeOffset.UtcNow,DateTimeOffset.UtcNow.AddDays(180),release),rsa));Console.WriteLine("Signed public descriptor; no executable uploaded.");
}
else throw new ArgumentException("Unknown command.");
