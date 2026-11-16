using System.Reflection;
using System.Windows;
using System.Windows.Interop;
internal static partial class Program
{
    static async Task RunFocus0139Checks(Scout.MainWindow window)
    {
        var other=new Window{Title="Scout isolated foreground fixture",Width=260,Height=100,ShowInTaskbar=false};
        _=new WindowInteropHelper(window).EnsureHandle();
        var source=(HwndSource)Get(window,"source")!;
        var type=typeof(Scout.App).Assembly.GetType("Scout.Shell.ScoutRegisteredShortcut")!;
        object relay=Activator.CreateInstance(type,BindingFlags.Instance|BindingFlags.NonPublic,null,new object?[]{source.Handle,13497,new Action<int>(_=>Call(window,"ToggleFromShortcut",false)),null},null)!;
        void Dispatch()=>type.GetMethod("Dispatch",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(relay,null);
        HwndSourceHook hook=(IntPtr hwnd,int message,IntPtr wp,IntPtr lp,ref bool handled)=>{if((bool)type.GetMethod("Receive",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(relay,new object[]{message,wp,lp})!)handled=true;return IntPtr.Zero;};
        source.AddHook(hook);
        try
        {
            window.Hide();other.Show();other.Activate();await Task.Delay(80);
            Check(!(bool)Get(window,"ScoutOwnsForeground")!,"hidden Scout cannot own the native foreground");
            Dispatch();await Task.Delay(180);
            Check(window.IsVisible,"registered Windows channel reveals Scout from another foreground window");
            Check((bool)Get(window,"ScoutOwnsForeground")!,"registered channel makes isolated Scout the actual Windows foreground");
            Dispatch();await Task.Delay(180);
            Check(!window.IsVisible,"registered channel hides Scout when its actual window is foreground");
            Call(window,"ShowScout");window.Hide();await Task.Delay(200);
            Check(!window.IsVisible,"bounded activation retries cannot reopen a hidden window");
            Dispatch();await Task.Delay(180);Dispatch();await Task.Delay(80);
            long revision=(long)Get(window,"shortcutActivationRevision")!;await Task.Delay(200);
            Check(!window.IsVisible&&(long)Get(window,"shortcutActivationRevision")! ==revision,"hide cancels pending activation revision without late reopening");
        }
        finally{source.RemoveHook(hook);((IDisposable)relay).Dispose();other.Close();}
    }
}
