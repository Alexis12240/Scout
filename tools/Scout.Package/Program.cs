using System.Security.Cryptography;
using System.Text.Json;
using Scout.Setup.Core;
if(args.Length is <2 or >3||args[0] is not ("create" or "verify" or "exercise" or "install")
    ||args[0]=="verify"&&args.Length!=2||args[0] is "create" or "exercise" or "install"&&args.Length!=3)
{Console.Error.WriteLine("Scout.Package create <payload> <version> | verify <payload> | exercise <payload> <absolute-new-destination> | install <payload> <absolute-new-destination>");return 2;}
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
    else if(args[0]=="verify")
    {
        var expected=PackageManifest.Load(manifestPath);var actual=await PackageManifest.CreateAsync(root,expected.Version);
        if(!expected.Files.SequenceEqual(actual.Files))throw new InvalidDataException("El contenido no coincide con el manifiesto o incluye archivos ajenos.");
        Console.WriteLine($"Scout {expected.Version}: {expected.Files.Count} archivos verificados; manifiesto SHA-256 {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(manifestPath)))}");
    }
    else if(args[0]=="install")return InstallOnce(root,manifestPath,args[2]);
    else return await ExerciseAsync(root,manifestPath,args[2]);
    return 0;
}
catch(Exception error)when(error is IOException or UnauthorizedAccessException or ArgumentException or System.Text.Json.JsonException)
{Console.Error.WriteLine(error.Message);return 1;}

static int InstallOnce(string payload,string manifestPath,string destinationArgument)
{
    if(!Path.IsPathFullyQualified(destinationArgument))throw new ArgumentException("La instalación requiere un destino nuevo absoluto.");
    string destination=Path.GetFullPath(destinationArgument).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar);
    string evidence=destination+".installation-verification.json";
    RequireNoLinks(destination);RequireNoLinks(evidence);
    if(Path.Exists(destination)||Path.Exists(evidence))throw new IOException("El destino y el informe deben ser nuevos. No se adoptan ni reemplazan carpetas existentes.");
    // This command installs files only. Windows startup/shortcuts remain an
    // explicit migration step, never an incidental mutation of user settings.
    using var ownership=new Mutex(true,@"Local\Scout.Desktop.v01",out bool created);
    bool acquired=created;
    try
    {
        if(!acquired)try{acquired=ownership.WaitOne(0);}catch(AbandonedMutexException){acquired=true;}
        if(!acquired)throw new IOException("Cierra Scout desde su menú antes de instalar.");
        var running=System.Diagnostics.Process.GetProcessesByName("Scout");
        try{if(running.Length!=0)throw new IOException("Scout o su worker siguen activos; espera su cierre normal.");}
        finally{foreach(var process in running)process.Dispose();}
        var manifest=PackageManifest.Load(manifestPath);
        var progress=new ExerciseProgressSink(value=>Console.WriteLine($"install: {value.Phase} · {value.CompletedBytes}/{value.TotalBytes} bytes"));
        // Keep mutex ownership on this OS thread throughout the transaction.
        var result=new TransactionalInstaller(new LocalInstallationHost()).InstallAsync(new(payload,destination,manifest),progress).GetAwaiter().GetResult();
        var verification=VerifyInstalledAsync(destination,manifest).GetAwaiter().GetResult();
        using var output=new FileStream(evidence,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        JsonSerializer.Serialize(output,new{Installed=true,Scope="Production transactional file installation; startup and shortcuts require explicit migration",Destination=destination,Version=manifest.Version,Result=result,Verification=verification},new JsonSerializerOptions{WriteIndented=true});
        Console.WriteLine("Instalación verificada: "+destination);return 0;
    }
    finally{if(acquired)ownership.ReleaseMutex();}
}
static async Task<int> ExerciseAsync(string payload,string manifestPath,string destinationArgument)
{
    if(!Path.IsPathFullyQualified(destinationArgument))throw new ArgumentException("La comprobación requiere un destino nuevo con ruta absoluta.");
    string destination=Path.GetFullPath(destinationArgument).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar);
    string evidence=destination+".exercise.json";
    RequireNoLinks(destination);RequireNoLinks(evidence);
    if(Directory.Exists(destination)||File.Exists(destination)||File.Exists(evidence)||Directory.Exists(evidence))
        throw new IOException("El destino y el informe de comprobación deben ser nuevos; no se sobrescriben instalaciones o informes existentes.");
    var manifest=PackageManifest.Load(manifestPath);
    var commits=new List<ExerciseProgress>();var results=new List<ExercisePass>();
    var report=new Dictionary<string,object?>
    {
        ["Success"]=false,["Scope"]="Real transactional install and repair of product payload in a new isolated directory; no WindowsIntegration, profile changes or cleanup",
        ["Payload"]=payload,["Destination"]=destination,["ManifestSha256"]=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(manifestPath))),
        ["Version"]=manifest.Version,["Passes"]=results,["CommitEvents"]=commits
    };
    int exit=1;
    try
    {
        // This is the production process-identity guard. A protected/unknown
        // Scout process remains a blocking condition; no test host bypasses it.
        var installer=new TransactionalInstaller(new LocalInstallationHost());
        for(int pass=1;pass<=2;pass++)
        {
            InstallationPhase? last=null;int number=pass;
            var progress=new ExerciseProgressSink(value=>
            {
                if(value.Phase==last)return;last=value.Phase;
                var entry=new ExerciseProgress(number,value.Phase.ToString(),value.CompletedBytes,value.TotalBytes,value.CompletedFiles,value.TotalFiles);
                if(value.Phase is InstallationPhase.Committing or InstallationPhase.Completed)commits.Add(entry);
                Console.WriteLine($"exercise {number}: {value.Phase} · {value.CompletedBytes}/{value.TotalBytes} bytes · {value.CompletedFiles}/{value.TotalFiles} archivos");
            });
            var result=await installer.InstallAsync(new(payload,destination,manifest),progress);
            if(result.ReplacedExisting!=(number==2))throw new InvalidDataException("La comprobación no respetó las fronteras de instalación inicial y reparación.");
            var verified=await VerifyInstalledAsync(destination,manifest);
            results.Add(new(number,number==1?"Install":"Repair",result.Version,result.Files,result.Bytes,result.ReplacedExisting,result.CleanupDeferred,verified));
        }
        report["Success"]=true;exit=0;
    }
    catch(Exception error)when(error is IOException or UnauthorizedAccessException or ArgumentException or JsonException)
    {
        report["ErrorType"]=error.GetType().Name;report["Error"]=error.Message;
        Console.Error.WriteLine(error.GetType().Name+": "+error.Message);
    }
    finally
    {
        RequireNoLinks(evidence);
        // Keep the owned fixture and its marker for audit. Evidence is outside
        // the installed directory so it cannot become an unexpected user file.
        using var output=new FileStream(evidence,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        await JsonSerializer.SerializeAsync(output,report,new JsonSerializerOptions{WriteIndented=true});
        await output.FlushAsync();Console.WriteLine("Informe de comprobación: "+evidence);
    }
    return exit;
}

