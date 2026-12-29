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
internal sealed partial class InstallerController:IDisposable
{
    readonly Window window;
    readonly SetupArguments options;
    readonly MascotMotion motion;
    readonly MascotPoseLayer pose;
    readonly DispatcherTimer scaleTimer;
    readonly string[] screens={"WelcomeScreen","ConfigScreen","ProgressScreen","PermissionScreen","FinishScreen","CanceledScreen"};
    readonly SetupPalette palette;
    ScoutAccessibility accessibility;
    double textScale=1;
    bool english,isClosing,running,closeRequested,installed,ntfsPrepared,ntfsAttempted,keyboardPrepared;
    bool launchAllowed=true;
    bool languageChosenByUser,startupToggledByUser,colorChosenByUser,applyingInitialPreferences;
    int scalePollInFlight;
    string destination="";
    readonly List<SetupNotice> configurationWarnings=new();
    int percent;
    readonly GlowRing progressRing=new GlowRing{Radius=112,Stroke=16};
    ViewState current;
    CancellationTokenSource cancellation;
    Task operation=Task.CompletedTask;
    readonly Task initialPreferencesLoad;
    bool updateStarted;

    internal InstallerController(Window win, SetupArguments arguments)
    {
        window = win;
        options = arguments;
        palette = new(window.Resources);
        WindowAppearance.AttachFrame(window);
        motion = new(Get<ScaleTransform>("EyeBlink"), Get<TranslateTransform>("EyeGaze"), Get<RotateTransform>("BodyRotation"), Get<TranslateTransform>("BodyMove"), blinkOnly: true);
        pose = new(window, Get<Canvas>("MascotRig"), Get<ScaleTransform>("PoseScale"), Get<RotateTransform>("PoseTilt"), Get<TranslateTransform>("PoseBob"), Get<ScaleTransform>("PoseEyeHeight"), Get<TranslateTransform>("PoseEyes"), Get<ShapePath>("EyeShapes"), Get<ShapePath>("HappyEyeShapes"));
        SystemParameters.StaticPropertyChanged += ContrastChanged;
        english = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "en";
        ShowPath(options.Destination);
        ScrollFade.Attach(window);

        scaleTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1300) };
        scaleTimer.Tick += (_, _) => _ = PollWindowsTextScaleAsync();

        Wire();

        applyingInitialPreferences = true;
        Get<RadioButton>("ColorViolet").IsChecked = true;
        SetPalette(SetupPalette.Default, false);
        applyingInitialPreferences = false;

        progressRing.SetResourceReference(GlowRing.ColorBrushProperty, "Accent");
        Get<Border>("ProgressRingHost").Child = progressRing;
        SetLanguage();
        Show(options.Update ? ViewState.Progress : ViewState.Welcome, false);
        if (options.Update) ShowUnmeasured(UiStrings.SetupClosingScout);

        window.Loaded += (_, _) =>
        {
            accessibility = new ScoutAccessibility(window);
            textScale = ScoutAccessibility.ReadWindowsTextScale();
            accessibility.Apply(textScale);
            UpdateResponsiveLayout();
            scaleTimer.Start();
            motion.StartIdle();
            motion.Blink();
            pose.Start();
        };
        window.SizeChanged += (_, _) => UpdateResponsiveLayout();
        Get<Grid>("AppSurface").SizeChanged += (_, _) => UpdateResponsiveLayout();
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
            for (int i = 0; i < 120 && !isClosing && await host.IsInstallationInUseAsync(options.Destination, CancellationToken.None); i++)
                await Task.Delay(1000);
            if (isClosing) return;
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

        if (!colorChosenByUser && SetupPalette.Contains(existing.Color))
        {
            applyingInitialPreferences = true;
            Get<RadioButton>("Color" + existing.Color).IsChecked = true;
            SetPalette(existing.Color, false);
            applyingInitialPreferences = false;
        }
    }

    async Task PollWindowsTextScaleAsync()
    {
        if (isClosing || Interlocked.CompareExchange(ref scalePollInFlight, 1, 0) != 0)
        {
            return;
        }

        try
        {
            double scale = await Task.Run(() =>
            {
                try
                {
                    object stored = Microsoft.Win32.Registry.GetValue(
                        @"HKEY_CURRENT_USER\Software\Microsoft\Accessibility",
                        "TextScaleFactor",
                        100);
                    int numeric = Convert.ToInt32(stored, CultureInfo.InvariantCulture);
                    if (numeric >= 100 && numeric <= 225)
                    {
                        return numeric / 100.0;
                    }
                }
                catch
                {
                }

                return 1.0;
            });

            if (!isClosing && accessibility is not null && Math.Abs(scale - textScale) >= 0.005)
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
            Volatile.Write(ref scalePollInFlight, 0);
        }
    }
    void ContrastChanged(object sender, PropertyChangedEventArgs args)
    {
        if (isClosing || args.PropertyName != "HighContrast" || !ScoutTheme.RefreshFromWindows()) return;
        palette.Refresh();
        ShowNotices();
    }
    T Get<T>(string name)where T:DependencyObject=>window.FindName(name) as T??throw new InvalidOperationException("Falta el control WPF: "+name);
    string LanguageCode=>english?"en-US":"es-MX";
    string Tr(UiString text,params object[] args)=>ScoutLocalization.Get(text,LanguageCode,args);
    void Text(string name,UiString text,params object[] args)=>Get<TextBlock>(name).Text=Tr(text,args);
    void Content(string name,UiString text,params object[] args)=>Get<Button>(name).Content=Tr(text,args);
    void Click(string name,Action action)=>Get<Button>(name).Click+=(_,_)=>action();
    // A long path ends in dots; whole, it is in its tooltip.
    void ShowPath(string path){var text=Get<TextBlock>("InstallPathText");text.Text=path;text.ToolTip=path;}
    void Wire()
    {
        Click("WelcomeContinue",()=>{pose.Launch();Show(ViewState.Config,true);});
        Click("WelcomeCancel",()=>window.Close());Click("ConfigBack",()=>Show(ViewState.Welcome,true));
        Click("ConfigInstall",()=>operation=InstallAsync());Click("ProgressCancel",()=>CancelOperation());
        Click("CanceledRestart",()=>{if(options.Update)operation=InstallAsync();else Show(ViewState.Config,true);});Click("CanceledClose",()=>window.Close());
        Click("FinishRestart",LaunchScout);Click("FinishClose",()=>window.Close());
        Click("PermissionQuit",()=>window.Close());Click("PermissionStandard",()=>Show(ViewState.Finish,true));
        Click("PermissionRetry",()=>operation=RetryNtfsAsync());
        Click("DetailsDone",HideDetails);WireLegal();
        Click("LanguageButton",()=>
        {
            var flyout=Get<Border>("LanguageFlyout");bool open=flyout.Visibility!=Visibility.Visible;
            flyout.Visibility=open?Visibility.Visible:Visibility.Collapsed;
            if(open){window.UpdateLayout();Get<Button>(english?"LanguageEn":"LanguageEs").Focus();}
        });
        window.PreviewKeyDown+=(_,e)=>
        {
            if(e.Key!=Key.Escape||Get<Border>("LanguageFlyout").Visibility!=Visibility.Visible)return;
            Get<Border>("LanguageFlyout").Visibility=Visibility.Collapsed;Get<Button>("LanguageButton").Focus();e.Handled=true;
        };
        window.PreviewMouseDown+=(_,e)=>
        {
            var flyout=Get<Border>("LanguageFlyout");
            if(flyout.Visibility==Visibility.Visible&&!flyout.IsMouseOver&&!Get<Button>("LanguageButton").IsMouseOver)flyout.Visibility=Visibility.Collapsed;
        };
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
        foreach (string name in SetupPalette.All.Select(t => t.Name))
        {
            string selected = name;
            Get<RadioButton>("Color" + name).Checked += (_, _) =>
            {
                SetPalette(selected, !applyingInitialPreferences);
                if (!applyingInitialPreferences)
                {
                    colorChosenByUser = true;
                    pose.Selection();
                }
            };
        }
        Click("ChangePathButton",()=>{var dialog=new Microsoft.Win32.OpenFolderDialog{Title=Tr(UiStrings.SetupChooseFolderTitle),InitialDirectory=Get<TextBlock>("InstallPathText").Text,Multiselect=false};if(dialog.ShowDialog(window)==true){ShowPath(dialog.FolderName);if(!running)pose.Typing();}});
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
        foreach(string name in new[]{"MinimizeButton","MaximizeButton","CloseButton","LanguageButton","ColorViolet","ColorCyan","ColorCoral","ColorAmber"})
            System.Windows.Automation.AutomationProperties.SetName(Get<Control>(name),(string)Get<Control>(name).ToolTip);
        Text("InstallerLabel",UiStrings.SetupInstallerLabel);Text("WelcomeTitle",UiStrings.SetupWelcomeTitle);
        Text("WelcomeSubtitle",UiStrings.SetupWelcomeSubtitle);Content("WelcomeContinue",UiStrings.SetupContinue);Content("WelcomeCancel",UiStrings.Cancel);
        Text("ConfigTitle",UiStrings.SetupConfigTitle);Text("ConfigSubtitle",UiStrings.SetupConfigSubtitle);
        Text("PathCaption",UiStrings.SetupPathCaption);Content("ChangePathButton",UiStrings.SetupChangePath);Text("ColorCaption",UiStrings.SetupColorCaption);
        Text("ColorHint",UiStrings.SetupColorHint);Text("IndexHint",UiStrings.SetupIndexHint);
        Get<CheckBox>("CreateShortcut").Content=new TextBlock{Text=Tr(UiStrings.SetupCreateShortcut),TextWrapping=TextWrapping.Wrap};
        Get<CheckBox>("StartWithWindows").Content=new TextBlock{Text=Tr(UiStrings.SetupStartWithWindows),TextWrapping=TextWrapping.Wrap};
        Content("ConfigBack",UiStrings.SetupBack);Content("ConfigInstall",UiStrings.SetupInstall);
        Text("ProgressTitle",options.Update?UiStrings.SetupUpdatingTitle:UiStrings.SetupProgressTitle);Content("ProgressCancel",UiStrings.Cancel);
        Text("PermissionTitle",UiStrings.SetupPermissionTitle);Text("PermissionDescription",UiStrings.SetupPermissionDescription);
        Text("PermissionFact1",UiStrings.SetupPermissionFact1);Text("PermissionFact2",UiStrings.SetupPermissionFact2);
        Content("PermissionQuit",UiStrings.SetupExit);Content("PermissionRetry",UiStrings.SettingsRetry);Content("PermissionStandard",UiStrings.SetupContinue);
        Text("FinishTitle",UiStrings.SetupFinishTitle);Text("FinishDescription",UiStrings.SetupFinishPreservedLead);
        Content("FinishRestart",UiStrings.SetupOpenScout);Content("FinishClose",UiStrings.SetupClose);
        Content("CanceledRestart",UiStrings.SetupTryAgain);Content("CanceledClose",UiStrings.SetupClose);
        WriteLegal();Text("DetailsTitle",UiStrings.SetupMissingTitle);Content("DetailsDone",UiStrings.AboutDone);
        Get<TextBlock>("LanguageText").Text=ScoutLocalization.DisplayName(LanguageCode);
        Get<ShapePath>("LanguageMarkEs").Visibility=english?Visibility.Hidden:Visibility.Visible;Get<ShapePath>("LanguageMarkEn").Visibility=english?Visibility.Visible:Visibility.Hidden;
        ShowNotices();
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
            destination = WindowsIntegration.ValidateDestination(Get<TextBlock>("InstallPathText").Text);
            Show(ViewState.Progress, true);
            Get<Button>("ProgressCancel").IsEnabled = true;
            pose.InstallBegin();
            percent = 0;
            ShowUnmeasured(UiStrings.SetupStageValidating);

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
            try{await WindowsIntegration.ConfigureAsync(destination,palette.Name,Get<CheckBox>("CreateShortcut").IsChecked==true,Get<CheckBox>("StartWithWindows").IsChecked==true,ntfsAttempted,english?"en-US":"es-MX",languageChosenByUser);}
            catch(Exception error){configurationWarnings.Add(SetupNotice.FromException(error,UiStrings.SetupWindowsIntegrationPending));}
            await ShowCompleteAsync();
            if(options.Update&&launchAllowed&&(options.StayClosed||StartScout())){closeRequested=true;return;}
            pose.InstallFinished();
            Show(ntfsPrepared&&keyboardPrepared?ViewState.Finish:ViewState.Permission,true);
        }
        catch(OperationCanceledException)
        {
            pose.InstallCancelled();
            ShowStopped(UiStrings.SetupCanceledTitle,Tr(UiStrings.SetupCanceledDescription),false);
        }
        catch(Exception error) when(installed)
        {
            // Scout is already in place: a later step is pending, the installation did not fail.
            configurationWarnings.Add(SetupNotice.FromException(error,UiStrings.SetupWindowsIntegrationPending));
            Show(ViewState.Permission,true);
        }
        catch(Exception error)
        {
            pose.InstallFailed();
            ShowStopped(UiStrings.SetupInstallFailedTitle,SetupNotice.FromException(error).Text(english),true);
        }
        finally{running=false;Get<Button>("ProgressCancel").IsEnabled=true;if(closeRequested)window.Close();}
    }
    void ShowStopped(UiString title,string reason,bool failed)
    {
        Text("CancelTitle",title);Get<TextBlock>("CancelDescription").Text=reason;
        Get<TextBlock>("CancelNote").Text=failed?Tr(UiStrings.SetupFailedDataPreserved):"";
        Get<ShapePath>("FailedIcon").Visibility=Get<TextBlock>("CancelNote").Visibility=failed?Visibility.Visible:Visibility.Collapsed;
        Show(ViewState.Canceled,true);
    }
    void OnProgress(InstallationProgress progress)
    {
        if(isClosing)return;
        // Undoing, recovering and validating have no measure. After Cancel, only undoing is news.
        bool undoing=progress.Phase is InstallationPhase.RollingBack;
        if(undoing)Get<Button>("ProgressCancel").IsEnabled=false;
        else if(cancellation?.IsCancellationRequested==true&&progress.Phase is not InstallationPhase.Completed)return;
        if(undoing||progress.Phase is InstallationPhase.Validating or InstallationPhase.Recovering)
        {
            ShowUnmeasured(undoing?UiStrings.SetupStageRollingBack:progress.Phase is InstallationPhase.Recovering?UiStrings.SetupStageRecovering:UiStrings.SetupStageValidating,undoing);
            return;
        }
        // Within one run the ring only moves forward.
        int reported=Math.Min(95,Math.Max(0,(int)(progress.Percent*0.95)));
        percent=Math.Max(percent,reported);ShowPercent();
        string stage=progress.Phase switch{
            InstallationPhase.Copying=>Tr(UiStrings.SetupStageCopying),
            InstallationPhase.Verifying=>Tr(UiStrings.SetupStageVerifying),InstallationPhase.Committing=>Tr(UiStrings.SetupStageCommitting),_=>Tr(UiStrings.SetupStageVerified)};
        Get<TextBlock>("StageText").Text=stage;Get<TextBlock>("ProgressDescription").Text=Tr(UiStrings.SetupFilesProgress,progress.CompletedFiles,progress.TotalFiles,FormatBytes(progress.CompletedBytes),FormatBytes(progress.TotalBytes));
        motion.InstallProgress(percent);
    }
    static string FormatBytes(long bytes)=>bytes>=1048576?(bytes/1048576d).ToString("F1",CultureInfo.CurrentCulture)+" MiB":(bytes/1024d).ToString("F1",CultureInfo.CurrentCulture)+" KiB";
    async Task PrepareNtfsAsync()
    {
        Text("StageText",UiStrings.SetupStagePreparingIntegration);
        if(WindowsKeyboardComponent.IsInstalledFor(destination))
        {
            configurationWarnings.RemoveAll(w=>w.Kind is SetupNoticeKind.Keyboard);
            SetupIntegrationException pending=new(UiStrings.SetupKeyboardNeedsAuth);
            try{keyboardPrepared=await WindowsKeyboardComponent.PrepareAsync(destination);}
            catch(SetupIntegrationException error){keyboardPrepared=false;pending=error;}
            catch(Exception error){keyboardPrepared=false;configurationWarnings.Add(SetupNotice.FromException(error,UiStrings.SetupKeyboardPrefix) with{Kind=SetupNoticeKind.Keyboard});return;}
            if(!keyboardPrepared)configurationWarnings.Add(SetupNotice.FromException(pending,UiStrings.SetupKeyboardPrefix) with{Kind=SetupNoticeKind.Keyboard});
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
        try
        {
            HideDetails();Show(ViewState.Progress,true);ShowUnmeasured(UiStrings.SetupStagePreparingIntegration);Get<Button>("ProgressCancel").IsEnabled=false;
            // Whoever just installed what was missing gets a real second look.
            var requirements=await Task.Run(()=>WindowsIntegration.Requirements(destination));
            configurationWarnings.RemoveAll(w=>w.Kind is SetupNoticeKind.Requirement);configurationWarnings.AddRange(requirements);
            launchAllowed=!requirements.Any(r=>r.BlocksLaunch);
            if(launchAllowed)await PrepareNtfsAsync();
            Show(launchAllowed&&ntfsPrepared&&keyboardPrepared?ViewState.Finish:ViewState.Permission,true);
        }
        catch(Exception error){Trace.TraceWarning($"Scout.Setup retry integration failed: {error}");configurationWarnings.Add(SetupNotice.FromException(error,UiStrings.SetupKeyboardPrefix));Show(ViewState.Permission,true);}
        finally{running=false;Get<Button>("ProgressCancel").IsEnabled=true;if(closeRequested)window.Close();}
    }
    void CancelOperation(){if(running){cancellation?.Cancel();Get<Button>("ProgressCancel").IsEnabled=false;ShowUnmeasured(UiStrings.SetupStageCancelling);}else window.Close();}
    void OnClosing(object sender,CancelEventArgs args)
    {
        if(running){args.Cancel=true;closeRequested=true;cancellation?.Cancel();Text("StageText",UiStrings.SetupStageWaitingFinish);return;}
        isClosing=true;Release();
    }
    void LaunchScout()
    {
        if(!installed)return;
        if(!launchAllowed){ShowDetails();return;}
        pose.Launch();
        if(StartScout())window.Close();
    }
    void Failed(UiString title,Exception error){string language=english?"en-US":"es-MX";FailureWindow.Show(window,ScoutLocalization.Text(title,language),error,language);}
    bool StartScout()
    {
        try{var start=new ProcessStartInfo(Path.Combine(destination,"Scout.exe")){UseShellExecute=true,WorkingDirectory=destination};if(ntfsAttempted)start.ArgumentList.Add("--ntfs-preparation-attempted");Process.Start(start)?.Dispose();return true;}
        catch(Exception error){Failed(UiStrings.SetupOpenScoutFailed,error);return false;}
    }
    void ShowDetails()
    {
        Get<StackPanel>("DetailsList").Children.Clear();
        foreach(var notice in configurationWarnings)
        {
            Button action=null;
            if(notice.Site is string site)action=CardAction(UiStrings.SetupOpenSite,()=>
            {
                try{Process.Start(new ProcessStartInfo(site){UseShellExecute=true})?.Dispose();}
                catch(Exception error){Failed(UiStrings.SetupOpenSiteFailed,error);}
            });
            else if(notice.Kind is not SetupNoticeKind.Other)action=CardAction(UiStrings.SettingsRetry,()=>operation=RetryNtfsAsync());
            Get<StackPanel>("DetailsList").Children.Add(NoticeCard(notice,action));
        }
        // Behind the panel nothing answers, so Tab, Enter and Esc stay in it.
        Get<Grid>("PageHost").IsEnabled=false;
        Get<Grid>("DetailsLayer").Visibility=Visibility.Visible;window.UpdateLayout();Get<Button>("DetailsDone").Focus();
    }
    void HideDetails()
    {
        if(Get<Grid>("DetailsLayer").Visibility!=Visibility.Visible)return;
        Get<Grid>("DetailsLayer").Visibility=Visibility.Collapsed;Get<Grid>("PageHost").IsEnabled=true;FocusPage();
    }
    void ShowNotices()
    {
        foreach(string name in new[]{"PermissionNotices","FinishNotices"})
        {
            var list=Get<StackPanel>(name);list.Children.Clear();
            foreach(var notice in configurationWarnings)list.Children.Add(NoticeCard(notice,notice.Site is null&&notice.Kind is SetupNoticeKind.Other?null:CardAction(UiStrings.SetupDetails,ShowDetails)));
        }
        if(Get<Grid>("DetailsLayer").Visibility==Visibility.Visible)ShowDetails();
    }
    Button CardAction(UiString text,Action action)
    {
        var button=new Button{Content=Tr(text),Style=(Style)window.FindResource("CardButton"),VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(12,0,-5,0)};
        button.FontSize*=textScale;button.Height*=Math.Min(1.65,1+(textScale-1)*0.48);
        button.Click+=(_,_)=>action();return button;
    }
    Border NoticeCard(SetupNotice notice,Button action)
    {
        var words=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
        TextBlock Line(string text,string style)
        {
            var line=new TextBlock{Text=text,Style=(Style)window.FindResource(style)};line.FontSize*=textScale;return line;
        }
        string title=notice.Title(english);
        if(title is not null)words.Children.Add(Line(title,"RowTitle"));
        words.Children.Add(Line(notice.Detail(english),title is null?"Body":"Detail"));
        var row=new DockPanel{Margin=new Thickness(0,12,0,12)};
        var icon=new ShapePath{Style=(Style)window.FindResource("WarningGlyph"),Margin=new Thickness(0,0,14,0),VerticalAlignment=VerticalAlignment.Center};
        DockPanel.SetDock(icon,Dock.Left);row.Children.Add(icon);
        if(action is not null){DockPanel.SetDock(action,Dock.Right);row.Children.Add(action);}
        row.Children.Add(words);
        return new Border{Style=(Style)window.FindResource("Card"),Margin=new Thickness(0,0,0,10),Child=row};
    }
    internal static void AnimateBlink(ScaleTransform target)
    {
        if(!SystemParameters.ClientAreaAnimation||SystemParameters.HighContrast)return;
        var frames=new DoubleAnimationUsingKeyFrames{Duration=new Duration(TimeSpan.FromMilliseconds(175)),FillBehavior=FillBehavior.Stop};
        frames.KeyFrames.Add(new LinearDoubleKeyFrame(1,KeyTime.FromTimeSpan(TimeSpan.Zero)));frames.KeyFrames.Add(new LinearDoubleKeyFrame(.10,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(85))));frames.KeyFrames.Add(new LinearDoubleKeyFrame(1,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(175))));target.BeginAnimation(ScaleTransform.ScaleYProperty,frames);
    }
    public void Dispose()
    {
        isClosing = true;
        Release();
        cancellation?.Dispose();
    }
    void Release()
    {
        SystemParameters.StaticPropertyChanged -= ContrastChanged;
        scaleTimer.Stop();
        motion.Dispose();
        pose.Dispose();
    }
        private void SetPalette(string name, bool animate)
        {
            if (!SetupPalette.Contains(name)) return;
            // The borderless window had no icon, so the taskbar showed a blank one.
            try
            {
                using var icon = Program.OpenResource("Scout-" + name + ".ico");
                window.Icon = System.Windows.Media.Imaging.BitmapFrame.Create(icon, System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
            }
            catch (Exception error) when (error is IOException or NotSupportedException or FileFormatException) { }
            palette.Choose(name, animate);
        }

        // Where the ring sits in the 540 × 690 canvas, and the size it takes in a small window.
        const double ArtWidth = 540, ArtHeight = 690, SmallArt = 74.0 / 112;

        private void UpdateResponsiveLayout()
        {
            if (window.ActualWidth < 200 || window.ActualHeight < 200) return;
            Grid surface = Get<Grid>("AppSurface");
            bool maximized = window.WindowState == WindowState.Maximized;
            Get<Button>("MaximizeButton").ToolTip = maximized ? Tr(UiStrings.Restore) : Tr(UiStrings.Maximize);

            bool compact = surface.ActualWidth < 940 || surface.ActualHeight < 565 ||
                (textScale >= 1.55 && surface.ActualWidth < 1200);
            bool measuring = current == ViewState.Progress;
            // In a small window the mascot only shows inside the ring, and only while installing.
            bool smallRing = compact && measuring && surface.ActualWidth >= 560;
            Viewbox art = Get<Viewbox>("MascotArea");
            art.Visibility = !compact || smallRing ? Visibility.Visible : Visibility.Collapsed;
            art.Width = compact ? ArtWidth * SmallArt : Double.NaN;
            art.Height = compact ? ArtHeight * SmallArt : Double.NaN;
            Grid.SetColumnSpan(art, compact ? 3 : 1);

            var columns = surface.ColumnDefinitions;
            columns[0].Width = smallRing ? new GridLength(280) : new GridLength(compact ? 28 : 540, compact ? GridUnitType.Pixel : GridUnitType.Star);
            columns[1].Width = new GridLength(compact ? 1 : 460, GridUnitType.Star);
            columns[2].Width = new GridLength(compact ? 28 : 80, compact ? GridUnitType.Pixel : GridUnitType.Star);

            Grid pages = Get<Grid>("PageHost");
            pages.MaxWidth = compact ? 690 : Double.PositiveInfinity;
            pages.Margin = new Thickness(0, 66, 0, compact ? 28 : 40);
            Get<TextBlock>("PercentText").Visibility = progressRing.Turning ? Visibility.Collapsed : Visibility.Visible;
        }

        // The engine reports copy, verification and activation in steps (45 -> 90 -> 95);
        // the ring glides toward the latest value instead of jumping to each one.
        private void ShowPercent()
        {
            bool measured = !progressRing.Turning;
            progressRing.SetResourceReference(GlowRing.ColorBrushProperty, "Accent");
            progressRing.Show(percent / 100.0, SystemParameters.ClientAreaAnimation);
            // Spanish keeps a space before the sign.
            Get<TextBlock>("PercentText").Text = percent.ToString(CultureInfo.CurrentCulture) + (english ? "%" : "\u00A0%");
            Get<TextBlock>("PercentText").Visibility = Visibility.Visible;
            if (!measured) ResizeProgressTitle(22);
        }

        /// <summary>Nothing to measure: an arc goes round and no percentage is written. White while it undoes, because it is
        /// no longer installing.</summary>
        private void ShowUnmeasured(UiString stage, bool undoing = false)
        {
            bool moves = SystemParameters.ClientAreaAnimation;
            if (undoing && !SystemParameters.HighContrast) progressRing.ColorBrush = new SolidColorBrush(Color.FromRgb(0xD8, 0xD8, 0xDE));
            else progressRing.SetResourceReference(GlowRing.ColorBrushProperty, "Accent");
            if (!progressRing.Turning) { progressRing.Turn(moves); ResizeProgressTitle(30); }
            Get<TextBlock>("PercentText").Visibility = Visibility.Collapsed;
            Get<TextBlock>("ProgressDescription").Text = "";
            string text = Tr(stage);
            Get<TextBlock>("StageText").Text = moves ? text : text.TrimEnd('…') + "…";
        }

        private void ResizeProgressTitle(double size)
        {
            var title = Get<TextBlock>("ProgressTitle");
            if (accessibility is null) title.FontSize = size; else accessibility.Resize(title, size);
        }

        /// <summary>The ring closes before your eyes instead of changing page on the same instant.</summary>
        private async Task ShowCompleteAsync()
        {
            percent = 100;
            ShowPercent();
            Text("StageText", UiStrings.AboutDone);
            if (!closeRequested) await Task.Delay(SystemParameters.ClientAreaAnimation ? 280 + 450 : 450);
        }

        private static UIElement BodyOf(Grid screen) => screen.Children[0];
        private static UIElement ButtonsOf(Grid screen) => screen.Children[1];

        private void Show(ViewState page, bool animate)
        {
            animate &= SystemParameters.ClientAreaAnimation;
            Grid leaving = Get<Grid>(screens[(int)current]), arriving = Get<Grid>(screens[(int)page]);
            motion.SetSearching(page == ViewState.Progress);
            pose.SetPointerTracking(page is ViewState.Welcome or ViewState.Config or ViewState.Finish);
            current = page;
            Get<Border>("LanguageFlyout").Visibility = Visibility.Collapsed;
            Get<Button>("LanguageButton").Visibility = page == ViewState.Welcome ? Visibility.Visible : Visibility.Collapsed;
            foreach (string name in screens)
            {
                Grid screen = Get<Grid>(name);
                BodyOf(screen).BeginAnimation(UIElement.OpacityProperty, null);
                BodyOf(screen).RenderTransform = null;
                BodyOf(screen).IsHitTestVisible = true;
                ButtonsOf(screen).Visibility = Visibility.Visible;
                screen.Visibility = screen == arriving || animate && screen == leaving ? Visibility.Visible : Visibility.Collapsed;
            }
            if (animate && leaving != arriving)
            {
                // The buttons stay in place and only change their text; the rest crosses.
                ButtonsOf(leaving).Visibility = Visibility.Hidden;
                BodyOf(leaving).IsHitTestVisible = false;
                var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(90));
                fade.Completed += (_, _) => { if (Get<Grid>(screens[(int)current]) != leaving) leaving.Visibility = Visibility.Collapsed; };
                BodyOf(leaving).BeginAnimation(UIElement.OpacityProperty, fade);

                var wait = TimeSpan.FromMilliseconds(70);
                var time = TimeSpan.FromMilliseconds(180);
                var slide = new TranslateTransform();
                BodyOf(arriving).RenderTransform = slide;
                BodyOf(arriving).BeginAnimation(UIElement.OpacityProperty, Hold(0, 1, wait, time));
                slide.BeginAnimation(TranslateTransform.XProperty, Hold(8, 0, wait, time));
            }
            palette.Light(page != ViewState.Canceled, animate);
            ShowNotices();
            UpdateResponsiveLayout();
            bool compact = Get<Viewbox>("MascotArea").Visibility != Visibility.Visible || Get<ColumnDefinition>("ArtColumn").Width.IsAbsolute;
            PlaceMascot(page == ViewState.Progress, animate && !compact);
            FocusPage();
            if (page == ViewState.Finish && launchAllowed && animate) Deliver();
        }

        private static DoubleAnimationUsingKeyFrames Hold(double from, double to, TimeSpan wait, TimeSpan time, IEasingFunction easing = null)
        {
            var frames = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
            frames.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            frames.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(wait)));
            frames.KeyFrames.Add(new EasingDoubleKeyFrame(to, KeyTime.FromTimeSpan(wait + time), easing ?? new CubicEase { EasingMode = EasingMode.EaseOut }));
            return frames;
        }

        // The keyboard always has a place on the new page. While installing it is the window itself, so a second
        // Enter on Install cannot land on Cancel.
        private void FocusPage()
        {
            if (!window.IsLoaded) return;
            string target = current switch
            {
                ViewState.Welcome => "WelcomeContinue", ViewState.Config => "ConfigInstall", ViewState.Permission => "PermissionStandard",
                ViewState.Finish => "FinishRestart", ViewState.Canceled => "CanceledRestart", _ => null
            };
            window.UpdateLayout();
            if (target is null) window.Focus(); else Get<Button>(target).Focus();
        }

        /// <summary>From 600 at (196, 392) to 142 at (250, 356), the centre of the ring. It moves whole, never stretched.</summary>
        private void PlaceMascot(bool inRing, bool animate)
        {
            double size = inRing ? 142.0 / 600 : 1;
            Glide(Get<ScaleTransform>("AreaScale"), ScaleTransform.ScaleXProperty, size, animate);
            Glide(Get<ScaleTransform>("AreaScale"), ScaleTransform.ScaleYProperty, size, animate);
            Glide(Get<TranslateTransform>("AreaMove"), TranslateTransform.XProperty, inRing ? 54 : 0, animate);
            Glide(Get<TranslateTransform>("AreaMove"), TranslateTransform.YProperty, inRing ? -36 : 0, animate);

            var host = Get<Border>("ProgressRingHost");
            var ring = Get<ScaleTransform>("RingScale");
            // The ring arrives when the mascot is almost there, and leaves before it grows again.
            var wait = TimeSpan.FromMilliseconds(inRing ? 260 : 0);
            var time = TimeSpan.FromMilliseconds(inRing ? 180 : 160);
            void Fade(UIElement element, double to)
            {
                double from = element.Opacity;
                element.BeginAnimation(UIElement.OpacityProperty, null);
                element.Opacity = to;
                if (animate && Math.Abs(from - to) > 0.001) element.BeginAnimation(UIElement.OpacityProperty, Hold(from, to, wait, time));
            }
            Fade(host, inRing ? 1 : 0);
            Fade(Get<UIElement>("RingPool"), inRing ? 0.20 : 0);
            Fade(Get<UIElement>("MascotPool"), inRing ? 0 : 0.26);
            foreach (var axis in new[] { ScaleTransform.ScaleXProperty, ScaleTransform.ScaleYProperty })
                ring.BeginAnimation(axis, animate && inRing ? Hold(120.0 / 112, 1, wait, time) : null);
        }

        private static void Glide(Animatable target, DependencyProperty property, double to, bool animate)
        {
            double from = (double)target.GetValue(property);
            target.SetValue(property, to);
            target.BeginAnimation(property, !animate || Math.Abs(from - to) < 0.0001 ? null
                : new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(420)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }, FillBehavior = FillBehavior.Stop });
        }

        /// <summary>A line of light on the edge, right under Open Scout: it is ready, and it is here.</summary>
        private void Deliver()
        {
            var light = Get<Grid>("DeliveryLight");
            var surface = Get<Grid>("AppSurface");
            var open = Get<Button>("FinishRestart");
            if (SystemParameters.HighContrast || !open.IsVisible) return;
            double middle = open.TransformToAncestor(surface).Transform(new Point(open.ActualWidth / 2, 0)).X;
            light.Margin = new Thickness(0, 0, surface.ActualWidth - middle - light.Width / 2, 0);
            var frames = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
            void Key(double value, double at) => frames.KeyFrames.Add(new LinearDoubleKeyFrame(value, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(at))));
            Key(0, 0); Key(1, 350); Key(1, 1300); Key(0, 2200);
            light.BeginAnimation(UIElement.OpacityProperty, frames);
        }
}
