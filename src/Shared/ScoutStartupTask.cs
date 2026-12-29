#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Scout.Shell;

internal sealed record StartupTaskPlan(StartupRegistrationAction Action,string Name,string Xml);

// Pure contract shared by the UI and installer. Names are scoped to the current
// user and profile; ownership additionally requires our marker and exact action.
internal static class ScoutStartupTask
{
    internal static readonly XNamespace Ns="http://schemas.microsoft.com/windows/2004/02/mit/task";
    internal const string Source="Scout.Startup/v1";
    internal static string Name(string userSid,string? profile=null)
    {
        ValidateSid(userSid);
        string scope=profile is null?"Default":Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Normalize(profile).ToUpperInvariant())))[..16];
        return "Scout Open at Login ("+userSid+") "+scope;
    }
    // Scheduler uses URI as the store path and can canonicalize it on register.
    // Source is our product marker; URI must be the real root task path.
    static string Uri(string userSid,string? profile)=>@"\"+Name(userSid,profile);
    static void ValidateSid(string sid)
    {
        if(string.IsNullOrWhiteSpace(sid)||!System.Text.RegularExpressions.Regex.IsMatch(sid,@"^S-1-(?:[0-9]+-)+[0-9]+$"))
            throw new ArgumentException("El inicio requiere el SID del usuario actual.",nameof(sid));
    }
    static string Normalize(string path)
    {
        // Reuse all command path and quoting validation, including drive roots.
        _=ScoutStartupRegistration.CreateCommand(path);
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }
    internal static string CreateXml(string userSid,string executable,string? profile=null,bool ntfsAttempted=false)
    {
        _=Name(userSid,profile);string full=Normalize(executable);
        string arguments=ScoutStartupRegistration.CreateArguments(profile,ntfsAttempted);
        XElement E(string name,params object[] content)=>new(Ns+name,content);
        var document=new XDocument(new XDeclaration("1.0","UTF-16",null),
            E("Task",new XAttribute("version","1.2"),
                E("RegistrationInfo",E("Description","Scout: inicio en segundo plano del usuario actual. Gestionado por la preferencia Iniciar con Windows."),E("Source",Source),E("URI",Uri(userSid,profile))),
                E("Triggers",E("LogonTrigger",E("Enabled","true"),E("Delay","PT0S"),E("UserId",userSid))),
                E("Principals",E("Principal",new XAttribute("id","ScoutUser"),E("UserId",userSid),E("LogonType","InteractiveToken"),E("RunLevel","LeastPrivilege"))),
                E("Settings",E("MultipleInstancesPolicy","IgnoreNew"),E("DisallowStartIfOnBatteries","false"),E("StopIfGoingOnBatteries","false"),E("AllowHardTerminate","false"),E("StartWhenAvailable","true"),E("RunOnlyIfNetworkAvailable","false"),E("IdleSettings",E("StopOnIdleEnd","false"),E("RestartOnIdle","false")),E("AllowStartOnDemand","true"),E("Enabled","true"),E("Hidden","false"),E("RunOnlyIfIdle","false"),E("WakeToRun","false"),E("ExecutionTimeLimit","PT0S"),E("Priority","5")),
                E("Actions",new XAttribute("Context","ScoutUser"),E("Exec",E("Command",full),E("Arguments",arguments),E("WorkingDirectory",Path.GetDirectoryName(full)!)))));
        return document.ToString();
    }
    internal static StartupTaskPlan Plan(string? existingXml,bool enabled,string userSid,string executable,string? profile=null,bool ntfsAttempted=false,IEnumerable<string>? recognizedExecutables=null)
    {
        string name=Name(userSid,profile),xml=CreateXml(userSid,executable,profile,ntfsAttempted);
        if(existingXml is null)return new(enabled?StartupRegistrationAction.Write:StartupRegistrationAction.None,name,xml);
        if(!IsOwned(existingXml,userSid,recognizedExecutables??new[]{executable},profile))return new(StartupRegistrationAction.Conflict,name,xml);
        return new(enabled?StartupRegistrationAction.Write:StartupRegistrationAction.Delete,name,xml);
    }
    internal static bool IsOwned(string xml,string userSid,IEnumerable<string> executables,string? profile=null)
    {
        try
        {
            if(xml.Length>131072)return false;
            using var reader=XmlReader.Create(new StringReader(xml),new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=131072});
            var root=XDocument.Load(reader).Root;
            if(root?.Name!=Ns+"Task")return false;
            XElement? Only(XElement? parent,string name)=>parent?.Elements().Count()==1&&parent.Elements().Single().Name==Ns+name?parent.Elements().Single():null;
            var info=root.Element(Ns+"RegistrationInfo");
            if(info?.Element(Ns+"Source")?.Value!=Source||info.Element(Ns+"URI")?.Value!=Uri(userSid,profile))return false;
            var principal=Only(root.Element(Ns+"Principals"),"Principal");
            if(principal is null||!IsCurrentUser(principal.Element(Ns+"UserId")?.Value,userSid)||principal.Element(Ns+"LogonType")?.Value!="InteractiveToken"||principal.Element(Ns+"RunLevel")?.Value is not (null or "LeastPrivilege")||principal.Element(Ns+"GroupId") is not null)return false;
            var trigger=Only(root.Element(Ns+"Triggers"),"LogonTrigger");
            if(!IsCurrentUser(trigger?.Element(Ns+"UserId")?.Value,userSid))return false;
            var actions=root.Element(Ns+"Actions");var action=Only(actions,"Exec");
            if(action is null||(string?)actions!.Attribute("Context")!=(string?)principal.Attribute("id"))return false;
            string? command=action.Element(Ns+"Command")?.Value;
            if(string.IsNullOrEmpty(command)||command.Contains('"'))return false;
            string? workingDirectory=action.Element(Ns+"WorkingDirectory")?.Value;
            if(string.IsNullOrWhiteSpace(workingDirectory)||!Path.IsPathFullyQualified(workingDirectory)||!string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(workingDirectory)),Path.GetDirectoryName(Path.GetFullPath(command)),StringComparison.OrdinalIgnoreCase))return false;
            return ScoutStartupRegistration.IsOwnedCommand("\""+command+"\" "+(action.Element(Ns+"Arguments")?.Value??""),executables,profile);
        }
        catch(Exception error)when(error is XmlException or ArgumentException or InvalidOperationException or NotSupportedException){return false;}
    }
    internal static bool IsCurrentUser(string? value,string userSid)
    {
        if(value==userSid)return true;
        if(string.IsNullOrEmpty(value)||!OperatingSystem.IsWindows())return false;
        // Scheduler can serialize the logon trigger as DOMAIN\name while its
        // principal stays a SID. Accept only this process's own account name,
        // after matching its SID; never resolve arbitrary accounts or domains.
        try
        {
            using var current=WindowsIdentity.GetCurrent();
            return current.User?.Value==userSid&&string.Equals(value,current.Name,StringComparison.OrdinalIgnoreCase);
        }
        catch(Exception error)when(error is UnauthorizedAccessException or System.Security.SecurityException){return false;}
    }
}

