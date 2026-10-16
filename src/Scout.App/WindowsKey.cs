using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Threading;
using Scout.Core;
namespace Scout;
internal sealed class WindowsKey : IDisposable
{
    delegate IntPtr Callback(int code,IntPtr message,IntPtr data);
    [StructLayout(LayoutKind.Sequential)]struct KeyInfo{public uint Key,Scan,Flags,Time;public UIntPtr Extra;}
    [DllImport("user32.dll",SetLastError=true)]static extern IntPtr SetWindowsHookEx(int id,Callback callback,IntPtr module,uint thread);
    [DllImport("user32.dll")]static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")]static extern IntPtr CallNextHookEx(IntPtr hook,int code,IntPtr message,IntPtr data);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]static extern IntPtr GetModuleHandle(string? name);
    [DllImport("user32.dll")]static extern short GetAsyncKeyState(int key);
    readonly Microsoft.Win32.SessionSwitchEventHandler sessionChanged;
    readonly Callback keyboard,mouse;readonly WinTap state=new();readonly Action toggle;IntPtr hook,mouseHook;
    readonly Thread thread;Dispatcher? hookDispatcher;Exception? startupError;int disposed;
    internal bool IsRunning=>thread.IsAlive&&hook!=IntPtr.Zero&&mouseHook!=IntPtr.Zero&&Volatile.Read(ref disposed)==0;
    internal WindowsKey(Action toggle)
    {
        this.toggle=toggle;keyboard=Keyboard;mouse=Mouse;
        sessionChanged=(_,_)=>{var dispatcher=hookDispatcher;if(dispatcher is not null&&!dispatcher.HasShutdownStarted)dispatcher.BeginInvoke(new Action(()=>{state.Reset();RemoveHooks();try{InstallHooks();}catch{/* Keep the alternate hotkey available after session changes. */}}));};
        using var ready=new ManualResetEventSlim();
        thread=new Thread(()=>
        {
            try{hookDispatcher=Dispatcher.CurrentDispatcher;InstallHooks();}
            catch(Exception ex){startupError=ex;}
            finally{ready.Set();}
            try{if(startupError is null)Dispatcher.Run();}
            finally{RemoveHooks();}
        }){IsBackground=true,Name="Scout Windows key"};
        thread.Start();ready.Wait();
        if(startupError is not null){Dispose();throw startupError;}
        try{Microsoft.Win32.SystemEvents.SessionSwitch+=sessionChanged;}catch{Dispose();throw;}
    }
    void InstallHooks()
    {
        hook=SetWindowsHookEx(13,keyboard,GetModuleHandle(null),0);
        if(hook!=IntPtr.Zero)mouseHook=SetWindowsHookEx(14,mouse,GetModuleHandle(null),0);
        if(hook==IntPtr.Zero||mouseHook==IntPtr.Zero){RemoveHooks();throw new InvalidOperationException("Windows no permitió instalar el atajo. Usa el atajo alternativo o la bandeja.");}
    }
    void RemoveHooks(){if(hook!=IntPtr.Zero)UnhookWindowsHookEx(hook);if(mouseHook!=IntPtr.Zero)UnhookWindowsHookEx(mouseHook);hook=mouseHook=IntPtr.Zero;}
    IntPtr Keyboard(int code,IntPtr message,IntPtr data)
    {
        if(code>=0&&Volatile.Read(ref disposed)==0)
        {
            var k=Marshal.PtrToStructure<KeyInfo>(data);if((k.Flags&0x10)==0)
            {
                int m=message.ToInt32();bool down=m is 0x100 or 0x104;bool up=m is 0x101 or 0x105;
                if(down||up)
                {
                    bool modifier=down&&(k.Key is 0x5B or 0x5C)&&((GetAsyncKeyState(0x10)&0x8000)!=0||(GetAsyncKeyState(0x11)&0x8000)!=0||(GetAsyncKeyState(0x12)&0x8000)!=0);
                    if(state.Process((int)k.Key,down,modifier)){try{Native.KeyChord(0xE8);toggle();}catch{/* Never block the user's key release on failure. */}}
                }
            }
        }
        return CallNextHookEx(hook,code,message,data);
    }
    IntPtr Mouse(int code,IntPtr message,IntPtr data){if(code>=0&&message.ToInt32() is 0x201 or 0x204 or 0x207 or 0x20B or 0x20A or 0x20E)state.MouseUsed();return CallNextHookEx(mouseHook,code,message,data);}
    public void Dispose(){if(Interlocked.Exchange(ref disposed,1)!=0)return;try{Microsoft.Win32.SystemEvents.SessionSwitch-=sessionChanged;}catch{}hookDispatcher?.BeginInvokeShutdown(DispatcherPriority.Send);if(Thread.CurrentThread!=thread)thread.Join(1000);}
}
