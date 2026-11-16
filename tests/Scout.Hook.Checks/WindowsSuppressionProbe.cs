using System.Runtime.InteropServices;
using System.Windows.Threading;

// Explicit diagnostic only. No injected input, modifier replay, app activation,
// profile access or persistent registration. Exits after two minutes or stop file.
internal static class WindowsSuppressionProbe
{
    delegate IntPtr Callback(int code,IntPtr message,IntPtr data);
    [StructLayout(LayoutKind.Sequential)]struct KeyInfo{public uint Key,Scan,Flags,Time;public UIntPtr Extra;}
    [DllImport("user32.dll",SetLastError=true)]static extern IntPtr SetWindowsHookEx(int id,Callback callback,IntPtr module,uint thread);
    [DllImport("user32.dll")]static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")]static extern IntPtr CallNextHookEx(IntPtr hook,int code,IntPtr message,IntPtr data);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]static extern IntPtr GetModuleHandle(string? name);
    [DllImport("user32.dll")]static extern short GetAsyncKeyState(int key);
    internal static void Run(bool tapOnly=false)
    {
        if(System.Diagnostics.Process.GetProcessesByName("Scout").Length!=0)throw new InvalidOperationException("Scout must be closed.");
        IntPtr hook=IntPtr.Zero;long downs=0,ups=0;int seconds=0,cleanups=0;long checkAt=0;ushort released=0;
        var state=new Scout.Core.WinTap();
        Callback callback=(code,message,data)=>
        {
            if(code>=0)
            {
                var key=Marshal.PtrToStructure<KeyInfo>(data);
                bool down=message.ToInt32() is 0x100 or 0x104;
                bool up=message.ToInt32() is 0x101 or 0x105;
                bool tap=false;if((key.Flags&0x10)==0&&(down||up))tap=state.Process((int)key.Key,down);
                if((key.Flags&0x10)==0&&key.Key is 0x5B or 0x5C)
                {
                    if(down){downs++;checkAt=0;}
                    if(up){ups++;if(tapOnly){released=(ushort)key.Key;checkAt=Environment.TickCount64+100;}}
                    if(!tapOnly||tap)return new IntPtr(1);
                }
            }
            return CallNextHookEx(hook,code,message,data);
        };
        hook=SetWindowsHookEx(13,callback,GetModuleHandle(null),0);
        if(hook==IntPtr.Zero)throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(250)};
        void Record()=>System.IO.File.WriteAllText("suppression-probe.json",System.Text.Json.JsonSerializer.Serialize(new{AtUtc=DateTime.UtcNow,Downs=downs,Ups=ups,TapOnly=tapOnly,Cleanups=cleanups,WindowsLogicallyDown=(GetAsyncKeyState(0x5B)&0x8000)!=0||(GetAsyncKeyState(0x5C)&0x8000)!=0}));
        timer.Tick+=(_,_)=>
        {
            if(checkAt>0&&Environment.TickCount64>=checkAt)
            {
                checkAt=0;if((GetAsyncKeyState(released)&0x8000)!=0){Scout.Native.KeyChord(released);cleanups++;Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Send);}
            }
            Record();if(++seconds>=480||System.IO.File.Exists("physical-probe.stop")||System.Diagnostics.Process.GetProcessesByName("Scout").Length!=0)Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Send);
        };
        try{Record();timer.Start();Dispatcher.Run();}
        finally{timer.Stop();UnhookWindowsHookEx(hook);GC.KeepAlive(callback);Record();}
    }
}
