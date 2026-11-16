using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Interop;
using System.Windows.Threading;
using Scout.Shell;
namespace Scout;

public partial class MainWindow
{
    HwndSource? keyBridgeTarget;
    IntPtr keyBridgePeer;
    bool keyBridgeActive;
    Func<IntPtr,bool> keyBridgeMatchesPeer=handle=>ScoutKeyBridgeProtocol.Peer(handle,ScoutKeyBridgeProtocol.Executable);
    DispatcherTimer? keyBridgeWatch;
    void PrepareKeyBridge()
    {
        if(exiting||hotkeyCapture||!settings.UseWindowsKey||Scout.Core.ScoutSettings.UsesCustomDataDirectory||!File.Exists(ScoutKeyBridgeProtocol.Executable))return;
        CreateKeyBridgeTarget();
        _=backendActivities.RunAsync(()=>Task.Run(()=>
        {
            try
            {
                var type=Type.GetTypeFromProgID("Schedule.Service");if(type is null)return;
                dynamic scheduler=Activator.CreateInstance(type)!;scheduler.Connect();
                dynamic task=scheduler.GetFolder(@"\").GetTask(ScoutKeyBridgeProtocol.TaskName);task.Run(null);
            }
            catch(COMException){}catch(UnauthorizedAccessException){}catch(InvalidOperationException){}catch(IOException){}
        }));
    }
    void CreateKeyBridgeTarget()
    {
        keyBridgeTarget=new HwndSource(new HwndSourceParameters(ScoutKeyBridgeProtocol.TargetName){ParentWindow=new IntPtr(-3),WindowStyle=0});
        keyBridgeTarget.AddHook(KeyBridgeMessage);
        keyBridgeWatch=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromSeconds(1)};
        keyBridgeWatch.Tick+=(_,_)=>{if(keyBridgeActive&&!keyBridgeMatchesPeer(keyBridgePeer))ApplyWindowsKey();};
        keyBridgeWatch.Start();
    }
    IntPtr KeyBridgeMessage(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam,ref bool handled)
    {
        if((uint)message!=ScoutKeyBridgeProtocol.Message||exiting||hotkeyCapture||!settings.UseWindowsKey||!keyBridgeMatchesPeer(lParam))return IntPtr.Zero;
        handled=true;
        if(wParam.ToInt32()==ScoutKeyBridgeProtocol.Ping)
        {
            // The helper waits for this acknowledgment before installing its
            // hook; therefore both captures are never active during handover.
            windowsKey?.Dispose();windowsKey=null;keyBridgePeer=lParam;keyBridgeActive=true;
            ScoutKeyBridgeProtocol.PostMessage(keyBridgePeer,ScoutKeyBridgeProtocol.Message,new IntPtr(ScoutKeyBridgeProtocol.Ack),hwnd);
            if(tray is not null)tray.Text="Scout · "+PrimaryShortcut;
        }
        else if(wParam.ToInt32()==ScoutKeyBridgeProtocol.Tap&&keyBridgeActive&&keyBridgePeer==lParam)ToggleFromWindowsKey();
        return new IntPtr(1);
    }
    void StopKeyBridge()
    {
        keyBridgeWatch?.Stop();keyBridgeWatch=null;
        if(keyBridgePeer!=IntPtr.Zero&&keyBridgeTarget is not null)
            ScoutKeyBridgeProtocol.SendMessageTimeout(keyBridgePeer,ScoutKeyBridgeProtocol.Message,new IntPtr(ScoutKeyBridgeProtocol.Stop),keyBridgeTarget.Handle,2,150,out _);
        keyBridgeActive=false;keyBridgePeer=IntPtr.Zero;keyBridgeTarget?.Dispose();keyBridgeTarget=null;
    }
    void ToggleFromWindowsKey()
    {if(exiting||hotkeyCapture)return;bool show=!(IsVisible&&IsActive);if(show)ShowScout();else Hide();QueueShortcutProbe(show);}
}
