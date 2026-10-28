using System.Security.Cryptography;
using System.Text.Json;
namespace Scout.Setup.Core;

public sealed record PackageFile(string Path,long Length,string Sha256);
public sealed record PackageManifest(int SchemaVersion,string Product,string Version,IReadOnlyList<PackageFile> Files)
{
    public const string FileName="scout-package.json";
    public static PackageManifest Load(string path)
    {
        PathPolicy.RequireRegularFile(path);
        if(new FileInfo(path).Length>8*1024*1024)throw new InvalidDataException("El manifiesto es demasiado grande.");
        var result=JsonSerializer.Deserialize<PackageManifest>(File.ReadAllBytes(path))??throw new InvalidDataException("Falta el manifiesto.");
        return result.ValidatedCopy();
    }
    public void Save(string path)=>DurableFile.WriteJson(path,ValidatedCopy());
    public PackageManifest ValidatedCopy()
    {
        if(SchemaVersion!=1||Product!="Scout"||string.IsNullOrWhiteSpace(Version)||Version.Length>128||Files is null||Files.Count is <2 or >100000)
            throw new InvalidDataException("Contrato de paquete Scout incompatible.");
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var files=new List<PackageFile>();long total=0,metadata=0;
        foreach(var file in Files)
        {
            if(file is null)throw new InvalidDataException("Entrada de paquete vacía.");
            string relative=PathPolicy.Relative(file.Path);
            if(!seen.Add(relative)||file.Length<0||file.Length>8L*1024*1024*1024||file.Sha256 is not {Length:64}||!file.Sha256.All(Uri.IsHexDigit))
                throw new InvalidDataException("Entrada de paquete inválida o duplicada.");
            BundledRuntimePolicy.Validate(file with{Path=relative});
            metadata=checked(metadata+relative.Length*6L+256);if(metadata>7*1024*1024)throw new InvalidDataException("Manifiesto fuera del presupuesto de metadatos.");
            total=checked(total+file.Length);if(total>64L*1024*1024*1024)throw new InvalidDataException("Paquete fuera del presupuesto permitido.");
            files.Add(file with{Path=relative,Sha256=file.Sha256.ToUpperInvariant()});
        }
        if(!seen.Contains("Scout.exe")||!seen.Contains("Scout.dll"))throw new InvalidDataException("El paquete no contiene Scout.exe y Scout.dll.");
        foreach(string name in seen)
            for(int slash=name.IndexOf('/');slash>=0;slash=name.IndexOf('/',slash+1))
                if(seen.Contains(name[..slash]))throw new InvalidDataException("Un archivo del paquete también se utiliza como carpeta.");
        return this with{Files=Array.AsReadOnly(files.OrderBy(f=>f.Path,StringComparer.OrdinalIgnoreCase).ToArray())};
    }
    public static async Task<PackageManifest> CreateAsync(string payloadRoot,string version,CancellationToken token=default)
    {
        payloadRoot=Path.GetFullPath(payloadRoot);PathPolicy.RequireDirectory(payloadRoot);var files=new List<PackageFile>();
        foreach(string file in PathPolicy.EnumerateFiles(payloadRoot))
        {
            token.ThrowIfCancellationRequested();string relative=Path.GetRelativePath(payloadRoot,file).Replace('\\','/');
            if(relative.Equals(FileName,StringComparison.OrdinalIgnoreCase))continue;
            relative=PathPolicy.Relative(relative);if(files.Count>=100000)throw new InvalidDataException("Demasiados archivos.");
            using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.Asynchronous|FileOptions.SequentialScan);
            long length=stream.Length;var hash=await SHA256.HashDataAsync(stream,token).ConfigureAwait(false);
            if(stream.Length!=length)throw new IOException("El paquete cambió durante su preparación.");
            files.Add(new(relative,length,Convert.ToHexString(hash)));
        }
        return new PackageManifest(1,"Scout",version,files).ValidatedCopy();
    }
}
