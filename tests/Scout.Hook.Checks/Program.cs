using System.Reflection;
using System.Windows.Threading;
internal static class Program
{
 [STAThread]static void Main()
 {
  // No synthetic keyboard/mouse input. Check the actual native hook lifecycle
  // and message pump while the creating (UI) thread does not pump messages.
  for(int pass=0;pass<3;pass++)
  {
   using var key=new Scout.WindowsKey(()=>{});
   var thread=(Thread)typeof(Scout.WindowsKey).GetField("thread",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(key)!;
   if(!key.IsRunning||thread==Thread.CurrentThread)throw new Exception("Hooks do not have a dedicated live thread.");
   using var pumped=new ManualResetEventSlim();
   Dispatcher.FromThread(thread)!.BeginInvoke(new Action(()=>pumped.Set()));
   if(!pumped.Wait(1500))throw new Exception("Hook pump blocked by the creating thread.");
   key.Dispose();
   if(thread.IsAlive||key.IsRunning)throw new Exception("Hook thread was not released.");
  }
  Console.WriteLine("PASS native hooks: 3 install/pump/dispose cycles on dedicated threads, without UI pumping or generated input.");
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
 }
}
