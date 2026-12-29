using System;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
namespace Scout;

/// <summary>Where the reminders and the notes are kept, encrypted for this Windows user and apart from the preferences.</summary>
internal static class AssistantFile
{
    /// <summary>Null when there is none. One that cannot be understood is set aside, never written over.</summary>
    internal static KeptThings? Read(string file)
    {
        if(!File.Exists(file))return null;
        byte[] written=File.ReadAllBytes(file);
        try
        {
            if(JsonSerializer.Deserialize<KeptThings>(ProtectedData.Unprotect(written,null,DataProtectionScope.CurrentUser)) is {Reminders:not null,Notes:not null} kept)return kept;
        }
        catch(Exception error) when(error is CryptographicException or JsonException){}
        File.Move(file,file+".unreadable",overwrite:true);
        return null;
    }

    internal static void Write(string file,KeptThings kept)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string fresh=file+".new";
        File.WriteAllBytes(fresh,ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(kept),null,DataProtectionScope.CurrentUser));
        File.Move(fresh,file,overwrite:true);
    }
}
