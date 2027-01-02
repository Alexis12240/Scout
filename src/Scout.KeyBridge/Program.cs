using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using Scout.KeyBridge.Loop;
using Scout.Shell;
namespace Scout.KeyBridge;

internal static class Program
{
    internal const int UnacknowledgedTapThreshold=4;
    /// <summary>How long Scout can be busy before Windows gets its key back. A shorter pause is only a pause: the tap waits and Scout opens.</summary>
    internal static readonly TimeSpan BusyLimit=TimeSpan.FromSeconds(3);
    static DateTime? silentSince;
    internal sealed record Configuration(string Sid,string Client);
    static MessageWindow? source;
    static WindowsKey? capture;
    static Task lastCaptureTeardown=Task.CompletedTask;
    static DispatcherTimer? pollTimer;
    static ScoutRegisteredShortcut? registeredShortcut;
    static IntPtr client;
    static string clientExecutable="";
    static readonly ScoutKeyBridgeProtocol.PeerIdentityCache clientCache=new();
    static DateTime lastClient=DateTime.UtcNow,lastPing=DateTime.MinValue,lastHealth=DateTime.MinValue;
    static int tapsSent,tapsDelivered;
    sealed class TapBinding(IntPtr client,IntPtr sender,uint pid):IDisposable
    {
        public readonly IntPtr Client=client,Sender=sender;
        public readonly uint Pid=pid;
        public IntPtr ActivationTarget;
        readonly Process process=Process.GetProcessById((int)pid);
        public void RetainIdentity(){_=process.SafeHandle;}
        public void Dispose()=>process.Dispose();
    }
    static TapBinding? tapBinding;
    static volatile bool supportsActivation;
    internal static bool ShouldReleaseHungClient(TimeSpan silent,int sent,int delivered)
        =>silent>=BusyLimit||Math.Max(0,sent-delivered)>=UnacknowledgedTapThreshold;
    static void ClearCapture()
    {
        supportsActivation=false;
        var previous=Interlocked.Exchange(ref tapBinding,null);
        var activeCapture=capture;
        capture=null;
        if(activeCapture is not null)lastCaptureTeardown=activeCapture.DisposeOffUiThreadAsync();
        Interlocked.Exchange(ref registeredShortcut,null)?.Dispose();
        Volatile.Write(ref tapsSent,0);
        Volatile.Write(ref tapsDelivered,0);
        previous?.Dispose();
    }
    [DllImport("user32.dll")]static extern bool ChangeWindowMessageFilterEx(IntPtr hwnd,uint message,uint action,IntPtr change);
    [DllImport("user32.dll")]static extern bool AllowSetForegroundWindow(uint pid);
    [STAThread]static int Main(string[] args)
    {
        try
        {
            RequireAdministrator();
            if(args.SequenceEqual(new[]{"--install"}))return Installer.Install();
            if(args.Length==2&&args[0]=="--install-client")return Installer.Install(args[1]);
            if(args.SequenceEqual(new[]{"--remove"}))return Installer.Remove();
            if(!args.SequenceEqual(new[]{"--run"})||!string.Equals(Path.GetFullPath(Environment.ProcessPath!),Path.GetFullPath(ScoutKeyBridgeProtocol.Executable),StringComparison.OrdinalIgnoreCase))return 2;
            var config=JsonSerializer.Deserialize<Configuration>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"owner.json")))??throw new InvalidDataException();
            if(config.Sid!=ScoutKeyBridgeProtocol.Sid||!Path.IsPathFullyQualified(config.Client))return 3;
            clientExecutable=config.Client;
            using var mutex=new Mutex(true,@"Local\Scout.KeyBridge."+ScoutKeyBridgeProtocol.Scope(config.Sid),out bool created);if(!created)return 0;
            using var receiver=new MessageWindow("Scout.KeyBridge.v1",Message);source=receiver;
            if(!ChangeWindowMessageFilterEx(receiver.Handle,ScoutKeyBridgeProtocol.Message,1,IntPtr.Zero)||!ChangeWindowMessageFilterEx(receiver.Handle,ScoutKeyBridgeProtocol.ActivationTargetMessage,1,IntPtr.Zero))throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            var timer=pollTimer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(250)};
            timer.Tick+=(_,_)=>Poll();timer.Start();
            try{Poll();Dispatcher.Run();}finally{timer.Stop();pollTimer=null;ClearCapture();lastCaptureTeardown.Wait(1000);clientCache.Dispose();}
            return 0;
        }
        catch(Exception error)
        {
            // Installer diagnostics use a new unpredictable file, never an
            // overwrite of a caller-selected path. Runtime capture writes none.
            if(args.SequenceEqual(new[]{"--install"})||args.Length==2&&args[0]=="--install-client"||args.SequenceEqual(new[]{"--remove"}))
            {
                try
                {
                    string path=Path.Combine(Path.GetTempPath(),"Scout-KeyBridge-Error-"+Guid.NewGuid().ToString("N")+".json");
                    using var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.Read);
                    JsonSerializer.Serialize(file,new{AtUtc=DateTime.UtcNow,Operation=args[0],Error=error.ToString(),HResult=error.HResult});
                }
                catch(IOException){}catch(UnauthorizedAccessException){}
            }
            Trace.TraceError("Scout key bridge: "+error.GetType().Name);return 1;
        }
    }
    internal static void RequireAdministrator()
    {using var identity=WindowsIdentity.GetCurrent();if(!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))throw new UnauthorizedAccessException(Scout.Core.ScoutLocalization.Text(Scout.Core.UiStrings.KeyBridgeUacRequired,Scout.Core.ScoutLocalization.SystemLanguage()));}
    static bool ValidateClientHandle(IntPtr window)
        =>window!=IntPtr.Zero&&clientCache.Matches(window,clientExecutable)&&ScoutKeyBridgeProtocol.IsMessageOnlyTarget(window,ScoutKeyBridgeProtocol.TargetName);
    static void RecordTapDelivered()
    {
        while(true)
        {
            int delivered=Volatile.Read(ref tapsDelivered);
            int sent=Volatile.Read(ref tapsSent);
            if(delivered>=sent)return;
            if(Interlocked.CompareExchange(ref tapsDelivered,delivered+1,delivered)==delivered)return;
        }
    }
    static void Poll()
    {
        if(client!=IntPtr.Zero&&!ValidateClientHandle(client)){ClearCapture();client=IntPtr.Zero;clientCache.Reset();}
        if(client==IntPtr.Zero)
        {
            IntPtr candidate=IntPtr.Zero;
            for(int i=0;i<32;i++)
            {
                candidate=ScoutKeyBridgeProtocol.FindWindowEx(new IntPtr(-3),candidate,null,ScoutKeyBridgeProtocol.TargetName);
                if(candidate==IntPtr.Zero)break;
                if(ValidateClientHandle(candidate)){client=candidate;break;}
            }
        }
        if(client==IntPtr.Zero){if(DateTime.UtcNow-lastClient>TimeSpan.FromSeconds(30))Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Send);return;}
        lastClient=DateTime.UtcNow;
        if(capture is not null&&!capture.IsRunning)ClearCapture();
        if(capture is not null)
        {
            int sent=Volatile.Read(ref tapsSent),delivered=Volatile.Read(ref tapsDelivered);
            bool healthDue=DateTime.UtcNow-lastHealth>TimeSpan.FromSeconds(1);
            if(sent>delivered||healthDue)
            {
                // Release Windows key capture if Scout.App's UI thread stays hung
                // or stops acknowledging delivered taps, then re-arm via Ping/Ack on recovery.
                if(ScoutKeyBridgeProtocol.IsResponsive(client))silentSince=null;else silentSince??=DateTime.UtcNow;
                if(ShouldReleaseHungClient(silentSince is {} since?DateTime.UtcNow-since:TimeSpan.Zero,sent,delivered))
                {
                    ClearCapture();
                    lastPing=DateTime.MinValue;
                    return;
                }
            }
            if(healthDue)
            {
                lastHealth=DateTime.UtcNow;
                ScoutKeyBridgeProtocol.PostMessage(client,ScoutKeyBridgeProtocol.Message,ScoutKeyBridgeProtocol.Packet(ScoutKeyBridgeProtocol.ChannelFailures,(int)Math.Min(0xFFFFFF,capture.FailedTaps)),source!.Handle);
                ScoutKeyBridgeProtocol.PostMessage(client,ScoutKeyBridgeProtocol.Message,ScoutKeyBridgeProtocol.Packet(ScoutKeyBridgeProtocol.Heartbeat,(int)capture.RefreshCount),source!.Handle);
                ScoutKeyBridgeProtocol.PostMessage(client,ScoutKeyBridgeProtocol.Message,ScoutKeyBridgeProtocol.Packet(ScoutKeyBridgeProtocol.Pending,Math.Max(0,sent-delivered)+(registeredShortcut?.Pending??0)),source.Handle);
            }
        }
        // Never queue Ping bursts while the client UI is unresponsive or resuming from sleep; wait until it pumps again.
        if(capture is null&&DateTime.UtcNow-lastPing>TimeSpan.FromSeconds(1)&&ScoutKeyBridgeProtocol.IsResponsive(client))
        {lastPing=DateTime.UtcNow;ScoutKeyBridgeProtocol.PostMessage(client,ScoutKeyBridgeProtocol.Message,ScoutKeyBridgeProtocol.Packet(ScoutKeyBridgeProtocol.Ping,ScoutKeyBridgeProtocol.HoldProtocol),source!.Handle);}
        if(pollTimer is not null)
        {
            var desired=capture is not null&&Volatile.Read(ref tapsSent)<=Volatile.Read(ref tapsDelivered)?TimeSpan.FromSeconds(1):TimeSpan.FromMilliseconds(250);
            if(pollTimer.Interval!=desired)pollTimer.Interval=desired;
        }
    }
    static IntPtr Message(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam,ref bool handled)
    {
        if(registeredShortcut?.Receive(message,wParam,lParam)==true){handled=true;return new IntPtr(1);}
        if(lParam==IntPtr.Zero||lParam!=client||!ValidateClientHandle(client))return IntPtr.Zero;
        if((uint)message==ScoutKeyBridgeProtocol.ActivationTargetMessage)
        {
            handled=true;var binding=Volatile.Read(ref tapBinding);
            if(binding is not null&&ActivationTarget.Valid(wParam,binding.Pid))
            {Volatile.Write(ref binding.ActivationTarget,wParam);supportsActivation=true;}
            return new IntPtr(1);
        }
        if((uint)message!=ScoutKeyBridgeProtocol.Message)return IntPtr.Zero;
        handled=true;
        int operation=ScoutKeyBridgeProtocol.Operation(wParam);
        if(operation==ScoutKeyBridgeProtocol.Ack&&capture is null)
        {
            ScoutKeyBridgeProtocol.GetWindowThreadProcessId(client,out uint pid);
            if(pid==0)return IntPtr.Zero;
            TapBinding binding;
            try{binding=new TapBinding(client,source!.Handle,pid);binding.RetainIdentity();}
            catch(Exception error)when(error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception){return IntPtr.Zero;}
            Volatile.Write(ref tapBinding,binding);silentSince=null;
            try{registeredShortcut=new ScoutRegisteredShortcut(source!.Handle,13490,DeliverTap);capture=new WindowsKey(Tapped,hold:ScoutKeyBridgeProtocol.Value(wParam)==1?Held:null);}
            catch(Exception error)
            {
                Trace.TraceError("Scout key bridge capture: "+error.GetType().Name);
                ClearCapture();client=IntPtr.Zero;clientCache.Reset();lastPing=DateTime.UtcNow;
                return IntPtr.Zero;
            }
        }
        else if(operation==ScoutKeyBridgeProtocol.Delivered&&capture is not null){RecordTapDelivered();}
        else if(operation==ScoutKeyBridgeProtocol.Stop){ClearCapture();client=IntPtr.Zero;clientCache.Reset();lastPing=DateTime.UtcNow;}
        return new IntPtr(1);
    }
    static void Tapped()=>Volatile.Read(ref registeredShortcut)?.Dispatch();
    static void Held(Scout.Core.WindowsHold step)
    {
        if(Volatile.Read(ref tapBinding) is not {} binding)return;
        int operation=step switch{Scout.Core.WindowsHold.Started=>ScoutKeyBridgeProtocol.HoldStarted,Scout.Core.WindowsHold.Released=>ScoutKeyBridgeProtocol.HoldReleased,_=>ScoutKeyBridgeProtocol.HoldBroken};
        ScoutKeyBridgeProtocol.PostMessage(binding.Client,ScoutKeyBridgeProtocol.Message,ScoutKeyBridgeProtocol.Packet(operation),binding.Sender);
    }
    static void DeliverTap(int timestamp)
    {
        // This callback is entered through an OS-generated WM_HOTKEY, not the
        // suppressed physical-key hook. The registered key is owned by us only.
        var binding=Volatile.Read(ref tapBinding);if(binding is null)return;
        bool granted=AllowSetForegroundWindow(binding.Pid);
        ScoutKeyBridgeProtocol.PostMessage(binding.Client,ScoutKeyBridgeProtocol.Message,ScoutKeyBridgeProtocol.Packet(ScoutKeyBridgeProtocol.ForegroundGrant,granted?1:0),binding.Sender);
        int operation=ScoutKeyBridgeProtocol.Tap;
        IntPtr target=Volatile.Read(ref binding.ActivationTarget);
        if(supportsActivation&&ActivationTarget.Valid(target,binding.Pid))
            operation=ActivationTarget.OwnsForeground(target)?ScoutKeyBridgeProtocol.TapHide:ScoutKeyBridgeProtocol.TapShow;
        if(ScoutKeyBridgeProtocol.PostMessage(binding.Client,ScoutKeyBridgeProtocol.Message,ScoutKeyBridgeProtocol.Packet(operation,timestamp),binding.Sender))Interlocked.Increment(ref tapsSent);
    }
}
