using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
namespace Scout.KeyBridge.Loop;

// The helper draws nothing: it needs a message loop, a timer and one message-only window.
// These have the shape of their WPF counterparts because WindowsKey is shared with Scout,
// so the helper does not have to carry and load all of WPF for them.

internal enum DispatcherPriority{Background,Send}

/// <summary>The message loop of one thread.</summary>
internal sealed class Dispatcher
{
    const uint Wake=0x8000,Timer=0x113;
    [StructLayout(LayoutKind.Sequential)]struct Msg{public IntPtr Window;public uint Message;public IntPtr WParam,LParam;public uint Time;public int X,Y;}
    [DllImport("user32.dll",EntryPoint="GetMessageW",SetLastError=true)]static extern int GetMessage(out Msg message,IntPtr window,uint first,uint last);
    [DllImport("user32.dll",EntryPoint="PeekMessageW")]static extern bool PeekMessage(out Msg message,IntPtr window,uint first,uint last,uint remove);
    [DllImport("user32.dll",EntryPoint="DispatchMessageW")]static extern IntPtr DispatchMessage(ref Msg message);
    [DllImport("user32.dll",EntryPoint="PostThreadMessageW")]static extern bool PostThreadMessage(uint thread,uint message,IntPtr wParam,IntPtr lParam);
    [DllImport("kernel32.dll")]static extern uint GetCurrentThreadId();
    [ThreadStatic]static Dispatcher? current;
    readonly uint thread=GetCurrentThreadId();
    readonly ConcurrentQueue<Action> pending=new();
    readonly Dictionary<UIntPtr,DispatcherTimer> timers=new();
    ExceptionDispatchInfo? failure;
    volatile bool shutdown;
    // Windows creates the queue of a thread the first time it looks at it; without one, posting is lost.
    Dispatcher()=>PeekMessage(out _,IntPtr.Zero,0,0,0);
    internal static Dispatcher CurrentDispatcher=>current??=new();
    internal bool HasShutdownStarted=>shutdown;
    internal void BeginInvoke(Action action){pending.Enqueue(action);PostThreadMessage(thread,Wake,IntPtr.Zero,IntPtr.Zero);}
    internal void BeginInvokeShutdown(DispatcherPriority _){shutdown=true;PostThreadMessage(thread,Wake,IntPtr.Zero,IntPtr.Zero);}
    /// <summary>An error must not cross Windows' own code: it is kept and leaves through <see cref="Run"/>.</summary>
    internal void Fail(Exception error){failure??=ExceptionDispatchInfo.Capture(error);shutdown=true;}
    internal void Watch(UIntPtr id,DispatcherTimer timer)=>timers[id]=timer;
    internal void Forget(UIntPtr id)=>timers.Remove(id);
    internal static void Run()=>CurrentDispatcher.Pump();
    void Pump()
    {
        while(!shutdown)
        {
            while(!shutdown&&pending.TryDequeue(out var action))action();
            if(shutdown)break;
            int read=GetMessage(out var message,IntPtr.Zero,0,0);
            if(read==0)break;
            if(read<0)throw new Win32Exception(Marshal.GetLastWin32Error());
            if(message.Window!=IntPtr.Zero)DispatchMessage(ref message);
            else if(message.Message==Timer&&timers.TryGetValue(unchecked((UIntPtr)(ulong)message.WParam.ToInt64()),out var timer))timer.Elapse();
        }
        shutdown=true;failure?.Throw();
    }
}

/// <summary>A timer that ticks on the loop of the thread that created it.</summary>
internal sealed class DispatcherTimer
{
    [DllImport("user32.dll",SetLastError=true)]static extern UIntPtr SetTimer(IntPtr window,UIntPtr id,uint milliseconds,IntPtr callback);
    [DllImport("user32.dll")]static extern bool KillTimer(IntPtr window,UIntPtr id);
    readonly Dispatcher dispatcher;
    UIntPtr id;TimeSpan interval;
    internal DispatcherTimer(DispatcherPriority _):this(_,Dispatcher.CurrentDispatcher){}
    internal DispatcherTimer(DispatcherPriority _,Dispatcher dispatcher)=>this.dispatcher=dispatcher;
    internal event EventHandler? Tick;
    internal TimeSpan Interval{get=>interval;set{interval=value;if(id!=UIntPtr.Zero){Stop();Start();}}}
    internal void Start()
    {
        if(id!=UIntPtr.Zero)return;
        id=SetTimer(IntPtr.Zero,UIntPtr.Zero,(uint)interval.TotalMilliseconds,IntPtr.Zero);
        if(id==UIntPtr.Zero)throw new Win32Exception(Marshal.GetLastWin32Error());
        dispatcher.Watch(id,this);
    }
    internal void Stop(){if(id==UIntPtr.Zero)return;KillTimer(IntPtr.Zero,id);dispatcher.Forget(id);id=UIntPtr.Zero;}
    internal void Elapse()=>Tick?.Invoke(this,EventArgs.Empty);
}

