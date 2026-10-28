using System.Text.Json;
namespace Scout.Setup.Core;

internal static class PathPolicy
{
    internal const string Marker=".scout-installation.json";
    static readonly HashSet<string> ProtectedDirectories=new(StringComparer.OrdinalIgnoreCase){"data","models","indices","indexes","userdata","user-data"};
    internal static string Relative(string? value)
    {
        if(string.IsNullOrWhiteSpace(value)||value.Length>1000||value.StartsWith('/')||value.StartsWith('\\')||value.Contains(':')||value.Contains('\0'))
            throw new InvalidDataException("Ruta de paquete no relativa.");
        string normalized=value.Replace('\\','/');var parts=normalized.Split('/');
        foreach(string part in parts)
        {
            string stem=part.Split('.')[0];
            if(part.Length==0||part is "." or ".."||part.Trim()!=part||part.EndsWith('.')||part.Any(c=>c<32||"<>\"|?*".Contains(c))
                ||ProtectedDirectories.Contains(part)||stem.Equals("CON",StringComparison.OrdinalIgnoreCase)||stem.Equals("NUL",StringComparison.OrdinalIgnoreCase)
                ||stem.Equals("AUX",StringComparison.OrdinalIgnoreCase)||stem.Equals("PRN",StringComparison.OrdinalIgnoreCase)
                ||System.Text.RegularExpressions.Regex.IsMatch(stem,"^(COM|LPT)[1-9¹²³]$",System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                throw new InvalidDataException("Ruta reservada o fuera del ámbito de binarios Scout.");
        }
        string name=parts[^1],extension=System.IO.Path.GetExtension(name);
        bool bundledWeight=BundledRuntimePolicy.IsWeightPath(normalized);
        if(name.Equals(Marker,StringComparison.OrdinalIgnoreCase)||name.Equals(PackageManifest.FileName,StringComparison.OrdinalIgnoreCase)
            ||name.Equals("settings.json",StringComparison.OrdinalIgnoreCase)||name.Equals("preferences.json",StringComparison.OrdinalIgnoreCase)
            ||name.StartsWith("settings.",StringComparison.OrdinalIgnoreCase)||name.StartsWith("scout-settings",StringComparison.OrdinalIgnoreCase)
            ||new[]{".db",".db3",".db-wal",".db-shm",".sqlite",".sqlite3",".safetensors",".onnx",".pt",".pth"}.Contains(extension,StringComparer.OrdinalIgnoreCase)
            ||(!bundledWeight&&(extension.Equals(".gguf",StringComparison.OrdinalIgnoreCase)||BundledRuntimePolicy.IsReservedWeightPath(normalized)))
            ||extension.StartsWith(".sqlite",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("El paquete incluye datos, preferencias o modelos.");
        return normalized;
    }
    internal static string Inside(string root,string relative)
    {
        string candidate=Path.GetFullPath(Path.Combine(root,Relative(relative).Replace('/',Path.DirectorySeparatorChar)));
        if(!IsWithin(candidate,root))throw new InvalidDataException("La ruta escapa del paquete.");
        CheckAncestors(candidate);return candidate;
    }
    internal static bool Same(string a,string b)=>string.Equals(Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar),Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar),OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal);
    internal static bool IsWithin(string path,string root)=>Path.GetFullPath(path).StartsWith(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar,OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal);
    internal static void CheckAncestors(string path)
    {
        for(string? current=Path.GetFullPath(path);current is not null;current=Path.GetDirectoryName(current))
        {
            // LinkTarget also catches dangling symbolic links, for which Exists is false.
            var info=new FileInfo(current);
            if(info.LinkTarget is not null||(File.Exists(current)||Directory.Exists(current))&&(File.GetAttributes(current)&FileAttributes.ReparsePoint)!=0)
                throw new IOException("No se admite una ruta mediante enlaces o reparse points.");
        }
    }
    internal static void RequireDirectory(string path){CheckAncestors(path);if(!Directory.Exists(path))throw new DirectoryNotFoundException(path);}
    internal static void RequireRegularFile(string path){CheckAncestors(path);if(!File.Exists(path)||(File.GetAttributes(path)&FileAttributes.Directory)!=0)throw new FileNotFoundException("Falta un archivo del paquete.",path);}
    internal static IEnumerable<string> EnumerateFiles(string root)
    {
        RequireDirectory(root);var pending=new Stack<string>();pending.Push(root);
        while(pending.TryPop(out var folder))
        {
            CheckAncestors(folder);
            foreach(string child in Directory.EnumerateFileSystemEntries(folder))
            {CheckAncestors(child);if(Directory.Exists(child))pending.Push(child);else{RequireRegularFile(child);yield return child;}}
        }
    }
}
internal sealed class MetadataWriteConflictException:IOException
{internal MetadataWriteConflictException():base("Ya existe un temporal de metadatos ajeno a esta escritura."){} }
internal static class DurableFile
{
    internal static readonly JsonSerializerOptions JsonOptions=new(){WriteIndented=true};
    internal static void WriteJson<T>(string path,T value,string? transactionId=null)
    {
        PathPolicy.CheckAncestors(path);string temporary=path+".writing-"+(transactionId??Guid.NewGuid().ToString("N"));
        bool created=false;
        try
        {
            using(var stream=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None,4096,FileOptions.WriteThrough))
            {created=true;JsonSerializer.Serialize(stream,value,JsonOptions);stream.Flush(true);}
            PathPolicy.CheckAncestors(path);File.Move(temporary,path,true);
        }
        catch(IOException)when(!created&&File.Exists(temporary)){throw new MetadataWriteConflictException();}
        finally{if(created&&File.Exists(temporary))File.Delete(temporary);}
    }
}
