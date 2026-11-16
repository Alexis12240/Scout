using System;
using System.Threading;
using System.Windows;
namespace Scout;
public partial class App : Application
{
    Mutex? instance;
    protected override void OnStartup(StartupEventArgs e)
    {
        EventManager.RegisterClassHandler(typeof(Window),FrameworkElement.LoadedEvent,new RoutedEventHandler((sender,_)=>{if(sender is Window window)DialogTheme.Apply(window);}));
        Scout.MainWindow.SetCurrentProcessExplicitAppUserModelID(Scout.MainWindow.AppIdentity);
        base.OnStartup(e);
        instance = new Mutex(true, @"Local\Scout.Desktop.v01", out var created);
        if (!created) { MessageBox.Show("Scout ya está abierto. Usa el atajo configurado o su icono en la bandeja.", "Scout"); Shutdown(); return; }
        try { var window = new MainWindow(); MainWindow = window; window.Show(); }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Scout no pudo iniciar"); Shutdown(1); }
    }
    protected override void OnExit(ExitEventArgs e) { instance?.Dispose(); base.OnExit(e); }
}
