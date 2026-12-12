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
            PostMessage(target.Handle,message,new IntPtr(1|(2<<8)),fake.Handle);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            PostMessage(target.Handle,message,new IntPtr(5|(9<<8)),fake.Handle);
            PostMessage(target.Handle,message,new IntPtr(7|(2<<8)),fake.Handle);
            await System.Threading.Tasks.Task.Delay(80);
            Check((bool)Get(window,"keyBridgeSupportsHealth")!&&(int)Get(window,"keyBridgeRenewals")! ==9&&(int)Get(window,"keyBridgePending")! ==2,"validated helper heartbeat reports renewals and unacknowledged taps without typed-key records");
            Check((bool)Get(window,"KeyBridgeResponsive")!,"recent helper heartbeat is responsive");
            Set(window,"keyBridgeHeartbeat",DateTime.UtcNow.AddSeconds(-7));Check(!(bool)Get(window,"KeyBridgeResponsive")!,"missing helper heartbeat is detected even while the peer window remains valid");
            Call(window,"OnSystemPowerChanged",true);
            var resumePolicy=(SystemResumeGracePolicy)Get(window,"systemResume")!;
            Check(resumePolicy.IsSuspended&&resumePolicy.ShouldDeferBackgroundWork,"system suspend transition activates resume deferral gate");
            Call(window,"OnSystemPowerChanged",false);
            Check(!resumePolicy.IsSuspended&&resumePolicy.ShouldDeferBackgroundWork&&(bool)Get(window,"KeyBridgeResponsive")!,"system resume transition grants KeyBridge wake watchdog grace and defers background storms");
            uint activationMessage=RegisterWindowMessage("Scout.KeyboardBridge.ActivationTarget.v1");
            IntPtr offered=IntPtr.Zero;
            fake.AddHook((IntPtr hwnd,int msg,IntPtr wp,IntPtr lp,ref bool handled)=>{if((uint)msg==activationMessage&&lp==target.Handle){offered=wp;handled=true;}return IntPtr.Zero;});
            PostMessage(target.Handle,message,new IntPtr(1|(3<<8)),fake.Handle);
            await System.Threading.Tasks.Task.Delay(80);
            Check((bool)Get(window,"keyBridgeDirectActivation")!&&offered==((HwndSource)Get(window,"source")!).Handle,"protocol 3 offers only Scout's own main window for direct input-thread activation");
            Call(window,"ShowScout");
            PostMessage(target.Handle,message,new IntPtr(11|(7<<8)),fake.Handle);
            PostMessage(target.Handle,message,new IntPtr(9|((Environment.TickCount&0xFFFFFF)<<8)),fake.Handle);
            await System.Threading.Tasks.Task.Delay(180);
            Check(window.IsVisible&&(int?)Get(window,"keyBridgeActivationResult")==7,"explicit show remains visible after helper activation already made Scout foreground");
            PostMessage(target.Handle,message,new IntPtr(10|((Environment.TickCount&0xFFFFFF)<<8)),fake.Handle);
            await System.Threading.Tasks.Task.Delay(180);
            Check(!window.IsVisible,"explicit helper hide is not reinterpreted after foreground changes");
            PostMessage(target.Handle,message,new IntPtr(1|(4<<8)),fake.Handle);
            await System.Threading.Tasks.Task.Delay(80);
            PostMessage(target.Handle,message,new IntPtr(12|(3<<8)),fake.Handle);
            await System.Threading.Tasks.Task.Delay(80);
            Check((int)Get(window,"keyBridgeProtocol")! ==4&&(int)Get(window,"keyBridgeChannelFailures")! ==3,"protocol 4 identifies registered-hotkey activation and reports native delivery failures separately");
            Call(window,"StopKeyBridge");
            Check(stopped&&Get(window,"keyBridgeTarget") is null&&!(bool)Get(window,"keyBridgeActive")!,"shutdown sends bounded stop before destroying the receiver and clears bridge ownership");
        }
        finally{Call(window,"StopKeyBridge");Set(window,"keyBridgeMatchesPeer",verifier);Set(window,"keyBridgeResumeGraceUntilUtcTicks",0L);((SystemResumeGracePolicy)Get(window,"systemResume")!).CancelGrace();settings.UseWindowsKey=enabled;}
    }
}
