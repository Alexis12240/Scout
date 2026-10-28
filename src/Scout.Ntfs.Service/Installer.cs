using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using Scout.Core;

namespace Scout.Ntfs.Service;

internal static class Installer
{
    static string Destination(string sid)=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Scout NTFS",NtfsBrokerProtocol.Name(sid));
    static void Admin()
    {using var identity=WindowsIdentity.GetCurrent();if(!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))throw new UnauthorizedAccessException("Se requiere UAC para instalar o retirar el auxiliar.");}
    static int Sc(params string[] args)
    {
        var start=new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"sc.exe")){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(var arg in args)start.ArgumentList.Add(arg);
        using var process=Process.Start(start)!;var stdout=process.StandardOutput.ReadToEndAsync();var stderr=process.StandardError.ReadToEndAsync();
        if(!process.WaitForExit(20000)){process.Kill(true);throw new TimeoutException("SCM timeout.");}
        Task.WhenAll(stdout,stderr).GetAwaiter().GetResult();return process.ExitCode;
    }
    static void Stop(string name)
    {
        _=Sc("stop",name);var watch=Stopwatch.StartNew();
        while(NtfsBrokerClient.ServiceProcess(name,false)!=0&&watch.Elapsed<TimeSpan.FromSeconds(15))Thread.Sleep(100);
        if(NtfsBrokerClient.ServiceProcess(name,false)!=0)throw new IOException("El auxiliar sigue ocupado; no se sobrescribirá.");
    }
    static void Protect(string directory,string sid)
    {
        var info=new DirectoryInfo(directory);var acl=new DirectorySecurity();acl.SetAccessRuleProtection(true,false);
        foreach(var owner in new[]{new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null),new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid,null)})
            acl.AddAccessRule(new(owner,FileSystemRights.FullControl,InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
        acl.AddAccessRule(new(new SecurityIdentifier(sid),FileSystemRights.ReadAndExecute,InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
        info.SetAccessControl(acl);
    }
    static void ValidateTree(string directory)
    {
        for(var current=new DirectoryInfo(directory);current is not null;current=current.Parent)
            if(current.Exists&&(current.Attributes&FileAttributes.ReparsePoint)!=0)throw new UnauthorizedAccessException("No se instala a través de enlaces.");
    }
    public static int Install(string sid)
    {
        Admin();string name=NtfsBrokerProtocol.Name(sid),destination=Destination(sid),parent=Path.GetDirectoryName(destination)!;
        ValidateTree(destination);Directory.CreateDirectory(parent);Protect(parent,sid);Directory.CreateDirectory(destination);Protect(destination,sid);Stop(name);
        // A dedicated protected directory is the only executable source used by SCM.
        foreach(var file in Directory.EnumerateFiles(AppContext.BaseDirectory,"*",SearchOption.AllDirectories))
        {
            if((File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0)throw new UnauthorizedAccessException();
            string relative=Path.GetRelativePath(AppContext.BaseDirectory,file),target=Path.Combine(destination,relative);ValidateTree(Path.GetDirectoryName(target)!);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);File.Copy(file,target,true);
        }
        File.WriteAllText(Path.Combine(destination,"owner.sid"),sid);
        string binary="\""+Path.Combine(destination,"Scout.Ntfs.Service.exe")+"\"";
        int created=Sc("create",name,"binPath=",binary,"start=","auto","DisplayName=","Scout — metadatos NTFS");
        if(created==1073){int changed=Sc("config",name,"binPath=",binary,"start=","auto");if(changed!=0)throw new IOException("SCM config: "+changed);}
        else if(created!=0)throw new IOException("SCM create: "+created);
        // The owner may query/start its own component, never reconfigure or stop it.
        int secured=Sc("sdset",name,"D:(A;;GA;;;SY)(A;;GA;;;BA)(A;;LCRP;;;"+new SecurityIdentifier(sid).Value+")");
        if(secured!=0)throw new IOException("SCM security: "+secured);
        int recovery=Sc("failure",name,"reset=","86400","actions=","restart/60000/restart/120000/restart/300000");
        if(recovery!=0)throw new IOException("SCM recovery: "+recovery);
        int failureFlag=Sc("failureflag",name,"1");if(failureFlag!=0)throw new IOException("SCM failure policy: "+failureFlag);
        _=Sc("description",name,"Proveedor de metadatos NTFS de solo lectura para Scout. No modifica el journal ni eleva la interfaz.");
        int started=Sc("start",name);if(started is not (0 or 1056))throw new IOException("SCM start: "+started);
        var watch=Stopwatch.StartNew();while(NtfsBrokerClient.ServiceProcess(name)==0&&watch.Elapsed<TimeSpan.FromSeconds(15))Thread.Sleep(100);
        return NtfsBrokerClient.ServiceProcess(name)!=0?0:1;
    }
    public static int Remove(string sid)
    {
        Admin();string name=NtfsBrokerProtocol.Name(sid);Stop(name);int result=Sc("delete",name);
        // Leave the protected payload recoverable; no indices, models or user files are deleted.
        return result is 0 or 1060?0:result;
    }
}
