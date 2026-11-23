using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Scout.Ntfs.Service;

/// <summary>One file the elevated installer may copy, as declared by the committed
/// Scout installation marker (relative to the service payload folder).</summary>
internal sealed record ServiceFile(string Path,long Length,string Sha256);

/// <summary>The declared file set of one service payload version.</summary>
internal sealed record ServicePayloadSet(int SchemaVersion,string Version,IReadOnlyList<ServiceFile> Files);

/// <summary>
/// Pure filesystem logic of the NTFS service installer: which files belong to the
/// service, how they are verified and how a complete versioned folder is published.
/// No SCM or ACL effect lives here, so every rule can be exercised without elevation.
/// </summary>
/// <remarks>
/// Threat model (see also the commit message): the source folder lives in the user's
/// per-user installation and is writable without elevation. The declared hashes come
/// from the installation marker written by the transactional installer, which lives
/// next to the binaries and is equally writable. Verification therefore guarantees
/// that the protected copy is exactly one coherent, complete, declared payload and
/// that nothing undeclared reaches the SYSTEM service folder. It does not authenticate
/// the payload against a same-user attacker who rewrites both binaries and marker;
/// that requires Authenticode or a trusted anchor outside the user's reach.
/// </remarks>
internal static class ServicePayload
{
    internal const string PayloadFolder="ntfs-service";
    internal const string ServiceExecutable="Scout.Ntfs.Service.exe";
    internal const string InstallationMarker=".scout-installation.json";
    internal const string OwnerFile="owner.sid";
    internal const string ManifestFile="service-files.json";
    internal const string CommittedState="committed";
    internal const int MaxFiles=4096;
    internal const long MaxMarkerBytes=8*1024*1024;
    const string VersionPrefix="payload-";
    const string StagingPrefix=".staging-";
    const string InvalidPrefix=".invalid-";

    static readonly StringComparer PathComparer=StringComparer.OrdinalIgnoreCase;

    /// <summary>Reads the service files declared by the committed installation that
    /// contains <paramref name="sourceDirectory"/> (expected: &lt;install&gt;\ntfs-service).</summary>
    internal static ServicePayloadSet ReadDeclared(string sourceDirectory)
    {
        string source=Path.TrimEndingDirectorySeparator(Path.GetFullPath(sourceDirectory));
        // Only the folder layout produced by the package builder is accepted, so a copy
        // of the executable placed elsewhere cannot pick an arbitrary marker.
        if(!PathComparer.Equals(Path.GetFileName(source),PayloadFolder))
            throw new InvalidDataException("El componente NTFS no se ejecuta desde una instalación de Scout.");
        string installation=Path.GetDirectoryName(source)
            ??throw new InvalidDataException("Instalación de Scout no válida.");
        string marker=Path.Combine(installation,InstallationMarker);
        RequireNoLinks(marker);
        var info=new FileInfo(marker);
        if(!info.Exists||info.Length>MaxMarkerBytes)
            throw new InvalidDataException("Falta el manifiesto confirmado de la instalación de Scout.");
        using var document=JsonDocument.Parse(File.ReadAllBytes(marker),new JsonDocumentOptions{MaxDepth=16});
        return ParseMarker(document.RootElement);
    }

