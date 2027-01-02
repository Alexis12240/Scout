using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
#if SCOUT_KEYBRIDGE
using Scout.KeyBridge.Loop;
#else
using System.Windows.Threading;
#endif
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
    readonly Callback keyboard,mouse;readonly WindowsModifierRouter state=new();readonly object stateLock=new();readonly Action toggle;readonly Action<WindowsReplay> replay;readonly Action<WindowsHold>? hold;IntPtr hook,mouseHook;
    [StructLayout(LayoutKind.Sequential)]struct MouseInfo{public int X,Y;public uint Data,Flags,Time;public UIntPtr Extra;}
    long keyboardEvents,windowsEvents,detectedTaps,maskFailures,toggleFailures,refreshes;
    DispatcherTimer? healthTimer;
    // Shorter would catch slow taps; longer feels like waiting.
    internal const int HoldMilliseconds=400;
    DispatcherTimer? holdTimer;int holdTurn,holdWatched;
    readonly Thread thread;Dispatcher? hookDispatcher;Exception? startupError;int disposed,activeCallbacks,sessionRenewalQueued;
    readonly object sessionGate=new();bool sessionSubscribed;Task teardownTask=Task.CompletedTask;
    internal long FailedTaps=>Interlocked.Read(ref toggleFailures);
    internal long RefreshCount=>Interlocked.Read(ref refreshes);
    internal bool IsRunning=>thread.IsAlive&&Volatile.Read(ref hook)!=IntPtr.Zero&&Volatile.Read(ref disposed)==0;
    internal string Report=>$"Eventos de teclado observados: {Interlocked.Read(ref keyboardEvents)} · eventos Windows: {Interlocked.Read(ref windowsEvents)} · pulsaciones solas: {Interlocked.Read(ref detectedTaps)} · fallos al evitar Inicio: {Interlocked.Read(ref maskFailures)} · fallos al solicitar Scout: {Interlocked.Read(ref toggleFailures)} · renovaciones preventivas: {Interlocked.Read(ref refreshes)}. Hilo y handles presentes no certifican que Windows siga entregando eventos.";
    static bool IsPhysicalKeyPressed(int key)=>(GetAsyncKeyState(key)&0x8000)!=0;
    /// <param name="hold">Told when the key is held alone. Without it, a tap can last as long as it wants.</param>
    internal WindowsKey(Action toggle,Action<WindowsReplay>? replay=null,Action<WindowsHold>? hold=null)
    {
        this.toggle=toggle;this.replay=replay??Native.ReplayWindowsChord;this.hold=hold;keyboard=Keyboard;mouse=Mouse;
        sessionChanged=(_,_)=>
        {
            if(Volatile.Read(ref disposed)!=0)return;
            var dispatcher=hookDispatcher;
            if(dispatcher is not null&&!dispatcher.HasShutdownStarted&&Interlocked.CompareExchange(ref sessionRenewalQueued,1,0)==0)
            {
                dispatcher.BeginInvoke(new Action(()=>
                {
                    Interlocked.Exchange(ref sessionRenewalQueued,0);
                    if(Volatile.Read(ref disposed)!=0)return;
                    // Only reset router state when no chord/tap is physically active (e.g. Win+L lock).
                    IntPtr nextKeyboard=SetWindowsHookEx(13,keyboard,GetModuleHandle(null),0);
                    if(nextKeyboard!=IntPtr.Zero)
                    {
                        var previousKeyboard=Volatile.Read(ref hook);
                        Volatile.Write(ref hook,nextKeyboard);
                        lock(stateLock){if(state.CanRenew(IsPhysicalKeyPressed))state.Reset();}
                        RemoveMouseHook();
                        if(previousKeyboard!=IntPtr.Zero)UnhookWindowsHookEx(previousKeyboard);
                        return;
                    }
                    lock(stateLock){if(state.CanRenew(IsPhysicalKeyPressed))state.Reset();}
                    RemoveHooks();
                    try{InstallHooks();}catch{/* Keep the alternate hotkey available after session changes. */}
                }));
            }
        };
        using var ready=new ManualResetEventSlim();
        // Windows drops a hook that is late to answer: this thread does next to nothing, and goes first when the computer is busy.
        thread=new Thread(()=>
        {
            try
            {
                hookDispatcher=Dispatcher.CurrentDispatcher;InstallHooks();
                // Windows can remove low-level hooks silently after a timeout.
                // Renew keyboard hook calmly at idle (30 s) so we don't churn kernel hooks every 5 s.
                healthTimer=new DispatcherTimer(DispatcherPriority.Background,hookDispatcher){Interval=TimeSpan.FromSeconds(30)};
                healthTimer.Tick+=(_,_)=>RefreshAtIdle();healthTimer.Start();
                holdTimer=new DispatcherTimer(DispatcherPriority.Send,hookDispatcher){Interval=TimeSpan.FromMilliseconds(HoldMilliseconds)};
                holdTimer.Tick+=(_,_)=>HoldElapsed();
            }
            catch(Exception ex){startupError=ex;}
            finally{ready.Set();}
            try{if(startupError is null)Dispatcher.Run();}
            finally{healthTimer?.Stop();holdTimer?.Stop();RemoveHooks();lock(stateLock){state.Reset();}}
        }){IsBackground=true,Name="Scout Windows key",Priority=ThreadPriority.Highest};
        thread.Start();ready.Wait();
        if(startupError is not null){Dispose();throw startupError;}
        // Register SessionSwitch off the caller/UI dispatcher so in-flight power or lock transitions never stall the UI thread.
        _=Task.Run(()=>
        {
            lock(sessionGate)
            {
                if(Volatile.Read(ref disposed)!=0||sessionSubscribed)return;
                try{Microsoft.Win32.SystemEvents.SessionSwitch+=sessionChanged;sessionSubscribed=true;}
                catch{}
            }
        });
    }
    void InstallHooks()
    {
        IntPtr nextKeyboard=SetWindowsHookEx(13,keyboard,GetModuleHandle(null),0);
        if(nextKeyboard==IntPtr.Zero)
        {
            RemoveHooks();
            throw new InvalidOperationException(Scout.Core.ScoutLocalization.Text(Scout.Core.UiStrings.ErrorHookRefused,Scout.Core.ScoutLocalization.CurrentLanguage));
        }
        Volatile.Write(ref hook,nextKeyboard);
    }
    void EnsureMouseHook()
    {
        if(Thread.CurrentThread!=thread||Volatile.Read(ref disposed)!=0||Volatile.Read(ref mouseHook)!=IntPtr.Zero)return;
        IntPtr nextMouse=SetWindowsHookEx(14,mouse,GetModuleHandle(null),0);
        if(nextMouse!=IntPtr.Zero)Volatile.Write(ref mouseHook,nextMouse);
    }
    void RemoveMouseHook()
    {
        IntPtr oldMouse=Interlocked.Exchange(ref mouseHook,IntPtr.Zero);
        if(oldMouse!=IntPtr.Zero)UnhookWindowsHookEx(oldMouse);
    }
    void RemoveHooks()
    {
        IntPtr oldKeyboard=Interlocked.Exchange(ref hook,IntPtr.Zero);
        if(oldKeyboard!=IntPtr.Zero)UnhookWindowsHookEx(oldKeyboard);
        RemoveMouseHook();
    }
    void RefreshAtIdle()
    {
        if(Volatile.Read(ref disposed)!=0)return;
        // Renew at a physical key-up boundary without keeping WH_MOUSE_LL active while idle.
        lock(stateLock){if(!state.CanRenew(IsPhysicalKeyPressed))return;}
        IntPtr nextKeyboard=SetWindowsHookEx(13,keyboard,GetModuleHandle(null),0);
        if(nextKeyboard==IntPtr.Zero)return;
        lock(stateLock)
        {
            if(Volatile.Read(ref disposed)!=0||!state.CanRenew(IsPhysicalKeyPressed))
            {
                UnhookWindowsHookEx(nextKeyboard);return;
            }
            var previousKeyboard=Volatile.Read(ref hook);
            Volatile.Write(ref hook,nextKeyboard);
            state.Reset();
            RemoveMouseHook();
            if(previousKeyboard!=IntPtr.Zero)UnhookWindowsHookEx(previousKeyboard);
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
                            if(down&&k.Key is 0x5B or 0x5C)lock(stateLock)state.ForgetLost(IsPhysicalKeyPressed);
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
        WindowsKeyRoute route;bool needsMouseHook,wasWithheld;
        lock(stateLock)
        {
            if(Volatile.Read(ref disposed)!=0)return false;
            wasWithheld=state.HasWithheldWinHold;
            route=state.Process((int)key.Key,down,modifierHeld);
            needsMouseHook=state.HasWithheldWinHold;
        }
        if(needsMouseHook)EnsureMouseHook();else RemoveMouseHook();
        if(needsMouseHook!=wasWithheld)WatchHold(needsMouseHook);
        if(route.Disposition==WindowsKeyDisposition.Replay)
        {
            try{replay(new(route.Prefix,new((ushort)key.Key,(ushort)key.Scan,(key.Flags&1)!=0)));}
            catch{lock(stateLock){state.ReplayFailed((int)key.Key);}Interlocked.Increment(ref maskFailures);}
        }
        if(route.Hold!=WindowsHold.None)TellHold(route.Hold);
        if(route.Tap)HandleTap();
        return route.Disposition!=WindowsKeyDisposition.Pass;
    }
    void WatchHold(bool withheld)
    {
        if(hold is null)return;
        int turn=Interlocked.Increment(ref holdTurn);
        if(!withheld)return;
        hookDispatcher?.BeginInvoke(new Action(()=>
        {
            if(turn!=Volatile.Read(ref holdTurn)||Volatile.Read(ref disposed)!=0)return;
            holdWatched=turn;holdTimer?.Stop();holdTimer?.Start();
        }));
    }
    void HoldElapsed()
    {
        holdTimer?.Stop();
        bool held;
        lock(stateLock){held=Volatile.Read(ref disposed)==0&&holdWatched==Volatile.Read(ref holdTurn)&&state.Hold();}
        if(held)TellHold(WindowsHold.Started);
    }
    void TellHold(WindowsHold step){try{hold?.Invoke(step);}catch{Interlocked.Increment(ref toggleFailures);}}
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
                    WindowsKeyRoute route;bool needsMouseHook;
                    lock(stateLock)
                    {
                        if(Volatile.Read(ref disposed)!=0)route=WindowsKeyRoute.Pass;
                        else route=state.MouseUsed();
                        needsMouseHook=state.HasWithheldWinHold;
                    }
                    if(!needsMouseHook){RemoveMouseHook();WatchHold(false);}
                    if(route.Disposition==WindowsKeyDisposition.Replay)
                    {try{replay(new(route.Prefix,Mouse:new((uint)message.ToInt32(),mouse.Data)));}catch{lock(stateLock){state.ReplayFailed();}Interlocked.Increment(ref maskFailures);}}
                    if(route.Disposition!=WindowsKeyDisposition.Pass)return new IntPtr(1);
                }
            }
            finally{Interlocked.Decrement(ref activeCallbacks);}
        }
        return currentHook!=IntPtr.Zero?CallNextHookEx(currentHook,code,message,data):IntPtr.Zero;
    }
    void CompleteDisposeSync()
    {
        lock(sessionGate)
        {
            if(sessionSubscribed)
            {
                try{Microsoft.Win32.SystemEvents.SessionSwitch-=sessionChanged;}catch{}
                sessionSubscribed=false;
            }
        }
        if(Thread.CurrentThread!=thread)
        {
            // Give an in-flight hook callback a brief grace window to leave state/callbacks before teardown.
            var deadline=Environment.TickCount64+150;
            while(Volatile.Read(ref activeCallbacks)>0&&Environment.TickCount64<deadline)Thread.Sleep(1);
            thread.Join(1000);
        }
        if(!thread.IsAlive)lock(stateLock){state.Reset();}
    }
    /// <summary>Stops hook capture immediately without blocking the UI dispatcher on thread joins or SystemEvents.</summary>
    internal Task DisposeOffUiThreadAsync()
    {
        if(Interlocked.Exchange(ref disposed,1)!=0)return teardownTask;
        hookDispatcher?.BeginInvokeShutdown(DispatcherPriority.Send);
        return teardownTask=Task.Run(CompleteDisposeSync);
    }
    // Unsubscribing SystemEvents can fail during process shutdown; disposal must still stop the hook.
    public void Dispose()
    {
        if(Interlocked.Exchange(ref disposed,1)!=0)
        {
            teardownTask.Wait(1000);
            return;
        }
        hookDispatcher?.BeginInvokeShutdown(DispatcherPriority.Send);
        CompleteDisposeSync();
    }
}