static async Task<ExerciseVerification> VerifyInstalledAsync(string destination,PackageManifest manifest)
{
    int count=0;long total=0;
    var expected=manifest.Files.Select(file=>file.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
    expected.Add(".scout-installation.json");
    var pending=new Stack<string>();pending.Push(destination);int actual=0;
    while(pending.TryPop(out var folder))
    {
        RequireNoLinks(folder);
        foreach(string child in Directory.EnumerateFileSystemEntries(folder))
        {
            RequireNoLinks(child);
            if(Directory.Exists(child)){pending.Push(child);continue;}
            string relative=Path.GetRelativePath(destination,child).Replace('\\','/');
            if(!expected.Contains(relative))throw new InvalidDataException("La instalación de comprobación contiene un archivo ajeno: "+relative);
            actual++;
        }
    }
    if(actual!=expected.Count)throw new InvalidDataException("La instalación de comprobación está incompleta.");
    foreach(var file in manifest.Files)
    {
        string path=Path.Combine(destination,file.Path.Replace('/',Path.DirectorySeparatorChar));RequireNoLinks(path);
        using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.Asynchronous|FileOptions.SequentialScan);
        if(input.Length!=file.Length||!Convert.ToHexString(await SHA256.HashDataAsync(input)).Equals(file.Sha256,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Un archivo instalado difiere del manifiesto: "+file.Path);
        count++;total=checked(total+file.Length);
    }
    return new(count,total);
}

static void RequireNoLinks(string path)
{
    for(string? current=Path.GetFullPath(path);current is not null;current=Path.GetDirectoryName(current))
    {
        if(new FileInfo(current).LinkTarget is not null||new DirectoryInfo(current).LinkTarget is not null
            ||((File.Exists(current)||Directory.Exists(current))&&(File.GetAttributes(current)&FileAttributes.ReparsePoint)!=0))
            throw new IOException("La comprobación no admite enlaces o reparse points.");
    }
}

sealed record ExerciseProgress(int Pass,string Phase,long CompletedBytes,long TotalBytes,int CompletedFiles,int TotalFiles);
sealed record ExerciseVerification(int HashFiles,long Bytes);
sealed record ExercisePass(int Pass,string Operation,string Version,int Files,long Bytes,bool ReplacedExisting,bool CleanupDeferred,ExerciseVerification Verification);
sealed class ExerciseProgressSink(Action<InstallationProgress> report):IProgress<InstallationProgress>
{public void Report(InstallationProgress value)=>report(value);}
