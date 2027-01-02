using System.Diagnostics;
using Microsoft.Win32;
using Scout.Core;

namespace Scout.Ntfs.Service;

/// <summary>Win32 error codes returned by sc.exe that the installer reacts to.</summary>
internal static class ScmError
{
    internal const int Success=0;
    internal const int ServiceAlreadyRunning=1056; // ERROR_SERVICE_ALREADY_RUNNING
    internal const int ServiceDoesNotExist=1060;   // ERROR_SERVICE_DOES_NOT_EXIST
    internal const int ServiceNotActive=1062;      // ERROR_SERVICE_NOT_ACTIVE
    internal const int ServiceExists=1073;         // ERROR_SERVICE_EXISTS
}

/// <summary>sc.exe argument lists. Pure, so quoting and security descriptors are testable.</summary>
internal static class ScmArguments
{
    internal const string DisplayName="Scout — metadatos NTFS";
    internal const string Description="Proveedor de metadatos NTFS de solo lectura para Scout. No modifica el journal ni eleva la interfaz.";
    internal const string RecoveryResetSeconds="86400";
    internal const string RecoveryActions="restart/60000/restart/120000/restart/300000";

    /// <summary>The binPath value. It is always quoted: "Program Files" contains a space,
    /// and an unquoted service path would let SCM try C:\Program.exe first.</summary>
    internal static string Binary(string directory)=>"\""+Path.Combine(directory,ServicePayload.ServiceExecutable)+"\"";

    /// <summary>SYSTEM and Administrators keep full control. The owner may only query
    /// status (LC) and start (RP) its own component, never reconfigure or stop it.</summary>
    internal static string Security(string ownerSid)=>"D:(A;;GA;;;SY)(A;;GA;;;BA)(A;;LCRP;;;"+ownerSid+")";

    // On demand: Scout starts it for listing a disk and it ends by itself. One from before was automatic; Configure changes that.
    internal static string[] Create(string name,string binary)=>["create",name,"binPath=",binary,"start=","demand","DisplayName=",DisplayName];
    internal static string[] Configure(string name,string binary)=>["config",name,"binPath=",binary,"start=","demand"];
    // Rollback restores the previous ImagePath verbatim. It stays on demand: Scout starts it when it needs it.
    internal static string[] RestoreBinary(string name,string binary)=>["config",name,"binPath=",binary];
    internal static string[] SetSecurity(string name,string ownerSid)=>["sdset",name,Security(ownerSid)];
    internal static string[] Recovery(string name)=>["failure",name,"reset=",RecoveryResetSeconds,"actions=",RecoveryActions];
    internal static string[] FailureFlag(string name)=>["failureflag",name,"1"];
    internal static string[] Describe(string name)=>["description",name,Description];
    internal static string[] Start(string name)=>["start",name];
    internal static string[] Stop(string name)=>["stop",name];
    internal static string[] Delete(string name)=>["delete",name];
}

/// <summary>The SCM effects the installer needs. Production uses sc.exe; tests use a fake.</summary>
internal interface IServiceControl
{
    /// <summary>Runs sc.exe with the given arguments and returns its exit code.</summary>
    int Run(string[] arguments);
    /// <summary>The registered ImagePath, or null when the service does not exist.</summary>
    string? ImagePath(string name);
    /// <summary>The service process id, or 0. With <paramref name="runningOnly"/> false a
    /// stopping process still counts, so files are not replaced under it.</summary>
    uint ProcessId(string name,bool runningOnly);
    /// <summary>Waits until <paramref name="condition"/> holds or the timeout elapses.</summary>
    bool WaitUntil(Func<bool> condition,TimeSpan timeout);
}

/// <summary>
/// Points the SCM entry at a verified payload folder. The switch is a single binPath
/// change; if anything after it fails, the previous binPath (or the absence of the
/// service) is restored and the previously running service is restarted.
/// </summary>
internal sealed class ServiceRegistration(IServiceControl scm)
{
    internal static readonly TimeSpan StopTimeout=TimeSpan.FromSeconds(15);
    internal static readonly TimeSpan StartTimeout=TimeSpan.FromSeconds(15);

    /// <summary>Stops the service and waits until its process has exited.</summary>
    internal void Stop(string name)
    {
        _=scm.Run(ScmArguments.Stop(name));
        if(!scm.WaitUntil(()=>scm.ProcessId(name,false)==0,StopTimeout))
            throw new IOException("El auxiliar sigue ocupado; no se sobrescribirá.");
    }

