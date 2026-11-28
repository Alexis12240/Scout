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
        catch{return Scout.Core.ScoutLocalization.Text(Scout.Core.UiStrings.UnavailableLowercase,Scout.Core.ScoutLocalization.CurrentLanguage);}
    });
    internal static string Report=>"Scout "+typeof(BuildIdentity).Assembly.GetName().Version?.ToString(3)+" · CORE01 · binario "+fingerprint.Value+
        "\nEjecutable: "+Environment.ProcessPath+"\nPerfil: "+Scout.Core.ScoutSettings.DataDirectory+
        "\n"+Scout.Core.ScoutLocalization.Get(Scout.Core.UiStrings.BuildFileIdentityLine,Scout.Core.ScoutLocalization.CurrentLanguage,Scout.Core.FileIdentityBackend.Name,Scout.Core.FileIdentityBackend.RustReads);
}
