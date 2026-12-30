using System;
using System.Threading;
using System.Windows;
namespace Scout;
public partial class App : Application
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int dwProcessId);

    // The WPF integration host initializes resources and constructs its own window.
    internal static bool SuppressAutomaticStartup {get;set;}
    public App()=>SharedWebEnvironment.RegisterHtmlPreviewProvider();
    Mutex? instance;
    EventWaitHandle? activation,exitRequest;
    RegisteredWaitHandle? activationWait,exitWait;
    internal StartupLaunchReceipt? StartupReceipt {get;private set;}
    protected override void OnStartup(StartupEventArgs e)
    {
        if(SuppressAutomaticStartup)return;
        Glass.ButtonCapsule.Attach();Glass.LiquidThumb.AttachToAll();
        var dataArgument=Array.IndexOf(e.Args,"--data-directory");
        if(dataArgument>=0)
        {
            try
            {
                if(dataArgument+1>=e.Args.Length)throw new ArgumentException(Scout.Core.ScoutLocalization.Text(Scout.Core.UiStrings.AppDataDirectoryMissingArg,Scout.Core.ScoutLocalization.SystemLanguage()));
                Scout.Core.ScoutSettings.ConfigureDataDirectory(e.Args[dataArgument+1]);
            }
            catch(Exception ex){FailureWindow.Show(null,Scout.Core.ScoutLocalization.Text(Scout.Core.UiStrings.AppDataDirectoryTitle,Scout.Core.ScoutLocalization.SystemLanguage()),ex,Scout.Core.ScoutLocalization.SystemLanguage());Shutdown(2);return;}
        }
        // After the profile is chosen, so failure records land in that profile.
        InstallFailureHandlers();
        PersistentMediaWorkerClient.OnUnexpectedWorkerExit = (code, origin) => FailureLog.Record(new System.IO.IOException($"worker-exit-0x{(uint)(code ?? 0):X8}"), origin);
        EventManager.RegisterClassHandler(typeof(Window),FrameworkElement.LoadedEvent,new RoutedEventHandler((sender,_)=>{if(sender is Window window)DialogTheme.Apply(window);}));
        Scout.MainWindow.SetCurrentProcessExplicitAppUserModelID(Scout.MainWindow.AppIdentity);
        base.OnStartup(e);
        var mutexName=@"Local\Scout.Desktop.v01";
        if(dataArgument>=0)mutexName+="."+Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Scout.Core.ScoutSettings.DataDirectory.ToUpperInvariant())));
        if(Array.IndexOf(e.Args,"--exit")>=0)
        {
            try{using var request=EventWaitHandle.OpenExisting(mutexName+".Exit");request.Set();Shutdown(0);}
            catch(WaitHandleCannotBeOpenedException){Shutdown(0);}
            return;
        }
        activation=new EventWaitHandle(false,EventResetMode.AutoReset,mutexName+".Activate");
        instance = new Mutex(true, mutexName, out var created);
        // Older logon registrations and manual launches may overlap. Background
        // duplicates must not bring the existing launcher to the foreground.
        if (!created)
        {
            if (Array.IndexOf(e.Args, "--background") < 0)
            {
                AllowSetForegroundWindow(-1);
                activation.Set();
            }
            Shutdown();
            return;
        }
        exitRequest=new EventWaitHandle(false,EventResetMode.AutoReset,mutexName+".Exit");
        // Only here: the helper processes and the tests measure nothing.
        Scout.Core.PerformanceLog.Start(Scout.Core.ScoutSettings.DataDirectory);
        Scout.Core.PerformanceLog.Add("start",Array.IndexOf(e.Args,"--background")>=0?"with-windows":"by-hand",(DateTime.Now-System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalMilliseconds,PerformanceSampler.Word(FailureLog.Version));
        PerformanceSampler.Start();
        NativeWorkerBackend.Started=(took,asked)=>Scout.Core.PerformanceLog.Add("engine","meaning",took.TotalMilliseconds,asked?"asked":"ahead");
        StartupReceipt=new(Scout.Core.ScoutSettings.DataDirectory,Array.IndexOf(e.Args,"--background")>=0);
        _=StartupReceipt.RecordAsync("started");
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
            RenderRecovery.ApplyCached();
            var window = new MainWindow();
            window.Loaded+=(_,_)=>{_=StartupReceipt.RecordAsync("window-loaded");};
            // Optional ordinary taskbar window for accessibility/desktop inspection.
            if(Array.IndexOf(e.Args,"--show-in-taskbar")>=0)window.ShowInTaskbar=true;
            bool background=Array.IndexOf(e.Args,"--background")>=0;
            window.ShowActivated=!background;
            MainWindow = window;
            // A background start never shows a frame; the first activation shows it.
            if(background){var started=window.StartHidden();_=StartupReceipt.RecordAsync("background-ready");started.Observe("background-start");}
            else
            {
                // Opened by hand, or by the installer: this is already the first time it is seen.
                window.ContentRendered+=(_,_)=>window.HandleFirstInteractiveOpen();
                window.PrepareInitialLayout();window.Show();
            }
            RenderRecovery.ObserveAsync().Observe("render-recovery");
            exitWait=ThreadPool.RegisterWaitForSingleObject(exitRequest,(_,_)=>
            {
                if(!Dispatcher.HasShutdownStarted)Dispatcher.BeginInvoke(new Action(async()=>{try{await window.ExitScoutAsync();}catch(Exception ex){FailureWindow.Show(window,UiText.Get(Scout.Core.UiStrings.AppExitFailedTitle),ex,UiText.Language);}}));
            },null,Timeout.Infinite,false);
            activationWait=ThreadPool.RegisterWaitForSingleObject(activation,(_,_)=>
            {
                if(!Dispatcher.HasShutdownStarted)Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input,new Action(()=>{window.ActivateExisting();_=StartupReceipt.RecordAsync("activated-existing");}));
            },null,Timeout.Infinite,false);
        }
        catch (Exception ex) { _=StartupReceipt.RecordAsync("startup-failed",ex.GetType().Name);var language=UiText.Configured?UiText.Language:Scout.Core.ScoutLocalization.SystemLanguage();FailureWindow.Show(null,Scout.Core.ScoutLocalization.Text(Scout.Core.UiStrings.AppStartupFailedTitle,language),ex,language); Shutdown(1); }
    }
    protected override void OnExit(ExitEventArgs e) { PerformanceSampler.Stop();Scout.Core.PerformanceLog.Add("end","closed");Scout.Core.PerformanceLog.Stop();exitWait?.Unregister(null);exitRequest?.Dispose();activationWait?.Unregister(null);activation?.Dispose();instance?.Dispose(); base.OnExit(e); }
}
