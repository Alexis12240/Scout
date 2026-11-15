using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
namespace Scout;
internal readonly record struct WindowTarget(IntPtr Handle,uint ProcessId,string Title);
internal static class Native
{
    [DllImport("user32.dll", SetLastError=true)] internal static extern bool RegisterHotKey(IntPtr hwnd,int id,uint modifiers,uint key);
    [DllImport("user32.dll")] internal static extern bool UnregisterHotKey(IntPtr hwnd,int id);
    [DllImport("user32.dll")] internal static extern bool LockWorkStation();
    [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] internal static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] internal static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd,StringBuilder text,int size);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd,StringBuilder text,int size);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc callback,IntPtr parameter);
    delegate bool EnumProc(IntPtr window,IntPtr parameter);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern bool PostMessage(IntPtr hwnd,uint message,IntPtr wParam,IntPtr lParam);
    [DllImport("user32.dll")] internal static extern bool DestroyIcon(IntPtr icon);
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
    internal static void KeyChord(params ushort[] keys)
    {
        var inputs=new List<Input>();
        foreach(var key in keys)inputs.Add(new Input{Type=1,Data=new InputUnion{Keyboard=new KeyboardInput{VirtualKey=key}}});
        for(var i=keys.Length-1;i>=0;i--)inputs.Add(new Input{Type=1,Data=new InputUnion{Keyboard=new KeyboardInput{VirtualKey=keys[i],Flags=2}}});
        if(SendInput((uint)inputs.Count,inputs.ToArray(),Marshal.SizeOf<Input>())!=inputs.Count)throw new InvalidOperationException("Windows no aceptó la tecla de sistema.");
    }
    internal static void MaskWindowsRelease(ushort key)
    {
        // The physical Win-up is swallowed by the hook. Submit the mask and
        // replacement release in one ordered batch, so Start cannot see the
        // release before the mask. Never hold or replay Win-down.
        // VK_FF key-up is the menu-mask used by Microsoft's PowerToys. A Win
        // release must also retain the physical key's extended/scancode form.
        var inputs=new[]{
            new Input{Type=1,Data=new InputUnion{Keyboard=new KeyboardInput{VirtualKey=0xFF,Flags=2}}},
            new Input{Type=1,Data=new InputUnion{Keyboard=new KeyboardInput{VirtualKey=key,Scan=key,Flags=3}}}};
        uint accepted=SendInput(2,inputs,Marshal.SizeOf<Input>());
        LastWindowsMaskError=accepted==2?0:Marshal.GetLastPInvokeError();
        if(accepted!=2)throw new InvalidOperationException("Windows no aceptó la liberación protegida de Win.");
    }
    internal static int LastWindowsMaskError{get;private set;}
}
