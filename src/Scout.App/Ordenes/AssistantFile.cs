using System;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
namespace Scout;

/// <summary>Where the reminders and the notes are kept, encrypted for this Windows user and apart from the preferences.</summary>
internal static class AssistantFile
{
    /// <summary>The one before the last, in case the computer goes off in the middle of writing.</summary>
    static string Before(string file)=>file+".before";

    /// <summary>Null when there is none. One that cannot be understood is set aside, never written over, and the one before it takes its place.</summary>
    internal static KeptThings? Read(string file)
    {
        if(File.Exists(file))
        {
            if(Understand(file) is {} kept)return kept;
            File.Move(file,file+".unreadable",overwrite:true);
        }
        return File.Exists(Before(file))?Understand(Before(file)):null;
    }
    /// <summary>What was deleted for good does not stay in the copy either.</summary>
    internal static void Forget(string file)=>File.Delete(Before(file));
    static KeptThings? Understand(string file)
    {
        byte[] written=File.ReadAllBytes(file);
        try{return JsonSerializer.Deserialize<KeptThings>(ProtectedData.Unprotect(written,null,DataProtectionScope.CurrentUser)) is {Reminders:not null,Notes:not null} kept?kept:null;}
        catch(Exception error) when(error is CryptographicException or JsonException){return null;}
    }

    internal static void Write(string file,KeptThings kept)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string fresh=file+".new";
        byte[] written=ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(kept),null,DataProtectionScope.CurrentUser);
        // On the disk for real before it takes the place of the other one.
        using(var stream=new FileStream(fresh,FileMode.Create,FileAccess.Write,FileShare.None)){stream.Write(written);stream.Flush(flushToDisk:true);}
        if(File.Exists(file))File.Copy(file,Before(file),overwrite:true);
        File.Move(fresh,file,overwrite:true);
    }
}
