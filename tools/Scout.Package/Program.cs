using System.Security.Cryptography;
using Scout.Setup.Core;
if(args.Length is <2 or >3||args[0] is not ("create" or "verify"))
{Console.Error.WriteLine("Scout.Package create <payload> <version> | verify <payload>");return 2;}
try
{
    string root=Path.GetFullPath(args[1]),manifestPath=Path.Combine(root,PackageManifest.FileName);
    foreach(string file in new[]{"Scout.exe","scout_identity.dll","ntfs-service/Scout.Ntfs.Service.exe","ntfs-service/scout_identity.dll"})
    {
        string path=Path.Combine(root,file);using var stream=File.OpenRead(path);using var reader=new BinaryReader(stream);
        if(stream.Length<64||reader.ReadUInt16()!=0x5A4D)throw new InvalidDataException("Falta un binario PE x64 válido: "+file);
        stream.Position=60;int offset=reader.ReadInt32();if(offset<64||offset>stream.Length-6)throw new InvalidDataException("Cabecera PE fuera de límites: "+file);
        stream.Position=offset;if(reader.ReadUInt32()!=0x00004550||reader.ReadUInt16()!=0x8664)throw new InvalidDataException("El paquete requiere Windows x64: "+file);
    }
    if(args[0]=="create")
    {
        if(args.Length!=3)throw new ArgumentException("Falta la versión de Scout.");
        var manifest=await PackageManifest.CreateAsync(root,args[2]);manifest.Save(manifestPath);
        Console.WriteLine($"Scout {manifest.Version}: {manifest.Files.Count} archivos; manifiesto creado.");
    }
    else
    {
        var expected=PackageManifest.Load(manifestPath);var actual=await PackageManifest.CreateAsync(root,expected.Version);
        if(!expected.Files.SequenceEqual(actual.Files))throw new InvalidDataException("El contenido no coincide con el manifiesto o incluye archivos ajenos.");
        Console.WriteLine($"Scout {expected.Version}: {expected.Files.Count} archivos verificados; manifiesto SHA-256 {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(manifestPath)))}");
    }
    return 0;
}
catch(Exception error)when(error is IOException or UnauthorizedAccessException or ArgumentException or System.Text.Json.JsonException)
{Console.Error.WriteLine(error.Message);return 1;}