internal delegate IntPtr MessageHook(IntPtr window,int message,IntPtr wParam,IntPtr lParam,ref bool handled);

/// <summary>A window nobody sees that only receives messages, found by its title.</summary>
internal sealed class MessageWindow:IDisposable
{
    delegate IntPtr Procedure(IntPtr window,uint message,IntPtr wParam,IntPtr lParam);
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]struct WindowClass
    {public uint Size,Style;public IntPtr Procedure;public int ClassExtra,WindowExtra;public IntPtr Instance,Icon,Cursor,Background;public string? Menu;public string Name;public IntPtr SmallIcon;}
    [DllImport("user32.dll",EntryPoint="RegisterClassExW",CharSet=CharSet.Unicode,SetLastError=true)]static extern ushort RegisterClassEx(ref WindowClass type);
    [DllImport("user32.dll",EntryPoint="UnregisterClassW",CharSet=CharSet.Unicode)]static extern bool UnregisterClass(string name,IntPtr instance);
    [DllImport("user32.dll",EntryPoint="CreateWindowExW",CharSet=CharSet.Unicode,SetLastError=true)]static extern IntPtr CreateWindowEx(uint extended,string type,string title,uint style,int x,int y,int width,int height,IntPtr parent,IntPtr menu,IntPtr instance,IntPtr parameter);
    [DllImport("user32.dll")]static extern bool DestroyWindow(IntPtr window);
    [DllImport("user32.dll",EntryPoint="DefWindowProcW")]static extern IntPtr DefWindowProc(IntPtr window,uint message,IntPtr wParam,IntPtr lParam);
    [DllImport("kernel32.dll",EntryPoint="GetModuleHandleW",CharSet=CharSet.Unicode)]static extern IntPtr GetModuleHandle(string? name);
    static readonly IntPtr MessageOnly=new(-3);
    readonly Dispatcher dispatcher=Dispatcher.CurrentDispatcher;
    readonly Procedure procedure;readonly MessageHook hook;
    readonly string type="Scout.MessageWindow."+Guid.NewGuid().ToString("N");
    readonly IntPtr instance=GetModuleHandle(null);
    internal IntPtr Handle{get;private set;}
    internal MessageWindow(string title,MessageHook hook)
    {
        this.hook=hook;procedure=Receive;
        var description=new WindowClass{Size=(uint)Marshal.SizeOf<WindowClass>(),Procedure=Marshal.GetFunctionPointerForDelegate(procedure),Instance=instance,Name=type};
        if(RegisterClassEx(ref description)==0)throw new Win32Exception(Marshal.GetLastWin32Error());
        Handle=CreateWindowEx(0,type,title,0,0,0,0,0,MessageOnly,IntPtr.Zero,instance,IntPtr.Zero);
        if(Handle==IntPtr.Zero){int error=Marshal.GetLastWin32Error();UnregisterClass(type,instance);throw new Win32Exception(error);}
    }
    IntPtr Receive(IntPtr window,uint message,IntPtr wParam,IntPtr lParam)
    {
        try{bool handled=false;var result=hook(window,unchecked((int)message),wParam,lParam,ref handled);if(handled)return result;}
        catch(Exception error){dispatcher.Fail(error);return IntPtr.Zero;}
        return DefWindowProc(window,message,wParam,lParam);
    }
    public void Dispose()
    {
        if(Handle==IntPtr.Zero)return;
        DestroyWindow(Handle);Handle=IntPtr.Zero;UnregisterClass(type,instance);GC.KeepAlive(procedure);
    }
}
