using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading;
using Scout.Core;
using Timer=System.Threading.Timer;
namespace Scout;

/// <summary>Now and then, what Scout and its helpers hold: memory, processor, handles and memory of the graphics card. What
/// only grows along the day is a leak. Once a minute in sight and every five hidden, away from the window's thread.</summary>
internal static class PerformanceSampler
{
    static readonly TimeSpan InSight=TimeSpan.FromMinutes(1),Hidden=TimeSpan.FromMinutes(5);
    static readonly TimeSpan AfterShowing=TimeSpan.FromSeconds(20),AfterHiding=TimeSpan.FromSeconds(60);

    static readonly object gate=new(),turn=new();
    static readonly Dictionary<(int Id,long Born),long> spent=[];
    static Timer? timer;
    static bool visible,machineTold;
    static long nextAt,lastAt;
    static double pausesMs;
    static (long Idle,long Busy) machine;
    static CardMemory? card;

    internal static void Start()
    {
        lock(gate)
        {
            timer??=new Timer(static _=>Tick(),null,Timeout.Infinite,Timeout.Infinite);
            Within(AfterHiding);
        }
    }

    internal static void Stop()
    {
        lock(gate){timer?.Dispose();timer=null;}
        lock(turn){card?.Dispose();card=null;}
    }

    /// <summary>The window came or went: soon afterwards is when the difference shows.</summary>
    internal static void Look(bool visible)
    {
        lock(gate){PerformanceSampler.visible=visible;if(timer is not null)Within(visible?AfterShowing:AfterHiding);}
    }

    // Opening and closing it all the time does not put the next sample off for ever.
    static void Within(TimeSpan wait)
    {
        long now=Environment.TickCount64,at=now+(long)wait.TotalMilliseconds;
        if(nextAt>now&&nextAt<=at)return;
        nextAt=at;timer!.Change(wait,Timeout.InfiniteTimeSpan);
    }

    static void Tick()
    {
        Now();
        lock(gate){if(timer is null)return;nextAt=0;Within(visible?InSight:Hidden);}
    }

    internal static void Now()
    {
        if(!PerformanceLog.On)return;
        try{lock(turn)Sample();}
        catch(Exception error) when(error is Win32Exception or InvalidOperationException or ExternalException or OverflowException or EntryPointNotFoundException or DllNotFoundException)
        {FailureLog.RecordTolerated(error,"measure-sample");}
    }

    static void Sample()
    {
        long now=Environment.TickCount64;
        double seconds=lastAt==0?0:(now-lastAt-PerformanceLog.Slept(now-lastAt))/1000.0;lastAt=now;
        bool shown;lock(gate)shown=visible;
        card??=new();
        var cards=card.Read();
        var seen=new HashSet<(int,long)>();
        // How much of one core it took since the last sample; nothing of a process that has just been met.
        double? Share((int,long) who,long total)
        {
            seen.Add(who);
            double? share=seconds>0&&spent.TryGetValue(who,out long before)?(total-before)/100000.0/seconds:null;
            spent[who]=total;
            return share;
        }

        var helpers=new List<(string Role,Reading Reading,double? Share,double? Card)>();
        foreach(var (id,read) in Tree(Environment.ProcessId))
        {
            double? share=Share((id,read.Born),read.Processor),onCard=cards.TryGetValue(id,out double bytes)?bytes/1048576:null;
            if(id!=Environment.ProcessId){helpers.Add((read.Role,read,share,onCard));continue;}
            var own=WindowMemory.Read();var pauses=GC.GetTotalPauseDuration().TotalMilliseconds;
            PerformanceLog.Add("window-memory",shown?"in-sight":"hidden",null,null,("private",Mega(own.Private)),("in-use",Mega(own.InUse)),("data",Mega(own.Data)),
                ("reserved",Mega(own.Reserved)),("rest",Mega(own.Rest)),("processor",share),("seconds",seconds),("handles",read.Handles),
                ("gdi",GetGuiResources(GetCurrentProcess(),0)),("user",GetGuiResources(GetCurrentProcess(),1)),("threads",ThreadPool.ThreadCount),
                ("collections",GC.CollectionCount(2)),("pauses",pauses-pausesMs),("card",onCard));
            pausesMs=pauses;
        }
        foreach(var role in helpers.GroupBy(one=>one.Role))
            PerformanceLog.Add("helper",role.Key,null,null,("count",role.Count()),("private",Mega(role.Sum(one=>one.Reading.Private))),("in-use",Mega(role.Sum(one=>one.Reading.InUse))),
                ("processor",role.Any(one=>one.Share is not null)?role.Sum(one=>one.Share??0):null),("handles",role.Sum(one=>one.Reading.Handles)),
                ("card",role.Any(one=>one.Card is not null)?role.Sum(one=>one.Card??0):null));
        foreach(var gone in spent.Keys.Where(who=>!seen.Contains(who)).ToArray())spent.Remove(gone);

        // How busy everything else was: a slow moment may not be Scout's.
        var status=new MemoryStatus{Size=(uint)Marshal.SizeOf<MemoryStatus>()};
        bool known=GlobalMemoryStatusEx(ref status);
        double? busy=null;
        if(GetSystemTimes(out long idle,out long kernel,out long user))
        {
            long all=kernel+user;
            if(machine.Busy!=0&&all>machine.Busy)busy=100-100.0*(idle-machine.Idle)/(all-machine.Busy);
            machine=(idle,all);
        }
        // Asking for the load of the card starts measuring it: only when somebody already does.
        PerformanceLog.Add("machine",SemanticPower.OnBattery()==true?"battery":"plugged",null,null,("processor",busy),("memory",known?status.Load:null),
            ("free",known?Mega((long)status.Available):null),("card-others",GpuContention.Process.Sampling?GpuContention.Process.ExternalLoad:null));
        if(!machineTold){machineTold=true;TellMachine(known?Mega((long)status.Total):null);}
    }

