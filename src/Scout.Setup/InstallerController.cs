using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Scout.Core;
using Scout.Setup.Core;
using ShapePath=System.Windows.Shapes.Path;

namespace Scout.Setup;
internal enum ViewState { Welcome, Config, Progress, Permission, Finish, Canceled }
internal sealed class InstallerController:IDisposable
{
    readonly Window window;
    readonly SetupArguments options;
    readonly MascotMotion motion;
    readonly MascotPoseLayer pose;
    readonly DispatcherTimer themeTimer;
    readonly string[] screens={"WelcomeScreen","ConfigScreen","ProgressScreen","PermissionScreen","FinishScreen","CanceledScreen"};
    readonly Dictionary<string,string[]> colors=new(){
        {"Violet",new[]{"#CF9FFF","#A768F3","#7439D0","#793DF0","#B98AFF"}},
        {"Cyan",new[]{"#91F1F9","#4AD9ED","#18AFC6","#16B7D2","#46D9EE"}},
        {"Coral",new[]{"#FFB9A8","#FF857E","#D95776","#F2737D","#FF887E"}},
        {"Amber",new[]{"#FFE4A2","#FFC25D","#ECA240","#DBA137","#FFC05A"}}};
    ScoutAccessibility accessibility;
    double textScale=1;
    bool english,isClosing,running,closeRequested,installed,ntfsPrepared,ntfsAttempted,keyboardPrepared;
    bool launchAllowed=true;
    bool languageChosenByUser,startupToggledByUser,colorChosenByUser,applyingInitialPreferences;
    int themePollInFlight;
    string color="Violet",destination="";
    readonly List<SetupNotice> configurationWarnings=new();
    string ConfigurationWarning=>string.Join("\n",configurationWarnings.Select(w=>w.Text(english)));
    int percent;
    ViewState current;
    CancellationTokenSource cancellation;
    Task operation=Task.CompletedTask;
    readonly Task initialPreferencesLoad;
    bool updateStarted;

