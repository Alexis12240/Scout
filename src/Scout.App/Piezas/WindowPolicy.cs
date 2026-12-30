using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Scout.Shell;
using Scout.Core;
namespace Scout;
public partial class MainWindow
{
    WindowsKey? windowsKey;
    ScoutRegisteredShortcut? localRegisteredShortcut;
    int localShortcutDispatchMilliseconds;
    bool windowsKeyTransitionInProgress;
    readonly List<Task> windowsKeyTeardowns=[];
    void TrackWindowsKeyTeardown(Task teardown)
    {
        windowsKeyTeardowns.RemoveAll(t=>t.IsCompleted);
        windowsKeyTeardowns.Add(teardown);
    }
    Task DrainWindowsKeyTeardownsAsync()
    {
        windowsKeyTeardowns.RemoveAll(t=>t.IsCompleted);
        return windowsKeyTeardowns.Count==0?Task.CompletedTask:Task.WhenAll(windowsKeyTeardowns.ToArray());
    }
    void StopLocalWindowsKey()
    {
        var existing=windowsKey;windowsKey=null;
        if(existing is not null)TrackWindowsKeyTeardown(existing.DisposeOffUiThreadAsync());
        localRegisteredShortcut?.Dispose();localRegisteredShortcut=null;
    }
    string PrimaryShortcut=>keyBridgeActive||windowsKey?.IsRunning==true?"Windows":Scout.Core.Hotkeys.Describe(settings.HotkeyModifiers,settings.HotkeyKey,UiText.Language);
    void ApplyWindowsKey()
    {
        if(windowsKeyTransitionInProgress)return;
        windowsKeyTransitionInProgress=true;
        try
        {
            StopKeyBridge();StopLocalWindowsKey();
            if(settings.UseWindowsKey&&!hotkeyCapture&&!exiting){var relay=new ScoutRegisteredShortcut(source!.Handle,HotkeyRegistrations.WindowsKeyId,tick=>{localShortcutDispatchMilliseconds=((Environment.TickCount&0xFFFFFF)-tick)&0xFFFFFF;ToggleFromWindowsKey(localShortcutDispatchMilliseconds);});localRegisteredShortcut=relay;windowsKey=new WindowsKey(relay.Dispatch,hold:HoldTalks?WindowsKeyHeld:null);
                if(Application.Current is App app&&app.StartupReceipt is {} receipt)_=receipt.RecordAsync("keyboard-local-ready");
                PrepareKeyBridge();}
        }
        catch(Exception ex){StopLocalWindowsKey();NotifyFailure(PlainError.Text(ex,UiText.Language));}
        finally{windowsKeyTransitionInProgress=false;if(tray is not null)tray.Text="Scout · "+PrimaryShortcut;}
    }
    void ApplyStartup()
    {
        string executable=Path.Combine(AppContext.BaseDirectory,"Scout.exe");
        string? profile=Scout.Core.ScoutSettings.UsesCustomDataDirectory?Scout.Core.ScoutSettings.DataDirectory:null;
        ScoutWindowsStartup.Apply(settings.StartWithWindows,executable,profile,settings.NtfsRuntimeAuthorizationAttempted);
    }
    void RestoreWindow()
    {
        // Windows itself cuts a window that is larger than the screen, and what was wished has to be known before that.
        var area=CurrentWorkArea();Width=wishedWidth.Fit(Math.Clamp(settings.WindowWidth,MinWidth,1600),area.Width);Height=wishedHeight.Fit(Math.Clamp(settings.WindowHeight,MinHeight,1100),area.Height);
        if(settings.WindowLeft>-99999&&settings.WindowTop>-99999){Left=settings.WindowLeft;Top=settings.WindowTop;}ClampWindow();
    }
    void SaveBounds()
    {
        if(WindowState!=WindowState.Normal||actionPanelOpen&&actionPanelWasCompact)return;settings.WindowLeft=Left;settings.WindowTop=Top;settings.WindowWidth=wishedWidth.Of(Width);settings.WindowHeight=compact?expandedHeight:wishedHeight.Of(Height);
        try{settings.Save();}
        catch(Exception error){FailureLog.RecordTolerated(error,"window-bounds-save");}
    }
    void MoveToPreferredMonitor()
    {
        System.Windows.Forms.Screen screen;
        if(settings.MonitorMode==MonitorModes.Primary)screen=System.Windows.Forms.Screen.PrimaryScreen!;
        else if(settings.MonitorMode==MonitorModes.Previous)return;
        else screen=System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position);
        var own=System.Windows.Forms.Screen.FromHandle(new WindowInteropHelper(this).Handle);
        if(own.DeviceName==screen.DeviceName)return;
        var dpi=System.Windows.Media.VisualTreeHelper.GetDpi(this);var area=screen.WorkingArea;Left=(area.Left+area.Width/2)/dpi.DpiScaleX-Width/2;Top=(area.Top+area.Height/2)/dpi.DpiScaleY-Height/2;
        Dispatcher.BeginInvoke(new Action(ClampWindow),DispatcherPriority.Loaded);
    }
}
