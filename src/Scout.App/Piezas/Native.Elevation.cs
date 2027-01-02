using System;
using System.Runtime.InteropServices;

namespace Scout;

internal static partial class Native
{
    [DllImport("kernel32.dll",EntryPoint="OpenProcess",SetLastError=true)]static extern IntPtr OpenProcessLimited(uint access,[MarshalAs(UnmanagedType.Bool)]bool inherit,uint pid);
    [DllImport("kernel32.dll",EntryPoint="CloseHandle")]static extern bool CloseKernelHandle(IntPtr handle);
    [DllImport("advapi32.dll",SetLastError=true)]static extern bool OpenProcessToken(IntPtr process,uint access,out IntPtr token);
    [DllImport("advapi32.dll",SetLastError=true)]static extern bool GetTokenInformation(IntPtr token,int information,out int value,int size,out int written);
    internal delegate void ForegroundChanged(IntPtr hook,uint change,IntPtr window,int item,int child,uint thread,uint time);
    [DllImport("user32.dll")]static extern IntPtr SetWinEventHook(uint first,uint last,IntPtr module,ForegroundChanged heard,uint pid,uint thread,uint flags);
    [DllImport("user32.dll")]internal static extern bool UnhookWinEvent(IntPtr hook);
    /// <summary>Tells each time another program comes to the front. Whoever asks keeps <paramref name="heard"/> alive.</summary>
    internal static IntPtr WatchForeground(ForegroundChanged heard)=>SetWinEventHook(3,3,IntPtr.Zero,heard,0,0,2);

    /// <summary>Whether a program runs as administrator. Its token is closed to the others, and that is already an answer.</summary>
    internal static bool Elevated(uint pid)
    {
        const uint queryLimited=0x1000,tokenQuery=8;const int tokenElevation=20,accessDenied=5;
        IntPtr process=pid==0?IntPtr.Zero:OpenProcessLimited(queryLimited,false,pid);
        if(process==IntPtr.Zero)return false;
        try
        {
            if(!OpenProcessToken(process,tokenQuery,out IntPtr token))return Marshal.GetLastWin32Error()==accessDenied;
            try{return GetTokenInformation(token,tokenElevation,out int elevated,sizeof(int),out _)&&elevated!=0;}
            finally{CloseKernelHandle(token);}
        }
        finally{CloseKernelHandle(process);}
    }
}
