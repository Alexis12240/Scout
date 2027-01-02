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
        // Coming, going and listening take their time; what is checked is where they end.
        async System.Threading.Tasks.Task<bool> When(Func<bool> ready){for(var limit=Stopwatch.StartNew();limit.Elapsed<TimeSpan.FromSeconds(5);await System.Threading.Tasks.Task.Delay(20))if(ready())return true;return ready();}
        try
        {
            // The helper is offered the window of Scout, which exists once it has been on screen.
            Call(window,"ShowScout");Check(await When(()=>window.IsVisible&&Get(window,"source") is not null),"Scout has its window before the helper connects");
            Call(window,"LeaveScout");Check(await When(()=>!window.IsVisible),"and it leaves");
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
            bool left=await When(()=>!window.IsVisible);await System.Threading.Tasks.Task.Delay(180);
            Check(left&&!window.IsVisible,"explicit helper hide is not reinterpreted after foreground changes");
            PostMessage(target.Handle,message,new IntPtr(1|(4<<8)),fake.Handle);
            await System.Threading.Tasks.Task.Delay(80);
            PostMessage(target.Handle,message,new IntPtr(12|(3<<8)),fake.Handle);
            await System.Threading.Tasks.Task.Delay(80);
            Check((int)Get(window,"keyBridgeProtocol")! ==4&&(int)Get(window,"keyBridgeChannelFailures")! ==3,"protocol 4 identifies registered-hotkey activation and reports native delivery failures separately");
            // The helper of before cannot tell how long the key lasts; the new one does, if Scout asks for it.
            Check((bool)Get(window,"KeyBridgeIsOld")!,"a helper that cannot tell when the key is held is known as old");
            int asked=-1;
            fake.AddHook((IntPtr hwnd,int msg,IntPtr wp,IntPtr lp,ref bool handled)=>{if((uint)msg==message&&lp==target.Handle&&(wp.ToInt32()&255)==2)asked=wp.ToInt32()>>8;return IntPtr.Zero;});
            PostMessage(target.Handle,message,new IntPtr(1|(5<<8)),fake.Handle);
            await System.Threading.Tasks.Task.Delay(80);
            Check(!(bool)Get(window,"KeyBridgeIsOld")!&&asked==1,"protocol 5 is asked to tell when the key is held");
            bool visible=window.IsVisible;
            PostMessage(target.Handle,message,new IntPtr(13),fake.Handle);
            await When(()=>(bool)Get(window,"heldToTalk")!);
            Check((bool)Get(window,"heldToTalk")!&&(bool)Get(window,"talkHeld")!&&window.IsVisible==visible,"the held key of the helper listens without opening the bar");
            PostMessage(target.Handle,message,new IntPtr(15),fake.Handle);
            await When(()=>!(bool)Get(window,"heldToTalk")!&&!(bool)Get(window,"IsDictationActive")!);
            Check(!(bool)Get(window,"heldToTalk")!&&!(bool)Get(window,"talkHeld")!&&!(bool)Get(window,"IsDictationActive")!,"another key with it stops the listening");
            PostMessage(target.Handle,message,new IntPtr(14),fake.Handle);
            await System.Threading.Tasks.Task.Delay(80);
            Check(!(bool)Get(window,"heldToTalk")!,"a release that began nothing does nothing");
            Check(Scout.Native.Elevated((uint)Environment.ProcessId)==Environment.IsPrivilegedProcess&&!Scout.Native.Elevated(0),"a program of administrator is told from the others");
            const string here=@"C:\Scout\Scout.exe",before=@"C:\Before\Scout.exe";
            Check(Scout.MainWindow.KeyBridgeOfferDue(true,false,before,here)&&!Scout.MainWindow.KeyBridgeOfferDue(true,true,here,here),"a new copy offers the helper that was already wanted, and only until it has been told");
            Check(!Scout.MainWindow.KeyBridgeOfferDue(false,false,"",here)&&Scout.MainWindow.KeyBridgeOfferDue(false,true,"",here)&&!Scout.MainWindow.KeyBridgeOfferDue(false,true,before,here),"without a helper it is offered after an administrator window, and not again in every copy");
            Check(Scout.MainWindow.KeyBridgeWait(1)==TimeSpan.FromSeconds(10)&&Scout.MainWindow.KeyBridgeWait(2)==TimeSpan.FromSeconds(20)&&Scout.MainWindow.KeyBridgeWait(50)==TimeSpan.FromSeconds(300),"a helper that does not answer is called again, each time later");
            Call(window,"ShowScout");await When(()=>window.IsVisible);
            Call(window,"OfferKeyBridge");
            var offer=(System.Windows.Controls.Button)Get(window,"ToastButton")!;
            Check(((System.Windows.FrameworkElement)Get(window,"ToastHost")!).IsVisible&&offer.IsVisible&&Equals(offer.Content,Scout.UiText.Get(UiStrings.KeyBridgeOfferAccept)),"the offer is seen with its button");
            Call(window,"HideNotice");
            Call(window,"StopKeyBridge");
            Check(stopped&&Get(window,"keyBridgeTarget") is null&&!(bool)Get(window,"keyBridgeActive")!,"shutdown sends bounded stop before destroying the receiver and clears bridge ownership");
        }
        finally{Call(window,"StopKeyBridge");Set(window,"keyBridgeMatchesPeer",verifier);Set(window,"keyBridgeResumeGraceUntilUtcTicks",0L);((SystemResumeGracePolicy)Get(window,"systemResume")!).CancelGrace();settings.UseWindowsKey=enabled;}
    }
}
