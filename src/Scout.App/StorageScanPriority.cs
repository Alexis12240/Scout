using System;
using System.Runtime.InteropServices;
using System.Threading;
namespace Scout;

/// <summary>Synchronous filesystem scans on their dedicated worker only.
/// Never changes the launcher process or UI priority.</summary>
internal sealed class StorageScanPriority:IDisposable
{
    readonly bool entered;
    internal bool Active=>entered;
    internal StorageScanPriority(){entered=SetThreadPriority(GetCurrentThread(),0x10000);}
    public void Dispose(){if(entered)SetThreadPriority(GetCurrentThread(),0x20000);}
    [DllImport("kernel32.dll")]static extern IntPtr GetCurrentThread();
    [DllImport("kernel32.dll")][return:MarshalAs(UnmanagedType.Bool)]static extern bool SetThreadPriority(IntPtr thread,int priority);
}
