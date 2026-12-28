using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
namespace Scout;
internal readonly record struct WindowTarget(IntPtr Handle,uint ProcessId,string Title);
internal readonly record struct WindowsKeyboardEvent(ushort Key,ushort Scan,bool Extended);
internal readonly record struct WindowsMouseEvent(uint Message,uint Data);
internal sealed record WindowsReplay(int[] Prefix,WindowsKeyboardEvent? Keyboard=null,WindowsMouseEvent? Mouse=null);
internal static partial class Native
{
    [DllImport("user32.dll", SetLastError=true)] internal static extern bool RegisterHotKey(IntPtr hwnd,int id,uint modifiers,uint key);
    [DllImport("user32.dll")] internal static extern bool UnregisterHotKey(IntPtr hwnd,int id);
    [DllImport("user32.dll")] internal static extern bool LockWorkStation();
    [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] internal static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] internal static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] internal static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd,StringBuilder text,int size);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd,StringBuilder text,int size);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc callback,IntPtr parameter);
    delegate bool EnumProc(IntPtr window,IntPtr parameter);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern bool PostMessage(IntPtr hwnd,uint message,IntPtr wParam,IntPtr lParam);
    [DllImport("user32.dll")] internal static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr hWnd,int nCmdShow);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd,uint dwFlags);
    [DllImport("user32.dll",ExactSpelling=true)] static extern bool GetMonitorInfoW(IntPtr hMonitor,ref MonitorInfo lpmi);
    [DllImport("user32.dll",SetLastError=true)] static extern bool SetWindowPos(IntPtr hWnd,IntPtr hWndInsertAfter,int x,int y,int cx,int cy,uint uFlags);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hWnd);
    internal static bool Minimized(IntPtr window) => IsIconic(window);
    [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr hWnd);
    [StructLayout(LayoutKind.Sequential)] struct NativeRect { public int Left,Top,Right,Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct MonitorInfo { public uint Size; public NativeRect Monitor,Work; public uint Flags; }
    const int SwMaximize=3,SwMinimize=6,SwRestore=9;
    const uint MonitorDefaultToNearest=2,SwpNoZOrder=0x0004,SwpAsyncWindowPos=0x4000;
    [DllImport("user32.dll",SetLastError=true)] static extern uint SendInput(uint count,Input[] inputs,int size);
    [StructLayout(LayoutKind.Sequential)] struct Input { public uint Type; public InputUnion Data; }
    [StructLayout(LayoutKind.Explicit)] struct InputUnion { [FieldOffset(0)] public KeyboardInput Keyboard; [FieldOffset(0)] public MouseInput Mouse; }
    [StructLayout(LayoutKind.Sequential)] struct KeyboardInput { public ushort VirtualKey,Scan; public uint Flags,Time; public UIntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)] struct MouseInput { public int X,Y; public uint MouseData,Flags,Time; public UIntPtr Extra; }
    [DllImport("powrprof.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.U1)] internal static extern bool SetSuspendState([MarshalAs(UnmanagedType.U1)] bool hibernate,[MarshalAs(UnmanagedType.U1)] bool force,[MarshalAs(UnmanagedType.U1)] bool disableWake);
    [DllImport("shell32.dll",CharSet=CharSet.Unicode)] internal static extern int SHEmptyRecycleBin(IntPtr owner,string? root,uint flags);
    internal static WindowTarget Target(IntPtr handle)
    { GetWindowThreadProcessId(handle,out var pid); var title=new StringBuilder(512); GetWindowText(handle,title,title.Capacity);return new(handle,pid,title.ToString()); }
    internal static WindowTarget Capture() => Target(GetForegroundWindow());
    internal static bool ValidExternal(WindowTarget target)
    { var name=new StringBuilder(256);GetClassName(target.Handle,name,name.Capacity);
        if(name.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")return false;
        return target.Handle!=IntPtr.Zero && target.Title.Length>0 && IsWindow(target.Handle) && Target(target.Handle).ProcessId==target.ProcessId && target.ProcessId!=(uint)Environment.ProcessId; }
    internal static List<WindowTarget> AppWindows()
    {
        var result=new List<WindowTarget>();
        EnumWindows((handle,_)=>
        {
            if(!IsWindowVisible(handle))return true;
            var target=Target(handle); if(target.Title.Length==0 || !ValidExternal(target))return true;
            try { using var process=Process.GetProcessById((int)target.ProcessId); if(process.ProcessName.Equals("explorer",StringComparison.OrdinalIgnoreCase))return true; }
            catch { return true; }
            result.Add(target);return true;
        },IntPtr.Zero);return result;
    }
    internal static bool RequestClose(WindowTarget target) => ValidExternal(target) && PostMessage(target.Handle,0x10,IntPtr.Zero,IntPtr.Zero);
    internal static bool MaximizeWindow(WindowTarget target)
    {
        if(!ValidExternal(target))return false;
        if(!IsZoomed(target.Handle)&&!ShowWindowAsync(target.Handle,SwMaximize))return false;
        SetForegroundWindow(target.Handle);
        return true;
    }
    internal static bool MinimizeWindow(WindowTarget target)
    {
        if(!ValidExternal(target))return false;
        return IsIconic(target.Handle)||ShowWindowAsync(target.Handle,SwMinimize);
    }
    internal static bool RestoreWindow(WindowTarget target)
    {
        if(!ValidExternal(target))return false;
        if(!ShowWindowAsync(target.Handle,SwRestore))return false;
        SetForegroundWindow(target.Handle);
        return true;
    }
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr window,int command);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window,out NativeRect bounds);
    /// <summary>To the next screen, in the same part of it. A maximized window stays maximized there.</summary>
    internal static bool MoveToOtherScreen(WindowTarget target)
    {
        if(!ValidExternal(target))return false;
        var screens=System.Windows.Forms.Screen.AllScreens;
        if(screens.Length<2)return false;
        int here=Array.FindIndex(screens,screen=>screen.DeviceName==System.Windows.Forms.Screen.FromHandle(target.Handle).DeviceName);
        static Scout.Core.WindowWorkRect Work(System.Windows.Forms.Screen screen)=>new(screen.WorkingArea.Left,screen.WorkingArea.Top,screen.WorkingArea.Right,screen.WorkingArea.Bottom);
        Scout.Core.WindowWorkRect from=Work(screens[Math.Max(0,here)]),to=Work(screens[(here+1)%screens.Length]);
        bool whole=IsZoomed(target.Handle);
        // Restoring has to be over before it is measured.
        if((whole||IsIconic(target.Handle))&&!ShowWindow(target.Handle,SwRestore)&&!IsWindowVisible(target.Handle))return false;
        if(!GetWindowRect(target.Handle,out var at))return false;
        var place=Scout.Core.WindowLayoutMath.ComputeMove(new(at.Left,at.Top,at.Right,at.Bottom),from,to);
        if(!SetWindowPos(target.Handle,IntPtr.Zero,place.X,place.Y,place.Width,place.Height,SwpNoZOrder))return false;
        if(whole)ShowWindow(target.Handle,SwMaximize);
        SetForegroundWindow(target.Handle);
        return true;
    }
    internal static bool SnapWindow(WindowTarget target,Func<int,int,int,int,(int X,int Y,int Width,int Height)> computePlacement)
    {
        if(!ValidExternal(target))return false;
        var monitor=MonitorFromWindow(target.Handle,MonitorDefaultToNearest);
        if(monitor==IntPtr.Zero)return false;
        var info=new MonitorInfo{Size=(uint)Marshal.SizeOf<MonitorInfo>()};
        if(!GetMonitorInfoW(monitor,ref info))return false;
        if(info.Work.Right<=info.Work.Left||info.Work.Bottom<=info.Work.Top)return false;
        var placement=computePlacement(info.Work.Left,info.Work.Top,info.Work.Right,info.Work.Bottom);
        if((IsIconic(target.Handle)||IsZoomed(target.Handle))&&!ShowWindowAsync(target.Handle,SwRestore))return false;
        if(!SetWindowPos(target.Handle,IntPtr.Zero,placement.X,placement.Y,placement.Width,placement.Height,SwpNoZOrder|SwpAsyncWindowPos))return false;
        SetForegroundWindow(target.Handle);
        return true;
    }
    internal static void KeyChord(params ushort[] keys)
    {
        var inputs=new List<Input>();
        foreach(var key in keys)inputs.Add(new Input{Type=1,Data=new InputUnion{Keyboard=new KeyboardInput{VirtualKey=key}}});
        for(var i=keys.Length-1;i>=0;i--)inputs.Add(new Input{Type=1,Data=new InputUnion{Keyboard=new KeyboardInput{VirtualKey=keys[i],Flags=2}}});
        if(SendInput((uint)inputs.Count,inputs.ToArray(),Marshal.SizeOf<Input>())!=inputs.Count)throw new InvalidOperationException(Scout.Core.ScoutLocalization.Text(Scout.Core.UiStrings.ErrorSystemKey,Scout.Core.ScoutLocalization.CurrentLanguage));
    }
    internal static void ReplayWindowsChord(WindowsReplay replay)
    {
        var inputs=new List<Input>();
        foreach(int key in replay.Prefix)inputs.Add(new Input{Type=1,Data=new InputUnion{Keyboard=new KeyboardInput{VirtualKey=(ushort)key,Scan=(ushort)key,Flags=1}}});
        if(replay.Keyboard is {} keyboard&&keyboard.Key is not (0x5B or 0x5C))
            inputs.Add(new Input{Type=1,Data=new InputUnion{Keyboard=new KeyboardInput{VirtualKey=keyboard.Key,Scan=keyboard.Scan,Flags=keyboard.Extended?1u:0u}}});
        if(replay.Mouse is {} mouse)
        {
            uint flag=mouse.Message switch{0x201=>2u,0x202=>4u,0x204=>8u,0x205=>16u,0x207=>32u,0x208=>64u,0x20B=>128u,0x20C=>256u,0x20A=>2048u,0x20E=>4096u,_=>throw new ArgumentException("Unsupported chord mouse event.")};
            uint data=mouse.Message is 0x20B or 0x20C?mouse.Data>>16:mouse.Message is 0x20A or 0x20E?unchecked((uint)(short)(mouse.Data>>16)):0;
            inputs.Add(new Input{Type=0,Data=new InputUnion{Mouse=new MouseInput{Flags=flag,MouseData=data}}});
        }
        uint accepted=SendInput((uint)inputs.Count,inputs.ToArray(),Marshal.SizeOf<Input>());
        LastWindowsMaskError=accepted==inputs.Count?0:Marshal.GetLastPInvokeError();
        if(accepted==inputs.Count)return;
        // Partial insertion is exceptional. Release any submitted prefix so an
        // input failure cannot strand a logical Windows modifier.
        if(accepted>0)
        {
            var releases=new List<Input>();
            for(int i=0;i<Math.Min(accepted,replay.Prefix.Length);i++)releases.Add(new Input{Type=1,Data=new InputUnion{Keyboard=new KeyboardInput{VirtualKey=(ushort)replay.Prefix[i],Scan=(ushort)replay.Prefix[i],Flags=3}}});
            if(releases.Count>0)SendInput((uint)releases.Count,releases.ToArray(),Marshal.SizeOf<Input>());
        }
        throw new InvalidOperationException(Scout.Core.ScoutLocalization.Text(Scout.Core.UiStrings.ErrorSystemKey,Scout.Core.ScoutLocalization.CurrentLanguage));
    }
    internal static uint SendRegisteredShortcut(ushort key)
    {
        if(key is <0x7c or >0x87)throw new ArgumentOutOfRangeException(nameof(key));
        var up=new Input{Type=1,Data=new InputUnion{Keyboard=new KeyboardInput{VirtualKey=key,Flags=2}}};
        var inputs=new[]{new Input{Type=1,Data=new InputUnion{Keyboard=new KeyboardInput{VirtualKey=key}}},up};
        uint accepted=SendInput(2,inputs,Marshal.SizeOf<Input>());
        LastWindowsMaskError=accepted==2?0:Marshal.GetLastPInvokeError();
        if(accepted==1)SendInput(1,new[]{up},Marshal.SizeOf<Input>());
        return accepted;
    }
    internal static int LastWindowsMaskError{get;private set;}
}
