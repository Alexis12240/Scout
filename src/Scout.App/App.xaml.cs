using System;
using System.Threading;
using System.Windows;
namespace Scout;
public partial class App : Application
{
    // The WPF integration host initializes resources and constructs its own window.
    internal static bool SuppressAutomaticStartup {get;set;}
    Mutex? instance;
    EventWaitHandle? activation;
    RegisteredWaitHandle? activationWait;
    protected override void OnStartup(StartupEventArgs e)
    {
        if(SuppressAutomaticStartup)return;
        var workerExit = SettingsFocusWorker.TryRun(e.Args)??NtfsSetup.TryRun(e.Args)??NativeWorkerProtocol.TryRun(e.Args)??Scout.Core.PdfPageTextWorker.TryRun(e.Args)??MediaVisualWorker.TryRun(e.Args)??MediaOcrWorker.TryRun(e.Args);
        if (workerExit.HasValue) { Shutdown(workerExit.Value); return; }
        var dataArgument=Array.IndexOf(e.Args,"--data-directory");
        if(dataArgument>=0)
        {
            try
            {
                if(dataArgument+1>=e.Args.Length)throw new ArgumentException("Falta la carpeta para --data-directory.");
                Scout.Core.ScoutSettings.ConfigureDataDirectory(e.Args[dataArgument+1]);
            }
            catch(Exception ex){MessageBox.Show(ex.Message,"Carpeta de datos de Scout");Shutdown(2);return;}
        }
        EventManager.RegisterClassHandler(typeof(Window),FrameworkElement.LoadedEvent,new RoutedEventHandler((sender,_)=>{if(sender is Window window)DialogTheme.Apply(window);}));
        Scout.MainWindow.SetCurrentProcessExplicitAppUserModelID(Scout.MainWindow.AppIdentity);
        base.OnStartup(e);
        var mutexName=@"Local\Scout.Desktop.v01";
        if(dataArgument>=0)mutexName+="."+Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Scout.Core.ScoutSettings.DataDirectory.ToUpperInvariant())));
        activation=new EventWaitHandle(false,EventResetMode.AutoReset,mutexName+".Activate");
        instance = new Mutex(true, mutexName, out var created);
        if (!created) { activation.Set();Shutdown();return; }
        try
        {
            // Setup records only the fact that its NTFS authorization was already
            // attempted. Existing preferences are written by Scout under its own
            // single-instance mutex, never concurrently patched by the installer.
            if(Array.IndexOf(e.Args,"--ntfs-preparation-attempted")>=0||Scout.Core.NtfsPreparationReceipt.WasAttempted(System.IO.Path.Combine(Scout.Core.ScoutSettings.DataDirectory,"ntfs-preparation.json")))
            {
                var preferences=Scout.Core.ScoutSettings.Load();
                if(!preferences.NtfsRuntimeAuthorizationAttempted)
                {preferences.NtfsRuntimeAuthorizationAttempted=true;preferences.Save();}
            }
            var window = new MainWindow();
            // Optional ordinary taskbar window for accessibility/desktop inspection.
            if(Array.IndexOf(e.Args,"--show-in-taskbar")>=0)window.ShowInTaskbar=true;
            MainWindow = window; window.Show();
            activationWait=ThreadPool.RegisterWaitForSingleObject(activation,(_,_)=>
            {
                if(!Dispatcher.HasShutdownStarted)Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input,new Action(window.ActivateExisting));
            },null,Timeout.Infinite,false);
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Scout no pudo iniciar"); Shutdown(1); }
    }
    protected override void OnExit(ExitEventArgs e) { activationWait?.Unregister(null);activation?.Dispose();instance?.Dispose(); base.OnExit(e); }
}
