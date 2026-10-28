using System;
using System.IO;
using System.Security.Cryptography;

namespace Scout;

internal static class BuildIdentity
{
    static readonly Lazy<string> fingerprint=new(()=>
    {
        try
        {
            using var stream=File.OpenRead(typeof(BuildIdentity).Assembly.Location);
            return Convert.ToHexString(SHA256.HashData(stream))[..16];
        }
        catch{return "no disponible";}
    });
    internal static string Report=>"Scout "+typeof(BuildIdentity).Assembly.GetName().Version?.ToString(3)+" · CORE01 · binario "+fingerprint.Value+
        "\nEjecutable: "+Environment.ProcessPath+"\nPerfil: "+Scout.Core.ScoutSettings.DataDirectory+
        "\nIdentidad de archivos: "+Scout.Core.FileIdentityBackend.Name+" · lecturas Rust: "+Scout.Core.FileIdentityBackend.RustReads;
}
