using System.Buffers;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security.Cryptography;
using System.Text.Json;
namespace Scout.Setup.Core;

public enum InstallationPhase { Validating, Copying, Verifying, Committing, Completed, RollingBack, Recovering }
public sealed record InstallationProgress(InstallationPhase Phase,long CompletedBytes,long TotalBytes,int CompletedFiles,int TotalFiles,string? RelativePath=null)
{
    public int Percent=>Phase switch
    {
        InstallationPhase.Validating=>0,
        InstallationPhase.Copying=>TotalBytes==0?45:(int)Math.Clamp(45.0*CompletedBytes/TotalBytes,0,45),
        InstallationPhase.Verifying=>45+(TotalBytes==0?45:(int)Math.Clamp(45.0*CompletedBytes/TotalBytes,0,45)),
        InstallationPhase.Committing=>95,
        InstallationPhase.Completed=>100,
        _=>0
    };
}
public sealed record InstallationPlan(string PayloadDirectory,string DestinationDirectory,PackageManifest Manifest);
public sealed record InstallationResult(string DestinationDirectory,string Version,int Files,long Bytes,bool ReplacedExisting)
{public bool CleanupDeferred {get;init;}};
public interface IInstallationHost
{
    Task<bool> IsInstallationInUseAsync(string destination,CancellationToken token);
    ValueTask OnCheckpointAsync(string checkpoint,CancellationToken token)=>ValueTask.CompletedTask;
}
public sealed class LocalInstallationHost : IInstallationHost
{
    const uint ProcessQueryLimitedInformation = 0x1000;
    const int ErrorInsufficientBuffer = 122;
    const int RmErrorMoreData = 234;
    const int MaxRestartManagerFiles = 128;

