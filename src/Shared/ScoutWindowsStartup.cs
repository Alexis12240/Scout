#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using Microsoft.Win32;

namespace Scout.Shell;

[SupportedOSPlatform("windows")]
internal static class ScoutWindowsStartup
{
    internal static string CurrentUserSid()
    {using var identity=WindowsIdentity.GetCurrent();return identity.User?.Value??throw new InvalidOperationException("No se pudo identificar el usuario de Windows.");}
    internal static void Apply(bool enabled,string executable,string? profile=null,bool ntfsAttempted=false,IEnumerable<string>? recognizedExecutables=null,Action? persist=null)
    {
        string sid=CurrentUserSid();
        using var store=new WindowsScoutStartupStore(sid,executable,profile,recognizedExecutables);
        ScoutStartupIntegration.Apply(store,enabled,sid,executable,profile,ntfsAttempted,recognizedExecutables,persist);
    }
    internal static void RemoveOwned(string executable,string? profile=null)
    {
        string sid=CurrentUserSid();using var store=new WindowsScoutStartupStore(sid,executable,profile,null);
        try{ScoutStartupIntegration.RemoveOwned(store,sid,executable,profile);}
        finally{ScoutReminderTask.RemoveOwned(executable,profile);}
    }
}

// Local Task Scheduler COM; interactive token of the current user, no passwords,
// administrator flags, external shell, UAC request or changes to other tasks.
[SupportedOSPlatform("windows")]
internal sealed class WindowsScoutStartupStore : IScoutStartupStore,IDisposable
{
    const string RunKey=@"Software\Microsoft\Windows\CurrentVersion\Run";
    readonly string sid;
    readonly string? profile;
    readonly string[] executables;
    object? service,folder;
    internal WindowsScoutStartupStore(string userSid,string executable,string? profile,IEnumerable<string>? recognizedExecutables)
    {sid=userSid;this.profile=profile;executables=(recognizedExecutables??new[]{executable}).ToArray();}
    public object? ReadRun(){using var run=Registry.CurrentUser.OpenSubKey(RunKey);return run?.GetValue("Scout");}
    public bool IsRunDisabledByWindows()
    {
        // Read-only compatibility guard for Windows Startup Apps. Never write
        // StartupApproved or override its known disabled states (3 and 7).
        using var approval=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run");
        return approval?.GetValue("Scout") is byte[] {Length:>0} value&&value[0] is 3 or 7;
    }
    public void WriteRun(object? command)
    {
        using var run=Registry.CurrentUser.CreateSubKey(RunKey);
        // Recheck ownership at the mutation boundary. A newly customized Run
        // entry must not be overwritten after the initial plan was calculated.
        var current=run.GetValue("Scout");
        if(current is not null&&(current is not string text||!ScoutStartupRegistration.IsOwnedCommand(text,executables,profile)))
            throw new InvalidOperationException("La entrada de inicio cambió durante la operación y se ha conservado.");
        if(command is null)run.DeleteValue("Scout",false);
        else if(command is string value)run.SetValue("Scout",value,RegistryValueKind.String);
        else throw new ArgumentException("El comando de inicio debe ser texto.");
    }
    dynamic Folder()
    {
        if(folder is not null)return folder;
        var type=Type.GetTypeFromProgID("Schedule.Service")??throw new InvalidOperationException("El Programador de tareas de Windows no está disponible.");
        service=Activator.CreateInstance(type)??throw new InvalidOperationException("No se pudo conectar al Programador de tareas.");
        dynamic scheduler=service;scheduler.Connect();folder=scheduler.GetFolder(@"\");return folder;
    }
    public string? ReadTask(string name)
    {
        object? task=null;
        try{dynamic root=Folder();task=root.GetTask(name);dynamic registered=task;return (string)registered.Xml;}
        // COM interop may translate HRESULT_FROM_WIN32(ERROR_FILE_NOT_FOUND)
        // into FileNotFoundException rather than leaving a COMException.
        catch(Exception error)when((error is COMException or FileNotFoundException)&&error.HResult==unchecked((int)0x80070002)){return null;}
        finally{Release(task);}
    }
    public void WriteTask(string name,string xml)
    {
        if(name!=ScoutStartupTask.Name(sid,profile)||!ScoutStartupTask.IsOwned(xml,sid,executables,profile))throw new InvalidOperationException("La tarea está fuera del ámbito de inicio de Scout.");
        string? current=ReadTask(name);
        if(current is not null&&!ScoutStartupTask.IsOwned(current,sid,executables,profile))throw new InvalidOperationException("La tarea de inicio cambió y se ha conservado.");
        object? task=null;
        try
        {
            dynamic root=Folder();
            // CREATE avoids replacing an unexpected concurrent new task. UPDATE
            // applies only after checking the existing task's complete ownership.
            task=root.RegisterTask(name,xml,current is null?2:4,sid,null,3,null);
            dynamic registered=task;
            if(!ScoutStartupTask.IsOwned((string)registered.Xml,sid,executables,profile))throw new InvalidOperationException("Windows no confirmó la tarea de inicio solicitada.");
        }
        catch(Exception error)when((error is COMException or UnauthorizedAccessException)&&error.HResult==unchecked((int)0x80070005))
        {throw new InvalidOperationException("Windows no permitió registrar la tarea de inicio del usuario. No se solicitaron privilegios ni se modificaron políticas del sistema.",error);}
        finally{Release(task);}
    }
    public void DeleteTask(string name)
    {
        if(name!=ScoutStartupTask.Name(sid,profile))throw new InvalidOperationException("La tarea está fuera del ámbito de Scout.");
        string? current=ReadTask(name);if(current is null)return;
        if(!ScoutStartupTask.IsOwned(current,sid,executables,profile))throw new InvalidOperationException("La tarea de inicio cambió y se ha conservado.");
        dynamic root=Folder();root.DeleteTask(name,0);
    }
    static void Release(object? value){if(value is not null&&Marshal.IsComObject(value))Marshal.FinalReleaseComObject(value);}
    public void Dispose(){Release(folder);folder=null;Release(service);service=null;}
}
