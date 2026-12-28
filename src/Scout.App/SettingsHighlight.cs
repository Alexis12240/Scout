using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Scout.Core;

namespace Scout;

/// <summary>A temporary, nonactivating, click-through frame. Coordinates come from
/// accessibility in physical pixels, never from assumptions about screen layout.</summary>
internal sealed class SettingsHighlight : Window
{
    static SettingsHighlight? active;
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(100)};
    readonly IntPtr target;
    readonly DateTime started=DateTime.UtcNow;
    readonly DateTime expires=DateTime.UtcNow.AddSeconds(2);
    Rect targetBounds;
    IntPtr mouseHook,locationHook;
    readonly MouseCallback mouseCallback;
    readonly LocationCallback locationCallback;
    SettingsHighlight(SettingsFocusResult result)
    {
        target=new IntPtr(result.Window);
        mouseCallback=(code,message,data)=>{if(code>=0&&message.ToInt64() is 0x20A or 0x20E or 0x201 or 0x204)Dispatcher.BeginInvoke(new Action(Close));return CallNextHookEx(IntPtr.Zero,code,message,data);};
        locationCallback=(_,_,window,_,_,_,_)=>{if(window==target&&DateTime.UtcNow-started>TimeSpan.FromMilliseconds(150))Dispatcher.BeginInvoke(new Action(Close));};
        WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;AllowsTransparency=true;
        Background=Brushes.Transparent;ShowActivated=false;ShowInTaskbar=false;Topmost=true;
        IsHitTestVisible=false;Focusable=false;
        bool found=result.State=="found";
        Content=found?new Border{BorderThickness=new Thickness(2),CornerRadius=new CornerRadius(7),Background=Brushes.Transparent}.UseTheme(Border.BorderBrushProperty,"FocusBrush")
            :new Border{CornerRadius=new CornerRadius(8),Padding=new Thickness(14),Child=new TextBlock{Text=UiText.Get(UiStrings.WindowSettingsOpenedHint),TextWrapping=TextWrapping.Wrap}.UseTheme(TextBlock.ForegroundProperty,"Ink")}.UseTheme(Border.BackgroundProperty,"RaisedBrush");
        SourceInitialized+=(_,_)=>
        {
            var handle=new WindowInteropHelper(this).Handle;
            long style=GetWindowLongPtr(handle,-20).ToInt64();
            SetWindowLongPtr(handle,-20,new IntPtr(style|0x20|0x80|0x08000000));
        };
        timer.Tick+=(_,_)=>
        {
            if(DateTime.UtcNow>=expires||GetForegroundWindow()!=target||!GetWindowRect(target,out var current)||!current.Equals(targetBounds)){Close();return;}
        };
        Closed+=(_,_)=>
        {
            timer.Stop();if(mouseHook!=IntPtr.Zero)UnhookWindowsHookEx(mouseHook);if(locationHook!=IntPtr.Zero)UnhookWinEvent(locationHook);if(active==this)active=null;
        };
        Loaded+=(_,_)=>
        {
            // Position after WPF has applied its initial layout. Positioning at
            // SourceInitialized lets WPF subsequently overwrite the coordinates.
            var handle=new WindowInteropHelper(this).Handle;
            var old=SetThreadDpiAwarenessContext(new IntPtr(-4));
            try
            {
                if(found)SetWindowPos(handle,new IntPtr(-1),(int)Math.Floor(result.X)-3,(int)Math.Floor(result.Y)-3,(int)Math.Ceiling(result.Width)+6,(int)Math.Ceiling(result.Height)+6,0x10);
                else if(GetWindowRect(target,out var rect))SetWindowPos(handle,new IntPtr(-1),rect.Left+24,rect.Top+60,Math.Max(200,Math.Min(450,rect.Right-rect.Left-48)),88,0x10);
            }
            finally{if(old!=IntPtr.Zero)SetThreadDpiAwarenessContext(old);}
            if(found)
            {
                // A real hole in the native window guarantees that the setting
                // stays visible even if layered-window transparency fails.
                if(!GetWindowRect(handle,out var bounds)||!CutOutCenter(handle,bounds.Right-bounds.Left,bounds.Bottom-bounds.Top)){Close();return;}
            }
            GetWindowRect(target,out targetBounds);
            mouseHook=SetWindowsHookEx(14,mouseCallback,GetModuleHandle(null),0);
            GetWindowThreadProcessId(target,out uint pid);
            locationHook=SetWinEventHook(0x800B,0x800B,IntPtr.Zero,locationCallback,pid,0,0);
            if(Glass.Motion.Level!=Glass.MotionLevel.None)
            {
                var fade=Glass.Motion.Fade(0,1);fade.BeginTime=expires-DateTime.UtcNow-fade.Duration.TimeSpan;
                BeginAnimation(OpacityProperty,fade);
            }
            timer.Start();
        };
    }
    static bool CutOutCenter(IntPtr handle,int width,int height)
    {
        if(width<=10||height<=10)return false;
        var outer=CreateRoundRectRgn(0,0,width,height,14,14);
        var inner=CreateRoundRectRgn(2,2,width-2,height-2,10,10);
        try
        {
            if(outer==IntPtr.Zero||inner==IntPtr.Zero||CombineRgn(outer,outer,inner,4)==0)return false;
            if(SetWindowRgn(handle,outer,true)==0)return false;
            outer=IntPtr.Zero; // Windows owns the region after a successful call.
            return true;
        }
        finally{if(outer!=IntPtr.Zero)DeleteObject(outer);if(inner!=IntPtr.Zero)DeleteObject(inner);}
    }
    internal static void ShowResult(SettingsFocusResult result)
    {
        active?.Close();
        if(result.Window==0||GetForegroundWindow()!=new IntPtr(result.Window))return;
        if(result.State=="found"&&(!double.IsFinite(result.X)||!double.IsFinite(result.Y)||!double.IsFinite(result.Width)||!double.IsFinite(result.Height)||result.Width<=1||result.Height<=1||result.Width>20000||result.Height>20000))return;
        active=new SettingsHighlight(result);active.Show();
    }
    [StructLayout(LayoutKind.Sequential)]struct Rect{public int Left,Top,Right,Bottom;}
    [DllImport("user32.dll")]static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]static extern bool GetWindowRect(IntPtr window,out Rect rect);
    [DllImport("user32.dll",EntryPoint="GetWindowLongPtrW")]static extern IntPtr GetWindowLongPtr(IntPtr window,int index);
    [DllImport("user32.dll",EntryPoint="SetWindowLongPtrW")]static extern IntPtr SetWindowLongPtr(IntPtr window,int index,IntPtr value);
    [DllImport("user32.dll")]static extern bool SetWindowPos(IntPtr window,IntPtr after,int x,int y,int width,int height,uint flags);
    [DllImport("user32.dll")]static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("gdi32.dll")]static extern IntPtr CreateRoundRectRgn(int left,int top,int right,int bottom,int ellipseWidth,int ellipseHeight);
    [DllImport("gdi32.dll")]static extern IntPtr CreateRectRgn(int left,int top,int right,int bottom);
    [DllImport("gdi32.dll")]static extern int CombineRgn(IntPtr destination,IntPtr first,IntPtr second,int mode);
    [DllImport("gdi32.dll")]static extern bool DeleteObject(IntPtr value);
    [DllImport("user32.dll")]static extern int SetWindowRgn(IntPtr window,IntPtr region,bool redraw);
    delegate IntPtr MouseCallback(int code,IntPtr message,IntPtr data);
    delegate void LocationCallback(IntPtr hook,uint eventType,IntPtr window,int objectId,int childId,uint thread,uint time);
    [DllImport("user32.dll")]static extern IntPtr SetWindowsHookEx(int id,MouseCallback callback,IntPtr module,uint thread);
    [DllImport("user32.dll")]static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")]static extern IntPtr CallNextHookEx(IntPtr hook,int code,IntPtr message,IntPtr data);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]static extern IntPtr GetModuleHandle(string? name);
    [DllImport("user32.dll")]static extern uint GetWindowThreadProcessId(IntPtr window,out uint pid);
    [DllImport("user32.dll")]static extern IntPtr SetWinEventHook(uint first,uint last,IntPtr module,LocationCallback callback,uint process,uint thread,uint flags);
    [DllImport("user32.dll")]static extern bool UnhookWinEvent(IntPtr hook);
}