    static readonly HashSet<string> AuxiliaryProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Scout",
        "Scout.KeyBridge",
        "llama-server",
        "whisper-cli",
        "pdftoppm",
        "ffmpeg"
    };

    static readonly string[] PriorityRelativePaths =
    [
        "Scout.exe",
        "Scout.dll",
        "keyboard/Scout.KeyBridge.exe",
        "ntfs-service/Scout.Ntfs.Service.exe",
        "runtime/llama-b11671-vulkan/llama-server.exe",
        "runtime/ffmpeg/ffmpeg.exe",
        "runtime/ffmpeg/ffprobe.exe"
    ];

    public Task<bool> IsInstallationInUseAsync(string destination, CancellationToken token) => Task.Run(() =>
    {
        string normalizedDestination = Path.GetFullPath(destination);
        int currentPid = Environment.ProcessId;
        Process[] processes = Process.GetProcesses();
        try
        {
            foreach (Process process in processes)
            {
                token.ThrowIfCancellationRequested();
                if (process.Id == currentPid)
                {
                    continue;
                }

                string name = string.Empty;
                try
                {
                    name = process.ProcessName;
                }
                catch (InvalidOperationException)
                {
                    continue;
                }

                if (OperatingSystem.IsWindows())
                {
                    if (TryGetProcessImagePath(process.Id, out string? executable))
                    {
                        if (executable is not null && PathPolicy.IsWithin(executable, normalizedDestination))
                        {
                            return true;
                        }

                        continue;
                    }

                    // If QueryFullProcessImageName could not open the process (e.g. elevated
                    // or exited), never ignore active Scout UI/session auxiliaries, while
                    // leaving LocalSystem Scout.Ntfs.Service in Program Files to Restart Manager.
                    if (!HasExitedSafe(process) && AuxiliaryProcessNames.Contains(name))
                    {
                        return true;
                    }
                }
                else
                {
                    try
                    {
                        string? executable = process.MainModule?.FileName;
                        if (executable is not null && PathPolicy.IsWithin(executable, normalizedDestination))
                        {
                            return true;
                        }
                    }
                    catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
                    {
                        if (AuxiliaryProcessNames.Contains(name))
                        {
                            return true;
                        }
                    }
                }
            }
        }
        finally
        {
            // Dispose every Process handle even when returning early or cancelling.
            foreach (Process process in processes)
            {
                process.Dispose();
            }
        }

        if (OperatingSystem.IsWindows() && Directory.Exists(normalizedDestination))
        {
            return IsLockedByRestartManager(normalizedDestination, currentPid, token);
        }

        return false;
    }, token);

    static bool HasExitedSafe(Process process)
    {
        try
        {
            return process.HasExited;
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }

    static bool TryGetProcessImagePath(int processId, out string? path)
    {
        path = null;
        if (processId <= 0)
        {
            return false;
        }

        IntPtr handle = OpenProcess(ProcessQueryLimitedInformation, false, (uint)processId);
        if (handle == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            char[] buffer = ArrayPool<char>.Shared.Rent(1024);
            try
            {
                while (true)
                {
                    uint length = (uint)buffer.Length;
                    if (QueryFullProcessImageName(handle, 0, buffer, ref length))
                    {
                        path = new string(buffer, 0, (int)length);
                        return true;
                    }

                    if (Marshal.GetLastWin32Error() != ErrorInsufficientBuffer || buffer.Length >= 32768)
                    {
                        return false;
                    }

                    int nextSize = Math.Min(32768, buffer.Length * 2);
                    ArrayPool<char>.Shared.Return(buffer);
                    buffer = ArrayPool<char>.Shared.Rent(nextSize);
                }
            }
            finally
            {
                ArrayPool<char>.Shared.Return(buffer);
            }
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    static bool IsLockedByRestartManager(string destination, int currentPid, CancellationToken token)
    {
        List<string> resources = CollectRestartManagerResources(destination, token);
        if (resources.Count == 0)
        {
            return false;
        }

        string sessionKey = Guid.NewGuid().ToString("N");
        if (RmStartSession(out uint sessionHandle, 0, sessionKey) != 0)
        {
            return false;
        }

        try
        {
            string[] files = resources.ToArray();
            if (RmRegisterResources(sessionHandle, (uint)files.Length, files, 0, IntPtr.Zero, 0, null) != 0)
            {
                return false;
            }

            uint count = 0;
            int status = RmGetList(sessionHandle, out uint needed, ref count, null, out _);
            if (status != 0 && status != RmErrorMoreData)
            {
                return false;
            }

            if (needed == 0)
            {
                return false;
            }

            RM_PROCESS_INFO[] affected = new RM_PROCESS_INFO[needed];
            count = needed;
            status = RmGetList(sessionHandle, out needed, ref count, affected, out _);
            if (status != 0 && status != RmErrorMoreData)
            {
                return false;
            }

            for (int i = 0; i < count && i < affected.Length; i++)
            {
                if (affected[i].Process.dwProcessId != currentPid)
                {
                    return true;
                }
            }

            return false;
        }
        finally
        {
            RmEndSession(sessionHandle);
        }
    }

    static List<string> CollectRestartManagerResources(string destination, CancellationToken token)
    {
        var resources = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            PathPolicy.RequireDirectory(destination);
            foreach (string relative in PriorityRelativePaths)
            {
                token.ThrowIfCancellationRequested();
                string candidate = Path.Combine(destination, relative.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(candidate) && seen.Add(candidate))
                {
                    resources.Add(candidate);
                }
            }

            foreach (string file in PathPolicy.EnumerateFiles(destination))
            {
                token.ThrowIfCancellationRequested();
                if (resources.Count >= MaxRestartManagerFiles)
                {
                    break;
                }

                string ext = Path.GetExtension(file);
                if ((ext.Equals(".exe", StringComparison.OrdinalIgnoreCase) || ext.Equals(".dll", StringComparison.OrdinalIgnoreCase))
                    && seen.Add(file))
                {
                    resources.Add(file);
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Ignore unreadable or linked subtrees here; transactional validation enforces path policy.
        }

        return resources;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct RM_UNIQUE_PROCESS
    {
        public int dwProcessId;
        public FILETIME ProcessStartTime;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct RM_PROCESS_INFO
    {
        public RM_UNIQUE_PROCESS Process;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string strAppName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string strServiceShortName;
        public uint ApplicationType;
        public uint AppStatus;
        public uint TSSessionId;
        [MarshalAs(UnmanagedType.Bool)]
        public bool bRestartable;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool QueryFullProcessImageName(IntPtr hProcess, uint dwFlags, [Out] char[] lpExeName, ref uint lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool CloseHandle(IntPtr hObject);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    static extern int RmStartSession(out uint pSessionHandle, int dwSessionFlags, string strSessionKey);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    static extern int RmRegisterResources(uint dwSessionHandle, uint nFiles, string[]? rgsFileNames, uint nApplications, IntPtr rgApplications, uint nServices, string[]? rgsServiceNames);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    static extern int RmGetList(uint dwSessionHandle, out uint pnProcInfoNeeded, ref uint pnProcInfo, [In, Out] RM_PROCESS_INFO[]? rgAffectedApps, out uint lpdwRebootReasons);

    [DllImport("rstrtmgr.dll")]
    static extern int RmEndSession(uint dwSessionHandle);
}
public sealed class InstallationBusyException():IOException("Scout está usando la instalación. Ciérralo desde Salir y espera a sus procesos antes de continuar.");
public sealed class InstallationRecoveryException(string message,Exception? inner=null):IOException(message,inner);

public sealed class TransactionalInstaller(IInstallationHost? host=null)
{
    readonly IInstallationHost host=host??new LocalInstallationHost();
    sealed record Installed(int SchemaVersion,string Product,string InstallationId,string State,PackageManifest Manifest);
    sealed record Journal(int SchemaVersion,string Product,string Id,string Destination,string Stage,string Backup,bool PreviousExisted,string? PreviousId,string ManifestHash,string? PreviousManifestHash,string State)
    {
        /// <summary>Files of the previous installation that were already broken before it was replaced, as they were: without a
        /// hash they were missing. An antivirus or a failed disk leaves it so, and installing again is how it is repaired.</summary>
        public IReadOnlyList<PackageFile>? PreviousDamaged {get;init;}
    }
    sealed record Paths(string Destination,string Journal,string Lock,string Prefix);
    static Paths Locations(string destination)
    {
        if(!Path.IsPathFullyQualified(destination))throw new ArgumentException("El destino debe ser una ruta absoluta.",nameof(destination));
        string full=Path.GetFullPath(destination).TrimEnd(Path.DirectorySeparatorChar);string? parent=Path.GetDirectoryName(full);string name=Path.GetFileName(full);
        if(parent is null||name.Length==0||full.Length>4096||full==Path.GetPathRoot(full))throw new ArgumentException("Destino de instalación inválido.");
        PathPolicy.CheckAncestors(full);Directory.CreateDirectory(parent);string prefix=Path.Combine(parent,"."+name+".scout-");
        return new(full,prefix+"transaction.json",prefix+"setup.lock",prefix);
    }
    static FileStream Lock(Paths paths)
    {
        PathPolicy.CheckAncestors(paths.Lock);
        try{return new FileStream(paths.Lock,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None,1,FileOptions.WriteThrough);}
        catch(IOException error){throw new InstallationRecoveryException("Otra preparación utiliza este destino o no se pudo bloquearlo.",error);}
    }
    public async Task<InstallationResult> InstallAsync(InstallationPlan plan,IProgress<InstallationProgress>? progress=null,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(plan);ArgumentNullException.ThrowIfNull(plan.Manifest);token.ThrowIfCancellationRequested();
        var manifest=plan.Manifest.ValidatedCopy();string payload=Path.GetFullPath(plan.PayloadDirectory);PathPolicy.RequireDirectory(payload);
        var paths=Locations(plan.DestinationDirectory);
        if(PathPolicy.Same(payload,paths.Destination)||PathPolicy.IsWithin(payload,paths.Destination)||PathPolicy.IsWithin(paths.Destination,payload))
            throw new InvalidDataException("El paquete y el destino deben estar separados.");
        using var ownership=Lock(paths);
        await RecoverLocked(paths,progress,token).ConfigureAwait(false);
        Report(progress,new(InstallationPhase.Validating,0,manifest.Files.Sum(f=>f.Length),0,manifest.Files.Count));
        ValidatePayload(payload,manifest);
        bool previous=Directory.Exists(paths.Destination);string? previousId=null,previousHash=null;IReadOnlyList<PackageFile>? damaged=null;
        if(File.Exists(paths.Destination))throw new IOException("El destino no es una carpeta.");
        if(previous)
        {
            if(Directory.EnumerateFileSystemEntries(paths.Destination).Any())
            {
                var installed = ReadInstalled(paths.Destination);
                if (installed.State != "committed")
                {
                    throw new InstallationRecoveryException("El destino no tiene un commit confirmado.");
                }
                damaged = await CaptureDamaged(paths.Destination, installed.Manifest, token).ConfigureAwait(false);
                previousId = installed.InstallationId;
                previousHash = HashManifest(installed.Manifest);
            }
        }
        await RequireIdle(paths.Destination,token).ConfigureAwait(false);
        string id=Guid.NewGuid().ToString("N");var journal=new Journal(1,"Scout",id,paths.Destination,paths.Prefix+"stage-"+id,paths.Prefix+"backup-"+id,previous,previousId,HashManifest(manifest),previousHash,"Copying"){PreviousDamaged=damaged};
        if(Directory.Exists(journal.Stage)||Directory.Exists(journal.Backup))throw new IOException("Ya existe una carpeta de transacción inesperada.");
        Save(paths,journal);bool committed=false;
        try
        {
            Directory.CreateDirectory(journal.Stage);await host.OnCheckpointAsync("stage-created",token).ConfigureAwait(false);
            WriteInstalled(journal.Stage,new(1,"Scout",id,"staging",manifest));
            await Copy(payload, journal.Stage, manifest, progress, token).ConfigureAwait(false);
            ValidateTree(journal.Stage, manifest);
            long verifiedBytes = manifest.Files.Sum(f => f.Length);
            Report(progress, new(InstallationPhase.Verifying, verifiedBytes, verifiedBytes, manifest.Files.Count, manifest.Files.Count));
            WriteInstalled(journal.Stage,new(1,"Scout",id,"installed",manifest));
            journal=journal with{State="ReadyToCommit"};Save(paths,journal);await host.OnCheckpointAsync("staged",token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();await RequireIdle(paths.Destination,token).ConfigureAwait(false);
            Report(progress,new(InstallationPhase.Committing,verifiedBytes,verifiedBytes,manifest.Files.Count,manifest.Files.Count));
            if(previous)
            {
                ValidatePrevious(paths.Destination,journal);journal=journal with{State="MovingPrevious"};Save(paths,journal);
                Directory.Move(paths.Destination,journal.Backup);journal=journal with{State="PreviousMoved"};Save(paths,journal);
            }
            await host.OnCheckpointAsync("previous-moved",token).ConfigureAwait(false);token.ThrowIfCancellationRequested();
            journal=journal with{State="Publishing"};Save(paths,journal);
            PathPolicy.CheckAncestors(journal.Stage);PathPolicy.CheckAncestors(paths.Destination);Directory.Move(journal.Stage,paths.Destination);
            journal=journal with{State="Published"};Save(paths,journal);await host.OnCheckpointAsync("published",token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            // Stage and destination live in the same parent directory, so Directory.Move is
            // an atomic metadata rename on the same volume; tree check confirms ownership.
            ValidateTree(paths.Destination, manifest);
            journal=journal with{State="Committed"};Save(paths,journal);committed=true;
            WriteInstalled(paths.Destination,new(1,"Scout",id,"committed",manifest));
            await host.OnCheckpointAsync("committed",CancellationToken.None).ConfigureAwait(false);
            // Retain a recoverable journal if cleanup fails; the installed set is
            // already committed and must never be rolled back for a cosmetic error.
            bool cleanupDeferred=false;
            try{CleanupPrevious(journal);File.Delete(paths.Journal);}catch(IOException){cleanupDeferred=true;}catch(UnauthorizedAccessException){cleanupDeferred=true;}
            Report(progress,new(InstallationPhase.Completed,manifest.Files.Sum(f=>f.Length),manifest.Files.Sum(f=>f.Length),manifest.Files.Count,manifest.Files.Count));
            return new(paths.Destination,manifest.Version,manifest.Files.Count,manifest.Files.Sum(f=>f.Length),previous){CleanupDeferred=cleanupDeferred};
        }
        catch(MetadataWriteConflictException error)
        {
            Save(paths,journal with{State="MetadataConflict"});
            throw new InstallationRecoveryException("Un temporal de metadatos ya existía. Se conservan todas las copias para revisión explícita.",error);
        }
        catch(Exception error)when(!committed)
        {
            try{Report(progress,new(InstallationPhase.RollingBack,0,0,0,0));await RecoverLocked(paths,null,CancellationToken.None).ConfigureAwait(false);}
            catch(Exception recovery){throw new InstallationRecoveryException("La preparación se detuvo. Se conservaron el journal y las copias para recuperar sin borrar datos inesperados.",new AggregateException(error,recovery));}
            throw;
        }
    }
    public async Task<bool> RecoverAsync(string destination,IProgress<InstallationProgress>? progress=null,CancellationToken token=default)
    {token.ThrowIfCancellationRequested();var paths=Locations(destination);using var ownership=Lock(paths);return await RecoverLocked(paths,progress,token).ConfigureAwait(false);}
    /// <summary>Read-only repair check: finishes any interrupted transaction, then
    /// compares every installed file with the committed manifest (presence, length,
    /// SHA-256). Problems are collected instead of stopping at the first one; nothing
    /// is modified. A damaged file can only be restored from a package.</summary>
    public async Task<IReadOnlyList<string>> VerifyInstalledAsync(string destination,IProgress<InstallationProgress>? progress=null,CancellationToken token=default)
    {
        var paths=Locations(destination);using var ownership=Lock(paths);
        await RecoverLocked(paths,progress,token).ConfigureAwait(false);
        var installed=ReadInstalled(paths.Destination);
        if(installed.State!="committed")throw new InstallationRecoveryException("La instalación no tiene un commit confirmado.");
        var problems=new List<string>();long done=0,total=installed.Manifest.Files.Sum(f=>f.Length);int files=0;
        foreach(var file in installed.Manifest.Files)
        {
            token.ThrowIfCancellationRequested();
            string path;
            try{path=PathPolicy.Inside(paths.Destination,file.Path);}
            catch(Exception error) when(error is IOException or UnauthorizedAccessException or ArgumentException){problems.Add(file.Path);continue;}
            try
            {
                if(!File.Exists(path)){problems.Add(file.Path);}
                else
                {
                    using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,128*1024,FileOptions.Asynchronous|FileOptions.SequentialScan);
                    if(stream.Length!=file.Length)problems.Add(file.Path);
                    else if(!Convert.ToHexString(await SHA256.HashDataAsync(stream,token).ConfigureAwait(false)).Equals(file.Sha256,StringComparison.OrdinalIgnoreCase))problems.Add(file.Path);
                }
            }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException){problems.Add(file.Path);}
            done+=file.Length;files++;Report(progress,new(InstallationPhase.Verifying,done,total,files,installed.Manifest.Files.Count,file.Path));
        }
        return problems;
    }
    public async Task UninstallAsync(string destination,string expectedInstallationId,CancellationToken token=default)
    {
        if(!Guid.TryParseExact(expectedInstallationId,"N",out _))throw new ArgumentException("Identidad de instalación inválida.");
        var paths=Locations(destination);using var ownership=Lock(paths);
        await RecoverLocked(paths,null,token).ConfigureAwait(false);
        var installed=ReadInstalled(paths.Destination);
        if(installed.State!="committed"||installed.InstallationId!=expectedInstallationId)
            throw new InstallationRecoveryException("La instalación cambió; vuelve a abrir su desinstalador.");
        await RequireIdle(paths.Destination,token).ConfigureAwait(false);token.ThrowIfCancellationRequested();
        // All remaining files are checked before deleting any. Unknown files,
        // modified binaries and links stop removal. The marker is removed last,
        // allowing a retry after interruption without broad recursive deletion.
        DeleteOwned(paths.Destination,expectedInstallationId,false,verifyRemaining:true);
    }
    public static string InstalledIdentity(string destination)=>ReadInstalled(destination) is {State:"committed"} value
        ?value.InstallationId:throw new InstallationRecoveryException("La instalación no está confirmada.");
    public static async Task<string> CopyUninstallerAsync(string destination,string temporary,CancellationToken token=default)
    {
        var installed=ReadInstalled(destination);
        if(installed.State!="committed")throw new InstallationRecoveryException("La instalación no está confirmada.");
        if(!Path.IsPathFullyQualified(temporary)||PathPolicy.Same(temporary,destination)||PathPolicy.IsWithin(temporary,destination)||PathPolicy.IsWithin(destination,temporary))
            throw new ArgumentException("La copia del desinstalador requiere una carpeta absoluta separada.");
        PathPolicy.CheckAncestors(temporary);
        if(Directory.Exists(temporary)||File.Exists(temporary))throw new IOException("La carpeta temporal ya existe.");
        var files=installed.Manifest.Files.Where(f=>f.Path.StartsWith("uninstall/",StringComparison.OrdinalIgnoreCase)).ToArray();
        if(!files.Any(f=>f.Path.Equals("uninstall/Scout.Setup.exe",StringComparison.OrdinalIgnoreCase)))throw new IOException("Falta el desinstalador administrado.");
        Directory.CreateDirectory(temporary);
        foreach(var file in files)
        {
            token.ThrowIfCancellationRequested();
            string source=PathPolicy.Inside(destination,file.Path),target=PathPolicy.Inside(temporary,file.Path["uninstall/".Length..]);
            PathPolicy.RequireRegularFile(source);Directory.CreateDirectory(Path.GetDirectoryName(target)!);File.Copy(source,target,false);
            using var stream=new FileStream(target,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(stream.Length!=file.Length||!Convert.ToHexString(await SHA256.HashDataAsync(stream,token).ConfigureAwait(false)).Equals(file.Sha256,StringComparison.OrdinalIgnoreCase))
                throw new InstallationRecoveryException("El desinstalador no coincide con su manifiesto; no se ejecutará la copia.");
        }
        return installed.InstallationId;
    }
    async Task RequireIdle(string destination,CancellationToken token)
    {if(await host.IsInstallationInUseAsync(destination,token).ConfigureAwait(false))throw new InstallationBusyException();}
    static string HashManifest(PackageManifest manifest)=>Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(manifest.ValidatedCopy())));
    static void Save(Paths paths,Journal journal)=>DurableFile.WriteJson(paths.Journal,journal);
    static void Report(IProgress<InstallationProgress>? progress,InstallationProgress value)
    {try{progress?.Report(value);}catch{/* Presentation cannot interrupt a durable filesystem transaction. */}}
    static void WriteInstalled(string directory,Installed value)=>DurableFile.WriteJson(Path.Combine(directory,PathPolicy.Marker),value,value.InstallationId);
    static Installed ReadInstalled(string directory)
    {
        PathPolicy.RequireDirectory(directory);string marker=Path.Combine(directory,PathPolicy.Marker);PathPolicy.RequireRegularFile(marker);
        if(new FileInfo(marker).Length>8*1024*1024)throw new InstallationRecoveryException("Marcador de instalación inválido.");
        var result=JsonSerializer.Deserialize<Installed>(File.ReadAllBytes(marker))??throw new InstallationRecoveryException("El destino no es una instalación administrada de Scout.");
        if(result.SchemaVersion!=1||result.Product!="Scout"||!Guid.TryParseExact(result.InstallationId,"N",out _)||result.State is not ("staging" or "installed" or "committed"))throw new InstallationRecoveryException("Marcador de instalación incompatible.");
        return result with{Manifest=result.Manifest.ValidatedCopy()};
    }
    static void ValidatePayload(string root,PackageManifest manifest)
    {
        var expected=manifest.Files.Select(f=>f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);int count=0;
        foreach(string path in PathPolicy.EnumerateFiles(root))
        {
            string relative=Path.GetRelativePath(root,path).Replace('\\','/');if(relative.Equals(PackageManifest.FileName,StringComparison.OrdinalIgnoreCase))continue;
            relative=PathPolicy.Relative(relative);if(!expected.Contains(relative))throw new InvalidDataException("El paquete contiene archivos no declarados: "+relative);count++;
        }
        if(count!=expected.Count)throw new InvalidDataException("El paquete está incompleto.");
    }
    static void ValidateTree(string root,PackageManifest manifest,IReadOnlyList<PackageFile>? damaged=null)
    {
        var expected=manifest.Files.Select(f=>f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);expected.Add(PathPolicy.Marker);int count=0;
        foreach(string path in PathPolicy.EnumerateFiles(root))
        {
            string relative=Path.GetRelativePath(root,path).Replace('\\','/');
            if(!expected.Contains(relative))throw new InstallationRecoveryException("Se encontró un archivo ajeno a la instalación; se conserva: "+relative);count++;
        }
        if(count!=expected.Count-(damaged?.Count(f=>f.Sha256.Length==0)??0))throw new InstallationRecoveryException("La instalación administrada está incompleta.");
    }
    const long LargeFileFlushThresholdBytes = 1024 * 1024;

    static async Task Copy(string payload, string stage, PackageManifest manifest, IProgress<InstallationProgress>? progress, CancellationToken token)
    {
        long done = 0;
        long total = manifest.Files.Sum(f => f.Length);
        int files = 0;
        byte[] buffer = new byte[128 * 1024];
        foreach (var file in manifest.Files)
        {
            token.ThrowIfCancellationRequested();
            string source = PathPolicy.Inside(payload, file.Path);
            string target = PathPolicy.Inside(stage, file.Path);
            PathPolicy.RequireRegularFile(source);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            PathPolicy.CheckAncestors(target);

            using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, buffer.Length, FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (input.Length != file.Length)
            {
                throw new InvalidDataException("Longitud de paquete inesperada: " + file.Path);
            }

            // Stage output uses FileShare.None so the streamed IncrementalHash covers the
            // exact bytes written to disk, removing redundant 1.2 GB post-copy re-reads.
            // Small files skip per-file Flush(true) barriers; commit-boundary metadata
            // journals/markers enforce durability via WriteThrough + Flush(true).
            using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, buffer.Length, FileOptions.Asynchronous | FileOptions.SequentialScan);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long copied = 0;
            int read;
            while ((read = await input.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
            {
                copied = checked(copied + read);
                if (copied > file.Length)
                {
                    throw new InvalidDataException("El paquete cambió durante la copia.");
                }

                hash.AppendData(buffer.AsSpan(0, read));
                await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                done += read;
                Report(progress, new(InstallationPhase.Copying, done, total, files, manifest.Files.Count, file.Path));
            }

            if (copied != file.Length)
            {
                throw new InvalidDataException("Copia incompleta: " + file.Path);
            }

            string actual = Convert.ToHexString(hash.GetHashAndReset());
            if (!actual.Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("SHA-256 incorrecto: " + file.Path);
            }

            if (file.Length >= LargeFileFlushThresholdBytes)
            {
                output.Flush(true);
            }
            else
            {
                await output.FlushAsync(token).ConfigureAwait(false);
            }

            files++;
        }
    }
    static async Task Verify(string root,PackageManifest manifest,IProgress<InstallationProgress>? progress,CancellationToken token)
    {
        long done=0,total=manifest.Files.Sum(f=>f.Length);int files=0;
        foreach(var file in manifest.Files)
        {
            token.ThrowIfCancellationRequested();string path=PathPolicy.Inside(root,file.Path);PathPolicy.RequireRegularFile(path);
            using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,128*1024,FileOptions.Asynchronous|FileOptions.SequentialScan);
            if(stream.Length!=file.Length)throw new InvalidDataException("Longitud verificada incorrecta: "+file.Path);
            string actual=Convert.ToHexString(await SHA256.HashDataAsync(stream,token).ConfigureAwait(false));
            if(!actual.Equals(file.Sha256,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("SHA-256 incorrecto: "+file.Path);
            done+=file.Length;files++;Report(progress,new(InstallationPhase.Verifying,done,total,files,manifest.Files.Count,file.Path));
        }
    }
    /// <summary>What is broken in an installation that is about to be replaced. Files that are not Scout's still stop it.</summary>
    static async Task<IReadOnlyList<PackageFile>?> CaptureDamaged(string root,PackageManifest manifest,CancellationToken token)
    {
        var damaged=new List<PackageFile>();
        foreach(var file in manifest.Files)
        {
            string path=PathPolicy.Inside(root,file.Path);
            if(!File.Exists(path)){damaged.Add(new(file.Path,0,""));continue;}
            using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,128*1024,FileOptions.Asynchronous|FileOptions.SequentialScan);
            string actual=Convert.ToHexString(await SHA256.HashDataAsync(stream,token).ConfigureAwait(false));
            if(!actual.Equals(file.Sha256,StringComparison.OrdinalIgnoreCase))damaged.Add(new(file.Path,stream.Length,actual));
        }
        ValidateTree(root,manifest,damaged);
        return damaged.Count==0?null:damaged;
    }
    static void ValidatePrevious(string root,Journal journal)
    {
        PathPolicy.RequireDirectory(root);
        if(journal.PreviousId is null){if(Directory.EnumerateFileSystemEntries(root).Any())throw new InstallationRecoveryException("El destino vacío fue modificado.");return;}
        var previous=ReadInstalled(root);if(previous.State!="committed"||previous.InstallationId!=journal.PreviousId||HashManifest(previous.Manifest)!=journal.PreviousManifestHash)throw new InstallationRecoveryException("Cambió el dueño de la instalación anterior.");ValidateTree(root,previous.Manifest,journal.PreviousDamaged);
    }
    static void DeleteOwned(string root,string id,bool requireComplete,string? manifestHash=null,bool verifyRemaining=false,IReadOnlyList<PackageFile>? damaged=null)
    {
        if(!Directory.Exists(root))return;
        if(!File.Exists(Path.Combine(root,PathPolicy.Marker)))
        {DeleteEmptyTree(root);return;}
        var installed=ReadInstalled(root);if(installed.InstallationId!=id||manifestHash is not null&&HashManifest(installed.Manifest)!=manifestHash)throw new InstallationRecoveryException("La carpeta no pertenece a esta transacción.");
        if(requireComplete)ValidateTree(root,installed.Manifest);
        else
        {
            var allowed=installed.Manifest.Files.Select(f=>f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);allowed.Add(PathPolicy.Marker);
            foreach(string path in PathPolicy.EnumerateFiles(root))if(!allowed.Contains(Path.GetRelativePath(root,path).Replace('\\','/')))throw new InstallationRecoveryException("La carpeta temporal contiene archivos ajenos; se conserva.");
        }
        if(verifyRemaining)
            foreach(var owned in installed.Manifest.Files)
            {
                var expected=damaged?.FirstOrDefault(f=>f.Path.Equals(owned.Path,StringComparison.OrdinalIgnoreCase)&&f.Sha256.Length>0)??owned;
                string path=PathPolicy.Inside(root,expected.Path);if(!File.Exists(path))continue;
                using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
                if(input.Length!=expected.Length||!Convert.ToHexString(SHA256.HashData(input)).Equals(expected.Sha256,StringComparison.OrdinalIgnoreCase))
                    throw new InstallationRecoveryException("La copia anterior cambió después de su captura; se conserva.");
            }
        foreach(string file in PathPolicy.EnumerateFiles(root).OrderBy(f=>Path.GetFileName(f)==PathPolicy.Marker?1:0).ToArray()){PathPolicy.CheckAncestors(file);File.Delete(file);}
        var directories=new List<string>();var pending=new Stack<string>();pending.Push(root);
        while(pending.TryPop(out var directory)){PathPolicy.CheckAncestors(directory);directories.Add(directory);foreach(string child in Directory.EnumerateDirectories(directory)){PathPolicy.CheckAncestors(child);pending.Push(child);}}
        foreach(string directory in directories.OrderByDescending(d=>d.Length))Directory.Delete(directory);
    }
    static void DeleteEmptyTree(string root)
    {
        if(PathPolicy.EnumerateFiles(root).Any())throw new InstallationRecoveryException("Una carpeta sin marcador contiene archivos; se conserva.");
        var directories=new List<string>();var pending=new Stack<string>();pending.Push(root);
        while(pending.TryPop(out var current))
        {PathPolicy.CheckAncestors(current);directories.Add(current);foreach(string child in Directory.EnumerateDirectories(current)){PathPolicy.CheckAncestors(child);pending.Push(child);}}
        foreach(string directory in directories.OrderByDescending(d=>d.Length))Directory.Delete(directory);
    }
    static void CleanupPrevious(Journal journal)
    {
        if (!Directory.Exists(journal.Backup))
        {
            return;
        }

        PathPolicy.RequireDirectory(journal.Backup);
        if (journal.PreviousId is null)
        {
            DeleteEmptyTree(journal.Backup);
        }
        else
        {
            DeleteOwned(journal.Backup, journal.PreviousId, false, journal.PreviousManifestHash, true, journal.PreviousDamaged);
        }
    }
    static void RemoveInterruptedMarkerWrite(string root,string id)
    {
        if(!Directory.Exists(root))return;
        string temporary=Path.Combine(root,PathPolicy.Marker+".writing-"+id);
        PathPolicy.CheckAncestors(temporary);
        if(File.Exists(temporary))File.Delete(temporary);
    }
    async Task<bool> RecoverLocked(Paths paths,IProgress<InstallationProgress>? progress,CancellationToken token)
    {
        if(!File.Exists(paths.Journal))return false;
        PathPolicy.RequireRegularFile(paths.Journal);if(new FileInfo(paths.Journal).Length>8*1024*1024)throw new InstallationRecoveryException("Journal de preparación inválido.");
        var journal=JsonSerializer.Deserialize<Journal>(File.ReadAllBytes(paths.Journal))??throw new InstallationRecoveryException("Journal vacío.");
        if(journal.State=="MetadataConflict")throw new InstallationRecoveryException("La transacción conserva un conflicto de metadatos; no se elimina nada automáticamente.");
        if(journal.SchemaVersion!=1||journal.Product!="Scout"||!Guid.TryParseExact(journal.Id,"N",out _)||!PathPolicy.Same(journal.Destination,paths.Destination)
            ||journal.Stage!=paths.Prefix+"stage-"+journal.Id||journal.Backup!=paths.Prefix+"backup-"+journal.Id
            ||journal.ManifestHash is not {Length:64}||!journal.ManifestHash.All(Uri.IsHexDigit)
            ||journal.PreviousId is not null&&(journal.PreviousManifestHash is not {Length:64}||!journal.PreviousManifestHash.All(Uri.IsHexDigit))
            ||journal.State is not ("Copying" or "ReadyToCommit" or "MovingPrevious" or "PreviousMoved" or "Publishing" or "Published" or "Committed"))
            throw new InstallationRecoveryException("Journal fuera de su ámbito de propiedad.");
        PathPolicy.CheckAncestors(journal.Stage);PathPolicy.CheckAncestors(journal.Backup);await RequireIdle(paths.Destination,token).ConfigureAwait(false);
        if(Directory.Exists(paths.Destination)&&File.Exists(Path.Combine(paths.Destination,PathPolicy.Marker)))
        {
            var receipt=ReadInstalled(paths.Destination);
            if(receipt.InstallationId==journal.Id&&receipt.State=="committed"&&journal.State!="Committed")
                throw new InstallationRecoveryException("El journal contradice un commit confirmado; no se modifica la instalación.");
        }
        // Only metadata writes whose exact nonce is recorded in this journal
        // are ours. Never wildcard-delete a user-created .writing-* file.
        RemoveInterruptedMarkerWrite(journal.Stage,journal.Id);
        if(Directory.Exists(paths.Destination)&&(journal.State is "Publishing" or "Published" or "Committed"))
        {
            string marker=Path.Combine(paths.Destination,PathPolicy.Marker);
            if(File.Exists(marker)&&ReadInstalled(paths.Destination).InstallationId==journal.Id)RemoveInterruptedMarkerWrite(paths.Destination,journal.Id);
        }
        Report(progress,new(InstallationPhase.Recovering,0,0,0,0));
        if(journal.State=="Committed")
        {
            var current=ReadInstalled(paths.Destination);if(current.InstallationId!=journal.Id||HashManifest(current.Manifest)!=journal.ManifestHash)throw new InstallationRecoveryException("No coincide la instalación confirmada.");
            ValidateTree(paths.Destination,current.Manifest);await Verify(paths.Destination,current.Manifest,null,token).ConfigureAwait(false);
            WriteInstalled(paths.Destination,current with{State="committed"});
            CleanupPrevious(journal);
        }
        else
        {
            if(Directory.Exists(paths.Destination))
            {
                bool isNew=File.Exists(Path.Combine(paths.Destination,PathPolicy.Marker))&&ReadInstalled(paths.Destination).InstallationId==journal.Id;
                if(isNew)
                {
                    if (ReadInstalled(paths.Destination).State == "committed")
                    {
                        throw new InstallationRecoveryException("El journal contradice un commit confirmado; no se elimina la instalación.");
                    }

                    // A prior interrupted rollback may have already removed some owned
                    // files before reaching the marker; requireComplete: false still
                    // rejects any unknown files while allowing partial cleanup to resume.
                    DeleteOwned(paths.Destination, journal.Id, requireComplete: false, journal.ManifestHash);
                }
                else if(journal.PreviousExisted)ValidatePrevious(paths.Destination,journal);
                else throw new InstallationRecoveryException("Apareció un destino ajeno; no se elimina.");
            }
            if(Directory.Exists(journal.Backup))
            {
                if(Directory.Exists(paths.Destination))throw new InstallationRecoveryException("Hay dos conjuntos anteriores; se requiere revisión.");
                ValidatePrevious(journal.Backup,journal);Directory.Move(journal.Backup,paths.Destination);
            }
            else if(journal.PreviousExisted&&!Directory.Exists(paths.Destination))throw new InstallationRecoveryException("Falta la instalación anterior para revertir.");
        }
        if(Directory.Exists(journal.Stage))DeleteOwned(journal.Stage,journal.Id,false,journal.ManifestHash);
        File.Delete(paths.Journal);return true;
    }
}
