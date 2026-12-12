using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Scout.Ntfs.Service;

internal static class ServiceHost
{
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]delegate void ServiceMain(uint argc,IntPtr argv);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]delegate void Handler(uint control);
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]struct Entry{[MarshalAs(UnmanagedType.LPWStr)]public string? Name;public ServiceMain? Main;}
    [StructLayout(LayoutKind.Sequential)]struct Status{public uint Type,State,Controls,Error,Specific,Checkpoint,Wait;}
    public static int Run(string name,Func<CancellationToken,Task> run)
    {
        using var stop=new CancellationTokenSource();IntPtr handle=IntPtr.Zero;
        object statusGate=new();
        var status=new Status{Type=0x10,State=2,Wait=15000,Checkpoint=1};
        Handler handler=control=>{lock(statusGate){if(control is 1 or 5){status.State=3;status.Controls=0;status.Wait=15000;if(handle!=IntPtr.Zero)SetServiceStatus(handle,ref status);stop.Cancel();}else if(handle!=IntPtr.Zero)SetServiceStatus(handle,ref status);}};
        ServiceMain main=(_,_)=>
        {
            handle=RegisterServiceCtrlHandler(name,handler);if(handle==IntPtr.Zero)return;
            lock(statusGate){SetServiceStatus(handle,ref status);}
            try
            {
                lock(statusGate){status.State=4;status.Controls=5;status.Checkpoint=status.Wait=0;SetServiceStatus(handle,ref status);}
                run(stop.Token).GetAwaiter().GetResult();
            }
            catch(OperationCanceledException)when(stop.IsCancellationRequested){}
            catch
            {
                lock(statusGate){status.Error=1064;status.Specific=0;status.State=3;status.Controls=0;status.Checkpoint=0;status.Wait=0;SetServiceStatus(handle,ref status);}
                try{stop.Cancel();}catch(ObjectDisposedException){}
            }
            finally
            {
                lock(statusGate){status.State=1;status.Controls=0;status.Checkpoint=0;status.Wait=0;SetServiceStatus(handle,ref status);}
            }
        };
        bool result=StartServiceCtrlDispatcher([new(){Name=name,Main=main},new()]);
        GC.KeepAlive(main);GC.KeepAlive(handler);
        if(!result)throw new Win32Exception(Marshal.GetLastWin32Error());return 0;
    }
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]static extern bool StartServiceCtrlDispatcher([In]Entry[] entries);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]static extern IntPtr RegisterServiceCtrlHandler(string name,Handler handler);
    [DllImport("advapi32.dll",SetLastError=true)]static extern bool SetServiceStatus(IntPtr service,ref Status status);
}
