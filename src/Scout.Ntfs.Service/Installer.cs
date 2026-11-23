using System.Security.AccessControl;
using System.Security.Principal;
using Scout.Core;

namespace Scout.Ntfs.Service;

/// <summary>
/// Elevated preparation of the per-user NTFS service. Runs from the user's Scout
/// installation (&lt;install&gt;\ntfs-service) after UAC; publishes a verified copy into
/// %ProgramFiles%\Scout NTFS\&lt;name&gt;\payload-&lt;id&gt; and points SCM at it.
/// Logic lives in <see cref="ServicePayload"/> and <see cref="ServiceRegistration"/>;
/// this class only applies the ACL and SCM effects.
/// </summary>
internal static class Installer
{
    static string ProductRoot()=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Scout NTFS");

    static void RequireAdministrator()
    {
        using var identity=WindowsIdentity.GetCurrent();
        if(!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            throw new UnauthorizedAccessException("Se requiere UAC para instalar o retirar el auxiliar.");
    }

    static void Protect(string directory,string sid)
    {
        var info=new DirectoryInfo(directory);var acl=new DirectorySecurity();acl.SetAccessRuleProtection(true,false);
        foreach(var owner in new[]{new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null),new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid,null)})
            acl.AddAccessRule(new(owner,FileSystemRights.FullControl,InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
        acl.AddAccessRule(new(new SecurityIdentifier(sid),FileSystemRights.ReadAndExecute,InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
        info.SetAccessControl(acl);
    }

    public static int Install(string sid)
    {
        RequireAdministrator();
        string name=NtfsBrokerProtocol.Name(sid);
        string source=AppContext.BaseDirectory;
        // Validate the declared payload before any privileged change: a tampered or
        // incomplete source stops here with SCM and Program Files untouched.
        var payload=ServicePayload.ReadDeclared(source);
        ServicePayload.RequireExactSource(source,payload);

        string productRoot=ProductRoot();
        string serviceRoot=Path.Combine(productRoot,name);
        ServicePayload.RequireNoLinks(serviceRoot);
        Directory.CreateDirectory(productRoot);
        Protect(productRoot,sid);
        Directory.CreateDirectory(serviceRoot);
        Protect(serviceRoot,sid);

        // The staging folder gets the protected ACL before the first byte is copied, so
        // the verification that follows covers files the user can no longer modify.
        string published=ServicePayload.Stage(source,payload,serviceRoot,sid,staging=>Protect(staging,sid));
        var scm=new ScServiceControl();
        string? previousImagePath=scm.ImagePath(name);
        new ServiceRegistration(scm).Commit(name,sid,published);
        // Only after SCM runs the new payload: keep it and the rollback target, retire the rest.
        ServicePayload.PruneSuperseded(serviceRoot,published,previousImagePath,sid);
        return 0;
    }

    public static int Remove(string sid)
    {
        RequireAdministrator();
        return new ServiceRegistration(new ScServiceControl()).Remove(NtfsBrokerProtocol.Name(sid));
    }
}
