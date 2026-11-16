using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Interop;
using System.Windows.Threading;
using Scout.Shell;
using Scout.Core;
namespace Scout;

public partial class MainWindow
{
    HwndSource? keyBridgeTarget;
    IntPtr keyBridgePeer;
    bool keyBridgeActive,keyBridgeSupportsHealth;
    bool? keyBridgeForegroundGrant;
    bool keyBridgeDirectActivation;
    int? keyBridgeActivationResult;
    DateTime keyBridgeHeartbeat,keyBridgeHealthSaved;
    int keyBridgeProtocol,keyBridgeChannelFailures;
    int keyBridgeRenewals,keyBridgePending,keyBridgeTaps,keyBridgeDispatchMs;
    bool KeyBridgeResponsive=>!keyBridgeSupportsHealth||DateTime.UtcNow-keyBridgeHeartbeat<=TimeSpan.FromSeconds(6);
    string KeyBridgeHealthReport=>!keyBridgeSupportsHealth?UiText.Get(UiStrings.ShortcutLegacyHelper):UiText.Get(UiStrings.ShortcutHealth,keyBridgeRenewals,keyBridgeTaps,keyBridgePending,keyBridgeDispatchMs);
    Func<IntPtr,bool> keyBridgeMatchesPeer=handle=>ScoutKeyBridgeProtocol.Peer(handle,ScoutKeyBridgeProtocol.Executable);
    DispatcherTimer? keyBridgeWatch;
    void PrepareKeyBridge()
    {
        if(exiting||hotkeyCapture||!settings.UseWindowsKey||Scout.Core.ScoutSettings.UsesCustomDataDirectory||!File.Exists(ScoutKeyBridgeProtocol.Executable))return;
        CreateKeyBridgeTarget();
        backendActivities.RunAsync(()=>Task.Run(()=>
        {
            try
            {
                var type=Type.GetTypeFromProgID("Schedule.Service");if(type is null)return;
                dynamic scheduler=Activator.CreateInstance(type)!;scheduler.Connect();
                dynamic task=scheduler.GetFolder(@"\").GetTask(ScoutKeyBridgeProtocol.TaskName);task.Run(null);
            }
            catch(COMException){}catch(UnauthorizedAccessException){}catch(InvalidOperationException){}catch(IOException){}
        })).Observe("key-bridge-start");
    }
    void CreateKeyBridgeTarget()
    {
        keyBridgeTarget=new HwndSource(new HwndSourceParameters(ScoutKeyBridgeProtocol.TargetName){ParentWindow=new IntPtr(-3),WindowStyle=0});
        keyBridgeTarget.AddHook(KeyBridgeMessage);
        keyBridgeWatch=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromSeconds(1)};
        keyBridgeWatch.Tick+=(_,_)=>{if(keyBridgeActive&&(!keyBridgeMatchesPeer(keyBridgePeer)||!KeyBridgeResponsive))ApplyWindowsKey();};
        keyBridgeWatch.Start();
    }
    IntPtr KeyBridgeMessage(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam,ref bool handled)
    {
        if((uint)message is var incoming&&incoming!=ScoutKeyBridgeProtocol.Message&&incoming!=ScoutKeyBridgeProtocol.ActivationContextMessage)return IntPtr.Zero;
        if(exiting||hotkeyCapture||!settings.UseWindowsKey||!keyBridgeMatchesPeer(lParam))return IntPtr.Zero;
        if((uint)message==ScoutKeyBridgeProtocol.ActivationContextMessage)
        {
            if(keyBridgeActive&&keyBridgeDirectActivation&&keyBridgePeer==lParam)
            {var target=Native.Target(wParam);if(Native.ValidExternal(target))previous=target;handled=true;}
            return IntPtr.Zero;
        }
        handled=true;
        int operation=ScoutKeyBridgeProtocol.Operation(wParam),value=ScoutKeyBridgeProtocol.Value(wParam);
        if(operation==ScoutKeyBridgeProtocol.Ping)
        {
            // The helper waits for this acknowledgment before installing its
            // hook; therefore both captures are never active during handover.
            StopLocalWindowsKey();keyBridgePeer=lParam;keyBridgeActive=true;keyBridgeProtocol=Math.Max(1,value);keyBridgeSupportsHealth=value>=2;keyBridgeDirectActivation=value>=3;keyBridgeForegroundGrant=null;keyBridgeActivationResult=null;keyBridgeHeartbeat=DateTime.UtcNow;
            ScoutKeyBridgeProtocol.PostMessage(keyBridgePeer,ScoutKeyBridgeProtocol.Message,new IntPtr(ScoutKeyBridgeProtocol.Ack),hwnd);
            if(keyBridgeDirectActivation&&source is not null)ScoutKeyBridgeProtocol.PostMessage(keyBridgePeer,ScoutKeyBridgeProtocol.ActivationTargetMessage,source.Handle,hwnd);
            if(System.Windows.Application.Current is App app&&app.StartupReceipt is {} receipt)_=receipt.RecordAsync("keyboard-protected-ready");
            if(tray is not null)tray.Text="Scout · "+PrimaryShortcut;
        }
        else if(keyBridgeActive&&keyBridgePeer==lParam)
        {
            if(operation==ScoutKeyBridgeProtocol.ChannelFailures)keyBridgeChannelFailures=value;
            else if(operation==ScoutKeyBridgeProtocol.Heartbeat){keyBridgeHeartbeat=DateTime.UtcNow;keyBridgeRenewals=value;SaveKeyBridgeHealth();}
            else if(operation==ScoutKeyBridgeProtocol.Pending)keyBridgePending=value;
            else if(operation==ScoutKeyBridgeProtocol.ForegroundGrant)keyBridgeForegroundGrant=value!=0;
            else if(operation==ScoutKeyBridgeProtocol.ActivationResult)keyBridgeActivationResult=value;
            else if(operation==ScoutKeyBridgeProtocol.Tap||keyBridgeDirectActivation&&operation is ScoutKeyBridgeProtocol.TapShow or ScoutKeyBridgeProtocol.TapHide)
            {
                keyBridgeTaps++;if(keyBridgeSupportsHealth)keyBridgeDispatchMs=((Environment.TickCount&0xFFFFFF)-value)&0xFFFFFF;
                ApplyShortcutRequest(true,operation==ScoutKeyBridgeProtocol.TapShow?true:operation==ScoutKeyBridgeProtocol.TapHide?false:null);
                if(keyBridgeSupportsHealth)ScoutKeyBridgeProtocol.PostMessage(keyBridgePeer,ScoutKeyBridgeProtocol.Message,new IntPtr(ScoutKeyBridgeProtocol.Delivered),hwnd);
            }
        }
        return new IntPtr(1);
    }
    void SaveKeyBridgeHealth()
    {
        if(exiting||DateTime.UtcNow-keyBridgeHealthSaved<TimeSpan.FromSeconds(10))return;
        keyBridgeHealthSaved=DateTime.UtcNow;
        var report=new{AtUtc=keyBridgeHealthSaved,Connected=keyBridgeActive,ChannelFailures=keyBridgeChannelFailures,Protocol=keyBridgeProtocol,Renewals=keyBridgeRenewals,HandledTaps=keyBridgeTaps,Pending=keyBridgePending,LastDeliveryMilliseconds=keyBridgeTaps>0?(int?)keyBridgeDispatchMs:null,ForegroundGrant=keyBridgeForegroundGrant,DirectActivation=keyBridgeDirectActivation,ActivationRoute=keyBridgeProtocol>=4?"RegisteredHotkey":"Legacy",ActivationResult=keyBridgeActivationResult};
        backendActivities.RunAsync(()=>Task.Run(()=>
        {
            try{string path=Path.Combine(Scout.Core.ScoutSettings.DataDirectory,"shortcut-health-v1.json"),temporary=path+".tmp";File.WriteAllText(temporary,System.Text.Json.JsonSerializer.Serialize(report));File.Move(temporary,path,true);}
            catch(Exception error)when(error is IOException or UnauthorizedAccessException){}
        })).Observe("key-bridge-health");
    }
    void StopKeyBridge()
    {
        keyBridgeWatch?.Stop();keyBridgeWatch=null;
        if(keyBridgePeer!=IntPtr.Zero&&keyBridgeTarget is not null)
            ScoutKeyBridgeProtocol.SendMessageTimeout(keyBridgePeer,ScoutKeyBridgeProtocol.Message,new IntPtr(ScoutKeyBridgeProtocol.Stop),keyBridgeTarget.Handle,2,150,out _);
        keyBridgeActive=false;keyBridgeSupportsHealth=false;keyBridgeDirectActivation=false;keyBridgeActivationResult=null;keyBridgeForegroundGrant=null;keyBridgePeer=IntPtr.Zero;keyBridgeTarget?.Dispose();keyBridgeTarget=null;
    }
    void ToggleFromWindowsKey()=>ToggleFromShortcut(true);
    void ToggleFromShortcut(bool probe)=>ApplyShortcutRequest(probe,null);
    void ApplyShortcutRequest(bool probe,bool? requestedVisible)
    {
        if(exiting||hotkeyCapture)return;
        bool show=requestedVisible??!ScoutOwnsForeground;
        if(show)ShowScout();else{shortcutActivationRevision++;Hide();}
        if(probe)QueueShortcutProbe(show);
    }
}
