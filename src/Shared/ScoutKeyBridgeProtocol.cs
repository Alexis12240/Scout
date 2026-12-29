#nullable enable
using System;
using System.Buffers;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;
namespace Scout.Shell;

// This protocol exposes only a physical-tap notification and capture lifetime.
// There are no paths, commands, key sequences or general privileged operations.
internal static class ScoutKeyBridgeProtocol
{
    internal const int Ping=1,Ack=2,Tap=3,Stop=4,Heartbeat=5,Delivered=6,Pending=7,ForegroundGrant=8,TapShow=9,TapHide=10,ActivationResult=11,ChannelFailures=12,HoldStarted=13,HoldReleased=14,HoldBroken=15;
    /// <summary>The first version whose helper tells when the key is held. The value of its Ack says whether Scout wants to know.</summary>
    internal const int HoldProtocol=5;
    const uint SmtoAbortIfHung=0x0002;
    const uint ProcessQueryLimitedInformation=0x1000;
    const uint Synchronize=0x00100000;
    const uint WaitTimeout=258;
    const uint StillActive=259;
    static readonly uint currentSessionId=unchecked((uint)Process.GetCurrentProcess().SessionId);
    internal static IntPtr Packet(int operation,int value=0)=>new(unchecked((long)((uint)value<<8|(uint)operation)));
    internal static int Operation(IntPtr packet)=>(int)((ulong)packet.ToInt64()&255);
    internal static int Value(IntPtr packet)=>(int)(((ulong)packet.ToInt64()>>8)&0xFFFFFF);
    internal const string Source="Scout.KeyboardBridge/v1";
    internal static string Sid {get {using var identity=WindowsIdentity.GetCurrent();return identity.User!.Value;}}
    internal static string Scope(string sid)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sid)))[..16];
    internal static string TargetName=>"Scout.KeyTarget.v1."+Scope(Sid)+"."+Process.GetCurrentProcess().SessionId;
    internal static string DirectoryPath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Scout Keyboard",Scope(Sid));
    internal static string Executable=>Path.Combine(DirectoryPath,"Scout.KeyBridge.exe");
    internal static string Launcher=>Path.Combine(DirectoryPath,"Scout.KeyBridge.Launch.exe");
    internal static string TaskName=>"Scout Keyboard Bridge ("+Sid+")";
    internal static readonly uint ActivationContextMessage=RegisterWindowMessage("Scout.KeyboardBridge.ActivationContext.v1");
    internal static readonly uint ActivationTargetMessage=RegisterWindowMessage("Scout.KeyboardBridge.ActivationTarget.v1");
    internal static readonly uint Message=RegisterWindowMessage("Scout.KeyboardBridge.Protocol.v1");

    internal static bool IsResponsive(IntPtr window,uint timeoutMs=250)
        =>window!=IntPtr.Zero&&IsWindow(window)&&SendMessageTimeout(window,0,IntPtr.Zero,IntPtr.Zero,SmtoAbortIfHung,timeoutMs,out _)!=IntPtr.Zero;

    internal static bool IsMessageOnlyTarget(IntPtr window,string expectedTitle)
    {
        if(window==IntPtr.Zero||!IsWindow(window)||GetAncestor(window,1)==GetDesktopWindow())return false;
        char[] buffer=ArrayPool<char>.Shared.Rent(256);
        try
        {
            int length=GetWindowText(window,buffer,buffer.Length);
            return length>0&&buffer.AsSpan(0,length).SequenceEqual(expectedTitle.AsSpan());
        }
        finally{ArrayPool<char>.Shared.Return(buffer);}
    }

    internal static bool Peer(IntPtr window,string executable)
    {
        using var cache=new PeerIdentityCache();
        return cache.Matches(window,executable);
    }

    internal sealed class PeerIdentityCache : IDisposable
    {
        IntPtr cachedWindow;
        uint cachedPid;
        string cachedExecutable="";
        string normalizedExecutable="";
        SafeProcessHandle? cachedHandle;
        bool canWait;

        internal bool Matches(IntPtr window,string executable)
        {
            if(window==IntPtr.Zero||!IsWindow(window))
            {
                Reset();
                return false;
            }
            GetWindowThreadProcessId(window,out uint pid);
            if(pid==0)
            {
                Reset();
                return false;
            }
            if(cachedHandle is not null&&!cachedHandle.IsInvalid&&!cachedHandle.IsClosed&&window==cachedWindow&&pid==cachedPid&&string.Equals(executable,cachedExecutable,StringComparison.OrdinalIgnoreCase))
            {
                if(IsProcessAlive(cachedHandle,canWait))return true;
                Reset();
                return false;
            }
            Reset();
            try
            {
                if(!ProcessIdToSessionId(pid,out uint sessionId)||sessionId!=currentSessionId)return false;
                bool waitable=true;
                SafeProcessHandle handle=OpenProcessHandle(ProcessQueryLimitedInformation|Synchronize,false,pid);
                if(handle.IsInvalid)
                {
                    handle.Dispose();
                    waitable=false;
                    handle=OpenProcessHandle(ProcessQueryLimitedInformation,false,pid);
                }
                if(handle.IsInvalid)
                {
                    handle.Dispose();
                    return false;
                }
                bool matched=false;
                try
                {
                    string expected=string.Equals(executable,cachedExecutable,StringComparison.OrdinalIgnoreCase)&&normalizedExecutable.Length>0
                        ?normalizedExecutable
                        :Path.GetFullPath(executable);
                    if(TryGetProcessImagePath(handle.DangerousGetHandle(),out string? actual)&&actual is not null&&string.Equals(Path.GetFullPath(actual),expected,StringComparison.OrdinalIgnoreCase))
                    {
                        cachedWindow=window;
                        cachedPid=pid;
                        cachedExecutable=executable;
                        normalizedExecutable=expected;
                        cachedHandle=handle;
                        canWait=waitable;
                        matched=true;
                    }
                }
                finally
                {
                    if(!matched)handle.Dispose();
                }
                return matched;
            }
            catch(ArgumentException){return false;}
            catch(InvalidOperationException){return false;}
            catch(System.ComponentModel.Win32Exception){return false;}
            catch(IOException){return false;}
        }

        internal void Reset()
        {
            cachedWindow=IntPtr.Zero;
            cachedPid=0;
            cachedHandle?.Dispose();
            cachedHandle=null;
            canWait=false;
        }

        public void Dispose()=>Reset();
    }

    static bool IsProcessAlive(SafeProcessHandle handle,bool canWait)
    {
        if(canWait)return WaitForSingleObject(handle,0)==WaitTimeout;
        return GetExitCodeProcess(handle,out uint exitCode)&&exitCode==StillActive;
    }

    internal static bool IsProcessRunningAt(string processName,string executablePath)
    {
        if(string.IsNullOrWhiteSpace(processName)||string.IsNullOrWhiteSpace(executablePath))return false;
        string fullTarget=Path.GetFullPath(executablePath);
        var processes=Process.GetProcessesByName(processName);
        try
        {
            foreach(var process in processes)
            {
                try
                {
                    if(TryGetProcessImagePath(process.Handle,out string? actual)&&!string.IsNullOrWhiteSpace(actual)
                        &&string.Equals(Path.GetFullPath(actual),fullTarget,StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
                catch(Exception error) when(error is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
                {
                }
            }
            return false;
        }
        finally
        {
            foreach(var process in processes)process.Dispose();
        }
    }

    static bool TryGetProcessImagePath(IntPtr processHandle,out string? path)
    {
        int capacity=1024;
        for(int attempt=0;attempt<4;attempt++)
        {
            char[] buffer=ArrayPool<char>.Shared.Rent(capacity);
            try
            {
                uint length=(uint)buffer.Length;
                if(QueryFullProcessImageName(processHandle,0,buffer,ref length))
                {
                    path=new string(buffer,0,(int)length);
                    return true;
                }
                if(Marshal.GetLastWin32Error()!=122)
                {
                    path=null;
                    return false;
                }
            }
            finally{ArrayPool<char>.Shared.Return(buffer);}
            capacity*=2;
        }
        path=null;
        return false;
    }

    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll")]internal static extern bool IsWindow(IntPtr window);
    [DllImport("user32.dll")]static extern IntPtr GetDesktopWindow();
    [DllImport("user32.dll")]static extern IntPtr GetAncestor(IntPtr window,uint flags);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern int GetWindowText(IntPtr window,[Out] char[] text,int maxCount);
    [DllImport("user32.dll")]internal static extern uint GetWindowThreadProcessId(IntPtr window,out uint pid);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]internal static extern IntPtr FindWindowEx(IntPtr parent,IntPtr after,string? className,string name);
    [DllImport("user32.dll")]internal static extern bool PostMessage(IntPtr window,uint message,IntPtr wParam,IntPtr lParam);
    [DllImport("user32.dll",SetLastError=true)]internal static extern IntPtr SendMessageTimeout(IntPtr window,uint message,IntPtr wParam,IntPtr lParam,uint flags,uint timeout,out UIntPtr result);
    [DllImport("kernel32.dll",EntryPoint="OpenProcess",SetLastError=true)]static extern SafeProcessHandle OpenProcessHandle(uint access,bool inherit,uint pid);
    [DllImport("kernel32.dll",SetLastError=true)]static extern bool ProcessIdToSessionId(uint pid,out uint sessionId);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]static extern bool QueryFullProcessImageName(IntPtr process,uint flags,[Out] char[] name,ref uint size);
    [DllImport("kernel32.dll",SetLastError=true)]static extern uint WaitForSingleObject(SafeProcessHandle handle,uint millis);
    [DllImport("kernel32.dll",SetLastError=true)]static extern bool GetExitCodeProcess(SafeProcessHandle handle,out uint exitCode);
}