    internal InstallerController(Window win, SetupArguments arguments)
    {
        window = win;
        options = arguments;
        WindowAppearance.AttachFrame(window);
        motion = new(Get<ScaleTransform>("EyeBlink"), Get<TranslateTransform>("EyeGaze"), Get<RotateTransform>("BodyRotation"), Get<TranslateTransform>("BodyMove"), blinkOnly: true);
        pose = new(window, Get<Canvas>("MascotRig"), Get<ScaleTransform>("PoseScale"), Get<RotateTransform>("PoseTilt"), Get<TranslateTransform>("PoseBob"), Get<ScaleTransform>("PoseEyeHeight"), Get<TranslateTransform>("PoseEyes"), Get<ShapePath>("EyeShapes"), Get<ShapePath>("HappyEyeShapes"));
        english = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "en";
        Get<TextBox>("InstallPathText").Text = options.Destination;

        themeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1300) };
        themeTimer.Tick += (_, _) => _ = PollWindowsThemeAndScaleAsync();

        Wire();

        applyingInitialPreferences = true;
        Get<RadioButton>("ColorViolet").IsChecked = true;
        SetPalette("Violet");
        applyingInitialPreferences = false;

        SetLanguage();
        Show(ViewState.Welcome, false);

        window.Loaded += (_, _) =>
        {
            accessibility = new ScoutAccessibility(window);
            textScale = ScoutAccessibility.ReadWindowsTextScale();
            accessibility.Apply(textScale);
            UpdateResponsiveLayout();
            themeTimer.Start();
            motion.StartIdle();
            motion.Blink();
            pose.Start();
        };
        window.SizeChanged += (_, _) => { UpdateResponsiveLayout(); UpdateProgressWidth(); };
        Get<Grid>("AppSurface").SizeChanged += (_, _) => { UpdateResponsiveLayout(); UpdateProgressWidth(); };
        window.StateChanged += (_, _) => { UpdateResponsiveLayout(); WindowAppearance.RequestRoundedCorners(window); };
        window.Closing += OnClosing;

        // Load existing settings off the UI thread so startup never blocks on disk I/O.
        initialPreferencesLoad = LoadExistingPreferencesSafelyAsync();
        // Update mode: the user already chose "Restart and update" in Scout. Keep the
        // saved preferences, install straight away and reopen Scout when it finishes.
        if (options.Update) window.ContentRendered += async (_, _) =>
        {
            if (updateStarted || running) return;
            updateStarted = true;
            await initialPreferencesLoad;
            // Scout drains its work before exiting (up to about a minute); wait for the
            // installation to be released instead of failing as "in use".
            var host = new WindowsInstallationHost();
            for (int i = 0; i < 120 && await host.IsInstallationInUseAsync(options.Destination, CancellationToken.None); i++)
                await Task.Delay(1000);
            operation = InstallAsync();
        };
    }

    async Task LoadExistingPreferencesSafelyAsync()
    {
        try { await LoadExistingPreferencesAsync(); }
        catch (Exception error) { Trace.TraceWarning($"Scout.Setup preferences load failed: {error}"); }
    }

    async Task LoadExistingPreferencesAsync()
    {
        var existing = await Task.Run(WindowsIntegration.ReadExistingPreferences);
        if (isClosing)
        {
            return;
        }

        if (!languageChosenByUser && existing.Language is string existingLanguage)
        {
            english = existingLanguage == "en-US";
            SetLanguage();
        }

        if (!startupToggledByUser && existing.HasStartup)
        {
            applyingInitialPreferences = true;
            Get<CheckBox>("StartWithWindows").IsChecked = existing.StartWithWindows;
            applyingInitialPreferences = false;
        }

        if (!colorChosenByUser && colors.ContainsKey(existing.Color))
        {
            applyingInitialPreferences = true;
            Get<RadioButton>("Color" + existing.Color).IsChecked = true;
            SetPalette(existing.Color);
            applyingInitialPreferences = false;
        }
    }

    async Task PollWindowsThemeAndScaleAsync()
    {
        if (isClosing || Interlocked.CompareExchange(ref themePollInFlight, 1, 0) != 0)
        {
            return;
        }

        try
        {
            var (darkMode, scale) = await Task.Run(() =>
            {
                bool dark = false;
                try
                {
                    object value = Microsoft.Win32.Registry.GetValue(
                        @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                        "AppsUseLightTheme",
                        1);
                    dark = Convert.ToInt32(value, CultureInfo.InvariantCulture) == 0;
                }
                catch
                {
                }

                double registryScale = 1.0;
                try
                {
                    object stored = Microsoft.Win32.Registry.GetValue(
                        @"HKEY_CURRENT_USER\Software\Microsoft\Accessibility",
                        "TextScaleFactor",
                        100);
                    int numeric = Convert.ToInt32(stored, CultureInfo.InvariantCulture);
                    if (numeric >= 100 && numeric <= 225)
                    {
                        registryScale = numeric / 100.0;
                    }
                }
                catch
                {
                }

                return (dark, registryScale);
            });

            if (isClosing)
            {
                return;
            }

            if (darkMode != ScoutTheme.Dark && ScoutTheme.RefreshFromWindows())
            {
                WindowAppearance.UpdateFrameTheme(window);
            }

            if (accessibility is not null && Math.Abs(scale - textScale) >= 0.005)
            {
                double currentScale = ScoutAccessibility.ReadWindowsTextScale();
                if (accessibility.Apply(currentScale))
                {
                    textScale = currentScale;
                    UpdateResponsiveLayout();
                }
            }
        }
        finally
        {
            Volatile.Write(ref themePollInFlight, 0);
        }
    }
    T Get<T>(string name)where T:DependencyObject=>window.FindName(name) as T??throw new InvalidOperationException("Falta el control WPF: "+name);
    string LanguageCode=>english?"en-US":"es-MX";
    string Tr(UiString text,params object[] args)=>ScoutLocalization.Get(text,LanguageCode,args);
    void Text(string name,UiString text,params object[] args)=>Get<TextBlock>(name).Text=Tr(text,args);
    void Content(string name,UiString text,params object[] args)=>Get<Button>(name).Content=Tr(text,args);
    void Click(string name,Action action)=>Get<Button>(name).Click+=(_,_)=>action();
    void Wire()
    {
        Click("WelcomeContinue",()=>{pose.Launch();Show(ViewState.Config,true);});
        Click("WelcomeCancel",()=>window.Close());Click("ConfigBack",()=>Show(ViewState.Welcome,true));
        Click("ConfigInstall",()=>operation=InstallAsync());Click("ProgressCancel",()=>CancelOperation());
        Click("CanceledRestart",()=>{SetLanguage();Show(ViewState.Config,true);});
        Click("FinishRestart",LaunchScout);Click("FinishClose",()=>window.Close());
        Click("PermissionQuit",()=>window.Close());Click("PermissionStandard",()=>{SetFinishDescription();Show(ViewState.Finish,true);});
        Click("PermissionRetry",()=>operation=RetryNtfsAsync());
        Click("PermissionDetails",ShowPreparationDetails);
        Click("LanguageButton",()=>{var flyout=Get<Border>("LanguageFlyout");flyout.Visibility=flyout.Visibility==Visibility.Visible?Visibility.Collapsed:Visibility.Visible;});
        Click("LanguageEs", () =>
        {
            languageChosenByUser = true;
            english = false;
            SetLanguage();
            Get<Border>("LanguageFlyout").Visibility = Visibility.Collapsed;
        });
        Click("LanguageEn", () =>
        {
            languageChosenByUser = true;
            english = true;
            SetLanguage();
            Get<Border>("LanguageFlyout").Visibility = Visibility.Collapsed;
        });
        Click("MinimizeButton",()=>window.WindowState=WindowState.Minimized);
        Click("MaximizeButton",()=>window.WindowState=window.WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized);
        Click("CloseButton",()=>window.Close());
        window.MouseLeftButtonDown+=(_,e)=>{var p=e.GetPosition(window);if(p.Y<=66&&p.X<window.ActualWidth-180&&e.ButtonState==MouseButtonState.Pressed)try{window.DragMove();}catch(InvalidOperationException){}};
        var startupBox = Get<CheckBox>("StartWithWindows");
        startupBox.Checked += (_, _) => { if (!applyingInitialPreferences) startupToggledByUser = true; };
        startupBox.Unchecked += (_, _) => { if (!applyingInitialPreferences) startupToggledByUser = true; };
        foreach (string name in colors.Keys)
        {
            string selected = name;
            Get<RadioButton>("Color" + name).Checked += (_, _) =>
            {
                SetPalette(selected);
                if (!applyingInitialPreferences)
                {
                    colorChosenByUser = true;
                    pose.Selection();
                }
            };
        }
        Get<TextBox>("InstallPathText").TextChanged+=(_,_)=>{if(!running)pose.Typing();};
        Click("ChangePathButton",()=>{var dialog=new Microsoft.Win32.OpenFolderDialog{Title=Tr(UiStrings.SetupChooseFolderTitle),InitialDirectory=Get<TextBox>("InstallPathText").Text,Multiselect=false};if(dialog.ShowDialog(window)==true)Get<TextBox>("InstallPathText").Text=dialog.FolderName;});
        foreach (string controlName in new[] { "WelcomeContinue", "ConfigInstall", "FinishRestart", "LanguageButton", "ColorViolet", "ColorCyan", "ColorCoral", "ColorAmber", "CreateShortcut", "StartWithWindows", "ChangePathButton" })
        {
            var control = Get<FrameworkElement>(controlName);
            control.MouseEnter += (_, _) => pose.SetControlHover(true);
            control.MouseLeave += (_, _) => pose.SetControlHover(false);
        }
    }
    void SetLanguage()
    {
        window.Title=Tr(UiStrings.SetupInstallerWindowTitle);
        Get<Button>("MinimizeButton").ToolTip=Tr(UiStrings.SetupMinimize);
        Get<Button>("MaximizeButton").ToolTip=window.WindowState==WindowState.Maximized?Tr(UiStrings.Restore):Tr(UiStrings.Maximize);
        Get<Button>("CloseButton").ToolTip=Tr(UiStrings.SetupClose);
        Get<Button>("LanguageButton").ToolTip=Tr(UiStrings.SetupChangeLanguage);
        Get<RadioButton>("ColorViolet").ToolTip=Tr(UiStrings.SetupColorViolet);
        Get<RadioButton>("ColorCyan").ToolTip=Tr(UiStrings.SetupColorCyan);
        Get<RadioButton>("ColorCoral").ToolTip=Tr(UiStrings.SetupColorCoral);
        Get<RadioButton>("ColorAmber").ToolTip=Tr(UiStrings.SetupColorAmber);
        Get<CheckBox>("StartWithWindows").ToolTip=Tr(UiStrings.SetupStartWithWindowsTooltip);
        Text("InstallerLabel",UiStrings.SetupInstallerLabel);Text("WelcomeTitle",UiStrings.SetupWelcomeTitle);
        Text("WelcomeSubtitle",UiStrings.SetupWelcomeSubtitle);Text("WelcomeContinueText",UiStrings.SetupContinue);Content("WelcomeCancel",UiStrings.Cancel);
        Text("ConfigTitle",UiStrings.SetupConfigTitle);Text("ConfigSubtitle",UiStrings.SetupConfigSubtitle);
        Text("PathCaption",UiStrings.SetupPathCaption);Content("ChangePathButton",UiStrings.SetupChangePath);Text("ColorCaption",UiStrings.SetupColorCaption);
        Text("ColorHint",UiStrings.SetupColorHint);
        Get<CheckBox>("CreateShortcut").Content=new TextBlock{Text=Tr(UiStrings.SetupCreateShortcut),TextWrapping=TextWrapping.Wrap};
        Get<CheckBox>("StartWithWindows").Content=new TextBlock{Text=Tr(UiStrings.SetupStartWithWindows),TextWrapping=TextWrapping.Wrap};
        Text("IndexTitle",UiStrings.SetupIndexTitle);Text("IndexHint",UiStrings.SetupIndexHint);
        Content("ConfigBack",UiStrings.SetupBack);Content("ConfigInstall",UiStrings.SetupInstall);Text("ProgressTitle",UiStrings.SetupProgressTitle);Content("ProgressCancel",UiStrings.Cancel);
        Text("PermissionTitle",UiStrings.SetupPermissionTitle);Text("PermissionDescription",UiStrings.SetupPermissionDescription);
        Text("PermissionFact1",UiStrings.SetupPermissionFact1);Text("PermissionFact2",UiStrings.SetupPermissionFact2);
        Content("PermissionDetails",UiStrings.SetupDetails);Content("PermissionQuit",UiStrings.SetupExit);Content("PermissionRetry",UiStrings.SettingsRetry);Content("PermissionStandard",UiStrings.SetupContinue);
        Text("FinishTitle",UiStrings.SetupFinishTitle);Content("FinishRestart",UiStrings.SetupOpenScout);Content("FinishClose",UiStrings.SetupClose);Content("CanceledRestart",UiStrings.SetupTryAgain);
        Get<TextBlock>("LanguageText").Text=ScoutLocalization.DisplayName(LanguageCode);Get<System.Windows.Shapes.Ellipse>("LanguageDotEs").Visibility=english?Visibility.Collapsed:Visibility.Visible;Get<System.Windows.Shapes.Ellipse>("LanguageDotEn").Visibility=english?Visibility.Visible:Visibility.Collapsed;
        if(current==ViewState.Finish)SetFinishDescription();
    }
    async Task InstallAsync()
    {
        if(running)return;
        running=true;installed=false;ntfsPrepared=false;ntfsAttempted=false;configurationWarnings.Clear();cancellation?.Dispose();cancellation=new();
        try
        {
            // AcquireApplicationOwnership opens a Mutex with thread affinity; keep its
            // acquisition and disposal on the UI thread (awaits resume on UI context).
            using var ownership = WindowsIntegration.AcquireApplicationOwnership();
            destination = WindowsIntegration.ValidateDestination(Get<TextBox>("InstallPathText").Text);
            Show(ViewState.Progress, true);
            pose.InstallBegin();
            percent = 0;
            UpdateProgressWidth();
            Text("StageText", UiStrings.SetupStageValidating);

            string manifestPath = options.ManifestPath;
            string languageCode = LanguageCode;
            var manifest = await Task.Run(() =>
            {
                if (!File.Exists(manifestPath))
                {
                    throw new FileNotFoundException(ScoutLocalization.Text(UiStrings.SetupMissingManifest, languageCode));
                }

                return PackageManifest.Load(manifestPath);
            }, cancellation.Token);

            var plan = new InstallationPlan(Path.GetDirectoryName(manifestPath), destination, manifest);
            using var progress=new CoalescingInstallationProgress(action=>window.Dispatcher.BeginInvoke(action),value=>{if(running&&current==ViewState.Progress&&!isClosing)OnProgress(value);});
            var installer=new TransactionalInstaller(new WindowsInstallationHost());
            // InstallAsync validates the payload and the installed tree synchronously
            // whenever recovery has nothing to do; start it on the thread pool so the
            // panel keeps animating. Its file lock has no thread affinity.
            var token=cancellation.Token;
            var result=await Task.Run(()=>installer.InstallAsync(plan,progress,token),token);
            progress.Dispose();
            OnProgress(new(InstallationPhase.Completed,result.Bytes,result.Bytes,result.Files,result.Files));
            installed=true;
            try
            {
                await Task.Run(() => WindowsUninstaller.Register(destination, manifest.Version));
            }
            catch(Exception error){configurationWarnings.Add(SetupNotice.FromException(error,UiStrings.SetupUninstallRegPending));}
            if(result.CleanupDeferred)configurationWarnings.Add(new(UiStrings.SetupCleanupBackupPending));
            if(closeRequested||cancellation.IsCancellationRequested){configurationWarnings.Add(new(UiStrings.SetupAdditionalConfigPending));Show(ViewState.Permission,true);return;}
            Get<Button>("ProgressCancel").IsEnabled=false;
            Text("StageText",UiStrings.SetupStageConfiguringWindows);
            var requirements = await Task.Run(() => WindowsIntegration.Requirements(destination));
            configurationWarnings.AddRange(requirements);
            launchAllowed=!requirements.Any(r=>r.BlocksLaunch);
            if(launchAllowed)await PrepareNtfsAsync();
            try{await WindowsIntegration.ConfigureAsync(destination,color,Get<CheckBox>("CreateShortcut").IsChecked==true,Get<CheckBox>("StartWithWindows").IsChecked==true,ntfsAttempted,english?"en-US":"es-MX",languageChosenByUser);}
            catch(Exception error){configurationWarnings.Add(SetupNotice.FromException(error,UiStrings.SetupWindowsIntegrationPending));}
            percent=100;UpdateProgressWidth(true);Get<TextBlock>("PercentText").Text="100%";pose.InstallFinished();
            Show(ntfsPrepared&&keyboardPrepared?ViewState.Finish:ViewState.Permission,true);
            if(options.Update&&installed&&launchAllowed)LaunchScout();
        }
        catch(OperationCanceledException)
        {
            pose.InstallCancelled();
            Text("CancelTitle",UiStrings.SetupCanceledTitle);Text("CancelDescription",UiStrings.SetupCanceledDescription);Show(ViewState.Canceled,true);
        }
        catch(Exception error)
        {
            pose.InstallFailed();
            Text("CancelTitle",installed?UiStrings.SetupInstalledPendingConfigTitle:UiStrings.SetupInstallFailedTitle);
            Get<TextBlock>("CancelDescription").Text=SetupNotice.FromException(error).Text(english)+"\n\n"+Tr(UiStrings.SetupFailedDataPreserved);Show(ViewState.Canceled,true);
        }
        finally{running=false;Get<Button>("ProgressCancel").IsEnabled=true;if(closeRequested)window.Close();}
    }
    void OnProgress(InstallationProgress progress)
    {
        if(isClosing)return;
        // Within one run the bar only moves forward; restoring the previous
        // installation is the one phase allowed to bring it back.
        int reported=Math.Min(95,Math.Max(0,(int)(progress.Percent*0.95)));
        percent=progress.Phase is InstallationPhase.RollingBack?reported:Math.Max(percent,reported);UpdateProgressWidth(true);Get<TextBlock>("PercentText").Text=percent+"%";
        string stage=progress.Phase switch{
            InstallationPhase.Validating=>Tr(UiStrings.SetupStageValidating),InstallationPhase.Copying=>Tr(UiStrings.SetupStageCopying),
            InstallationPhase.Verifying=>Tr(UiStrings.SetupStageVerifying),InstallationPhase.Committing=>Tr(UiStrings.SetupStageCommitting),
            InstallationPhase.RollingBack=>Tr(UiStrings.SetupStageRollingBack),InstallationPhase.Recovering=>Tr(UiStrings.SetupStageRecovering),_=>Tr(UiStrings.SetupStageVerified)};
        Get<TextBlock>("StageText").Text=stage;Get<TextBlock>("ProgressDescription").Text=Tr(UiStrings.SetupFilesProgress,progress.CompletedFiles,progress.TotalFiles,FormatBytes(progress.CompletedBytes),FormatBytes(progress.TotalBytes));
        motion.InstallProgress(percent);
    }
    static string FormatBytes(long bytes)=>bytes>=1048576?(bytes/1048576d).ToString("F1",CultureInfo.CurrentCulture)+" MiB":(bytes/1024d).ToString("F1",CultureInfo.CurrentCulture)+" KiB";
    async Task PrepareNtfsAsync()
    {
        Text("StageText",UiStrings.SetupStagePreparingIntegration);
        if(WindowsKeyboardComponent.IsInstalledFor(destination))
        {
            try{keyboardPrepared=await WindowsKeyboardComponent.PrepareAsync(destination);}
            catch(Exception error){keyboardPrepared=false;configurationWarnings.Add(SetupNotice.FromException(error,UiStrings.SetupKeyboardPrefix));}
        }
        else
        {
            // Scout.KeyBridge is opt-in from Preferences, so standard installation
            // and updates stay free of UAC prompts by default.
            keyboardPrepared=true;
        }
        // Scout reads the NTFS change journal as a standard user, so installing asks for
        // no NTFS authorization. The elevated component (MFT enumeration for the first
        // discovery) is an optional advanced choice made later from Scout.
        ntfsPrepared=true;
    }
    async Task RetryNtfsAsync()
    {
        if(running||!installed)return;running=true;
        try{Show(ViewState.Progress,true);Get<Button>("ProgressCancel").IsEnabled=false;await PrepareNtfsAsync();Show(ntfsPrepared&&keyboardPrepared?ViewState.Finish:ViewState.Permission,true);}
        catch(Exception error){Trace.TraceWarning($"Scout.Setup retry integration failed: {error}");configurationWarnings.Add(SetupNotice.FromException(error,UiStrings.SetupKeyboardPrefix));Show(ViewState.Permission,true);}
        finally{running=false;Get<Button>("ProgressCancel").IsEnabled=true;if(closeRequested)window.Close();}
    }
    void CancelOperation(){if(running){cancellation?.Cancel();Text("StageText",UiStrings.SetupStageCancelling);}else window.Close();}
    void OnClosing(object sender,CancelEventArgs args)
    {
        if(running){args.Cancel=true;closeRequested=true;cancellation?.Cancel();Text("StageText",UiStrings.SetupStageWaitingFinish);return;}
        isClosing=true;themeTimer.Stop();motion.Dispose();pose.Dispose();
    }
    void LaunchScout()
    {
        if(!installed)return;
        if(!launchAllowed){ShowPreparationDetails();return;}
        pose.Launch();
        try{var start=new ProcessStartInfo(Path.Combine(destination,"Scout.exe")){UseShellExecute=true,WorkingDirectory=destination};if(ntfsAttempted)start.ArgumentList.Add("--ntfs-preparation-attempted");Process.Start(start);window.Close();}
        catch(Exception error){MessageBox.Show(error.Message,"Scout",MessageBoxButton.OK,MessageBoxImage.Error);}
    }
    void ShowPreparationDetails()
    {
        var details=new Window{Owner=window,Title=Tr(UiStrings.SetupPreparationWindowTitle),Width=640,Height=420,MinWidth=360,MinHeight=280,WindowStartupLocation=WindowStartupLocation.CenterOwner,FontFamily=window.FontFamily,Background=(Brush)Application.Current.Resources["WindowSurface"]};
        var panel=new StackPanel{Margin=new Thickness(24)};
        panel.Children.Add(new TextBlock{Text=Tr(UiStrings.SetupPreparationWindowDetail),TextWrapping=TextWrapping.Wrap,Foreground=(Brush)Application.Current.Resources["BodyBrush"],FontSize=15});
        if(configurationWarnings.Count>0)panel.Children.Add(new TextBlock{Text=ConfigurationWarning,TextWrapping=TextWrapping.Wrap,Foreground=(Brush)Application.Current.Resources["BodyBrush"],Margin=new Thickness(0,16,0,16)});
        foreach(var item in new[]{(".NET 10 Desktop Runtime","https://dotnet.microsoft.com/download/dotnet/10.0"),("Microsoft Edge WebView2","https://developer.microsoft.com/microsoft-edge/webview2/")})
        {
            var button=new Button{Content=Tr(UiStrings.SetupOpenOfficialWebsite)+item.Item1,Margin=new Thickness(0,8,0,0),Padding=new Thickness(12,8,12,8)};
            string url=item.Item2;button.Click+=(_,_)=>{try{Process.Start(new ProcessStartInfo(url){UseShellExecute=true});}catch(Exception error){MessageBox.Show(error.Message,"Scout");}};panel.Children.Add(button);
        }
        details.Content=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};details.SourceInitialized+=(_,_)=>WindowAppearance.RequestRoundedCorners(details);details.ShowDialog();
    }
    void SetFinishDescription()=>Get<TextBlock>("FinishDescription").Text=Tr(UiStrings.SetupFinishPreservedLead)+(!keyboardPrepared?"\n"+Tr(UiStrings.SetupFinishKeyboardPending):"")+(configurationWarnings.Count>0?"\n"+ConfigurationWarning:"");
    static Brush BrushOf(string hex)=>(Brush)new BrushConverter().ConvertFromString(hex);
    static Color Mix(Color from, Color to, double amount) => Color.FromRgb(
        (byte)Math.Round(from.R + (to.R - from.R) * amount),
        (byte)Math.Round(from.G + (to.G - from.G) * amount),
        (byte)Math.Round(from.B + (to.B - from.B) * amount));
    internal static void AnimateBlink(ScaleTransform target)
    {
        if(!SystemParameters.ClientAreaAnimation||SystemParameters.HighContrast)return;
        var frames=new DoubleAnimationUsingKeyFrames{Duration=new Duration(TimeSpan.FromMilliseconds(175)),FillBehavior=FillBehavior.Stop};
        frames.KeyFrames.Add(new LinearDoubleKeyFrame(1,KeyTime.FromTimeSpan(TimeSpan.Zero)));frames.KeyFrames.Add(new LinearDoubleKeyFrame(.10,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(85))));frames.KeyFrames.Add(new LinearDoubleKeyFrame(1,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(175))));target.BeginAnimation(ScaleTransform.ScaleYProperty,frames);
    }
    public void Dispose()
    {
        isClosing = true;
        themeTimer.Stop();
        motion.Dispose();
        pose.Dispose();
        cancellation?.Dispose();
    }
        private void SetPalette(string name)
        {
            if (!colors.ContainsKey(name)) return;
            color = name;
            // The borderless window had no icon, so the taskbar showed a blank one.
            try
            {
                using var icon = Program.OpenResource("Scout-" + name + ".ico");
                window.Icon = System.Windows.Media.Imaging.BitmapFrame.Create(icon, System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
            }
            catch (Exception error) when (error is IOException or NotSupportedException or FileFormatException) { }
            string[] shades = colors[name];
            LinearGradientBrush gradient = (Get<ShapePath>("MascotBody").Fill as LinearGradientBrush).CloneCurrentValue();
            gradient.GradientStops[0].Color = (Color)ColorConverter.ConvertFromString(shades[0]);
            gradient.GradientStops[1].Color = (Color)ColorConverter.ConvertFromString(shades[1]);
            gradient.GradientStops[2].Color = (Color)ColorConverter.ConvertFromString(shades[2]);
            Get<ShapePath>("MascotBody").Fill = gradient;
            Color accentColor = (Color)ColorConverter.ConvertFromString(shades[3]);
            var accentBrush = new SolidColorBrush(accentColor); accentBrush.Freeze();
            var hoverBrush = new SolidColorBrush(Mix(accentColor, Colors.Black, 0.11)); hoverBrush.Freeze();
            var pressedBrush = new SolidColorBrush(Mix(accentColor, Colors.Black, 0.21)); pressedBrush.Freeze();
            window.Resources["Accent"] = accentBrush;
            window.Resources["AccentHover"] = hoverBrush;
            window.Resources["AccentPressed"] = pressedBrush;
            window.Resources["Mark"] = BrushOf(shades[4]);
        }

        private void UpdateResponsiveLayout()
        {
            if (window.ActualWidth < 200 || window.ActualHeight < 200) return;
            Grid surface = Get<Grid>("AppSurface");
            RectangleGeometry clip = surface.Clip as RectangleGeometry;
            bool maximized = window.WindowState == WindowState.Maximized;
            double radius = maximized ? 0 : 16;
            if (clip != null)
            {
                clip.Rect = new Rect(0, 0, surface.ActualWidth, surface.ActualHeight);
                clip.RadiusX = radius;
                clip.RadiusY = radius;
            }
            Get<Border>("AppFrame").CornerRadius = new CornerRadius(radius);
            Get<Button>("MaximizeButton").ToolTip = maximized ? Tr(UiStrings.Restore) : Tr(UiStrings.Maximize);

            bool compact = surface.ActualWidth < 940 || surface.ActualHeight < 565 ||
                (textScale >= 1.55 && surface.ActualWidth < 1200);
            bool configuring = current == ViewState.Config;
            surface.ColumnDefinitions[0].Width = new GridLength(compact ? 0 : configuring ? 470 : 610, GridUnitType.Star);
            surface.ColumnDefinitions[1].Width = new GridLength(compact ? 1 : configuring ? 610 : 470, GridUnitType.Star);
            Get<Viewbox>("MascotArea").Visibility = compact ? Visibility.Collapsed : Visibility.Visible;

            Grid pages = Get<Grid>("PageHost");
            if (compact)
            {
                Grid.SetColumn(pages, 0);
                Grid.SetColumnSpan(pages, 2);
                pages.HorizontalAlignment = HorizontalAlignment.Center;
                pages.MaxWidth = 690;
                pages.Width = Math.Max(260, surface.ActualWidth - 56);
                pages.Margin = new Thickness(20, textScale > 1.3 ? 98 : 82, 20, 20);
            }
            else
            {
                Grid.SetColumn(pages, 1);
                Grid.SetColumnSpan(pages, 1);
                pages.HorizontalAlignment = HorizontalAlignment.Stretch;
                pages.Width = Double.NaN;
                pages.MaxWidth = surface.ActualWidth >= 1350 ? 620 : 520;
                pages.Margin = new Thickness(0,
                    surface.ActualHeight > 790 ? 112 : 91,
                    configuring ? 40 : surface.ActualWidth >= 1350 ? 70 : 79, 29);
            }
            // El selector conserva espacio para sus textos cuando la escala
            // de accesibilidad crece; la forma del avatar permanece vectorial.
            Grid selector = Get<Grid>("LanguageSelector");
            selector.Width = Math.Min(335, 224 + (textScale - 1) * 100);
            // El flyout tiene que crecer junto con sus DOS botones; de lo
            // contrario el texto de Windows a 150–225 % sobresale del marco.
            double buttonFactor = Math.Min(1.65, 1.0 + (textScale - 1.0) * 0.48);
            double languagePopupHeight = 91 * buttonFactor;
            Get<Border>("LanguageFlyout").Height = languagePopupHeight;
            selector.Height = languagePopupHeight + 42 * buttonFactor + 20;
            Get<Border>("PathInputBorder").Height = 50 * Math.Min(1.5, 1 + (textScale - 1) * 0.35);
        }

        // The engine reports copy, verification and activation in steps (45 -> 90 -> 95)
        // and the fill used to jump to each one. It now glides toward the latest value;
        // a resize repositions it at once.
        private void UpdateProgressWidth() => UpdateProgressWidth(false);
        private void UpdateProgressWidth(bool animate)
        {
            var fill = Get<Border>("ProgressFill");
            double track = Get<Border>("ProgressTrack").ActualWidth;
            if (track <= 0) return;
            double target = track * percent / 100.0;
            if (!animate || !SystemParameters.ClientAreaAnimation)
            {
                fill.BeginAnimation(FrameworkElement.WidthProperty, null);
                fill.Width = target;
                return;
            }
            double from = double.IsNaN(fill.ActualWidth) ? 0 : fill.ActualWidth;
            fill.BeginAnimation(FrameworkElement.WidthProperty, new DoubleAnimation(from, target, TimeSpan.FromMilliseconds(420)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }

        private void Show(ViewState page, bool animate)
        {
            motion.SetSearching(page == ViewState.Progress);
            pose.SetPointerTracking(page is ViewState.Welcome or ViewState.Config or ViewState.Finish);
            current = page;
            Get<Border>("LanguageFlyout").Visibility = Visibility.Collapsed;
            foreach (string screen in screens) Get<Grid>(screen).Visibility = Visibility.Collapsed;
            Grid panel = Get<Grid>(screens[(int)page]);
            panel.Visibility = Visibility.Visible;
            UpdateResponsiveLayout();
            if (animate)
            {
                DoubleAnimation fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260));
                fade.FillBehavior = FillBehavior.Stop;
                panel.BeginAnimation(UIElement.OpacityProperty, fade);
            }
            if (page == ViewState.Finish) SetFinishDescription();
        }


}
