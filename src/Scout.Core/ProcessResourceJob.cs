using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Scout.Core;

// The job owns only the model worker and its descendants, never the WPF host.
public sealed class ProcessResourceJob : IDisposable
{
    readonly SafeFileHandle job;
    readonly object gate=new();
    int currentCpuPercent;
    public ProcessResourceJob(long committedBytes,int cpuPercent)
    {
        if(committedBytes<64L*1024*1024||cpuPercent is <1 or >100)throw new ArgumentOutOfRangeException(nameof(committedBytes));
        job=CreateJobObject(IntPtr.Zero,null);if(job.IsInvalid)throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            var limits=new JobLimits();limits.Basic.LimitFlags=0x2000|0x100|0x200;
            limits.ProcessMemoryLimit=(UIntPtr)(ulong)committedBytes;limits.JobMemoryLimit=(UIntPtr)(ulong)committedBytes;
            if(!SetMemory(job,9,ref limits,(uint)Marshal.SizeOf<JobLimits>()))throw new Win32Exception(Marshal.GetLastWin32Error());
            SetCpuPercent(cpuPercent);
        }
        catch{job.Dispose();throw;}
    }
    public int CurrentCpuPercent{get{lock(gate)return currentCpuPercent;}}
    public void SetCpuPercent(int cpuPercent)
    {
        if(cpuPercent is <1 or >100)throw new ArgumentOutOfRangeException(nameof(cpuPercent));
        lock(gate)
        {
            var cpu=new CpuLimits{Flags=1|4,Rate=(uint)(cpuPercent*100)};
            if(!SetCpu(job,15,ref cpu,(uint)Marshal.SizeOf<CpuLimits>()))throw new Win32Exception(Marshal.GetLastWin32Error());
            currentCpuPercent=cpuPercent;
        }
    }
    public uint CpuRate
    {get{if(!QueryCpu(job,15,out var cpu,(uint)Marshal.SizeOf<CpuLimits>(),IntPtr.Zero))throw new Win32Exception(Marshal.GetLastWin32Error());return cpu.Rate;}}
    public void Assign(Process process){if(!AssignProcessToJobObject(job,process.Handle))throw new Win32Exception(Marshal.GetLastWin32Error());}
    public void Dispose()=>job.Dispose();
    [StructLayout(LayoutKind.Sequential)]struct CpuLimits{public uint Flags,Rate;}
    [StructLayout(LayoutKind.Sequential)]struct BasicLimits{public long PerProcessUserTimeLimit,PerJobUserTimeLimit;public uint LimitFlags;public UIntPtr MinimumWorkingSetSize,MaximumWorkingSetSize;public uint ActiveProcessLimit;public UIntPtr Affinity;public uint PriorityClass,SchedulingClass;}
    [StructLayout(LayoutKind.Sequential)]struct IoCounters{public ulong ReadOperationCount,WriteOperationCount,OtherOperationCount,ReadTransferCount,WriteTransferCount,OtherTransferCount;}
    [StructLayout(LayoutKind.Sequential)]struct JobLimits{public BasicLimits Basic;public IoCounters Io;public UIntPtr ProcessMemoryLimit,JobMemoryLimit,PeakProcessMemoryUsed,PeakJobMemoryUsed;}
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]static extern SafeFileHandle CreateJobObject(IntPtr attributes,string? name);
    [DllImport("kernel32.dll",EntryPoint="SetInformationJobObject",SetLastError=true)]static extern bool SetMemory(SafeFileHandle job,int info,ref JobLimits limits,uint length);
    [DllImport("kernel32.dll",EntryPoint="SetInformationJobObject",SetLastError=true)]static extern bool SetCpu(SafeFileHandle job,int info,ref CpuLimits limits,uint length);
    [DllImport("kernel32.dll",EntryPoint="QueryInformationJobObject",SetLastError=true)]static extern bool QueryCpu(SafeFileHandle job,int info,out CpuLimits limits,uint length,IntPtr returned);
    [DllImport("kernel32.dll",SetLastError=true)]static extern bool AssignProcessToJobObject(SafeFileHandle job,IntPtr process);
}