    static double Mega(long bytes)=>bytes/1048576.0;

    /// <summary>What the machine is made of, once: its kind of processor and cards, never its name.</summary>
    static void TellMachine(double? memory)
    {
        PerformanceLog.Add("made-of","system",null,null,("build",Environment.OSVersion.Version.Build),("cores",Environment.ProcessorCount),("memory",memory),("screens",GetSystemMetrics(80)));
        try
        {
            using var query=new ManagementObjectSearcher("SELECT Name FROM Win32_VideoController");query.Options.Timeout=TimeSpan.FromSeconds(3);
            using var found=query.Get();
            foreach(ManagementObject one in found)using(one)PerformanceLog.Add("made-of","card",null,Word(one["Name"] as string));
        }
        catch(Exception error) when(error is ManagementException or COMException or UnauthorizedAccessException){}
        PerformanceLog.Add("made-of","processor",null,Word(Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0","ProcessorNameString",null) as string));
    }

    internal static string Word(string? name)
    {
        string word=string.Concat((name??"").Trim().Select(letter=>char.IsAsciiLetterOrDigit(letter)?letter:'-'));
        while(word.Contains("--"))word=word.Replace("--","-");
        return word.Length>DiagnosticEventLog.MaxTokenLength?word[..DiagnosticEventLog.MaxTokenLength]:word;
    }

    // --- The processes

    /// <summary>What a helper does, by the first of its own arguments. Anything else has no name here.</summary>
    internal static string RoleOf(string program,string command)=>Path.GetFileNameWithoutExtension(program).ToLowerInvariant() switch
    {
        "scout"=>command.Contains("--native-embedding-worker")?"meaning":command.Contains("--dictation-worker")?"dictation":command.Contains("--media-visual-worker")?"pictures"
            :command.Contains("--media-ocr-worker")?"ocr":command.Contains("--pdf-text-worker")?"pdf-text":command.Contains("--settings-focus-worker")?"settings-focus":"scout-other",
        "llama-server"=>"dictation-large",
        "whisper-cli" or "whisper-server"=>"transcription",
        "ffmpeg" or "ffprobe"=>"video",
        "msedgewebview2"=>command.Contains("--type=renderer")?"web-page":command.Contains("--type=gpu-process")?"web-graphics":command.Contains("--type=")?"web-service":"web-browser",
        "scout.keybridge"=>"windows-key",
        "conhost"=>"console",
        _=>"other",
    };

    /// <summary>Scout and the processes it works with. An application opened from Scout is also born from it, but what it
    /// holds, and what it opens in turn, is not Scout's.</summary>
    static List<(int Id,Reading Reading)> Tree(int root)
    {
        var found=new List<(int Id,Reading Reading)>();
        if(Reading.Of(root,"Scout.exe") is not {} scout)return found;
        found.Add((root,scout));
        IntPtr all=CreateToolhelp32Snapshot(2,0);
        if(all==new IntPtr(-1))return found;
        var children=new Dictionary<int,List<(int,string)>>();
        try
        {
            var one=new ProcessEntry{Size=(uint)Marshal.SizeOf<ProcessEntry>()};
            for(bool more=Process32FirstW(all,ref one);more;more=Process32NextW(all,ref one))
            {
                if(!children.TryGetValue((int)one.Parent,out var list))children[(int)one.Parent]=list=[];
                list.Add(((int)one.Id,one.Program));
            }
        }
        finally{CloseHandle(all);}
        var met=new HashSet<int>{root};
        for(int i=0;i<found.Count&&found.Count<64;i++)
            if(children.TryGetValue(found[i].Id,out var list))
                foreach(var (id,program) in list)
                    if(met.Add(id)&&Reading.Of(id,program) is {Mine:true} read)found.Add((id,read));
        return found;
    }

    readonly record struct Reading(string Role,long Private,long InUse,long Processor,uint Handles,long Born,bool Mine)
    {
        static readonly long Started=BornAt(GetCurrentProcess());
        static long BornAt(IntPtr process)=>GetProcessTimes(process,out long born,out _,out _,out _)?born:0;

        internal static Reading? Of(int id,string program)
        {
            IntPtr process=OpenProcess(0x1000,false,id);
            if(process==IntPtr.Zero)return null;
            try
            {
                var memory=new Counters{Size=Marshal.SizeOf<Counters>()};
                if(!GetProcessTimes(process,out long born,out _,out long kernel,out long user)||!GetProcessMemoryInfo(process,ref memory,memory.Size))return null;
                // Windows gives the numbers of processes again: one that is older than Scout was never its helper.
                if(born<Started)return null;
                GetProcessHandleCount(process,out uint handles);
                string role=id==Environment.ProcessId?"window":RoleOf(program,CommandOf(process));
                return new(role,(long)memory.Private,(long)memory.WorkingSet,kernel+user,handles,born,role!="other"||Inside(process));
            }
            finally{CloseHandle(process);}
        }

        // A tool without a name here is still a helper when it lives with Scout or in its profile. Where it lives is not kept.
        static bool Inside(IntPtr process)
        {
            var path=new System.Text.StringBuilder(1024);int length=path.Capacity;
            if(!QueryFullProcessImageNameW(process,0,path,ref length))return false;
            return new[]{AppContext.BaseDirectory,ScoutSettings.DataDirectory}.Any(folder=>path.ToString().StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder))+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase));
        }

