using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Linq;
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

    /// <summary>Whether any process of the same program shows a window with a title.</summary>
    internal bool HasWindow(int id)
    {
        int root=Root(id);bool found=false;
        EnumWindows((window,_)=>
        {
            if(!IsWindowVisible(window)||GetWindowTextLength(window)==0)return true;
            GetWindowThreadProcessId(window,out uint owner);
            return !(found=Root((int)owner)==root);
        },0);
        return found;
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
    delegate bool EachWindow(nint window,nint state);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("user32.dll")]static extern bool EnumWindows(EachWindow each,nint state);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("user32.dll")]static extern bool IsWindowVisible(nint window);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("user32.dll",EntryPoint="GetWindowTextLengthW")]static extern int GetWindowTextLength(nint window);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("user32.dll")]static extern uint GetWindowThreadProcessId(nint window,out uint process);
}

/// <summary>
/// Which other programs are using the microphone, so that the music goes down for them too. Only who uses it is looked at, never
/// what is heard. Windows writes down each time a program takes the microphone or leaves it, for its own icon next to the clock:
/// that wakes Scout at once, and then it asks the microphones who is there. As that note may not come, it also asks now and then.
/// </summary>
internal static class MicrophoneUsers
{
    const string Notes=@"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";
    /// <summary>The note may come a little before the sound. And while somebody uses it, a song may begin.</summary>
    static readonly TimeSpan Soon=TimeSpan.FromMilliseconds(250),Settling=TimeSpan.FromSeconds(3),WhileUsed=TimeSpan.FromSeconds(1),WithoutNotes=TimeSpan.FromSeconds(1.5);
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
        string? own=programs.Name(Environment.ProcessId);
        // Another Scout open at the same time waits for «Hey Scout» too.
        found.RemoveAll(id=>programs.Name(id) is var name&&(ProgramFamily.AlwaysListens(name)||name is not null&&name==own&&name.StartsWith("Scout.exe",StringComparison.OrdinalIgnoreCase)));
        return found;
    }

    /// <summary>Begins or stops watching. Asked for again, it goes on as it was.</summary>
    /// <param name="notes">Whether to use the notes of Windows. Only the tests go without them.</param>
    internal static void Watch(bool on,bool notes=true)
    {
        lock(gate)
        {
            if(on==stop is not null)return;
            if(!on){stop!.Set();stop=null;OtherSounds.Music.Others(false);SongsOfCallers.ResumeAsync().Observe("songs-of-callers");return;}
            var mine=stop=new(false);
            new Thread(()=>Follow(mine,notes)){IsBackground=true,Name="Scout microphone users",Priority=ThreadPriority.BelowNormal}.Start();
        }
    }

    static void Follow(ManualResetEvent mine,bool useNotes)
    {
        using var changed=new AutoResetEvent(false);
        using var notes=useNotes?Open():null;
        var turns=new MicrophoneTurns();
        long settled=Environment.TickCount64;
        bool used=false;
        while(true)
        {
            // Listened for before looking, so nothing that changes meanwhile is missed.
            bool told=notes is not null&&RegNotifyChangeKeyValue(notes.Handle,true,Names|Values|AnyThread,changed.SafeWaitHandle,true)==0;
            while(true)
            {
                bool before=used;
                string[] talking=[];
                try
                {
                    var recording=Now();
                    var programs=recording.Count>0?new RunningPrograms():null;
                    if(OtherSounds.Music.TakeRaised())turns.Settle();
                    var talked=turns.Look(recording,TimeSpan.FromMilliseconds(Environment.TickCount64),id=>programs!.HasWindow(id),_=>OtherSounds.Now().Any(sound=>sound.Speaking&&sound.Playing));
                    used=talked.Count>0;
                    talking=[..talked.Select(id=>programs!.Name(programs.Root(id))??programs.Name(id)).OfType<string>().Distinct()];
                }
                catch(Exception error){FailureLog.RecordTolerated(error,"microphone-users");used=false;}
                lock(gate)
                {
                    if(!ReferenceEquals(stop,mine)){mine.Dispose();return;}
                    OtherSounds.Music.Others(used);
                    if(used)SongsOfCallers.PauseAsync(talking).Observe("songs-of-callers");
                    else if(before)SongsOfCallers.ResumeAsync().Observe("songs-of-callers");
                }
                if(used!=before)_=DiagnosticEventLog.Record(DiagnosticEventLog.Create("microphone-users",used?talking.FirstOrDefault("unknown").Replace(' ','_'):"none",used?"music-down":"music-back"),static()=>ScoutSettings.DataDirectory);
                var wait=Environment.TickCount64<settled?Soon:used?WhileUsed:WithoutNotes;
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
