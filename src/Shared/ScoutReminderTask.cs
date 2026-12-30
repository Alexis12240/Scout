#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Xml;
using System.Xml.Linq;

namespace Scout.Shell;

/// <summary>
/// Opens Scout, hidden, when something it was asked to remember is due and it may be closed. One task for the next one of all
/// and another for the next alarm, because only an alarm takes the computer out of its sleep. Windows learns an hour, never what it is about.
/// </summary>
internal static class ScoutReminderTask
{
    internal const string Source="Scout.Reminders/v1";
    /// <summary>After so long it only waits for Scout to be opened.</summary>
    internal static readonly TimeSpan Waits=TimeSpan.FromDays(30);
    static readonly XNamespace Ns=ScoutStartupTask.Ns;
    static XElement E(string name,params object[] content)=>new(Ns+name,content);

    /// <summary>The same scope as the task that opens Scout with Windows: this user and this profile.</summary>
    internal static string Name(string sid,bool alarm,string? profile=null)=>ScoutStartupTask.Name(sid,profile).Replace("Scout Open at Login",alarm?"Scout Alarm":"Scout Reminder",StringComparison.Ordinal);

    /// <param name="at">In universal time.</param>
    /// <param name="sessions">Also when the user comes back after that hour: a missed task alone waits about ten minutes.</param>
    internal static string CreateXml(string sid,string executable,DateTime at,bool alarm,string? profile=null,bool sessions=true)
    {
        string full=Path.GetFullPath(executable),arguments=ScoutStartupRegistration.CreateArguments(profile);
        _=ScoutStartupRegistration.CreateCommand(executable,profile);
        static string Hour(DateTime when)=>when.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'",System.Globalization.CultureInfo.InvariantCulture);
        object[] From()=>[E("Enabled","true"),E("StartBoundary",Hour(at)),E("EndBoundary",Hour(at+Waits))];
        var triggers=E("Triggers",E("TimeTrigger",From()));
        if(sessions)triggers.Add(
            E("LogonTrigger",From(),E("UserId",sid)),
            E("SessionStateChangeTrigger",From(),E("StateChange","SessionUnlock"),E("UserId",sid)));
        return new XDocument(E("Task",new XAttribute("version","1.2"),
            E("RegistrationInfo",E("Description","Scout: avisa a la hora de lo próximo que le pediste recordar. Aquí solo está la hora."),E("Source",Source),E("URI",@"\"+Name(sid,alarm,profile))),
            triggers,
            E("Principals",E("Principal",new XAttribute("id","ScoutUser"),E("UserId",sid),E("LogonType","InteractiveToken"),E("RunLevel","LeastPrivilege"))),
            // Parallel: the Scout that the last one opened may still be running, and the new one only has to see it and leave.
            E("Settings",E("MultipleInstancesPolicy","Parallel"),E("DisallowStartIfOnBatteries","false"),E("StopIfGoingOnBatteries","false"),E("AllowHardTerminate","false"),E("StartWhenAvailable","true"),E("RunOnlyIfNetworkAvailable","false"),E("IdleSettings",E("StopOnIdleEnd","false"),E("RestartOnIdle","false")),E("AllowStartOnDemand","true"),E("Enabled","true"),E("Hidden","false"),E("RunOnlyIfIdle","false"),E("WakeToRun",alarm?"true":"false"),E("ExecutionTimeLimit","PT0S"),E("Priority","5")),
            E("Actions",new XAttribute("Context","ScoutUser"),E("Exec",E("Command",full),E("Arguments",arguments),E("WorkingDirectory",Path.GetDirectoryName(full)!))))).ToString();
    }

    /// <summary>Ours: mark, place, user, profile and a Scout that only opens hidden.</summary>
    /// <param name="executable">That one alone, or null for any Scout: the installed one and a preview share the reminders.</param>
    internal static bool IsOwned(string xml,string sid,bool alarm,string? profile=null,string? executable=null)
    {
        try
        {
            if(xml.Length>131072)return false;
            using var reader=XmlReader.Create(new StringReader(xml),new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null});
            var root=XDocument.Load(reader).Root;
            if(root?.Name!=Ns+"Task"||root.Element(Ns+"RegistrationInfo") is not {} info||info.Element(Ns+"Source")?.Value!=Source||info.Element(Ns+"URI")?.Value!=@"\"+Name(sid,alarm,profile))return false;
            if(root.Element(Ns+"Principals")?.Elements().ToArray() is not [var principal]||!ScoutStartupTask.IsCurrentUser(principal.Element(Ns+"UserId")?.Value,sid)||principal.Element(Ns+"RunLevel")?.Value is not (null or "LeastPrivilege"))return false;
            if(root.Element(Ns+"Actions")?.Elements().ToArray() is not [var action]||action.Name!=Ns+"Exec"||action.Element(Ns+"Command")?.Value is not {Length:>0} command||command.Contains('"'))return false;
            if(executable is null&&!string.Equals(Path.GetFileName(command),"Scout.exe",StringComparison.OrdinalIgnoreCase))return false;
            return ScoutStartupRegistration.IsOwnedCommand("\""+command+"\" "+(action.Element(Ns+"Arguments")?.Value??""),[executable??command],profile);
        }
        catch(Exception error) when(error is XmlException or ArgumentException or InvalidOperationException or NotSupportedException){return false;}
    }

    /// <summary>Leaves each task at its hour, or without it when there is nothing to wait for.</summary>
    [SupportedOSPlatform("windows")]
    internal static void Apply(DateTime? next,DateTime? alarm,string executable,string? profile=null)
    {
        string sid=ScoutWindowsStartup.CurrentUserSid();
        InTasks(root=>{One(root,next,false);One(root,alarm,true);});
        void One(dynamic root,DateTime? at,bool wakes)
        {
            string name=Name(sid,wakes,profile);string? there=Read(root,name);
            if(there is not null&&!IsOwned(there,sid,wakes,profile))throw new InvalidOperationException("Una tarea de Windows con el nombre de los recordatorios de Scout no es suya y se ha conservado.");
            if(at is not {} hour){if(there is not null)root.DeleteTask(name,0);return;}
            try{Write(true);}
            // Some computers keep the triggers of the session for administrators. The hour itself is always allowed.
            catch(Exception error) when(error.HResult==unchecked((int)0x80070005)){Write(false);}
            // Creates or updates, for this user in its own session and without a password.
            void Write(bool sessions)=>Release(root.RegisterTask(name,CreateXml(sid,executable,hour,wakes,profile,sessions),6,sid,null,3,null));
        }
    }

    /// <summary>Only those that open that very Scout, when it is being uninstalled.</summary>
    [SupportedOSPlatform("windows")]
    internal static void RemoveOwned(string executable,string? profile=null)
    {
        string sid=ScoutWindowsStartup.CurrentUserSid();
        InTasks(root=>
        {
            foreach(bool alarm in new[]{false,true})
            {
                string name=Name(sid,alarm,profile);
                if((string?)Read(root,name) is {} there&&IsOwned(there,sid,alarm,profile,executable))root.DeleteTask(name,0);
            }
        });
    }

    /// <summary>What Windows has of ours, or null.</summary>
    [SupportedOSPlatform("windows")]
    internal static string? Registered(bool alarm,string? profile=null)
    {
        string? found=null;string name=Name(ScoutWindowsStartup.CurrentUserSid(),alarm,profile);
        InTasks(root=>found=Read(root,name));
        return found;
    }

    [SupportedOSPlatform("windows")]
    static void InTasks(Action<dynamic> work)
    {
        object? service=null,folder=null;
        try
        {
            service=Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")??throw new InvalidOperationException("El Programador de tareas de Windows no está disponible."));
            dynamic scheduler=service!;scheduler.Connect();folder=scheduler.GetFolder(@"\");
            work(folder!);
        }
        finally{Release(folder);Release(service);}
    }
    [SupportedOSPlatform("windows")]
    static string? Read(dynamic root,string name)
    {
        object? task=null;
        try{task=root.GetTask(name);dynamic registered=task!;return (string)registered.Xml;}
        catch(Exception error) when((error is COMException or FileNotFoundException)&&error.HResult==unchecked((int)0x80070002)){return null;}
        finally{Release(task);}
    }
    [SupportedOSPlatform("windows")]
    static void Release(object? value){if(value is not null&&Marshal.IsComObject(value))Marshal.FinalReleaseComObject(value);}
}