    internal void Commit(string name,string ownerSid,string payloadDirectory)
    {
        string binary=ScmArguments.Binary(payloadDirectory);
        string? previousBinary=scm.ImagePath(name);
        bool wasRunning=scm.ProcessId(name,true)!=0;
        // Stopping first is the only change made before the switch; a stop that does
        // not complete aborts with the registration untouched.
        Stop(name);
        bool created=false;
        bool switched=false;
        try
        {
            if(previousBinary is null)
            {
                int result=scm.Run(ScmArguments.Create(name,binary));
                if(result==ScmError.ServiceExists)
                {
                    // Registered concurrently since the lookup: treat it as an update.
                    previousBinary=scm.ImagePath(name);
                    Require(scm.Run(ScmArguments.Configure(name,binary)),"config");
                    switched=true;
                }
                else
                {
                    Require(result,"create");
                    created=true;
                }
            }
            else
            {
                Require(scm.Run(ScmArguments.Configure(name,binary)),"config");
                switched=true;
            }
            Require(scm.Run(ScmArguments.SetSecurity(name,ownerSid)),"security");
            Require(scm.Run(ScmArguments.Recovery(name)),"recovery");
            Require(scm.Run(ScmArguments.FailureFlag(name)),"failure policy");
            _=scm.Run(ScmArguments.Describe(name));
            int started=scm.Run(ScmArguments.Start(name));
            if(started is not (ScmError.Success or ScmError.ServiceAlreadyRunning))
                throw new IOException("SCM start: "+started);
            if(!scm.WaitUntil(()=>scm.ProcessId(name,true)!=0,StartTimeout))
                throw new IOException("El servicio NTFS no llegó a ejecutarse.");
        }
        catch
        {
            Rollback(name,created,switched,previousBinary,wasRunning);
            throw;
        }
    }

    // Best effort: the original failure is what the caller must see. Each step is
    // attempted even if an earlier one fails, so as much state as possible returns.
    void Rollback(string name,bool created,bool switched,string? previousBinary,bool wasRunning)
    {
        _=scm.Run(ScmArguments.Stop(name));
        _=scm.WaitUntil(()=>scm.ProcessId(name,false)==0,StopTimeout);
        if(created)
        {
            _=scm.Run(ScmArguments.Delete(name));
            return;
        }
        if(switched&&previousBinary is not null)
            _=scm.Run(ScmArguments.RestoreBinary(name,previousBinary));
        if(wasRunning)
            _=scm.Run(ScmArguments.Start(name));
    }

    internal int Remove(string name)
    {
        Stop(name);
        int result=scm.Run(ScmArguments.Delete(name));
        // Leave the protected payload recoverable; no indices, models or user files are deleted.
        return result is ScmError.Success or ScmError.ServiceDoesNotExist?ScmError.Success:result;
    }

    static void Require(int result,string step)
    {
        if(result!=ScmError.Success)
            throw new IOException("SCM "+step+": "+result);
    }
}

/// <summary>Production SCM access through %SystemRoot%\System32\sc.exe.</summary>
internal sealed class ScServiceControl:IServiceControl
{
    static readonly TimeSpan CommandTimeout=TimeSpan.FromSeconds(20);
    static readonly TimeSpan PollInterval=TimeSpan.FromMilliseconds(100);
    const string ServicesKey=@"SYSTEM\CurrentControlSet\Services\";

    public int Run(string[] arguments)
    {
        // Absolute System32 path: never resolve sc.exe through PATH or the current directory.
        string executable=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"sc.exe");
        var start=new ProcessStartInfo(executable)
        {
            UseShellExecute=false,
            CreateNoWindow=true,
            RedirectStandardOutput=true,
            RedirectStandardError=true,
        };
        foreach(string argument in arguments)
            start.ArgumentList.Add(argument);
        using var process=Process.Start(start)!;
        var stdout=process.StandardOutput.ReadToEndAsync();
        var stderr=process.StandardError.ReadToEndAsync();
        if(!process.WaitForExit(CommandTimeout))
        {
            process.Kill(true);
            throw new TimeoutException("SCM timeout.");
        }
        Task.WhenAll(stdout,stderr).GetAwaiter().GetResult();
        return process.ExitCode;
    }

    public string? ImagePath(string name)
    {
        using var key=Registry.LocalMachine.OpenSubKey(ServicesKey+name);
        return key?.GetValue("ImagePath",null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
    }

    public uint ProcessId(string name,bool runningOnly)=>NtfsBrokerClient.ServiceProcess(name,runningOnly);

    // SCM has no blocking "wait for state" call short of NotifyServiceStatusChange;
    // Microsoft's documented pattern is to poll QueryServiceStatusEx. Polling is kept
    // in this single place, bounded by named timeouts, in a short-lived elevated CLI.
    public bool WaitUntil(Func<bool> condition,TimeSpan timeout)
    {
        var watch=Stopwatch.StartNew();
        while(!condition())
        {
            if(watch.Elapsed>=timeout)
                return false;
            Thread.Sleep(PollInterval);
        }
        return true;
    }
}