        // Read only to know which helper it is. It may carry paths, so it goes no further than RoleOf.
        static string CommandOf(IntPtr process)
        {
            _=NtQueryInformationProcess(process,60,IntPtr.Zero,0,out int size);
            if(size is <=0 or >1<<17)return "";
            IntPtr buffer=Marshal.AllocHGlobal(size);
            try
            {
                if(NtQueryInformationProcess(process,60,buffer,size,out _)!=0)return "";
                int bytes=(ushort)Marshal.ReadInt16(buffer);
                IntPtr words=Marshal.ReadIntPtr(buffer,IntPtr.Size);
                return words==IntPtr.Zero?"":Marshal.PtrToStringUni(words,bytes/2)??"";
            }
            finally{Marshal.FreeHGlobal(buffer);}
        }
    }

    /// <summary>Memory each process has asked of the graphics card. «Dedicated Usage» only adds up along the day; this one does not.</summary>
    sealed class CardMemory:IDisposable
    {
        IntPtr query,counter;
        internal CardMemory()
        {
            if(PdhOpenQueryW(null,IntPtr.Zero,out query)!=0){query=IntPtr.Zero;return;}
            if(PdhAddEnglishCounterW(query,@"\GPU Process Memory(*)\Total Committed",IntPtr.Zero,out counter)!=0)Dispose();
        }
        internal Dictionary<int,double> Read()
        {
            var found=new Dictionary<int,double>();
            if(query==IntPtr.Zero||PdhCollectQueryData(query)!=0)return found;
            uint bytes=0;
            if(PdhGetFormattedCounterArrayW(counter,0x200,ref bytes,out uint count,IntPtr.Zero)!=0x800007D2||bytes==0)return found;
            IntPtr buffer=Marshal.AllocHGlobal((int)bytes);
            try
            {
                if(PdhGetFormattedCounterArrayW(counter,0x200,ref bytes,out count,buffer)!=0)return found;
                int size=Marshal.SizeOf<CounterItem>();
                for(int i=0;i<count;i++)
                {
                    var item=Marshal.PtrToStructure<CounterItem>(buffer+i*size);
                    // «pid_1234_luid_…», one for each card.
                    if(item.Status is 0 or 1&&Marshal.PtrToStringUni(item.Name)?.Split('_') is ["pid",var number,..]&&int.TryParse(number,out int id))found[id]=found.GetValueOrDefault(id)+item.Value;
                }
            }
            finally{Marshal.FreeHGlobal(buffer);}
            return found;
        }
        public void Dispose(){if(query!=IntPtr.Zero)_=PdhCloseQuery(query);query=IntPtr.Zero;}
    }

    [StructLayout(LayoutKind.Sequential)]struct CounterItem{public IntPtr Name;public uint Status;public double Value;}
    [StructLayout(LayoutKind.Sequential)]struct MemoryStatus{public uint Size,Load;public ulong Total,Available,TotalPage,AvailablePage,TotalVirtual,AvailableVirtual,Extended;}
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct ProcessEntry
    {
        public uint Size,Usage,Id;public nuint Heap;public uint Module,Threads,Parent;public int Priority;public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)]public string Program;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Counters{public int Size;public uint PageFaults;public nuint PeakWorkingSet,WorkingSet,PeakPaged,Paged,PeakNonPaged,NonPaged,Pagefile,PeakPagefile,Private;}

    [DllImport("kernel32.dll")]static extern IntPtr GetCurrentProcess();
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("kernel32.dll",CharSet=CharSet.Unicode)][return:MarshalAs(UnmanagedType.Bool)]static extern bool QueryFullProcessImageNameW(IntPtr process,int flags,System.Text.StringBuilder path,ref int length);
    [DllImport("kernel32.dll",SetLastError=true)]static extern IntPtr OpenProcess(uint access,bool inherit,int id);
    [DllImport("kernel32.dll")]static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")]static extern IntPtr CreateToolhelp32Snapshot(uint what,uint process);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]static extern bool Process32FirstW(IntPtr snapshot,ref ProcessEntry entry);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]static extern bool Process32NextW(IntPtr snapshot,ref ProcessEntry entry);
    [DllImport("kernel32.dll")]static extern bool GetProcessTimes(IntPtr process,out long created,out long exited,out long kernel,out long user);
    [DllImport("kernel32.dll")]static extern bool GetProcessHandleCount(IntPtr process,out uint count);
    [DllImport("kernel32.dll",EntryPoint="K32GetProcessMemoryInfo")]static extern bool GetProcessMemoryInfo(IntPtr process,ref Counters counters,int size);
    [DllImport("kernel32.dll")]static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
    [DllImport("kernel32.dll")]static extern bool GetSystemTimes(out long idle,out long kernel,out long user);
    [DllImport("ntdll.dll")]static extern int NtQueryInformationProcess(IntPtr process,int what,IntPtr buffer,int size,out int needed);
    [DllImport("user32.dll")]static extern uint GetGuiResources(IntPtr process,uint which);
    [DllImport("user32.dll")]static extern int GetSystemMetrics(int index);
    [DllImport("pdh.dll",CharSet=CharSet.Unicode)]static extern uint PdhOpenQueryW(string? source,IntPtr user,out IntPtr query);
    [DllImport("pdh.dll",CharSet=CharSet.Unicode)]static extern uint PdhAddEnglishCounterW(IntPtr query,string path,IntPtr user,out IntPtr counter);
    [DllImport("pdh.dll")]static extern uint PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll",CharSet=CharSet.Unicode)]static extern uint PdhGetFormattedCounterArrayW(IntPtr counter,uint format,ref uint bytes,out uint count,IntPtr items);
    [DllImport("pdh.dll")]static extern uint PdhCloseQuery(IntPtr query);
}
