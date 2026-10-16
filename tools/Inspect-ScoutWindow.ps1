$ErrorActionPreference='Stop'
Add-Type @'
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class ScoutWindowInspection {
 [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr hwnd,int attribute,out int value,int size);
 [DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam,uint flags,uint timeout,out UIntPtr result);
 [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd,StringBuilder value,int size);
 delegate bool Callback(IntPtr hwnd,IntPtr data);
 [DllImport("user32.dll")] static extern bool EnumWindows(Callback callback,IntPtr data);
 public static IntPtr Find(uint pid){IntPtr found=IntPtr.Zero;EnumWindows((hwnd,data)=>{GetWindowThreadProcessId(hwnd,out var owner);var text=new StringBuilder(256);if(owner==pid){GetWindowText(hwnd,text,256);if(text.ToString()=="Scout"){found=hwnd;return false;}}return true;},IntPtr.Zero);return found;}
 public static ulong Icon(IntPtr hwnd,int size){if(hwnd==IntPtr.Zero)return 0;SendMessageTimeout(hwnd,0x7f,(IntPtr)size,IntPtr.Zero,2,1000,out var icon);return icon.ToUInt64();}
}
'@
$rows=foreach($process in Get-Process Scout -ErrorAction SilentlyContinue){
 $handle=[ScoutWindowInspection]::Find($process.Id)
 $kind=0; $nc=0
 $kindResult=[ScoutWindowInspection]::DwmGetWindowAttribute($handle,38,[ref]$kind,4)
 $ncResult=[ScoutWindowInspection]::DwmGetWindowAttribute($handle,1,[ref]$nc,4)
 [pscustomobject]@{PID=$process.Id;Path=$process.Path;Handle=$handle.ToInt64();Backdrop=$kind;BackdropResult=$kindResult;NonClientComposition=$nc;NonClientResult=$ncResult;SmallIcon=[ScoutWindowInspection]::Icon($handle,0);LargeIcon=[ScoutWindowInspection]::Icon($handle,1)}
}
$rows | ConvertTo-Json
