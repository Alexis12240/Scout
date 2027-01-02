using System.Reflection;
using System.Windows.Threading;
internal static class Program
{
 [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]struct Rect{public int Left,Top,Right,Bottom;}
 [System.Runtime.InteropServices.DllImport("user32.dll")]static extern bool GetClientRect(IntPtr hwnd,out Rect rect);
 [System.Runtime.InteropServices.DllImport("user32.dll")]static extern bool GetWindowRect(IntPtr hwnd,out Rect rect);
 [STAThread]static void Main(string[] args)
 {
  if(args.Contains("--suppress-probe")){WindowsSuppressionProbe.Run(args.Contains("--tap-only"));return;}
  if(args.Contains("--physical-probe")){PhysicalProbe();return;}
  RunChecks();
 }
 [STAThread]static void RunChecks()
 {
  // No synthetic keyboard/mouse input. Check the actual native hook lifecycle
  // and message pump while the creating (UI) thread does not pump messages.
  for(int pass=0;pass<3;pass++)
  {
   using var key=new Scout.WindowsKey(()=>{},_=>{});
   var thread=(Thread)typeof(Scout.WindowsKey).GetField("thread",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(key)!;
   if(!key.IsRunning||thread==Thread.CurrentThread)throw new Exception("Hooks do not have a dedicated live thread.");
   using var pumped=new ManualResetEventSlim();
   Dispatcher.FromThread(thread)!.BeginInvoke(new Action(()=>pumped.Set()));
   if(!pumped.Wait(1500))throw new Exception("Hook pump blocked by the creating thread.");
   key.Dispose();
   if(thread.IsAlive||key.IsRunning)throw new Exception("Hook thread was not released.");
  }
  Console.WriteLine("PASS native hooks: 3 install/pump/dispose cycles on dedicated threads, without UI pumping or generated input.");
  {
   using var asyncKey=new Scout.WindowsKey(()=>{},_=>{});
   var thread=(Thread)typeof(Scout.WindowsKey).GetField("thread",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(asyncKey)!;
   var teardown=asyncKey.DisposeOffUiThreadAsync();
   if(asyncKey.IsRunning)throw new Exception("Async teardown left hook reporting active.");
   if(!teardown.Wait(2000)||thread.IsAlive)throw new Exception("Off-UI teardown did not release hook thread in background.");
   Console.WriteLine("PASS non-blocking off-UI WindowsKey teardown releases hook thread without UI pumping.");
  }
  int taps=0;var replayed=new List<Scout.WindowsReplay>();
  using(var key=new Scout.WindowsKey(()=>taps++,batch=>replayed.Add(batch)))
  {
   if(!key.ProcessKey(0x5B,true)||replayed.Count!=0||taps!=0)throw new Exception("A tap must withhold Win-down without generating input.");
   if(!key.ProcessKey(0x5B,false)||taps!=1||replayed.Count!=0)throw new Exception("Tap release must be consumed without leaving a logical modifier.");
   key.ProcessKey(0x5C,true);key.ProcessKey(0x5C,false);
   if(taps!=2||replayed.Count!=0)throw new Exception("Right Win must use the same tap policy.");
   if(!key.ProcessKey(0x5B,true)||!key.ProcessKey(0x5B,true)||replayed.Count!=0)throw new Exception("Win repeats must remain withheld.");
   if(!key.ProcessKey(0x45,true)||replayed.Count!=1||!replayed[0].Prefix.SequenceEqual(new[]{0x5B})||replayed[0].Keyboard?.Key!=0x45)throw new Exception("First chord key must be replayed atomically after the withheld Win prefix.");
   if(key.ProcessKey(0x45,false)||key.ProcessKey(0x5B,false)||taps!=2)throw new Exception("Original chord releases must clear the replayed modifiers without a Scout tap.");
   if(key.ProcessKey(0x5B,true,true)||key.ProcessKey(0x5B,false)||taps!=2)throw new Exception("Win with an existing modifier must pass unchanged.");
   Console.WriteLine("PASS lone Win down/up and repeats withheld without input; Win+E replay order and physical releases preserved.");
  }
  {
   int opened=0,replays=0;var steps=new List<Scout.Core.WindowsHold>();
   using var key=new Scout.WindowsKey(()=>opened++,_=>replays++,step=>{lock(steps)steps.Add(step);});
   int Count(){lock(steps)return steps.Count;}
   bool Wait(int count){for(int turn=0;turn<150&&Count()<count;turn++)Thread.Sleep(10);return Count()==count;}
   key.ProcessKey(0x5B,true);Thread.Sleep(200);key.ProcessKey(0x5B,false);Thread.Sleep(500);
   if(opened!=1||Count()!=0)throw new Exception("A tap of 200 ms must open Scout and never listen.");
   var watch=System.Diagnostics.Stopwatch.StartNew();
   key.ProcessKey(0x5B,true);
   for(int turn=0;turn<10&&Count()==0;turn++){Thread.Sleep(33);key.ProcessKey(0x5B,true);}
   if(!Wait(1)||steps[0]!=Scout.Core.WindowsHold.Started)throw new Exception("The held key must listen while its repeats arrive.");
   long started=watch.ElapsedMilliseconds;
   key.ProcessKey(0x5B,false);
   if(!Wait(2)||steps[1]!=Scout.Core.WindowsHold.Released||opened!=1||replays!=0)throw new Exception("Letting the held key go must not open Scout nor reach Windows.");
   if(started<350)throw new Exception($"The key was taken as held after {started} ms.");
   key.ProcessKey(0x5B,true);if(!Wait(3))throw new Exception("The key can be held again.");
   key.ProcessKey(0x45,true);key.ProcessKey(0x45,false);key.ProcessKey(0x5B,false);
   if(!Wait(4)||steps[3]!=Scout.Core.WindowsHold.Broken||replays!=1||opened!=1)throw new Exception("Win+E pressed slowly must reach Windows and stop the listening.");
   key.ProcessKey(0x5B,true);key.ProcessKey(0x45,true);Thread.Sleep(600);key.ProcessKey(0x45,false);key.ProcessKey(0x5B,false);
   if(Count()!=4||replays!=2)throw new Exception("A shortcut of Windows must never listen, however long it is held.");
   Console.WriteLine($"PASS held Windows key: listens after {started} ms, ends when let go, and taps and Win+E stay as they were.");
  }
  int requests=0;
  using(var key=new Scout.WindowsKey(()=>requests++,_=>throw new InvalidOperationException("controlled replay failure")))
  {
   key.ProcessKey(0x5B,true);
   if(!key.ProcessKey(0x45,true)||!key.ProcessKey(0x45,false)||!key.ProcessKey(0x5B,false))throw new Exception("Failed chord must not become ordinary typing or a dangling prefix.");
   if(requests!=0||!key.Report.Contains("fallos al evitar Inicio: 1"))throw new Exception("Chord replay failure must be observable and must not activate Scout.");
   if(!key.ProcessKey(0x5B,true)||!key.ProcessKey(0x5B,false)||requests!=1)throw new Exception("The next lone tap must recover without replaying a failed chord.");
   Console.WriteLine("PASS failed replay suppresses accidental typing, records failure and recovers for the next tap.");
  }
  using(var key=new Scout.WindowsKey(()=>throw new InvalidOperationException("controlled dispatch failure"),_=>{}))
  {
   key.HandleTap();
   if(!key.Report.Contains("fallos al solicitar Scout: 1"))throw new Exception("Activation failure was hidden.");
   Console.WriteLine("PASS activation request failure is isolated and reported without escaping into the hook.");
  }
  var router=new Scout.Core.WindowsModifierRouter();
  if(router.HasWithheldWinHold)throw new Exception("Mouse hook must stay inactive when idle.");
  router.Process(0x5B,true);
  if(!router.HasWithheldWinHold)throw new Exception("Withheld Win-down must arm on-demand mouse chord detection.");
  var mouse=router.MouseUsed();
  if(router.HasWithheldWinHold||mouse.Disposition!=Scout.Core.WindowsKeyDisposition.Replay||!mouse.Prefix.SequenceEqual(new[]{0x5B})||router.Process(0x5B,false).Tap)throw new Exception("Mouse chord must replay its withheld prefix, disarm mouse tracking, and never become a Scout tap.");
  router.Reset();router.Process(0x5B,true);if(!router.HasWithheldWinHold)throw new Exception("Win hold did not arm tracking.");
  router.Process(0x5B,false);if(router.HasWithheldWinHold)throw new Exception("Win tap release did not disarm mouse tracking.");
  router.Reset();router.Process(0x5B,true);var both=router.Process(0x5C,true);
  if(both.Disposition!=Scout.Core.WindowsKeyDisposition.Replay||!both.Prefix.SequenceEqual(new[]{0x5B,0x5C})||router.Process(0x5B,false).Tap||router.Process(0x5C,false).Tap)throw new Exception("Two Windows keys must not be mistaken for a tap.");
  router.Reset();router.Process(0x10,true);
  if(router.Process(0x5B,true).Disposition!=Scout.Core.WindowsKeyDisposition.Pass||router.Process(0x5B,false).Tap)throw new Exception("Existing physical modifier must retain its original path.");
  Console.WriteLine("PASS mouse prefixes, both Windows keys, reset and already-held modifiers preserve routing contracts.");
  var window=new System.Windows.Window{WindowStyle=System.Windows.WindowStyle.None};
  new System.Windows.Interop.WindowInteropHelper(window).EnsureHandle();
  try
  {
   if(!Scout.WindowMaterial.Apply(window,true,30,out var status)||!status.Contains("composición NC 1"))throw new Exception("Native backdrop composition failed: "+status);
   if(Scout.WindowMaterial.Apply(window,false,30,out _))throw new Exception("Backdrop remains enabled after disabling it.");
   if(!Scout.WindowMaterial.Apply(window,true,30,out status)||!status.Contains("DWM tipo 3"))throw new Exception("Backdrop did not recover after re-enabling: "+status);
   Console.WriteLine("PASS native backdrop enable/disable/re-enable: "+status);
  }
  finally{window.Close();}
  var popup=new Scout.TrayPopup{WindowStyle=System.Windows.WindowStyle.None,Width=250,Height=400,ResizeMode=System.Windows.ResizeMode.NoResize};
  var popupHandle=new System.Windows.Interop.WindowInteropHelper(popup).EnsureHandle();
  if(!Scout.WindowMaterial.Apply(popup,true,30,out var popupStatus))throw new Exception(popupStatus);
  if(!GetClientRect(popupHandle,out var client)||!GetWindowRect(popupHandle,out var bounds)||client.Bottom-client.Top!=bounds.Bottom-bounds.Top)throw new Exception("Tray has a reserved non-client caption strip.");
  Console.WriteLine("PASS tray full client area: no reserved native caption strip.");
  int closing=0;popup.Closing+=(_,_)=>{closing++;popup.Dismiss();};
  popup.Dismiss();popup.Dismiss();
  if(closing!=1)throw new Exception("Tray popup reentered closing.");
  Console.WriteLine("PASS tray close reentrancy: dismissal during Closing and after Closed is safe.");
 }
 static void PhysicalProbe()
 {
  if(System.Diagnostics.Process.GetProcessesByName("Scout").Length!=0)throw new InvalidOperationException("Close Scout normally before the isolated hook probe.");
  string receipt=System.IO.Path.Combine(Environment.CurrentDirectory,"physical-probe.json");
  int taps=0;using var done=new ManualResetEventSlim();
  using var key=new Scout.WindowsKey(()=>Interlocked.Increment(ref taps));
  for(int elapsed=0;elapsed<120;elapsed++)
  {
   System.IO.File.WriteAllText(receipt,System.Text.Json.JsonSerializer.Serialize(new{AtUtc=DateTime.UtcNow,Taps=Volatile.Read(ref taps),Hook=key.Report,Scout.Native.LastWindowsMaskError}));
   if(System.IO.File.Exists(System.IO.Path.Combine(Environment.CurrentDirectory,"physical-probe.stop"))||System.Diagnostics.Process.GetProcessesByName("Scout").Length!=0||done.Wait(TimeSpan.FromSeconds(1)))break;
  }
 }

}
