using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Win32;
using Scout.Shell;
namespace Scout.KeyBridge;

internal static class Installer
{
    internal static string ProductVersion()
    {
        string? info=typeof(Installer).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if(!string.IsNullOrWhiteSpace(info))return info.Split('+')[0];
        return typeof(Installer).Assembly.GetName().Version?.ToString()??"0.14.0";
    }
    static readonly XNamespace Ns="http://schemas.microsoft.com/windows/2004/02/mit/task";
    static string Entry=>@"Software\Microsoft\Windows\CurrentVersion\Uninstall\Scout.Keyboard."+ScoutKeyBridgeProtocol.Scope(ScoutKeyBridgeProtocol.Sid);
    static dynamic Scheduler(){var type=Type.GetTypeFromProgID("Schedule.Service",true)!;dynamic service=Activator.CreateInstance(type)!;service.Connect();return service;}
    static dynamic? Existing(dynamic folder)
    {
        try{return folder.GetTask(ScoutKeyBridgeProtocol.TaskName);}
        catch(FileNotFoundException){return null;}
        catch(System.Runtime.InteropServices.COMException error)when(error.HResult==unchecked((int)0x80070002)){return null;}
    }
    internal static bool Owned(string xml)
    {
        using var reader=System.Xml.XmlReader.Create(new StringReader(xml),new System.Xml.XmlReaderSettings{DtdProcessing=System.Xml.DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=131072});
        var root=XDocument.Load(reader).Root;
        string? user=root?.Element(Ns+"Principals")?.Element(Ns+"Principal")?.Element(Ns+"UserId")?.Value;
        using var current=WindowsIdentity.GetCurrent();
        return root?.Element(Ns+"RegistrationInfo")?.Element(Ns+"Source")?.Value==ScoutKeyBridgeProtocol.Source
            &&(user==ScoutKeyBridgeProtocol.Sid||string.Equals(user,current.Name,StringComparison.OrdinalIgnoreCase))
            &&root.Element(Ns+"Actions")?.Elements().Count()==1
            &&root.Element(Ns+"Actions")?.Element(Ns+"Exec")?.Element(Ns+"Command")?.Value==ScoutKeyBridgeProtocol.Launcher
            &&string.IsNullOrEmpty(root.Element(Ns+"Actions")?.Element(Ns+"Exec")?.Element(Ns+"Arguments")?.Value);
    }
    internal static string TaskSecurity=>"O:BAG:BAD:P(A;;GA;;;SY)(A;;GA;;;BA)(A;;GRGX;;;"+ScoutKeyBridgeProtocol.Sid+")";
    internal static bool ProtectedTask(string sddl)
    {
        var security=new RawSecurityDescriptor(sddl);
        if(security.Owner!=new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid,null)||security.DiscretionaryAcl is null)return false;
        foreach(var entry in security.DiscretionaryAcl)
        {
            if(entry is not CommonAce ace||ace.AceQualifier!=AceQualifier.AccessAllowed)continue;
            if(ace.SecurityIdentifier.IsWellKnown(WellKnownSidType.LocalSystemSid)||ace.SecurityIdentifier.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid))continue;
            if(ace.SecurityIdentifier.Value!=ScoutKeyBridgeProtocol.Sid||((uint)ace.AccessMask&0x500D0116u)!=0)return false;
        }
        return true;
    }
    internal static string TaskXml()
    {
        XElement E(string name,params object[] content)=>new(Ns+name,content);
        return new XDocument(E("Task",new XAttribute("version","1.2"),
            E("RegistrationInfo",E("Source",ScoutKeyBridgeProtocol.Source),E("Description",Scout.Core.ScoutLocalization.Text(Scout.Core.UiStrings.KeyBridgeTaskDescription,Scout.Core.ScoutLocalization.SystemLanguage()))),
            E("Triggers"),E("Principals",E("Principal",new XAttribute("id","ScoutUser"),E("UserId",ScoutKeyBridgeProtocol.Sid),E("LogonType","InteractiveToken"),E("RunLevel","HighestAvailable"))),
            E("Settings",E("MultipleInstancesPolicy","IgnoreNew"),E("DisallowStartIfOnBatteries","false"),E("StopIfGoingOnBatteries","false"),E("AllowStartOnDemand","true"),E("ExecutionTimeLimit","PT0S"),E("Priority","5")),
            E("Actions",new XAttribute("Context","ScoutUser"),E("Exec",E("Command",ScoutKeyBridgeProtocol.Launcher),E("WorkingDirectory",ScoutKeyBridgeProtocol.DirectoryPath))))).ToString();
    }
    static void NoLinks(string path)
    {
        for(var current=new DirectoryInfo(path);current is not null;current=current.Parent)
            {
                try{if((File.GetAttributes(current.FullName)&FileAttributes.ReparsePoint)!=0)throw new IOException("El auxiliar requiere una carpeta protegida sin enlaces.");}
                catch(FileNotFoundException){}catch(DirectoryNotFoundException){}
            }
    }
    static void Protect(string path)
    {
        var acl=new DirectorySecurity();acl.SetAccessRuleProtection(true,false);
        var administrators=new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid,null);acl.SetOwner(administrators);
        foreach(var sid in new[]{new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null),administrators})
            acl.AddAccessRule(new(sid,FileSystemRights.FullControl,InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
        acl.AddAccessRule(new(new SecurityIdentifier(ScoutKeyBridgeProtocol.Sid),FileSystemRights.ReadAndExecute,InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
        new DirectoryInfo(path).SetAccessControl(acl);
    }
    static string Hash(string path){using var stream=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(stream));}
    static void ProtectFile(string path)
    {
        var acl=new FileSecurity();acl.SetAccessRuleProtection(true,false);var administrators=new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid,null);acl.SetOwner(administrators);
        foreach(var sid in new[]{new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null),administrators})acl.AddAccessRule(new(sid,FileSystemRights.FullControl,AccessControlType.Allow));
        acl.AddAccessRule(new(new SecurityIdentifier(ScoutKeyBridgeProtocol.Sid),FileSystemRights.ReadAndExecute,AccessControlType.Allow));new FileInfo(path).SetAccessControl(acl);
    }
    internal static string PackagePath(string root,string relative)
    {
        if(string.IsNullOrWhiteSpace(relative)||Path.IsPathFullyQualified(relative)||relative.Contains(":",StringComparison.Ordinal)||relative.Split('\\','/').Any(p=>p is ".." or "." or ""))throw new InvalidDataException("Ruta de paquete inválida.");
        string full=Path.GetFullPath(Path.Combine(root,relative));
        if(!full.StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root))+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Ruta fuera del paquete.");
        return full;
    }
    static Dictionary<string,string> ReadManifest(string root)
    {
        var manifest=JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllText(Path.Combine(root,"bridge-files.json")))??throw new InvalidDataException();
        if(manifest.Count is <2 or >2000||!manifest.ContainsKey("Scout.KeyBridge.Launch.exe")||!manifest.ContainsKey("Scout.KeyBridge.exe"))throw new InvalidDataException("Paquete del auxiliar incompleto.");
        foreach(var item in manifest)
        {
            string file=PackagePath(root,item.Key);NoLinks(file);
            if(item.Value.Length!=64||!item.Value.All(Uri.IsHexDigit)||Hash(file)!=item.Value)throw new IOException("El paquete cambió: "+item.Key);
        }
        return manifest;
    }
    /// <summary>
    /// After a successful install, removes earlier backups (<c>.previous-*</c>) and failed
    /// stages (<c>.failed-*</c>) of <paramref name="destination"/> whose owner.json names this
    /// user. Kept: <paramref name="keep"/>, the backup this install made (the rollback copy);
    /// without one, the newest existing backup. A folder without a matching owner, another
    /// scope's folder or one that cannot be removed is left alone (the next install retries).
    /// </summary>
    /// <returns>Folders removed.</returns>
    internal static IReadOnlyList<string> PruneBackups(string destination,string? keep,string sid)
    {
        string target=Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        string parent=Path.GetDirectoryName(target)!,name=Path.GetFileName(target);
        bool Owned(string directory)
        {
            try{return JsonSerializer.Deserialize<Program.Configuration>(File.ReadAllText(Path.Combine(directory,"owner.json")))?.Sid==sid;}
            catch(Exception error) when(error is IOException or UnauthorizedAccessException or JsonException){return false;}
        }
        var candidates=Directory.EnumerateDirectories(parent)
            .Where(directory=>Path.GetFileName(directory) is var folder&&(folder.StartsWith(name+".previous-",StringComparison.OrdinalIgnoreCase)||folder.StartsWith(name+".failed-",StringComparison.OrdinalIgnoreCase)))
            .Where(Owned).ToList();
        string? retained=keep is null?null:Path.TrimEndingDirectorySeparator(Path.GetFullPath(keep));
        if(retained is null||!candidates.Contains(retained,StringComparer.OrdinalIgnoreCase))
            retained=candidates.Where(directory=>Path.GetFileName(directory).StartsWith(name+".previous-",StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(Directory.GetLastWriteTimeUtc).FirstOrDefault();
        var removed=new List<string>();
        foreach(string directory in candidates.Where(directory=>!string.Equals(directory,retained,StringComparison.OrdinalIgnoreCase)))
        {
            try{NoLinks(directory);Directory.Delete(directory,true);removed.Add(directory);}
            catch(Exception error) when(error is IOException or UnauthorizedAccessException){}
        }
        return removed;
    }
    // Backups and failed stages stay within the protected product parent.
    // Never delete an old helper while replacing it; PruneBackups runs only after success.
    static string Sibling(string suffix)
    {
        string parent=Path.GetDirectoryName(ScoutKeyBridgeProtocol.DirectoryPath)!;
        string path=Path.GetFullPath(ScoutKeyBridgeProtocol.DirectoryPath+suffix+Guid.NewGuid().ToString("N"));
        if(Path.GetDirectoryName(path)!=Path.GetFullPath(parent))throw new InvalidDataException();NoLinks(path);return path;
    }
    // The task ends as soon as its launcher does. The helper goes on while Scout is open and keeps
    // its own files in use, so it is closed here: only the one of this protected folder.
    static bool CloseHelper()=>Helpers(process=>{process.Kill();return process.WaitForExit(5000);});
    static bool HelperOpen(){bool open=false;Helpers(_=>open=true);return open;}
    static bool Helpers(Func<Process,bool> each)
    {
        foreach(var process in Process.GetProcessesByName("Scout.KeyBridge"))using(process)
        {
            try
            {
                if(process.Id==Environment.ProcessId||!string.Equals(process.MainModule?.FileName,ScoutKeyBridgeProtocol.Executable,StringComparison.OrdinalIgnoreCase))continue;
                if(!each(process))return false;
            }
            catch(InvalidOperationException){}
            catch(System.ComponentModel.Win32Exception){return false;}
        }
        return true;
    }
    /// <summary>An installed Scout, or a preview build downloaded to try it.</summary>
    internal static bool RecognizedClient(string client)
    {
        string? folder=Path.GetDirectoryName(client);
        return folder is not null&&File.Exists(client)&&(File.Exists(Path.Combine(folder,".scout-installation.json"))||File.Exists(Path.Combine(folder,"scout-preview.json")));
    }
    internal static bool OwnedBy(Program.Configuration? owner,string sid)=>owner is not null&&owner.Sid==sid&&!string.IsNullOrWhiteSpace(owner.Client);
    internal static int Install(string? requestedClient=null)
    {
        Program.RequireAdministrator();
        string client=requestedClient is null?Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","Scout","Scout.exe"):Path.GetFullPath(requestedClient),destination=ScoutKeyBridgeProtocol.DirectoryPath;
        if(requestedClient is not null&&(!Path.IsPathFullyQualified(requestedClient)||!string.Equals(Path.GetFileName(client),"Scout.exe",StringComparison.OrdinalIgnoreCase)))throw new InvalidDataException("Cliente Scout no valido.");
        NoLinks(client);
        if(!RecognizedClient(client))throw new IOException("No se encuentra la instalación de Scout del usuario actual.");
        // Validate every incoming byte before stopping the installed helper.
        var manifest=ReadManifest(AppContext.BaseDirectory);NoLinks(destination);
        dynamic service=Scheduler();dynamic folder=service.GetFolder(@"\");dynamic? previous=Existing(folder);
        string? previousXml=previous is null?null:(string)previous.Xml,previousSecurity=previous is null?null:(string)previous.GetSecurityDescriptor(7);
        if(previous is not null&&(!Owned(previousXml!)||!ProtectedTask(previousSecurity!)))throw new IOException("La tarea existente no pertenece al auxiliar protegido.");
        bool installed=File.Exists(Path.Combine(destination,"owner.json"));
        if(previous is not null&&!installed)throw new IOException("La tarea existente no tiene un paquete verificable; se conserva.");
        using var oldRegistration=Registry.CurrentUser.OpenSubKey(Entry);
        var registryBefore=oldRegistration?.GetValueNames().ToDictionary(name=>name,name=>(Value:oldRegistration.GetValue(name),Kind:oldRegistration.GetValueKind(name)));
        if(Directory.Exists(destination)&&!installed&&Directory.EnumerateFileSystemEntries(destination).Any())throw new IOException("La carpeta contiene archivos ajenos.");
        if(installed)
        {
            var owner=JsonSerializer.Deserialize<Program.Configuration>(File.ReadAllText(Path.Combine(destination,"owner.json")));
            // Same user, another copy of Scout: the helper serves one copy at a time and moves to
            // the one that asked, always behind the administrator prompt. Another user is refused.
            if(!OwnedBy(owner,ScoutKeyBridgeProtocol.Sid))throw new IOException("Propietario del auxiliar no válido.");
            var old=ReadManifest(destination);
            // Reject unexpected data instead of moving another product's files.
            var allowed=old.Keys.Select(p=>PackagePath(destination,p)).Concat(new[]{"owner.json","bridge-files.json","installation-receipt.json"}.Select(p=>Path.Combine(destination,p))).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var dirs=new Queue<string>();dirs.Enqueue(destination);
            while(dirs.TryDequeue(out var dir))foreach(var entry in Directory.EnumerateFileSystemEntries(dir))
            {
                NoLinks(entry);if(Directory.Exists(entry))dirs.Enqueue(entry);else if(!allowed.Contains(entry))throw new IOException("Archivo ajeno en el auxiliar: "+Path.GetFileName(entry));
            }
        }
        // Reinstalling from the protected folder itself has nothing to copy.
        if(installed&&string.Equals(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory),Path.TrimEndingDirectorySeparator(destination),StringComparison.OrdinalIgnoreCase))return 0;
        bool wasRunning=previous is not null&&((int)previous.State==4||HelperOpen());
        if(previous is not null)
        {
            // An open Scout asks for its helper again as soon as it loses it: not while it is being replaced.
            previous.Enabled=false;previous.Stop(0);var watch=Stopwatch.StartNew();
            while((int)previous.State==4&&watch.Elapsed<TimeSpan.FromSeconds(5))Thread.Sleep(50);
            if((int)previous.State==4||!CloseHelper()){previous.Enabled=true;throw new IOException("El auxiliar anterior no terminó; se conserva.");}
        }
        string? backup=null;bool registered=false,registryTouched=false;
        try
        {
            string parent=Path.GetDirectoryName(destination)!;Directory.CreateDirectory(parent);Protect(parent);
            if(installed){backup=Sibling(".previous-");Directory.Move(destination,backup);}
            Directory.CreateDirectory(destination);Protect(destination);
            foreach(var item in manifest)
            {
                string source=PackagePath(AppContext.BaseDirectory,item.Key),target=PackagePath(destination,item.Key);NoLinks(source);NoLinks(target);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);File.Copy(source,target,false);ProtectFile(target);
                if(Hash(target)!=item.Value)throw new IOException("El auxiliar copiado no coincide: "+item.Key);
            }
            File.WriteAllText(Path.Combine(destination,"owner.json"),JsonSerializer.Serialize(new Program.Configuration(ScoutKeyBridgeProtocol.Sid,client)));
            File.WriteAllText(Path.Combine(destination,"bridge-files.json"),JsonSerializer.Serialize(manifest));
            ProtectFile(Path.Combine(destination,"owner.json"));ProtectFile(Path.Combine(destination,"bridge-files.json"));
            dynamic task=folder.RegisterTask(ScoutKeyBridgeProtocol.TaskName,TaskXml(),6,ScoutKeyBridgeProtocol.Sid,null,3,TaskSecurity);registered=true;
            string security=(string)task.GetSecurityDescriptor(7);
            if(!Owned((string)task.Xml)||!ProtectedTask(security))throw new UnauthorizedAccessException("No se pudo proteger la tarea del auxiliar.");
            string version=ProductVersion();
            File.WriteAllText(Path.Combine(destination,"installation-receipt.json"),JsonSerializer.Serialize(new{Version=version,User=ScoutKeyBridgeProtocol.Sid,Client=client,Task=ScoutKeyBridgeProtocol.TaskName,Files=manifest.Count,TaskSecurity=security,NoLogonTrigger=true,Verified=true,PreviousDirectory=backup}));
            ProtectFile(Path.Combine(destination,"installation-receipt.json"));
            registryTouched=true;using var registration=Registry.CurrentUser.CreateSubKey(Entry);
            registration.SetValue("DisplayName","Scout — atajo en ventanas administrativas");registration.SetValue("Publisher","Scout");registration.SetValue("DisplayVersion",version);
            registration.SetValue("InstallLocation",destination);registration.SetValue("UninstallString","\""+ScoutKeyBridgeProtocol.Executable+"\" --remove");registration.SetValue("NoModify",1);registration.SetValue("NoRepair",1);
            registration.SetValue("SystemComponent",1,RegistryValueKind.DWord);registration.SetValue("ParentKeyName","Scout");registration.SetValue("ParentDisplayName","Scout");
            // The install is complete: keep this run's backup as the rollback copy, retire older ones.
            // Never let retention undo a completed install through the rollback below.
            try{PruneBackups(destination,backup,ScoutKeyBridgeProtocol.Sid);}
            catch(Exception error) when(error is IOException or UnauthorizedAccessException or InvalidDataException){}
            return 0;
        }
        catch
        {
            if(registered){try{folder.GetTask(ScoutKeyBridgeProtocol.TaskName).Stop(0);}catch{}}
            if(backup is not null&&Directory.Exists(backup))
            {
                if(Directory.Exists(destination))Directory.Move(destination,Sibling(".failed-"));
                Directory.Move(backup,destination);
            }
            if(previousXml is not null){dynamic restored=folder.RegisterTask(ScoutKeyBridgeProtocol.TaskName,previousXml,6,ScoutKeyBridgeProtocol.Sid,null,3,previousSecurity);if(wasRunning)restored.Run(null);}
            else if(registered)folder.DeleteTask(ScoutKeyBridgeProtocol.TaskName,0);
            if(registryBefore is null&&registryTouched)Registry.CurrentUser.DeleteSubKey(Entry,false);
            if(registryBefore is not null){using var restoredRegistration=Registry.CurrentUser.CreateSubKey(Entry);foreach(string name in restoredRegistration.GetValueNames())restoredRegistration.DeleteValue(name,false);foreach(var value in registryBefore)if(value.Value.Value is not null)restoredRegistration.SetValue(value.Key,value.Value.Value,value.Value.Kind);}
            throw;
        }
    }
    internal static int Remove()
    {
        Program.RequireAdministrator();dynamic service=Scheduler();dynamic folder=service.GetFolder(@"\");dynamic? task=Existing(folder);
        if(task is not null){if(!Owned((string)task.Xml))throw new IOException("No se retira una tarea ajena.");task.Stop(0);folder.DeleteTask(ScoutKeyBridgeProtocol.TaskName,0);}
        CloseHelper();
        Registry.CurrentUser.DeleteSubKey(Entry,false);
        // Protected binaries remain recoverable. No profile, index or model is touched.
        return 0;
    }
}
