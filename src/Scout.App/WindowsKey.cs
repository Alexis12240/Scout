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
    [StructLayout(LayoutKind.Sequential)]struct LastInput{public uint Size,Time;}
    [DllImport("user32.dll")]static extern bool GetLastInputInfo(ref LastInput input);
    readonly Microsoft.Win32.SessionSwitchEventHandler sessionChanged;
    readonly Callback keyboard,mouse;readonly WindowsModifierRouter state=new();readonly object stateLock=new();readonly Action toggle;readonly Action<WindowsReplay> replay;IntPtr hook,mouseHook;
    [StructLayout(LayoutKind.Sequential)]struct MouseInfo{public int X,Y;public uint Data,Flags,Time;public UIntPtr Extra;}
    long keyboardEvents,windowsEvents,detectedTaps,maskFailures,toggleFailures,refreshes;
    DispatcherTimer? healthTimer;
    readonly Thread thread;Dispatcher? hookDispatcher;Exception? startupError;int disposed,activeCallbacks;
    internal long FailedTaps=>Interlocked.Read(ref toggleFailures);
    internal long RefreshCount=>Interlocked.Read(ref refreshes);
    internal bool IsRunning=>thread.IsAlive&&Volatile.Read(ref hook)!=IntPtr.Zero&&Volatile.Read(ref mouseHook)!=IntPtr.Zero&&Volatile.Read(ref disposed)==0;
    internal string Report=>$"Eventos de teclado observados: {Interlocked.Read(ref keyboardEvents)} · eventos Windows: {Interlocked.Read(ref windowsEvents)} · pulsaciones solas: {Interlocked.Read(ref detectedTaps)} · fallos al evitar Inicio: {Interlocked.Read(ref maskFailures)} · fallos al solicitar Scout: {Interlocked.Read(ref toggleFailures)} · renovaciones preventivas: {Interlocked.Read(ref refreshes)}. Hilo y handles presentes no certifican que Windows siga entregando eventos.";
    static bool IsPhysicalKeyPressed(int key)=>(GetAsyncKeyState(key)&0x8000)!=0;
    internal WindowsKey(Action toggle,Action<WindowsReplay>? replay=null)
    {
        this.toggle=toggle;this.replay=replay??Native.ReplayWindowsChord;keyboard=Keyboard;mouse=Mouse;
        sessionChanged=(_,_)=>
        {
            if(Volatile.Read(ref disposed)!=0)return;
            var dispatcher=hookDispatcher;
            if(dispatcher is not null&&!dispatcher.HasShutdownStarted)
            {
                dispatcher.BeginInvoke(new Action(()=>
                {
                    if(Volatile.Read(ref disposed)!=0)return;
                    // Only reset router state when no chord/tap is physically active (e.g. Win+L lock).
                    IntPtr nextKeyboard=SetWindowsHookEx(13,keyboard,GetModuleHandle(null),0),nextMouse=IntPtr.Zero;
                    if(nextKeyboard!=IntPtr.Zero)nextMouse=SetWindowsHookEx(14,mouse,GetModuleHandle(null),0);
                    if(nextKeyboard!=IntPtr.Zero&&nextMouse!=IntPtr.Zero)
                    {
                        var previousKeyboard=Volatile.Read(ref hook);var previousMouse=Volatile.Read(ref mouseHook);
                        Volatile.Write(ref hook,nextKeyboard);Volatile.Write(ref mouseHook,nextMouse);
                        lock(stateLock){if(state.CanRenew(IsPhysicalKeyPressed))state.Reset();}
                        if(previousKeyboard!=IntPtr.Zero)UnhookWindowsHookEx(previousKeyboard);
                        if(previousMouse!=IntPtr.Zero)UnhookWindowsHookEx(previousMouse);
                        return;
                    }
                    if(nextKeyboard!=IntPtr.Zero)UnhookWindowsHookEx(nextKeyboard);
                    if(nextMouse!=IntPtr.Zero)UnhookWindowsHookEx(nextMouse);
                    lock(stateLock){if(state.CanRenew(IsPhysicalKeyPressed))state.Reset();}
                    RemoveHooks();
                    try{InstallHooks();}catch{/* Keep the alternate hotkey available after session changes. */}
                }));
            }
        };
        using var ready=new ManualResetEventSlim();
        thread=new Thread(()=>
        {
            try
            {
                hookDispatcher=Dispatcher.CurrentDispatcher;InstallHooks();
                // Windows can remove low-level hooks silently after a timeout.
                // Refresh only at an idle keyboard boundary, never in a chord.
                healthTimer=new DispatcherTimer(DispatcherPriority.Background,hookDispatcher){Interval=TimeSpan.FromSeconds(5)};
                healthTimer.Tick+=(_,_)=>RefreshAtIdle();healthTimer.Start();
            }
            catch(Exception ex){startupError=ex;}
            finally{ready.Set();}
            try{if(startupError is null)Dispatcher.Run();}
            finally{healthTimer?.Stop();RemoveHooks();lock(stateLock){state.Reset();}}
        }){IsBackground=true,Name="Scout Windows key"};
        thread.Start();ready.Wait();
        if(startupError is not null){Dispose();throw startupError;}
        try{Microsoft.Win32.SystemEvents.SessionSwitch+=sessionChanged;}catch{Dispose();throw;}
    }
    void InstallHooks()
    {
        IntPtr nextKeyboard=SetWindowsHookEx(13,keyboard,GetModuleHandle(null),0);
        IntPtr nextMouse=nextKeyboard!=IntPtr.Zero?SetWindowsHookEx(14,mouse,GetModuleHandle(null),0):IntPtr.Zero;
        if(nextKeyboard==IntPtr.Zero||nextMouse==IntPtr.Zero)
        {
            if(nextKeyboard!=IntPtr.Zero)UnhookWindowsHookEx(nextKeyboard);
            if(nextMouse!=IntPtr.Zero)UnhookWindowsHookEx(nextMouse);
            RemoveHooks();
            throw new InvalidOperationException("Windows no permitió instalar el atajo. Usa el atajo alternativo o la bandeja.");
        }
        Volatile.Write(ref hook,nextKeyboard);
        Volatile.Write(ref mouseHook,nextMouse);
    }
    void RemoveHooks()
    {
        IntPtr oldKeyboard=Interlocked.Exchange(ref hook,IntPtr.Zero);
        IntPtr oldMouse=Interlocked.Exchange(ref mouseHook,IntPtr.Zero);
        if(oldKeyboard!=IntPtr.Zero)UnhookWindowsHookEx(oldKeyboard);
        if(oldMouse!=IntPtr.Zero)UnhookWindowsHookEx(oldMouse);
    }
    void RefreshAtIdle()
    {
        if(Volatile.Read(ref disposed)!=0)return;
        // Renew at a physical key-up boundary, even during continuous mouse use.
        // Install the replacement before removing old handles: a failed renewal
        // must leave the existing capture available. All callbacks use this thread.
        lock(stateLock){if(!state.CanRenew(IsPhysicalKeyPressed))return;}
        IntPtr nextKeyboard=SetWindowsHookEx(13,keyboard,GetModuleHandle(null),0),nextMouse=IntPtr.Zero;
        if(nextKeyboard!=IntPtr.Zero)nextMouse=SetWindowsHookEx(14,mouse,GetModuleHandle(null),0);
        if(nextKeyboard==IntPtr.Zero||nextMouse==IntPtr.Zero){if(nextKeyboard!=IntPtr.Zero)UnhookWindowsHookEx(nextKeyboard);if(nextMouse!=IntPtr.Zero)UnhookWindowsHookEx(nextMouse);return;}
        lock(stateLock)
        {
            if(Volatile.Read(ref disposed)!=0||!state.CanRenew(IsPhysicalKeyPressed))
            {
                UnhookWindowsHookEx(nextKeyboard);UnhookWindowsHookEx(nextMouse);return;
            }
            var previousKeyboard=Volatile.Read(ref hook);var previousMouse=Volatile.Read(ref mouseHook);
            Volatile.Write(ref hook,nextKeyboard);Volatile.Write(ref mouseHook,nextMouse);
            state.Reset();
            if(previousKeyboard!=IntPtr.Zero)UnhookWindowsHookEx(previousKeyboard);
            if(previousMouse!=IntPtr.Zero)UnhookWindowsHookEx(previousMouse);
        }
        Interlocked.Increment(ref refreshes);
    }
    IntPtr Keyboard(int code,IntPtr message,IntPtr data)
    {
        IntPtr currentHook=Volatile.Read(ref hook);
        if(code>=0&&Volatile.Read(ref disposed)==0)
        {
            Interlocked.Increment(ref activeCallbacks);
            try
            {
                if(Volatile.Read(ref disposed)==0)
                {
                    var k=Marshal.PtrToStructure<KeyInfo>(data);
                    if((k.Flags&0x10)==0)
                    {
                        Interlocked.Increment(ref keyboardEvents);if(k.Key is 0x5B or 0x5C)Interlocked.Increment(ref windowsEvents);
                        int m=message.ToInt32();bool down=m is 0x100 or 0x104;bool up=m is 0x101 or 0x105;
                        if(down||up)
                        {
                            bool modifier=down&&(k.Key is 0x5B or 0x5C)&&(IsPhysicalKeyPressed(0x10)||IsPhysicalKeyPressed(0x11)||IsPhysicalKeyPressed(0x12));
                            if(ProcessPhysicalKey(k,down,modifier))return new IntPtr(1);
                        }
                    }
                }
            }
            finally{Interlocked.Decrement(ref activeCallbacks);}
        }
        return currentHook!=IntPtr.Zero?CallNextHookEx(currentHook,code,message,data):IntPtr.Zero;
    }
    internal bool ProcessKey(int key,bool down,bool modifierHeld=false)
        =>Volatile.Read(ref disposed)==0&&ProcessPhysicalKey(new KeyInfo{Key=(uint)key,Scan=(uint)key,Flags=key is 0x5B or 0x5C?1u:0u},down,modifierHeld);
    bool ProcessPhysicalKey(KeyInfo key,bool down,bool modifierHeld)
    {
        WindowsKeyRoute route;
        lock(stateLock)
        {
            if(Volatile.Read(ref disposed)!=0)return false;
            route=state.Process((int)key.Key,down,modifierHeld);
        }
        if(route.Disposition==WindowsKeyDisposition.Replay)
        {
            try{replay(new(route.Prefix,new((ushort)key.Key,(ushort)key.Scan,(key.Flags&1)!=0)));}
            catch{lock(stateLock){state.ReplayFailed((int)key.Key);}Interlocked.Increment(ref maskFailures);}
        }
        if(route.Tap)HandleTap();
        return route.Disposition!=WindowsKeyDisposition.Pass;
    }
    internal bool HandleTap()
    {
        Interlocked.Increment(ref detectedTaps);
        try{toggle();}catch{Interlocked.Increment(ref toggleFailures);}
        return false;
    }
    IntPtr Mouse(int code,IntPtr message,IntPtr data)
    {
        IntPtr currentHook=Volatile.Read(ref mouseHook);
        if(code>=0&&Volatile.Read(ref disposed)==0&&message.ToInt32() is 0x201 or 0x204 or 0x207 or 0x20B or 0x20A or 0x20E)
        {
            Interlocked.Increment(ref activeCallbacks);
            try
            {
                var mouse=Marshal.PtrToStructure<MouseInfo>(data);
                if((mouse.Flags&1)==0)
                {
                    WindowsKeyRoute route;
                    lock(stateLock)
                    {
                        if(Volatile.Read(ref disposed)!=0)route=WindowsKeyRoute.Pass;
                        else route=state.MouseUsed();
                    }
                    if(route.Disposition==WindowsKeyDisposition.Replay)
                    {try{replay(new(route.Prefix,Mouse:new((uint)message.ToInt32(),mouse.Data)));}catch{lock(stateLock){state.ReplayFailed();}Interlocked.Increment(ref maskFailures);}}
                    if(route.Disposition!=WindowsKeyDisposition.Pass)return new IntPtr(1);
                }
            }
            finally{Interlocked.Decrement(ref activeCallbacks);}
        }
        return currentHook!=IntPtr.Zero?CallNextHookEx(currentHook,code,message,data):IntPtr.Zero;
    }
    // Unsubscribing SystemEvents can fail during process shutdown; disposal must still stop the hook.
    public void Dispose()
    {
        if(Interlocked.Exchange(ref disposed,1)!=0)return;
        try{Microsoft.Win32.SystemEvents.SessionSwitch-=sessionChanged;}catch{}
        if(Thread.CurrentThread!=thread)
        {
            // Give an in-flight hook callback a brief grace window to leave state/callbacks before teardown.
            var deadline=Environment.TickCount64+150;
            while(Volatile.Read(ref activeCallbacks)>0&&Environment.TickCount64<deadline)Thread.Sleep(1);
        }
        hookDispatcher?.BeginInvokeShutdown(DispatcherPriority.Send);
        if(Thread.CurrentThread!=thread)thread.Join(1000);
        if(!thread.IsAlive)lock(stateLock){state.Reset();}
    }
}
