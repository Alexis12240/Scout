using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using System.Windows.Interop;
using System.Windows.Threading;
using Scout.Shell;
namespace Scout.KeyBridge;

internal static class Program
{
    internal sealed record Configuration(string Sid,string Client);
    static HwndSource? source;
    static WindowsKey? capture;
    static ScoutRegisteredShortcut? registeredShortcut;
    static IntPtr client;
    static string clientExecutable="";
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
    static void ClearCapture(){supportsActivation=false;var previous=Interlocked.Exchange(ref tapBinding,null);capture?.Dispose();capture=null;Interlocked.Exchange(ref registeredShortcut,null)?.Dispose();previous?.Dispose();}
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
            var parameters=new HwndSourceParameters("Scout.KeyBridge.v1"){ParentWindow=new IntPtr(-3),WindowStyle=0};
            using var receiver=new HwndSource(parameters);source=receiver;receiver.AddHook(Message);
            if(!ChangeWindowMessageFilterEx(receiver.Handle,ScoutKeyBridgeProtocol.Message,1,IntPtr.Zero)||!ChangeWindowMessageFilterEx(receiver.Handle,ScoutKeyBridgeProtocol.ActivationTargetMessage,1,IntPtr.Zero))throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(250)};
            timer.Tick+=(_,_)=>Poll();timer.Start();
            try{Poll();Dispatcher.Run();}finally{timer.Stop();ClearCapture();}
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
    {using var identity=WindowsIdentity.GetCurrent();if(!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))throw new UnauthorizedAccessException("Se requiere autorización UAC para preparar el auxiliar del atajo.");}
    static void Poll()
    {
        if(client!=IntPtr.Zero&&!ScoutKeyBridgeProtocol.Peer(client,clientExecutable)){ClearCapture();client=IntPtr.Zero;}
        if(client==IntPtr.Zero)
        {
            IntPtr candidate=IntPtr.Zero;
            for(int i=0;i<32;i++)
            {
                candidate=ScoutKeyBridgeProtocol.FindWindowEx(new IntPtr(-3),candidate,null,ScoutKeyBridgeProtocol.TargetName);
                if(candidate==IntPtr.Zero)break;
                if(ScoutKeyBridgeProtocol.Peer(candidate,clientExecutable)){client=candidate;break;}
            }
        }
        if(client==IntPtr.Zero){if(DateTime.UtcNow-lastClient>TimeSpan.FromSeconds(5))Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Send);return;}
        lastClient=DateTime.UtcNow;
        if(capture is not null&&!capture.IsRunning)ClearCapture();
        if(capture is not null&&DateTime.UtcNow-lastHealth>TimeSpan.FromSeconds(1))
        {
            lastHealth=DateTime.UtcNow;
            ScoutKeyBridgeProtocol.PostMessage(client,ScoutKeyBridgeProtocol.Message,ScoutKeyBridgeProtocol.Packet(ScoutKeyBridgeProtocol.ChannelFailures,(int)Math.Min(0xFFFFFF,capture.FailedTaps)),source!.Handle);
            ScoutKeyBridgeProtocol.PostMessage(client,ScoutKeyBridgeProtocol.Message,ScoutKeyBridgeProtocol.Packet(ScoutKeyBridgeProtocol.Heartbeat,(int)capture.RefreshCount),source!.Handle);
            ScoutKeyBridgeProtocol.PostMessage(client,ScoutKeyBridgeProtocol.Message,ScoutKeyBridgeProtocol.Packet(ScoutKeyBridgeProtocol.Pending,Math.Max(0,Volatile.Read(ref tapsSent)-Volatile.Read(ref tapsDelivered))+(registeredShortcut?.Pending??0)),source.Handle);
        }
        if(capture is null&&DateTime.UtcNow-lastPing>TimeSpan.FromSeconds(1))
        {lastPing=DateTime.UtcNow;ScoutKeyBridgeProtocol.PostMessage(client,ScoutKeyBridgeProtocol.Message,ScoutKeyBridgeProtocol.Packet(ScoutKeyBridgeProtocol.Ping,4),source!.Handle);}
    }
    static IntPtr Message(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam,ref bool handled)
    {
        if(registeredShortcut?.Receive(message,wParam,lParam)==true){handled=true;return new IntPtr(1);}
        if(lParam!=client||!ScoutKeyBridgeProtocol.Peer(client,clientExecutable))return IntPtr.Zero;
        if((uint)message==ScoutKeyBridgeProtocol.ActivationTargetMessage)
        {
            handled=true;var binding=Volatile.Read(ref tapBinding);
            if(binding is not null&&ActivationTarget.Valid(wParam,binding.Pid))
            {Volatile.Write(ref binding.ActivationTarget,wParam);supportsActivation=true;}
            return new IntPtr(1);
        }
        if((uint)message!=ScoutKeyBridgeProtocol.Message)return IntPtr.Zero;
        handled=true;
        if(ScoutKeyBridgeProtocol.Operation(wParam)==ScoutKeyBridgeProtocol.Ack&&capture is null)
        {
            ScoutKeyBridgeProtocol.GetWindowThreadProcessId(client,out uint pid);
            var binding=new TapBinding(client,source!.Handle,pid);binding.RetainIdentity();Volatile.Write(ref tapBinding,binding);
            try{registeredShortcut=new ScoutRegisteredShortcut(source!.Handle,13490,DeliverTap);capture=new WindowsKey(Tapped);}catch{ClearCapture();throw;}
        }
        else if(ScoutKeyBridgeProtocol.Operation(wParam)==ScoutKeyBridgeProtocol.Delivered){Interlocked.Increment(ref tapsDelivered);}
        else if(ScoutKeyBridgeProtocol.Operation(wParam)==ScoutKeyBridgeProtocol.Stop){ClearCapture();client=IntPtr.Zero;lastPing=DateTime.UtcNow;}
        return new IntPtr(1);
    }
    static void Tapped()=>Volatile.Read(ref registeredShortcut)?.Dispatch();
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
