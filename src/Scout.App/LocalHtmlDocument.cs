using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
namespace Scout;
internal sealed record LocalHtmlDocument(string Path,string Folder,string Host,Uri Address)
{
    static readonly Regex ResourceReferenceRegex=new(@"<(?:link|script|img|source|video|audio)\b[^>]*?\b(?:href|src|poster)\s*=\s*[""']([^""']+)[""']",RegexOptions.IgnoreCase|RegexOptions.Compiled,TimeSpan.FromSeconds(1));
    internal static bool Supports(string path)=>System.IO.Path.GetExtension(path).ToLowerInvariant() is ".html" or ".htm";
    internal static Task<LocalHtmlDocument> OpenAsync(string path,CancellationToken cancellationToken=default)=>Task.Run(()=>Open(path),cancellationToken);
    internal static LocalHtmlDocument Open(string path)
    {
        if(!Supports(path))throw new IOException(Scout.Core.ScoutLocalization.Text(Scout.Core.UiStrings.ErrorNotHtml,Scout.Core.ScoutLocalization.CurrentLanguage));
        var full=System.IO.Path.GetFullPath(path);
        if(!File.Exists(full))throw new FileNotFoundException(Scout.Core.ScoutLocalization.Text(Scout.Core.UiStrings.ErrorMissing,Scout.Core.ScoutLocalization.CurrentLanguage),full);
        var folder=FindResourceRoot(full);
        var host="scout-"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(folder.ToUpperInvariant())))[..16].ToLowerInvariant()+".invalid";
        var relative=System.IO.Path.GetRelativePath(folder,full).Replace('\\','/');
        return new(full,folder,host,new Uri("https://"+host+"/"+string.Join('/',Array.ConvertAll(relative.Split('/'),Uri.EscapeDataString))));
    }
    // A nested documentation page can share ../_static with its siblings. Expand only
    // to an existing site entry point, at most three parents, with a real resource
    // reference as evidence. Never expose an entire drive or rewrite the source HTML.
    static string FindResourceRoot(string path)
    {
        var immediate=System.IO.Path.GetDirectoryName(path)!;
        List<string>? candidates=null;
        var candidate=Directory.GetParent(immediate);
        for(int depth=1;depth<=3&&candidate is not null;depth++,candidate=candidate.Parent)
        {
            if(candidate.Parent is null)break;
            if(!File.Exists(System.IO.Path.Combine(candidate.FullName,"index.html"))&&!File.Exists(System.IO.Path.Combine(candidate.FullName,"index.htm")))continue;
            candidates??=new List<string>(3);
            candidates.Add(candidate.FullName);
        }
        if(candidates is null)return immediate;
        const int maxChars=262144;
        string html;
        char[] chars=ArrayPool<char>.Shared.Rent(maxChars);
        try
        {
            using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            using var reader=new StreamReader(stream);
            int read=reader.ReadBlock(chars,0,maxChars);
            html=new string(chars,0,read);
        }
        finally{ArrayPool<char>.Shared.Return(chars);}
        var resources=ResourceReferenceRegex.Matches(html);
        var documentAddress=new Uri(path);
        foreach(string rootCandidate in candidates)
        {
            foreach(Match match in resources)
            {
                var reference=WebUtility.HtmlDecode(match.Groups[1].Value);
                if(!reference.StartsWith("../",StringComparison.Ordinal))continue;
                if(!Uri.TryCreate(documentAddress,reference,out var resource)||!resource.IsFile)continue;
                var local=resource.LocalPath;
                if(IsWithin(rootCandidate,local)&&!IsWithin(immediate,local)&&File.Exists(local))return rootCandidate;
            }
        }
        return immediate;
    }
    static bool IsWithin(string folder,string path)=>path.StartsWith(folder.TrimEnd(System.IO.Path.DirectorySeparatorChar)+System.IO.Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
    internal static bool IsWebAddress(string value)=>Uri.TryCreate(value,UriKind.Absolute,out var uri)&&uri.Scheme is "http" or "https";
    internal string? LocalPath(string address)
    {
        if(!Uri.TryCreate(address,UriKind.Absolute,out var uri)||!IsWebAddress(address)||uri.Host!=Host)return null;
        try
        {
            var path=System.IO.Path.GetFullPath(System.IO.Path.Combine(Folder,Uri.UnescapeDataString(uri.AbsolutePath).TrimStart('/').Replace('/',System.IO.Path.DirectorySeparatorChar)));
            return IsWithin(Folder,path)&&Supports(path)?path:null;
        }
        catch(Exception ex) when(ex is ArgumentException or NotSupportedException or PathTooLongException){return null;}
    }
}
