using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
namespace Scout;
internal sealed record LocalHtmlDocument(string Path,string Folder,string Host,Uri Address)
{
    internal static bool Supports(string path)=>System.IO.Path.GetExtension(path).ToLowerInvariant() is ".html" or ".htm";
    internal static LocalHtmlDocument Open(string path)
    {
        if(!Supports(path))throw new IOException("El archivo no es HTML.");
        var full=System.IO.Path.GetFullPath(path);
        if(!File.Exists(full))throw new FileNotFoundException("El archivo HTML no está disponible.",full);
        var folder=System.IO.Path.GetDirectoryName(full)!;
        var host="scout-"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(folder.ToUpperInvariant())))[..16].ToLowerInvariant()+".invalid";
        return new(full,folder,host,new Uri("https://"+host+"/"+Uri.EscapeDataString(System.IO.Path.GetFileName(full))));
    }
    internal static bool IsWebAddress(string value)=>Uri.TryCreate(value,UriKind.Absolute,out var uri)&&uri.Scheme is "http" or "https";
    internal string? LocalPath(string address)
    {
        if(!Uri.TryCreate(address,UriKind.Absolute,out var uri)||!IsWebAddress(address)||uri.Host!=Host)return null;
        try
        {
            var path=System.IO.Path.GetFullPath(System.IO.Path.Combine(Folder,Uri.UnescapeDataString(uri.AbsolutePath).TrimStart('/').Replace('/',System.IO.Path.DirectorySeparatorChar)));
            return path.StartsWith(Folder.TrimEnd(System.IO.Path.DirectorySeparatorChar)+System.IO.Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)&&Supports(path)?path:null;
        }
        catch(Exception ex) when(ex is ArgumentException or NotSupportedException or PathTooLongException){return null;}
    }
}
