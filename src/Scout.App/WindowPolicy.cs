using System;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
namespace Scout;
public partial class MainWindow
{
    WindowsKey? windowsKey;
    string PrimaryShortcut=>windowsKey?.IsRunning==true?"Windows":Scout.Core.Hotkeys.Describe(settings.HotkeyModifiers,settings.HotkeyKey);
    void ApplyWindowsKey()
    {
        windowsKey?.Dispose();windowsKey=null;
        try{if(settings.UseWindowsKey)windowsKey=new WindowsKey(()=>Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>{if(IsVisible&&IsActive)Hide();else ShowScout();})));}
        catch(Exception ex){Notify(ex.Message);}
        finally{if(tray is not null)tray.Text="Scout · "+PrimaryShortcut;}
    }
    void ApplyStartup()
    {
        using var run=Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        string executable="\""+Path.Combine(AppContext.BaseDirectory,"Scout.exe")+"\"";
        string directory=Scout.Core.ScoutSettings.DataDirectory;
        // Double trailing backslashes before the closing quote, including drive
        // roots, so Windows receives the same absolute path after a reboot.
        string profile=Scout.Core.ScoutSettings.UsesCustomDataDirectory?" --data-directory \""+directory+new string('\\',directory.Length-directory.TrimEnd('\\').Length)+"\"":"";
        string command=executable+profile+" --background";
        if(settings.StartWithWindows)run.SetValue("Scout",command);
        else
        {
            // Disabling an isolated trial must not remove the habitual profile's
            // startup registration. Only remove this profile's own command.
            string existing=run.GetValue("Scout") as string??"";
            if(string.Equals(existing,command,StringComparison.OrdinalIgnoreCase))run.DeleteValue("Scout",false);
        }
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
