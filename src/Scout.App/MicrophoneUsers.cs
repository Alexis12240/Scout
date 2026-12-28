using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using Scout.Core;
namespace Scout;

/// <summary>The programs that run now, as they were when it was made.</summary>
internal sealed class RunningPrograms
{
    readonly Dictionary<int,(int Parent,string Name)> all=[];

    internal RunningPrograms()
    {
        using var list=CreateToolhelp32Snapshot(Processes,0);
        if(list.IsInvalid)return;
        var one=new Entry{Size=(uint)Marshal.SizeOf<Entry>()};
        for(bool more=Process32First(list,ref one);more;more=Process32Next(list,ref one))all[(int)one.Id]=((int)one.Parent,one.File);
    }

    internal string? Name(int id)=>all.TryGetValue(id,out var one)?one.Name:null;
    internal int Root(int id)=>ProgramFamily.Root(id,one=>all.TryGetValue(one,out var found)?found:null);

    const uint Processes=2;
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct Entry
    {
        internal uint Size,Usage,Id;
        internal nint Heap;
        internal uint Module,Threads,Parent;
        internal int Priority;
        internal uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)]internal string File;
    }
    sealed class Snapshot():SafeHandleZeroOrMinusOneIsInvalid(true)
    {
        protected override bool ReleaseHandle()=>CloseHandle(handle);
    }
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("kernel32.dll",SetLastError=true)]static extern Snapshot CreateToolhelp32Snapshot(uint flags,uint process);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("kernel32.dll",EntryPoint="Process32FirstW",CharSet=CharSet.Unicode)]static extern bool Process32First(Snapshot list,ref Entry entry);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("kernel32.dll",EntryPoint="Process32NextW",CharSet=CharSet.Unicode)]static extern bool Process32Next(Snapshot list,ref Entry entry);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("kernel32.dll")]static extern bool CloseHandle(nint handle);
}

/// <summary>
/// Which other programs are using the microphone, so that the music goes down for them too. Only who uses it is looked at, never
/// what is heard. Windows writes down each time a program takes the microphone or leaves it, for its own icon next to the clock:
/// Scout sleeps until that changes, and then asks the microphones who is there.
/// </summary>
internal static class MicrophoneUsers
{
    const string Notes=@"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";
    /// <summary>The note may come a little before the sound. And while somebody uses it, a song may begin.</summary>
    static readonly TimeSpan Soon=TimeSpan.FromMilliseconds(250),Settling=TimeSpan.FromSeconds(3),WhileUsed=TimeSpan.FromSeconds(2),WithoutNotes=TimeSpan.FromSeconds(4);
    static readonly object gate=new();
    static ManualResetEvent? stop;

    /// <summary>The processes that are recording now. Scout, that may be waiting for «Hey Scout» all day, does not count.</summary>
    internal static IReadOnlyList<int> Now()
    {
        var found=new List<int>();
        using var devices=new MMDeviceEnumerator();
        foreach(var device in devices.EnumerateAudioEndPoints(DataFlow.Capture,DeviceState.Active))
        {
            using(device)
            {
                try
                {
                    var all=device.AudioSessionManager.Sessions;
                    for(int i=0;i<all.Count;i++)
                    {
                        using var session=all[i];
                        int id=(int)session.GetProcessID;
                        if(id!=0&&id!=Environment.ProcessId&&session.State==AudioSessionState.AudioSessionStateActive&&!found.Contains(id))found.Add(id);
                    }
                }
                catch(Exception error){FailureLog.RecordTolerated(error,"microphone-users");} // A microphone that has just been unplugged.
            }
        }
        if(found.Count==0)return found;
        var programs=new RunningPrograms();
        found.RemoveAll(id=>ProgramFamily.AlwaysListens(programs.Name(id)));
        return found;
    }

    /// <summary>Begins or stops watching. Asked for again, it goes on as it was.</summary>
    internal static void Watch(bool on)
    {
        lock(gate)
        {
            if(on==stop is not null)return;
            if(!on){stop!.Set();stop=null;OtherSounds.Music.Others(false);return;}
            var mine=stop=new(false);
            new Thread(()=>Follow(mine)){IsBackground=true,Name="Scout microphone users",Priority=ThreadPriority.BelowNormal}.Start();
        }
    }

    static void Follow(ManualResetEvent mine)
    {
        using var changed=new AutoResetEvent(false);
        using var notes=Open();
        long settled=Environment.TickCount64;
        bool used=false;
        while(true)
        {
            // Listened for before looking, so nothing that changes meanwhile is missed.
            bool told=notes is not null&&RegNotifyChangeKeyValue(notes.Handle,true,Names|Values|AnyThread,changed.SafeWaitHandle,true)==0;
            while(true)
            {
                try{used=Now().Count>0;}
                catch(Exception error){FailureLog.RecordTolerated(error,"microphone-users");used=false;}
                lock(gate)
                {
                    if(!ReferenceEquals(stop,mine)){mine.Dispose();return;}
                    OtherSounds.Music.Others(used);
                }
                var wait=Environment.TickCount64<settled?Soon:used?WhileUsed:told?Timeout.InfiniteTimeSpan:WithoutNotes;
                int what=WaitHandle.WaitAny([mine,changed],wait);
                if(what==0){mine.Dispose();return;}
                if(what==1){settled=Environment.TickCount64+(long)Settling.TotalMilliseconds;break;}
            }
        }
    }

    static RegistryKey? Open()
    {
        try{return Registry.CurrentUser.OpenSubKey(Notes);}
        catch(Exception error) when(error is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException){FailureLog.RecordTolerated(error,"microphone-notes");return null;}
    }

    const uint Names=1,Values=4,AnyThread=0x10000000;
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("advapi32.dll")]static extern int RegNotifyChangeKeyValue(SafeRegistryHandle key,bool below,uint what,SafeWaitHandle told,bool later);
}
