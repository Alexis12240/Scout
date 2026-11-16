using System;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Scout.Shell;
namespace Scout;
public partial class MainWindow
{
    WindowsKey? windowsKey;
    string PrimaryShortcut=>keyBridgeActive||windowsKey?.IsRunning==true?"Windows":Scout.Core.Hotkeys.Describe(settings.HotkeyModifiers,settings.HotkeyKey,UiText.Language);
    void ApplyWindowsKey()
    {
        StopKeyBridge();windowsKey?.Dispose();windowsKey=null;
        try{if(settings.UseWindowsKey&&!hotkeyCapture&&!exiting){windowsKey=new WindowsKey(()=>Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(ToggleFromWindowsKey)));PrepareKeyBridge();}}
        catch(Exception ex){Notify(ex.Message);}
        finally{if(tray is not null)tray.Text="Scout · "+PrimaryShortcut;}
    }
    void ApplyStartup()
    {
        string executable=Path.Combine(AppContext.BaseDirectory,"Scout.exe");
        string? profile=Scout.Core.ScoutSettings.UsesCustomDataDirectory?Scout.Core.ScoutSettings.DataDirectory:null;
        ScoutWindowsStartup.Apply(settings.StartWithWindows,executable,profile,settings.NtfsRuntimeAuthorizationAttempted);
    }
    void RestoreWindow()
    {
        Width=Math.Clamp(settings.WindowWidth,MinWidth,1600);Height=Math.Clamp(settings.WindowHeight,MinHeight,1100);
        if(settings.WindowLeft>-99999&&settings.WindowTop>-99999){Left=settings.WindowLeft;Top=settings.WindowTop;}ClampWindow();
    }
    void SaveBounds()
    {
        if(WindowState!=WindowState.Normal||actionPanelOpen&&actionPanelWasCompact)return;settings.WindowLeft=Left;settings.WindowTop=Top;settings.WindowWidth=Width;settings.WindowHeight=compact?expandedHeight:Height;
        try{settings.Save();}catch{}
    }
    void MoveToPreferredMonitor()
    {
        System.Windows.Forms.Screen screen;
        if(settings.MonitorMode=="Principal")screen=System.Windows.Forms.Screen.PrimaryScreen!;
        else if(settings.MonitorMode=="Anterior")return;
        else screen=System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position);
        var own=System.Windows.Forms.Screen.FromHandle(new WindowInteropHelper(this).Handle);
        if(own.DeviceName==screen.DeviceName)return;
        var dpi=System.Windows.Media.VisualTreeHelper.GetDpi(this);var area=screen.WorkingArea;Left=(area.Left+area.Width/2)/dpi.DpiScaleX-Width/2;Top=(area.Top+area.Height/2)/dpi.DpiScaleY-Height/2;
        Dispatcher.BeginInvoke(new Action(ClampWindow),DispatcherPriority.Loaded);
    }
}
