using System.Reflection;
using System.Windows.Threading;
internal static class Program
{
 [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]struct Rect{public int Left,Top,Right,Bottom;}
 [System.Runtime.InteropServices.DllImport("user32.dll")]static extern bool GetClientRect(IntPtr hwnd,out Rect rect);
 [System.Runtime.InteropServices.DllImport("user32.dll")]static extern bool GetWindowRect(IntPtr hwnd,out Rect rect);
 [STAThread]static void Main()
 {
  // No synthetic keyboard/mouse input. Check the actual native hook lifecycle
  // and message pump while the creating (UI) thread does not pump messages.
  for(int pass=0;pass<3;pass++)
  {
   using var key=new Scout.WindowsKey(()=>{},()=>{});
   var thread=(Thread)typeof(Scout.WindowsKey).GetField("thread",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(key)!;
   if(!key.IsRunning||thread==Thread.CurrentThread)throw new Exception("Hooks do not have a dedicated live thread.");
   using var pumped=new ManualResetEventSlim();
   Dispatcher.FromThread(thread)!.BeginInvoke(new Action(()=>pumped.Set()));
   if(!pumped.Wait(1500))throw new Exception("Hook pump blocked by the creating thread.");
   key.Dispose();
   if(thread.IsAlive||key.IsRunning)throw new Exception("Hook thread was not released.");
  }
  Console.WriteLine("PASS native hooks: 3 install/pump/dispose cycles on dedicated threads, without UI pumping or generated input.");
  int taps=0,masks=0;
  using(var key=new Scout.WindowsKey(()=>taps++,()=>masks++))
  {
   if(key.ProcessKey(0x5B,true)||!key.ProcessKey(0x5B,false)||taps!=1||masks!=1)throw new Exception("Lone Win release must be consumed after its ordered mask replacement.");
   if(key.ProcessKey(0x5C,true)||!key.ProcessKey(0x5C,false)||taps!=2)throw new Exception("Right Win must use the same release policy.");
   key.ProcessKey(0x5B,true);key.ProcessKey(0x45,true);key.ProcessKey(0x45,false);
   if(key.ProcessKey(0x5B,false)||taps!=2||masks!=2)throw new Exception("Win+E must pass through without a tap or a replacement release.");
   Console.WriteLine("PASS both lone Win releases consumed; Win+E preserved without generated input.");
  }
  int requests=0;
  using(var key=new Scout.WindowsKey(()=>requests++,()=>throw new InvalidOperationException("controlled mask failure")))
  {
   key.HandleTap();
   if(requests!=1||!key.Report.Contains("fallos al evitar Inicio: 1")||!key.Report.Contains("pulsaciones solas: 1"))throw new Exception("Menu-mask failure suppressed activation or was hidden.");
   Console.WriteLine("PASS rejected Start-menu mask still requests Scout and records the failure without generated input.");
  }
  using(var key=new Scout.WindowsKey(()=>throw new InvalidOperationException("controlled dispatch failure"),()=>{}))
  {
   key.HandleTap();
   if(!key.Report.Contains("fallos al solicitar Scout: 1"))throw new Exception("Activation failure was hidden.");
   Console.WriteLine("PASS activation request failure is isolated and reported without escaping into the hook.");
  }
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
  Console.WriteLine("PASS tray full client area: acrylic has no reserved native caption strip.");
  int closing=0;popup.Closing+=(_,_)=>{closing++;popup.Dismiss();};
  popup.Dismiss();popup.Dismiss();
  if(closing!=1)throw new Exception("Tray popup reentered closing.");
  Console.WriteLine("PASS tray close reentrancy: dismissal during Closing and after Closed is safe.");
 }
}
