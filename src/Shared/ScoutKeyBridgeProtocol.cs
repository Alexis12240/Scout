#nullable enable
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
namespace Scout.Shell;

// This protocol exposes only a physical-tap notification and capture lifetime.
// There are no paths, commands, key sequences or general privileged operations.
internal static class ScoutKeyBridgeProtocol
{
    internal const int Ping=1,Ack=2,Tap=3,Stop=4,Heartbeat=5,Delivered=6,Pending=7,ForegroundGrant=8,TapShow=9,TapHide=10,ActivationResult=11,ChannelFailures=12;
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
    internal static bool Peer(IntPtr window,string executable)
    {
        if(window==IntPtr.Zero||!IsWindow(window))return false;
        GetWindowThreadProcessId(window,out uint pid);
        try
        {
            using var process=Process.GetProcessById((int)pid);
            if(process.SessionId!=Process.GetCurrentProcess().SessionId)return false;
            IntPtr handle=OpenProcess(0x1000,false,pid);if(handle==IntPtr.Zero)return false;
            try{var path=new StringBuilder(32768);uint length=(uint)path.Capacity;return QueryFullProcessImageName(handle,0,path,ref length)&&string.Equals(Path.GetFullPath(path.ToString()),Path.GetFullPath(executable),StringComparison.OrdinalIgnoreCase);}
            finally{CloseHandle(handle);}
        }
        catch(ArgumentException){return false;}catch(InvalidOperationException){return false;}catch(System.ComponentModel.Win32Exception){return false;}catch(IOException){return false;}
    }
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll")]internal static extern bool IsWindow(IntPtr window);
    [DllImport("user32.dll")]internal static extern uint GetWindowThreadProcessId(IntPtr window,out uint pid);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]internal static extern IntPtr FindWindowEx(IntPtr parent,IntPtr after,string? className,string name);
    [DllImport("user32.dll")]internal static extern bool PostMessage(IntPtr window,uint message,IntPtr wParam,IntPtr lParam);
    [DllImport("user32.dll",SetLastError=true)]internal static extern IntPtr SendMessageTimeout(IntPtr window,uint message,IntPtr wParam,IntPtr lParam,uint flags,uint timeout,out UIntPtr result);
    [DllImport("kernel32.dll",SetLastError=true)]static extern IntPtr OpenProcess(uint access,bool inherit,uint pid);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]static extern bool QueryFullProcessImageName(IntPtr process,uint flags,StringBuilder name,ref uint size);
    [DllImport("kernel32.dll")]static extern bool CloseHandle(IntPtr handle);
}
