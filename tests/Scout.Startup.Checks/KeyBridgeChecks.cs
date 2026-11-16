using System;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using Scout.Core;
internal static partial class Program
{
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll")]static extern bool PostMessage(IntPtr hwnd,uint message,IntPtr wParam,IntPtr lParam);
    static async System.Threading.Tasks.Task RunKeyBridgeChecks(Scout.MainWindow window)
    {
        var settings=(ScoutSettings)Get(window,"settings")!;bool enabled=settings.UseWindowsKey;
        object verifier=Get(window,"keyBridgeMatchesPeer")!;
        try
        {
            settings.UseWindowsKey=true;
            Call(window,"PrepareKeyBridge");
            Check(Get(window,"keyBridgeTarget") is null,"isolated profile cannot start or connect to installed privileged helper");
            Call(window,"CreateKeyBridgeTarget");
            var target=(HwndSource)Get(window,"keyBridgeTarget")!;
            using var fake=new HwndSource(new HwndSourceParameters("Scout.KeyBridge.Fixture"){ParentWindow=new IntPtr(-3),WindowStyle=0});
            uint message=RegisterWindowMessage("Scout.KeyboardBridge.Protocol.v1");bool ack=false,stopped=false;
            fake.AddHook((IntPtr hwnd,int msg,IntPtr wp,IntPtr lp,ref bool handled)=>{if((uint)msg==message&&lp==target.Handle){if(wp.ToInt32()==2)ack=true;if(wp.ToInt32()==4)stopped=true;handled=true;}return IntPtr.Zero;});
            PostMessage(target.Handle,message,new IntPtr(1),fake.Handle);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(!(bool)Get(window,"keyBridgeActive")!&&!ack,"unprotected peer cannot take over capture or obtain an acknowledgment");
            Set(window,"keyBridgeMatchesPeer",new Func<IntPtr,bool>(handle=>handle==fake.Handle));
            PostMessage(target.Handle,message,new IntPtr(1),fake.Handle);
            var watch=Stopwatch.StartNew();while(!ack&&watch.Elapsed<TimeSpan.FromSeconds(2)){await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);await System.Threading.Tasks.Task.Delay(10);}
            Check(ack&&(bool)Get(window,"keyBridgeActive")!&&Get(window,"windowsKey") is null,"validated handover disables local capture before acknowledging the helper");
            Call(window,"StopKeyBridge");
            Check(stopped&&Get(window,"keyBridgeTarget") is null&&!(bool)Get(window,"keyBridgeActive")!,"shutdown sends bounded stop before destroying the receiver and clears bridge ownership");
        }
        finally{Call(window,"StopKeyBridge");Set(window,"keyBridgeMatchesPeer",verifier);settings.UseWindowsKey=enabled;}
    }
}
