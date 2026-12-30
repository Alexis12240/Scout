using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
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
    static readonly TimeSpan KeyBridgeResumeGraceDuration=TimeSpan.FromSeconds(15);
    DateTime keyBridgeHeartbeat,keyBridgeHealthSaved;
    long keyBridgeResumeGraceUntilUtcTicks;
    bool keyBridgeReceiptRecorded;
    int keyBridgeProtocol,keyBridgeChannelFailures;
    int keyBridgeRenewals,keyBridgePending,keyBridgeTaps,keyBridgeDispatchMs;
    bool KeyBridgeResponsive=>!keyBridgeSupportsHealth||DateTime.UtcNow-keyBridgeHeartbeat<=TimeSpan.FromSeconds(6)||DateTime.UtcNow.Ticks<Interlocked.Read(ref keyBridgeResumeGraceUntilUtcTicks);
    internal void RefreshKeyBridgeWatchdogOnResume()=>Interlocked.Exchange(ref keyBridgeResumeGraceUntilUtcTicks,DateTime.UtcNow.Add(KeyBridgeResumeGraceDuration).Ticks);
    internal void RefreshKeyBridgeOnUiResume(){if(keyBridgeActive)keyBridgeHeartbeat=DateTime.UtcNow;}
    string KeyBridgeHealthReport=>!keyBridgeSupportsHealth?UiText.Get(UiStrings.ShortcutLegacyHelper):UiText.Get(UiStrings.ShortcutHealth,keyBridgeRenewals,keyBridgeTaps,keyBridgePending,keyBridgeDispatchMs);
    // One identity cache for the session: the static Peer() opened the helper's
    // process and queried its image path on every message and watch tick (about
    // three times a second on the UI thread). A cache hit is IsWindow plus a
    // zero-timeout wait on the retained process handle.
    // One launcher window per process, so one cache; only the UI thread uses it.
    static readonly ScoutKeyBridgeProtocol.PeerIdentityCache keyBridgePeerIdentity=new();
    Func<IntPtr,bool> keyBridgeMatchesPeer=handle=>keyBridgePeerIdentity.Matches(handle,ScoutKeyBridgeProtocol.Executable);
    // Ping/Ack handover: the local capture stays until the helper proves its own
    // capture with a first heartbeat, so the Windows key never goes dead between
    // StopLocalWindowsKey() and the helper's hook. A tap seen twice during that
    // short overlap is collapsed.
    bool keyBridgeHandoffPending;long keyBridgeLastToggle;
    DispatcherTimer? keyBridgeWatch;
    void PrepareKeyBridge()
    {
        if(exiting||hotkeyCapture||!settings.UseWindowsKey||Scout.Core.ScoutSettings.UsesCustomDataDirectory)return;
        if(!IsKeyBridgeInstalledForCurrentApp()){WatchForKeyBridgeOffer();return;}
        CreateKeyBridgeTarget();
        keyBridgeCalls=0;CallKeyBridge();
    }
    // The helper can take long to start with Windows, or end by itself: until it answers it is called again, each time later.
    int keyBridgeCalls;long keyBridgeNextCall;
    internal static TimeSpan KeyBridgeWait(int calls)=>TimeSpan.FromSeconds(Math.Min(300,10*Math.Pow(2,Math.Clamp(calls-1,0,5))));
    void CallKeyBridge()
    {
        keyBridgeNextCall=Environment.TickCount64+(long)KeyBridgeWait(++keyBridgeCalls).TotalMilliseconds;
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
        keyBridgeWatch.Tick+=(_,_)=>
        {
            if(exiting||windowsKeyTransitionInProgress||systemResume.ShouldDeferBackgroundWork)return;
            if(keyBridgeHandoffPending){if(DateTime.UtcNow-keyBridgeHeartbeat>TimeSpan.FromSeconds(3))AbandonKeyBridgeHandoff();return;}
            if(keyBridgeActive&&(!keyBridgeMatchesPeer(keyBridgePeer)||!KeyBridgeResponsive))
            {
                if(windowsKey?.IsRunning==true){StopKeyBridge();PrepareKeyBridge();}
                else ApplyWindowsKey();
            }
            else if(!keyBridgeActive&&keyBridgeCalls>0&&Environment.TickCount64>=keyBridgeNextCall)CallKeyBridge();
        };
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
            // The helper installs its hook only after this acknowledgment. A helper
            // with health reports keeps the local capture alive until its first
            // heartbeat proves the hook (see CompleteKeyBridgeHandoff); a legacy
            // helper cannot prove it, so the local capture stops right away.
            keyBridgePeer=lParam;keyBridgeActive=true;keyBridgeProtocol=Math.Max(1,value);keyBridgeSupportsHealth=value>=2;keyBridgeDirectActivation=value>=3;keyBridgeForegroundGrant=null;keyBridgeActivationResult=null;keyBridgeHeartbeat=DateTime.UtcNow;
            keyBridgeHandoffPending=keyBridgeSupportsHealth&&windowsKey is not null;if(!keyBridgeHandoffPending&&windowsKey is not null)StopLocalWindowsKey();
            ScoutKeyBridgeProtocol.PostMessage(keyBridgePeer,ScoutKeyBridgeProtocol.Message,ScoutKeyBridgeProtocol.Packet(ScoutKeyBridgeProtocol.Ack,keyBridgeProtocol>=ScoutKeyBridgeProtocol.HoldProtocol&&HoldTalks?1:0),hwnd);
            if(keyBridgeDirectActivation&&source is not null)ScoutKeyBridgeProtocol.PostMessage(keyBridgePeer,ScoutKeyBridgeProtocol.ActivationTargetMessage,source.Handle,hwnd);
            if(!keyBridgeReceiptRecorded&&System.Windows.Application.Current is App app&&app.StartupReceipt is {} receipt){keyBridgeReceiptRecorded=true;_=receipt.RecordAsync("keyboard-protected-ready");}
            if(tray is not null)tray.Text="Scout · "+PrimaryShortcut;
        }
        else if(keyBridgeActive&&keyBridgePeer==lParam)
        {
            if(operation==ScoutKeyBridgeProtocol.ChannelFailures)keyBridgeChannelFailures=value;
            else if(operation==ScoutKeyBridgeProtocol.Heartbeat){keyBridgeHeartbeat=DateTime.UtcNow;keyBridgeRenewals=value;CompleteKeyBridgeHandoff();SaveKeyBridgeHealth();}
            else if(operation==ScoutKeyBridgeProtocol.Pending)keyBridgePending=value;
            else if(operation==ScoutKeyBridgeProtocol.ForegroundGrant)keyBridgeForegroundGrant=value!=0;
            else if(operation==ScoutKeyBridgeProtocol.HoldStarted)HearHeldKey(WindowsHold.Started);
            else if(operation==ScoutKeyBridgeProtocol.HoldReleased)HearHeldKey(WindowsHold.Released);
            else if(operation==ScoutKeyBridgeProtocol.HoldBroken)HearHeldKey(WindowsHold.Broken);
            else if(operation==ScoutKeyBridgeProtocol.ActivationResult)keyBridgeActivationResult=value;
            else if(operation==ScoutKeyBridgeProtocol.Tap||keyBridgeDirectActivation&&operation is ScoutKeyBridgeProtocol.TapShow or ScoutKeyBridgeProtocol.TapHide)
            {
                // A delivered tap also proves the helper's capture.
                bool overlap=keyBridgeHandoffPending;CompleteKeyBridgeHandoff();
                if(overlap&&Environment.TickCount64-keyBridgeLastToggle<250)
                {if(keyBridgeSupportsHealth)ScoutKeyBridgeProtocol.PostMessage(keyBridgePeer,ScoutKeyBridgeProtocol.Message,new IntPtr(ScoutKeyBridgeProtocol.Delivered),hwnd);return new IntPtr(1);}
                keyBridgeTaps++;if(keyBridgeSupportsHealth)keyBridgeDispatchMs=((Environment.TickCount&0xFFFFFF)-value)&0xFFFFFF;
                ApplyShortcutRequest(true,operation==ScoutKeyBridgeProtocol.TapShow?true:operation==ScoutKeyBridgeProtocol.TapHide?false:null);
                if(keyBridgeSupportsHealth)ScoutKeyBridgeProtocol.PostMessage(keyBridgePeer,ScoutKeyBridgeProtocol.Message,new IntPtr(ScoutKeyBridgeProtocol.Delivered),hwnd);
            }
        }
        return new IntPtr(1);
    }
    void CompleteKeyBridgeHandoff()
    {
        if(!keyBridgeHandoffPending)return;
        keyBridgeHandoffPending=false;StopLocalWindowsKey();
        if(tray is not null)tray.Text="Scout · "+PrimaryShortcut;
    }
    // The helper acknowledged but never proved its capture: keep the local one
    // and let it ping again.
    void AbandonKeyBridgeHandoff()
    {
        keyBridgeHandoffPending=false;
        if(keyBridgePeer!=IntPtr.Zero&&keyBridgeTarget is not null)
            ScoutKeyBridgeProtocol.PostMessage(keyBridgePeer,ScoutKeyBridgeProtocol.Message,new IntPtr(ScoutKeyBridgeProtocol.Stop),keyBridgeTarget.Handle);
        keyBridgeActive=false;keyBridgeSupportsHealth=false;keyBridgeDirectActivation=false;keyBridgePeer=IntPtr.Zero;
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
        {
            // Keep synchronous delivery for in-process check fixtures while never blocking the UI thread on an external hung helper.
            uint peerThread=ScoutKeyBridgeProtocol.GetWindowThreadProcessId(keyBridgePeer,out uint peerPid);
            if(peerPid==Environment.ProcessId&&peerThread!=0)
                ScoutKeyBridgeProtocol.SendMessageTimeout(keyBridgePeer,ScoutKeyBridgeProtocol.Message,new IntPtr(ScoutKeyBridgeProtocol.Stop),keyBridgeTarget.Handle,2,150,out _);
            else
                ScoutKeyBridgeProtocol.PostMessage(keyBridgePeer,ScoutKeyBridgeProtocol.Message,new IntPtr(ScoutKeyBridgeProtocol.Stop),keyBridgeTarget.Handle);
        }
        keyBridgeHandoffPending=false;keyBridgeActive=false;keyBridgeSupportsHealth=false;keyBridgeDirectActivation=false;keyBridgeActivationResult=null;keyBridgeForegroundGrant=null;keyBridgePeer=IntPtr.Zero;keyBridgeTarget?.Dispose();keyBridgeTarget=null;
    }
    // With Scout busy, whoever sees nothing taps again: both taps ask to see Scout, and the second one does not hide it.
    long windowsKeyShownAt=long.MinValue/2;
    internal static bool AskedBeforeShown(long now,int waited,long shownAt)=>now-waited<=shownAt;
    void ToggleFromWindowsKey(int waited)
    {
        long now=keyBridgeLastToggle=Environment.TickCount64;
        ApplyShortcutRequest(true,IsVisible&&leaving==0&&AskedBeforeShown(now,waited,windowsKeyShownAt)?true:null);
        if(IsVisible&&leaving==0)windowsKeyShownAt=Environment.TickCount64;
    }
    void ToggleFromShortcut(bool probe)=>ApplyShortcutRequest(probe,null);
    void ApplyShortcutRequest(bool probe,bool? requestedVisible)
    {
        if(exiting||hotkeyCapture)return;
        bool show=requestedVisible??(leaving!=0||!ScoutOwnsForeground);
        Scout.Core.PerformanceLog.Add("key",show?"show":"hide",null,probe?"windows":"shortcut",("talking",Talking?1:0));
        if(show)ShowScout();else LeaveScout();
        if(probe)QueueShortcutProbe(show);
    }
}
