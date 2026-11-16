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
    static IntPtr client;
    static string clientExecutable="";
    static DateTime lastClient=DateTime.UtcNow,lastPing=DateTime.MinValue;
    [DllImport("user32.dll")]static extern bool ChangeWindowMessageFilterEx(IntPtr hwnd,uint message,uint action,IntPtr change);
    [DllImport("user32.dll")]static extern bool AllowSetForegroundWindow(uint pid);
    [STAThread]static int Main(string[] args)
    {
        try
        {
            RequireAdministrator();
            if(args.SequenceEqual(new[]{"--install"}))return Installer.Install();
            if(args.SequenceEqual(new[]{"--remove"}))return Installer.Remove();
            if(!args.SequenceEqual(new[]{"--run"})||!string.Equals(Path.GetFullPath(Environment.ProcessPath!),Path.GetFullPath(ScoutKeyBridgeProtocol.Executable),StringComparison.OrdinalIgnoreCase))return 2;
            var config=JsonSerializer.Deserialize<Configuration>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"owner.json")))??throw new InvalidDataException();
            if(config.Sid!=ScoutKeyBridgeProtocol.Sid||!Path.IsPathFullyQualified(config.Client))return 3;
            clientExecutable=config.Client;
            using var mutex=new Mutex(true,@"Local\Scout.KeyBridge."+ScoutKeyBridgeProtocol.Scope(config.Sid),out bool created);if(!created)return 0;
            var parameters=new HwndSourceParameters("Scout.KeyBridge.v1"){ParentWindow=new IntPtr(-3),WindowStyle=0};
            using var receiver=new HwndSource(parameters);source=receiver;receiver.AddHook(Message);
            if(!ChangeWindowMessageFilterEx(receiver.Handle,ScoutKeyBridgeProtocol.Message,1,IntPtr.Zero))throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(250)};
            timer.Tick+=(_,_)=>Poll();timer.Start();
            try{Poll();Dispatcher.Run();}finally{timer.Stop();capture?.Dispose();capture=null;}
            return 0;
        }
        catch(Exception error)
        {
            // Installer diagnostics use a new unpredictable file, never an
            // overwrite of a caller-selected path. Runtime capture writes none.
            if(args.SequenceEqual(new[]{"--install"})||args.SequenceEqual(new[]{"--remove"}))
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
        if(client!=IntPtr.Zero&&!ScoutKeyBridgeProtocol.Peer(client,clientExecutable)){capture?.Dispose();capture=null;client=IntPtr.Zero;}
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
        if(capture is null&&DateTime.UtcNow-lastPing>TimeSpan.FromSeconds(1))
        {lastPing=DateTime.UtcNow;ScoutKeyBridgeProtocol.PostMessage(client,ScoutKeyBridgeProtocol.Message,new IntPtr(ScoutKeyBridgeProtocol.Ping),source!.Handle);}
    }
    static IntPtr Message(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam,ref bool handled)
    {
        if((uint)message!=ScoutKeyBridgeProtocol.Message||lParam!=client||!ScoutKeyBridgeProtocol.Peer(client,clientExecutable))return IntPtr.Zero;
        handled=true;
        if(wParam.ToInt32()==ScoutKeyBridgeProtocol.Ack)capture??=new WindowsKey(Tapped);
        else if(wParam.ToInt32()==ScoutKeyBridgeProtocol.Stop){capture?.Dispose();capture=null;client=IntPtr.Zero;lastPing=DateTime.UtcNow;}
        return new IntPtr(1);
    }
    static void Tapped()
    {
        // The native hook never waits for UI, process queries or IPC.
        source?.Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>
        {
            if(!ScoutKeyBridgeProtocol.Peer(client,clientExecutable))return;
            ScoutKeyBridgeProtocol.GetWindowThreadProcessId(client,out uint pid);_=AllowSetForegroundWindow(pid);
            ScoutKeyBridgeProtocol.PostMessage(client,ScoutKeyBridgeProtocol.Message,new IntPtr(ScoutKeyBridgeProtocol.Tap),source.Handle);
        }));
    }
}
