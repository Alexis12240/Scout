using System.Diagnostics;
using System.IO;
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
            E("RegistrationInfo",E("Source",ScoutKeyBridgeProtocol.Source),E("Description","Scout: captura del atajo con ventanas administrativas. Sólo se inicia a petición de Scout; no ejecuta búsquedas ni comandos.")),
            E("Triggers"),E("Principals",E("Principal",new XAttribute("id","ScoutUser"),E("UserId",ScoutKeyBridgeProtocol.Sid),E("LogonType","InteractiveToken"),E("RunLevel","HighestAvailable"))),
            E("Settings",E("MultipleInstancesPolicy","IgnoreNew"),E("DisallowStartIfOnBatteries","false"),E("StopIfGoingOnBatteries","false"),E("AllowStartOnDemand","true"),E("ExecutionTimeLimit","PT0S"),E("Priority","5")),
            E("Actions",new XAttribute("Context","ScoutUser"),E("Exec",E("Command",ScoutKeyBridgeProtocol.Launcher),E("WorkingDirectory",ScoutKeyBridgeProtocol.DirectoryPath))))).ToString();
    }
    static void NoLinks(string path)
    {
        for(var current=new DirectoryInfo(path);current is not null;current=current.Parent)
            if(current.Exists&&(current.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("El auxiliar requiere una carpeta protegida sin enlaces.");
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
    internal static int Install()
    {
        Program.RequireAdministrator();
        string client=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","Scout","Scout.exe");
        if(!File.Exists(client)||!File.Exists(Path.Combine(Path.GetDirectoryName(client)!,".scout-installation.json")))throw new IOException("No se encuentra la instalación de Scout del usuario actual.");
        var manifest=JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"bridge-files.json")))??throw new InvalidDataException();
        if(!manifest.ContainsKey("Scout.KeyBridge.Launch.exe")||!manifest.ContainsKey("Scout.KeyBridge.exe"))throw new InvalidDataException("Falta el lanzador protegido del auxiliar.");
        if(manifest.Keys.Any(path=>Path.IsPathFullyQualified(path)||path.Contains("..",StringComparison.Ordinal)))throw new InvalidDataException("Ruta de paquete inválida.");
        if(File.Exists(Path.Combine(ScoutKeyBridgeProtocol.DirectoryPath,"owner.json"))&&manifest.Any(item=>!File.Exists(Path.Combine(ScoutKeyBridgeProtocol.DirectoryPath,item.Key))||Hash(Path.Combine(ScoutKeyBridgeProtocol.DirectoryPath,item.Key))!=item.Value))
            throw new IOException("Ya existe otra versión del auxiliar. Se conserva hasta preparar una transición verificada.");
        if(Directory.Exists(ScoutKeyBridgeProtocol.DirectoryPath)&&!File.Exists(Path.Combine(ScoutKeyBridgeProtocol.DirectoryPath,"owner.json"))&&Directory.EnumerateFileSystemEntries(ScoutKeyBridgeProtocol.DirectoryPath).Any())throw new IOException("La carpeta del auxiliar contiene archivos ajenos.");
        dynamic service=Scheduler();dynamic folder=service.GetFolder(@"\");dynamic? previous=Existing(folder);
        if(previous is not null&&!Owned((string)previous.Xml))throw new IOException("Existe una tarea ajena con ese nombre.");
        if(previous is not null){previous.Stop(0);Thread.Sleep(1000);}
        string parent=Path.GetDirectoryName(ScoutKeyBridgeProtocol.DirectoryPath)!;NoLinks(ScoutKeyBridgeProtocol.DirectoryPath);
        Directory.CreateDirectory(parent);Protect(parent);Directory.CreateDirectory(ScoutKeyBridgeProtocol.DirectoryPath);Protect(ScoutKeyBridgeProtocol.DirectoryPath);
        foreach(var item in manifest)
        {
            if(Path.IsPathFullyQualified(item.Key)||item.Key.Contains("..",StringComparison.Ordinal))throw new InvalidDataException("Ruta de paquete inválida.");
            string source=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,item.Key)),target=Path.GetFullPath(Path.Combine(ScoutKeyBridgeProtocol.DirectoryPath,item.Key));
            if(!source.StartsWith(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)||!target.StartsWith(ScoutKeyBridgeProtocol.DirectoryPath+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException();
            if((File.GetAttributes(source)&FileAttributes.ReparsePoint)!=0||Hash(source)!=item.Value)throw new IOException("El paquete cambió: "+item.Key);
            NoLinks(Path.GetDirectoryName(target)!);Directory.CreateDirectory(Path.GetDirectoryName(target)!);File.Copy(source,target,true);ProtectFile(target);
            if(Hash(target)!=item.Value)throw new IOException("El auxiliar copiado no coincide: "+item.Key);
        }
        File.WriteAllText(Path.Combine(ScoutKeyBridgeProtocol.DirectoryPath,"owner.json"),JsonSerializer.Serialize(new Program.Configuration(ScoutKeyBridgeProtocol.Sid,client)));
        File.WriteAllText(Path.Combine(ScoutKeyBridgeProtocol.DirectoryPath,"bridge-files.json"),JsonSerializer.Serialize(manifest));
        ProtectFile(Path.Combine(ScoutKeyBridgeProtocol.DirectoryPath,"owner.json"));ProtectFile(Path.Combine(ScoutKeyBridgeProtocol.DirectoryPath,"bridge-files.json"));
        dynamic task=folder.RegisterTask(ScoutKeyBridgeProtocol.TaskName,TaskXml(),6,ScoutKeyBridgeProtocol.Sid,null,3,TaskSecurity);
        string registeredSecurity=(string)task.GetSecurityDescriptor(7);
        if(!Owned((string)task.Xml)||!ProtectedTask(registeredSecurity)){task.Stop(0);folder.DeleteTask(ScoutKeyBridgeProtocol.TaskName,0);throw new UnauthorizedAccessException("No se pudo proteger la tarea del auxiliar.");}
        using(var registration=Registry.CurrentUser.CreateSubKey(Entry))
        {
            registration.SetValue("DisplayName","Scout — atajo en ventanas administrativas");registration.SetValue("Publisher","Scout");registration.SetValue("DisplayVersion","0.13.6");
            registration.SetValue("InstallLocation",ScoutKeyBridgeProtocol.DirectoryPath);registration.SetValue("UninstallString","\""+ScoutKeyBridgeProtocol.Executable+"\" --remove");
            registration.SetValue("NoModify",1);registration.SetValue("NoRepair",1);
        }
        File.WriteAllText(Path.Combine(ScoutKeyBridgeProtocol.DirectoryPath,"installation-receipt.json"),JsonSerializer.Serialize(new{Version="0.13.6",User=ScoutKeyBridgeProtocol.Sid,Client=client,Task=ScoutKeyBridgeProtocol.TaskName,Files=manifest.Count,TaskSecurity=registeredSecurity,NoLogonTrigger=true,Verified=true}));
        ProtectFile(Path.Combine(ScoutKeyBridgeProtocol.DirectoryPath,"installation-receipt.json"));
        return 0;
    }
    internal static int Remove()
    {
        Program.RequireAdministrator();dynamic service=Scheduler();dynamic folder=service.GetFolder(@"\");dynamic? task=Existing(folder);
        if(task is not null){if(!Owned((string)task.Xml))throw new IOException("No se retira una tarea ajena.");task.Stop(0);folder.DeleteTask(ScoutKeyBridgeProtocol.TaskName,0);}
        Registry.CurrentUser.DeleteSubKey(Entry,false);
        // Protected binaries remain recoverable. No profile, index or model is touched.
        return 0;
    }
}