internal interface IScoutStartupStore
{
    bool IsRunDisabledByWindows()=>false;
    object? ReadRun();
    void WriteRun(object? command);
    string? ReadTask(string name);
    void WriteTask(string name,string xml);
    void DeleteTask(string name);
}

internal static class ScoutStartupIntegration
{
    internal static void Apply(IScoutStartupStore store,bool enabled,string userSid,string executable,string? profile=null,bool ntfsAttempted=false,IEnumerable<string>? recognizedExecutables=null,Action? persist=null)
    {
        var known=(recognizedExecutables??new[]{executable}).ToArray();
        object? priorRun=store.ReadRun();string taskName=ScoutStartupTask.Name(userSid,profile);string? priorTask=store.ReadTask(taskName);
        var run=ScoutStartupRegistration.Plan(priorRun,false,executable,profile,ntfsAttempted,known);
        var task=ScoutStartupTask.Plan(priorTask,enabled,userSid,executable,profile,ntfsAttempted,known);
        if(run.Action==StartupRegistrationAction.Conflict||task.Action==StartupRegistrationAction.Conflict)
            throw new InvalidOperationException("Se conservó otra entrada o tarea de inicio con destino, usuario, perfil o argumentos distintos. No se modificó el inicio automático.");
        if(enabled&&store.IsRunDisabledByWindows())throw new InvalidOperationException("Windows tiene deshabilitado el inicio de Scout. Habilítalo en Aplicaciones de inicio de Windows antes de activar esta opción; no se creará una tarea que eluda esa elección.");
        bool taskChanged=false,runChanged=false;
        try
        {
            if(task.Action==StartupRegistrationAction.Write){taskChanged=true;store.WriteTask(task.Name,task.Xml);}
            else if(task.Action==StartupRegistrationAction.Delete){taskChanged=true;store.DeleteTask(task.Name);}
            if(run.Action==StartupRegistrationAction.Write){runChanged=true;store.WriteRun(run.Command);}
            else if(run.Action==StartupRegistrationAction.Delete){runChanged=true;store.WriteRun(null);}
            persist?.Invoke();
        }
        catch(Exception failure)
        {
            var errors=new List<Exception>{failure};
            if(runChanged)try{store.WriteRun(priorRun);}catch(Exception rollback){errors.Add(rollback);}
            if(taskChanged)try{if(priorTask is null)store.DeleteTask(taskName);else store.WriteTask(taskName,priorTask);}catch(Exception rollback){errors.Add(rollback);}
            if(errors.Count>1)throw new AggregateException("No se completó el cambio de inicio ni su reversión. Revisa el Programador de tareas.",errors);
            throw;
        }
    }
    internal static void RemoveOwned(IScoutStartupStore store,string userSid,string executable,string? profile=null)
    {
        var errors=new List<Exception>();
        try
        {
            string name=ScoutStartupTask.Name(userSid,profile);string? xml=store.ReadTask(name);
            if(xml is not null&&ScoutStartupTask.IsOwned(xml,userSid,new[]{executable},profile))store.DeleteTask(name);
        }
        catch(Exception error){errors.Add(error);}
        try{if(store.ReadRun() is string command&&ScoutStartupRegistration.IsOwnedCommand(command,new[]{executable},profile))store.WriteRun(null);}
        catch(Exception error){errors.Add(error);}
        if(errors.Count>0)throw new AggregateException("Quedó pendiente retirar una integración de inicio de Scout.",errors);
    }
}