    /// <summary>Selects the <c>ntfs-service/</c> entries of a committed installation marker.</summary>
    internal static ServicePayloadSet ParseMarker(JsonElement root)
    {
        // A marker in "staging" or "installed" state belongs to an unfinished transaction;
        // its files may still change, so only a committed installation is a valid source.
        if(Integer(root,"SchemaVersion")!=1||Text(root,"Product")!="Scout"||Text(root,"State")!=CommittedState)
            throw new InvalidDataException("La instalación de Scout no está confirmada.");
        var manifest=Property(root,"Manifest",JsonValueKind.Object);
        if(Integer(manifest,"SchemaVersion")!=1||Text(manifest,"Product")!="Scout")
            throw new InvalidDataException("Manifiesto de Scout incompatible.");
        string version=Text(manifest,"Version");
        if(version.Length is 0 or >128)
            throw new InvalidDataException("Versión de Scout no válida.");
        string prefix=PayloadFolder+"/";
        var files=new List<ServiceFile>();
        var seen=new HashSet<string>(PathComparer);
        foreach(var entry in Property(manifest,"Files",JsonValueKind.Array).EnumerateArray())
        {
            string declared=Text(entry,"Path");
            if(!declared.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))
                continue;
            string relative=ValidateRelative(declared[prefix.Length..]);
            // Installer-owned metadata is written by the elevated installer itself; a
            // payload that declares these names could otherwise pre-seed the owner SID.
            if(PathComparer.Equals(relative,OwnerFile)||PathComparer.Equals(relative,ManifestFile))
                throw new InvalidDataException("El paquete declara un archivo reservado del servicio.");
            long length=Long(entry,"Length");
            string hash=Text(entry,"Sha256");
            if(length<0||hash.Length!=64||!hash.All(Uri.IsHexDigit))
                throw new InvalidDataException("Entrada de manifiesto inválida: "+relative);
            if(!seen.Add(relative))
                throw new InvalidDataException("Entrada de manifiesto duplicada: "+relative);
            if(files.Count>=MaxFiles)
                throw new InvalidDataException("Demasiados archivos en el componente NTFS.");
            files.Add(new ServiceFile(relative,length,hash.ToUpperInvariant()));
        }
        if(!seen.Contains(ServiceExecutable))
            throw new InvalidDataException("El manifiesto no declara el servicio NTFS.");
        var ordered=files.OrderBy(file=>file.Path,PathComparer).ToArray();
        return new ServicePayloadSet(1,version,ordered);
    }

    /// <summary>Content identity of a payload: equal file sets share one folder name.</summary>
    internal static string Identity(ServicePayloadSet payload)
    {
        var text=new StringBuilder();
        foreach(var file in payload.Files.OrderBy(file=>file.Path,PathComparer))
            text.Append(file.Path.ToUpperInvariant()).Append('\n').Append(file.Length).Append('\n').Append(file.Sha256).Append('\n');
        byte[] digest=SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString()));
        return VersionPrefix+Convert.ToHexString(digest)[..16].ToLowerInvariant();
    }

    /// <summary>Rejects a source folder that contains anything not declared, or misses a declared file.</summary>
    internal static void RequireExactSource(string sourceDirectory,ServicePayloadSet payload)
    {
        // An undeclared file (for example a planted DLL) is a tampering signal. It is
        // never copied, and the whole preparation stops before any SCM change.
        RequireExactTree(Path.GetFullPath(sourceDirectory),payload.Files.Select(file=>file.Path));
    }

    /// <summary>
    /// Publishes the payload as <c>&lt;serviceRoot&gt;\payload-&lt;id&gt;</c> and returns that folder.
    /// Files are copied into a fresh staging folder, verified there (inside the
    /// protected tree, where the user can no longer alter them) and only then renamed
    /// into place. A failure never leaves a partially written version folder.
    /// </summary>
    /// <param name="protect">Applies the protected ACL to the new staging folder (no-op in tests).</param>
    /// <param name="copy">Copies one file; replaceable to simulate failures in tests.</param>
    internal static string Stage(string sourceDirectory,ServicePayloadSet payload,string serviceRoot,string ownerSid,
        Action<string> protect,Action<string,string>? copy=null)
    {
        copy??=CopyFile;
        string source=Path.GetFullPath(sourceDirectory);
        string root=Path.GetFullPath(serviceRoot);
        string target=Path.Combine(root,Identity(payload));
        RequireNoLinks(target);
        if(Directory.Exists(target))
        {
            if(TryVerifyPublished(target,payload,ownerSid))
                return target;
            // Never delete a previous folder: set it aside so it stays inspectable.
            Directory.Move(target,UniqueSibling(root,Path.GetFileName(target)+InvalidPrefix));
        }
        string staging=UniqueSibling(root,StagingPrefix);
        Directory.CreateDirectory(staging);
        try
        {
            protect(staging);
            foreach(var file in payload.Files)
            {
                string from=Contained(source,file.Path);
                string to=Contained(staging,file.Path);
                RequireNoLinks(from);
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                copy(from,to);
            }
            WriteNew(Path.Combine(staging,OwnerFile),Encoding.ASCII.GetBytes(ownerSid));
            WriteNew(Path.Combine(staging,ManifestFile),JsonSerializer.SerializeToUtf8Bytes(payload,new JsonSerializerOptions{WriteIndented=true}));
            // Verify the copy that SCM will execute, not the user-writable source: a
            // source swapped during the copy is detected here.
            VerifyPublished(staging,payload,ownerSid);
            Directory.Move(staging,target);
            return target;
        }
        catch
        {
            DeleteOwnStaging(staging);
            throw;
        }
    }

    /// <summary>Verifies an exact published tree: declared files with their hashes plus installer metadata.</summary>
    internal static void VerifyPublished(string directory,ServicePayloadSet payload,string ownerSid)
    {
        var expected=payload.Files.Select(file=>file.Path).Append(OwnerFile).Append(ManifestFile);
        RequireExactTree(directory,expected);
        foreach(var file in payload.Files)
            RequireHash(Contained(directory,file.Path),file);
        string owner=File.ReadAllText(Path.Combine(directory,OwnerFile)).Trim();
        if(owner!=ownerSid)
            throw new InvalidDataException("La carpeta del servicio pertenece a otro usuario.");
    }

    static bool TryVerifyPublished(string directory,ServicePayloadSet payload,string ownerSid)
    {
        try
        {
            VerifyPublished(directory,payload,ownerSid);
            return true;
        }
        catch(Exception error) when(error is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Validates a manifest-relative path and returns it with Windows separators.</summary>
    internal static string ValidateRelative(string relative)
    {
        if(string.IsNullOrWhiteSpace(relative)||relative.Length>512||relative.Contains(':')||relative.Contains('\\')||relative.Contains('\0'))
            throw new InvalidDataException("Ruta de paquete inválida.");
        string[] parts=relative.Split('/');
        foreach(string part in parts)
        {
            if(part.Length==0||part is "." or ".."||part.Trim()!=part||part.EndsWith('.')||part.Any(character=>character<32||"<>\"|?*".Contains(character)))
                throw new InvalidDataException("Ruta de paquete inválida.");
        }
        return string.Join(Path.DirectorySeparatorChar,parts);
    }

    /// <summary>Resolves a validated relative path and proves it stays inside <paramref name="root"/>.</summary>
    internal static string Contained(string root,string relative)
    {
        string normalizedRoot=Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        string full=Path.GetFullPath(Path.Combine(normalizedRoot,relative));
        if(!full.StartsWith(normalizedRoot+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Ruta fuera del paquete.");
        return full;
    }

    /// <summary>Rejects a path when it, or any existing ancestor, is a link or reparse point.</summary>
    internal static void RequireNoLinks(string path)
    {
        for(string? current=Path.GetFullPath(path);current is not null;current=Path.GetDirectoryName(current))
        {
            // LinkTarget also catches dangling symbolic links, for which Exists is false.
            bool exists=File.Exists(current)||Directory.Exists(current);
            if(new FileInfo(current).LinkTarget is not null||exists&&(File.GetAttributes(current)&FileAttributes.ReparsePoint)!=0)
                throw new UnauthorizedAccessException("No se instala a través de enlaces o reparse points.");
        }
    }

    static void RequireExactTree(string directory,IEnumerable<string> expectedRelativePaths)
    {
        var expected=new HashSet<string>(expectedRelativePaths,PathComparer);
        string root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        RequireNoLinks(root);
        if(!Directory.Exists(root))
            throw new DirectoryNotFoundException("Falta la carpeta del componente NTFS.");
        var pending=new Stack<string>();
        pending.Push(root);
        int found=0;
        while(pending.TryPop(out var folder))
        {
            foreach(string entry in Directory.EnumerateFileSystemEntries(folder))
            {
                RequireNoLinks(entry);
                if(Directory.Exists(entry))
                {
                    pending.Push(entry);
                    continue;
                }
                string relative=Path.GetRelativePath(root,entry);
                if(!expected.Contains(relative))
                    throw new InvalidDataException("Archivo no declarado en el componente NTFS: "+relative);
                found++;
            }
        }
        if(found!=expected.Count)
            throw new InvalidDataException("El componente NTFS está incompleto.");
    }

    static void RequireHash(string path,ServiceFile expected)
    {
        RequireNoLinks(path);
        // FileShare.Read blocks writers while the hash is computed.
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.SequentialScan);
        if(stream.Length!=expected.Length)
            throw new InvalidDataException("Tamaño distinto al declarado: "+expected.Path);
        string actual=Convert.ToHexString(SHA256.HashData(stream));
        if(!actual.Equals(expected.Sha256,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("El archivo no coincide con el manifiesto: "+expected.Path);
    }

    static void CopyFile(string from,string to)
    {
        using var input=new FileStream(from,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.SequentialScan);
        using var output=new FileStream(to,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536);
        input.CopyTo(output);
        output.Flush(true);
    }

    static void WriteNew(string path,byte[] content)
    {
        using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        output.Write(content);
        output.Flush(true);
    }

    static string UniqueSibling(string root,string prefix)
    {
        string path=Path.Combine(root,prefix+Guid.NewGuid().ToString("N"));
        RequireNoLinks(path);
        return path;
    }

    /// <summary>
    /// After SCM runs <paramref name="current"/>, removes the payload folders it superseded.
    /// Kept: the running payload and the one it replaced (the rollback target, from the
    /// previous ImagePath; without one in this root, the newest other payload). Removed:
    /// only folders named exactly like a published payload whose owner file names this
    /// user. Folders set aside as invalid, other users' folders and anything else stay.
    /// A folder that cannot be removed is left for the next update.
    /// </summary>
    /// <returns>Folders removed.</returns>
    internal static IReadOnlyList<string> PruneSuperseded(string serviceRoot,string current,string? previousImagePath,string ownerSid)
    {
        string root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(serviceRoot));
        string running=Path.TrimEndingDirectorySeparator(Path.GetFullPath(current));
        RequireNoLinks(root);
        bool Published(string directory)=>Path.GetFileName(directory) is {Length:24} name
            &&name.StartsWith(VersionPrefix,StringComparison.Ordinal)&&name[VersionPrefix.Length..].All(character=>character is >='0' and <='9' or >='a' and <='f');
        bool Owned(string directory)
        {
            try{return File.ReadAllText(Path.Combine(directory,OwnerFile)).Trim()==ownerSid;}
            catch(Exception error) when(error is IOException or UnauthorizedAccessException){return false;}
        }
        var candidates=Directory.EnumerateDirectories(root)
            .Where(directory=>Published(directory)&&!PathComparer.Equals(directory,running)&&Owned(directory))
            .ToList();
        string? rollback=PreviousPayload(root,previousImagePath);
        if(rollback is null||!candidates.Contains(rollback,PathComparer))
            rollback=candidates.OrderByDescending(Directory.GetLastWriteTimeUtc).FirstOrDefault();
        var removed=new List<string>();
        foreach(string directory in candidates.Where(directory=>!PathComparer.Equals(directory,rollback)))
        {
            try
            {
                RequireNoLinks(directory);
                Directory.Delete(directory,true);
                removed.Add(directory);
            }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException)
            {
                // In use or unreadable: the next update retries.
            }
        }
        return removed;
    }

    /// <summary>The payload folder of a registered ImagePath (<c>"…\payload-id\Scout.Ntfs.Service.exe" args</c>) inside <paramref name="root"/>.</summary>
    static string? PreviousPayload(string root,string? imagePath)
    {
        if(string.IsNullOrWhiteSpace(imagePath))return null;
        string trimmed=imagePath.Trim();
        string executable=trimmed.StartsWith('"')&&trimmed.IndexOf('"',1) is int end and >0?trimmed[1..end]:trimmed.Split(' ')[0];
        try
        {
            string? directory=Path.GetDirectoryName(Path.GetFullPath(executable));
            return directory is not null&&PathComparer.Equals(Path.GetDirectoryName(directory),root)?Path.TrimEndingDirectorySeparator(directory):null;
        }
        catch(Exception error) when(error is ArgumentException or NotSupportedException or PathTooLongException){return null;}
    }

    // Only the staging folder created by this run is removed: it holds nothing but
    // copies written moments ago. Superseded versions are removed by PruneSuperseded.
    static void DeleteOwnStaging(string staging)
    {
        try
        {
            if(Directory.Exists(staging))
                Directory.Delete(staging,true);
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException)
        {
            // An unreadable leftover is harmless: it is never referenced by SCM.
        }
    }

    static JsonElement Property(JsonElement element,string name,JsonValueKind kind)
    {
        if(element.ValueKind!=JsonValueKind.Object||!element.TryGetProperty(name,out var value)||value.ValueKind!=kind)
            throw new InvalidDataException("Manifiesto de Scout incompleto: "+name);
        return value;
    }
    static string Text(JsonElement element,string name)=>Property(element,name,JsonValueKind.String).GetString()!;
    static int Integer(JsonElement element,string name)
        =>Property(element,name,JsonValueKind.Number).TryGetInt32(out int value)?value:throw new InvalidDataException("Manifiesto de Scout inválido: "+name);
    static long Long(JsonElement element,string name)
        =>Property(element,name,JsonValueKind.Number).TryGetInt64(out long value)?value:throw new InvalidDataException("Manifiesto de Scout inválido: "+name);
}
