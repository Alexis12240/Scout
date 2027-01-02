using System;
using System.Runtime.InteropServices;
namespace Scout;
/// <summary>What the memory of Scout's own window is made of. Private: only its own, without what Windows shares between programs.
/// Data: what its code holds. Reserved: what .NET keeps on top of the data. The rest is drawing, drivers and the web pages' side.</summary>
internal readonly record struct WindowMemory(DateTime At,long InUse,long Private,long Data,long Reserved)
{
    internal long Rest=>Math.Max(0,Private-Data-Reserved);
    internal static WindowMemory Read()
    {
        var gc=GC.GetGCMemoryInfo(GCKind.Any);
        // Before the first collection there is no reading of it.
        long data=gc.Index>0?gc.HeapSizeBytes-gc.FragmentedBytes:GC.GetTotalMemory(false),committed=Math.Max(data,gc.TotalCommittedBytes);
        var counters=new Counters{Size=Marshal.SizeOf<Counters>()};
        if(!GetProcessMemoryInfo(GetCurrentProcess(),ref counters,counters.Size))return new(DateTime.Now,Environment.WorkingSet,0,data,committed-data);
        return new(DateTime.Now,(long)counters.WorkingSet,(long)counters.PrivateUsage,data,committed-data);
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Counters
    {
        public int Size;public uint PageFaults;
        public nuint PeakWorkingSet,WorkingSet,PeakPaged,Paged,PeakNonPaged,NonPaged,Pagefile,PeakPagefile,PrivateUsage;
    }
    [DllImport("kernel32.dll")]
    static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll",EntryPoint="K32GetProcessMemoryInfo",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool GetProcessMemoryInfo(IntPtr process,ref Counters counters,int size);
}
