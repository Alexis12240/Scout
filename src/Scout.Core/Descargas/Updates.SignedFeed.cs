using System.Security.Cryptography;
using System.Text.Json;

namespace Scout.Core;
public sealed record ScoutSignedChannel(int SchemaVersion,string Product,ScoutUpdateChannel Channel,DateTimeOffset GeneratedAt,DateTimeOffset ValidUntil,ScoutUpdateRelease? Release);
public sealed record ScoutSignedEnvelope(int SchemaVersion,string Payload,string Signature);
public static class ScoutSignedFeed
{
    public static byte[] Encode(ScoutSignedChannel channel,RSA publisher)
    {
        byte[] payload=JsonSerializer.SerializeToUtf8Bytes(channel);
        if(payload.Length>40_000)throw new InvalidDataException("Channel payload too large.");
        var envelope=new ScoutSignedEnvelope(1,Convert.ToBase64String(payload),Convert.ToBase64String(publisher.SignData(payload,HashAlgorithmName.SHA256,RSASignaturePadding.Pss)));
        return JsonSerializer.SerializeToUtf8Bytes(envelope);
    }
    public static ScoutUpdateRelease? Decode(ReadOnlySpan<byte> bytes,ScoutUpdateSource source,ScoutUpdateChannel channel,string publicKey,DateTimeOffset now)
    {
        if(bytes.Length>ScoutUpdateRelease.MaximumDescriptorBytes)throw new InvalidDataException("Signed feed exceeds budget.");
        var envelope=JsonSerializer.Deserialize<ScoutSignedEnvelope>(bytes)??throw new InvalidDataException("Empty signed channel.");
        if(envelope.SchemaVersion!=1||envelope.Payload is null||envelope.Signature is null||envelope.Payload.Length>54000||envelope.Signature.Length>1024)throw new InvalidDataException("Invalid signed channel envelope.");
        byte[] payload=Convert.FromBase64String(envelope.Payload),signature=Convert.FromBase64String(envelope.Signature);
        using var rsa=RSA.Create();rsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey),out _);
        if(!rsa.VerifyData(payload,signature,HashAlgorithmName.SHA256,RSASignaturePadding.Pss))throw new InvalidDataException("Scout publisher signature is invalid.");
        var content=JsonSerializer.Deserialize<ScoutSignedChannel>(payload)??throw new InvalidDataException("Empty channel payload.");
        if(content.SchemaVersion!=1||content.Product!="Scout"||content.Channel!=channel||content.GeneratedAt>now.AddDays(1)||content.ValidUntil<=now||content.ValidUntil<=content.GeneratedAt)throw new InvalidDataException("Wrong, expired or future Scout channel.");
        return content.Release?.Validated(source);
    }
}
