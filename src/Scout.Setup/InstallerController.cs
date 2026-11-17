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
    bool updateStarted;

    internal InstallerController(Window win, SetupArguments arguments)
    {
        window = win;
        options = arguments;
        motion = new(Get<ScaleTransform>("EyeBlink"), Get<TranslateTransform>("EyeGaze"), Get<RotateTransform>("BodyRotation"), Get<TranslateTransform>("BodyMove"));
        pose = new(window, Get<Canvas>("MascotRig"), Get<ScaleTransform>("PoseScale"), Get<RotateTransform>("PoseTilt"), Get<TranslateTransform>("PoseBob"), Get<ScaleTransform>("PoseEyeHeight"), Get<TranslateTransform>("PoseEyes"), Get<ShapePath>("EyeShapes"), Get<ShapePath>("EyeSmile"));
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
            UpdateScaleStatus();
            themeTimer.Start();
            motion.StartIdle();
            motion.Blink();
            pose.Start();
        };
        window.SizeChanged += (_, _) => { UpdateResponsiveLayout(); UpdateProgressWidth(); };
        Get<Grid>("AppSurface").SizeChanged += (_, _) => { UpdateResponsiveLayout(); UpdateProgressWidth(); };
        window.StateChanged += (_, _) => UpdateResponsiveLayout();
        window.Closing += OnClosing;

        // Load existing settings off the UI thread so startup never blocks on disk I/O.
        _ = LoadExistingPreferencesAsync();
        // Update mode: the user already chose "Restart and update" in Scout. Keep the
        // saved preferences, install straight away and reopen Scout when it finishes.
        if (options.Update) window.ContentRendered += async (_, _) =>
        {
            if (updateStarted || running) return;
            updateStarted = true;
            await LoadExistingPreferencesAsync();
            // Scout drains its work before exiting (up to about a minute); wait for the
            // installation to be released instead of failing as "in use".
            var host = new WindowsInstallationHost();
            for (int i = 0; i < 120 && await host.IsInstallationInUseAsync(options.Destination, CancellationToken.None); i++)
                await Task.Delay(1000);
            operation = InstallAsync();
        };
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
                    UpdateScaleStatus();
                }
            }
        }
        finally
        {
            Volatile.Write(ref themePollInFlight, 0);
        }
    }
    T Get<T>(string name)where T:DependencyObject=>window.FindName(name) as T??throw new InvalidOperationException("Falta el control WPF: "+name);
    string Tr(string es,string en)=>english?en:es;
    void Text(string name,string es,string en)=>Get<TextBlock>(name).Text=Tr(es,en);
    void Content(string name,string es,string en)=>Get<Button>(name).Content=Tr(es,en);
    void Click(string name,Action action)=>Get<Button>(name).Click+=(_,_)=>action();
    void Wire()
    {
        Click("WelcomeContinue",()=>{motion.CedeElPaso();Show(ViewState.Config,true);});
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
                    motion.AttendChoice();
                    pose.Selection();
                }
            };
        }
        Get<TextBox>("InstallPathText").TextChanged+=(_,_)=>{if(!running)pose.Typing();};
        Click("ChangePathButton",()=>{var dialog=new Microsoft.Win32.OpenFolderDialog{Title=Tr("Elige una carpeta dedicada a Scout dentro de tu perfil de usuario.","Choose a dedicated Scout folder in your user profile."),InitialDirectory=Get<TextBox>("InstallPathText").Text,Multiselect=false};if(dialog.ShowDialog(window)==true)Get<TextBox>("InstallPathText").Text=dialog.FolderName;});
    }
    void SetLanguage()
    {
        Get<CheckBox>("StartWithWindows").ToolTip=Tr("Se guardará tu elección; puedes cambiarla después desde Ajustes.","Your choice will be saved; you can change it later in Settings.");
        Text("InstallerLabel","Instalador","Installer");Text("WelcomeTitle","Bienvenido a\nScout","Welcome to\nScout");
        Text("WelcomeSubtitle","Tu búsqueda, a un instante de distancia.","Your search, just a moment away.");Text("WelcomeContinueText","Continuar","Continue");Content("WelcomeCancel","Cancelar","Cancel");
        Text("ConfigTitle","Personaliza Scout","Personalize Scout");Text("ConfigSubtitle","Vamos a dejar todo listo para ti.","Let's get everything ready.");
        Text("PathCaption","Ubicación por usuario","User installation location");Content("ChangePathButton","Cambiar","Change");Text("ColorCaption","Elige tu color","Choose your color");
        Text("ColorHint","Se guardarán el color y el inicio elegidos. Tus demás ajustes se conservan.","Your color and startup choices will be saved. Other settings are preserved.");
        Get<CheckBox>("CreateShortcut").Content=new TextBlock{Text=Tr("Crear acceso directo en el escritorio","Create a desktop shortcut"),TextWrapping=TextWrapping.Wrap};
        Get<CheckBox>("StartWithWindows").Content=new TextBlock{Text=Tr("Iniciar Scout con Windows","Start Scout with Windows"),TextWrapping=TextWrapping.Wrap};
        Text("IndexTitle","Núcleo NTFS integrado","Integrated NTFS component");Text("IndexHint","Windows solicitará autorización. Elegirás tus carpetas desde Scout.","Windows authorization is required. Choose your search folders in Scout.");
        Content("ConfigBack","Atrás","Back");Content("ConfigInstall","Instalar","Install");Text("ProgressTitle","Instalando Scout","Installing Scout");Content("ProgressCancel","Cancelar","Cancel");
        Text("PermissionTitle","Scout instalado;\nintegración pendiente","Scout installed;\nintegration pending");Text("PermissionDescription","Los archivos de Scout están verificados. Falta preparar o comprobar su integración con Windows.","Scout files are verified. Windows integration still needs to be prepared or checked.");
        Text("PermissionFact1","• Tu índice y tus preferencias se conservan","• Your index and preferences are preserved");Text("PermissionFact2","• Completa la autorización desde Scout cuando estés listo","• Complete authorization from Scout when ready");
        Content("PermissionDetails","Ver detalles","Details");Content("PermissionQuit","Salir","Exit");Content("PermissionRetry","Reintentar","Retry");Content("PermissionStandard","Continuar","Continue");
        Text("FinishTitle","Scout está instalado","Scout is installed");Content("FinishRestart","Abrir Scout","Open Scout");Content("FinishClose","Cerrar","Close");Content("CanceledRestart","Volver a intentar","Try again");
        Text("LanguageText","Español (México)","English (US)");Get<System.Windows.Shapes.Ellipse>("LanguageDotEs").Visibility=english?Visibility.Collapsed:Visibility.Visible;Get<System.Windows.Shapes.Ellipse>("LanguageDotEn").Visibility=english?Visibility.Visible:Visibility.Collapsed;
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
            Text("StageText", "Validando el paquete", "Validating package");

            string manifestPath = options.ManifestPath;
            bool isEnglish = english;
            var manifest = await Task.Run(() =>
            {
                if (!File.Exists(manifestPath))
                {
                    throw new FileNotFoundException(isEnglish
                        ? "The real payload manifest is missing. Use --payload with a prepared Scout package."
                        : "Falta el manifiesto del paquete real. Usa --payload con la carpeta preparada de Scout.");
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
            catch(Exception error){configurationWarnings.Add(SetupNotice.FromException(error,"Desinstalación en Windows pendiente: ","Windows uninstall registration pending: "));}
            if(result.CleanupDeferred)configurationWarnings.Add(new("La versión está verificada; queda pendiente retirar el respaldo de la transacción anterior.","The version is verified; removing the previous transaction backup remains pending."));
            if(closeRequested||cancellation.IsCancellationRequested){configurationWarnings.Add(new("La configuración adicional sigue pendiente.","Additional configuration remains pending."));Show(ViewState.Permission,true);return;}
            Get<Button>("ProgressCancel").IsEnabled=false;
            Text("StageText","Configurando integración con Windows","Configuring Windows integration");
            var requirements = await Task.Run(() => WindowsIntegration.Requirements(destination));
            configurationWarnings.AddRange(requirements);
            launchAllowed=!requirements.Any(r=>r.BlocksLaunch);
            if(launchAllowed)await PrepareNtfsAsync();
            try{await WindowsIntegration.ConfigureAsync(destination,color,Get<CheckBox>("CreateShortcut").IsChecked==true,Get<CheckBox>("StartWithWindows").IsChecked==true,ntfsAttempted,english?"en-US":"es-MX",languageChosenByUser);}
            catch(Exception error){configurationWarnings.Add(SetupNotice.FromException(error,"Integración de Windows pendiente: ","Windows integration pending: "));}
            percent=100;UpdateProgressWidth(true);Get<TextBlock>("PercentText").Text="100%";pose.InstallFinished();
            Show(ntfsPrepared&&keyboardPrepared?ViewState.Finish:ViewState.Permission,true);
            if(options.Update&&installed&&launchAllowed)LaunchScout();
        }
        catch(OperationCanceledException)
        {
            pose.InstallCancelled();
            Text("CancelTitle","Instalación cancelada","Installation canceled");Text("CancelDescription","La operación se detuvo. Se conserva la instalación anterior; los datos personales no se modificaron.","The operation stopped. The previous installation and personal data were preserved.");Show(ViewState.Canceled,true);
        }
        catch(Exception error)
        {
            pose.InstallFailed();
            Text("CancelTitle",installed?"Scout instalado; configuración pendiente":"No se completó la instalación",installed?"Scout installed; configuration pending":"Installation did not complete");
            Get<TextBlock>("CancelDescription").Text=SetupNotice.FromException(error).Text(english)+"\n\n"+Tr("No se borraron índices ni modelos. Si una operación anterior quedó pendiente, el motor la revisará al reintentar.","Indexes and models were not deleted. Pending transactions are checked before retrying.");Show(ViewState.Canceled,true);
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
            InstallationPhase.Validating=>Tr("Validando el paquete","Validating package"),InstallationPhase.Copying=>Tr("Copiando archivos","Copying files"),
            InstallationPhase.Verifying=>Tr("Verificando SHA-256","Verifying SHA-256"),InstallationPhase.Committing=>Tr("Activando archivos verificados","Activating verified files"),
            InstallationPhase.RollingBack=>Tr("Restaurando la instalación anterior","Restoring previous installation"),InstallationPhase.Recovering=>Tr("Recuperando una operación interrumpida","Recovering interrupted operation"),_=>Tr("Archivos verificados","Files verified")};
        Get<TextBlock>("StageText").Text=stage;Get<TextBlock>("ProgressDescription").Text=$"{progress.CompletedFiles}/{progress.TotalFiles} "+Tr("archivos · ","files · ")+FormatBytes(progress.CompletedBytes)+" / "+FormatBytes(progress.TotalBytes);
        motion.InstallProgress(percent);
    }
    static string FormatBytes(long bytes)=>bytes>=1048576?(bytes/1048576d).ToString("F1",CultureInfo.CurrentCulture)+" MiB":(bytes/1024d).ToString("F1",CultureInfo.CurrentCulture)+" KiB";
    async Task PrepareNtfsAsync()
    {
        Text("StageText","Preparando la integración de Scout","Preparing Scout integration");
        try{keyboardPrepared=await WindowsKeyboardComponent.PrepareAsync(destination);}
        catch(Exception error){keyboardPrepared=false;configurationWarnings.Add(SetupNotice.FromException(error,"Teclado: ","Keyboard: "));}
        Text("StageText","Preparando el núcleo NTFS","Preparing NTFS component");
        Text("ProgressDescription","Los archivos están verificados. Windows solicitará autorización para el componente NTFS.","Files are verified. Windows will request authorization for the NTFS component.");
        try{ntfsPrepared=await WindowsIntegration.PrepareNtfsAsync(destination);}
        catch(Exception error){ntfsPrepared=false;configurationWarnings.Add(SetupNotice.FromException(error,"NTFS: ","NTFS: "));}
        finally{ntfsAttempted|=WindowsIntegration.NtfsAuthorizationAttempted;}
    }
    async Task RetryNtfsAsync()
    {
        if(running||!installed)return;running=true;
        try{Show(ViewState.Progress,true);Get<Button>("ProgressCancel").IsEnabled=false;await PrepareNtfsAsync();Show(ntfsPrepared&&keyboardPrepared?ViewState.Finish:ViewState.Permission,true);}
        finally{running=false;Get<Button>("ProgressCancel").IsEnabled=true;if(closeRequested)window.Close();}
    }
    void CancelOperation(){if(running){cancellation?.Cancel();Text("StageText","Cancelando · conservando el progreso confirmado","Cancelling · preserving committed progress");}else window.Close();}
    void OnClosing(object sender,CancelEventArgs args)
    {
        if(running){args.Cancel=true;closeRequested=true;cancellation?.Cancel();Text("StageText","Esperando que termine la operación en curso","Waiting for the active operation to finish");return;}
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
        var details=new Window{Owner=window,Title=Tr("Scout — Preparación","Scout — Preparation"),Width=640,Height=420,MinWidth=360,MinHeight=280,WindowStartupLocation=WindowStartupLocation.CenterOwner,FontFamily=window.FontFamily,Background=(Brush)Application.Current.Resources["WindowSurface"]};
        var panel=new StackPanel{Margin=new Thickness(24)};
        panel.Children.Add(new TextBlock{Text=Tr("Scout ya está instalado y sus archivos están verificados. El núcleo NTFS requiere autorización de Windows. No se elevó esta interfaz ni se borraron datos.","Scout files are installed and verified. The NTFS component needs Windows authorization. This interface was not elevated and no user data was deleted."),TextWrapping=TextWrapping.Wrap,Foreground=(Brush)Application.Current.Resources["BodyBrush"],FontSize=15});
        if(configurationWarnings.Count>0)panel.Children.Add(new TextBlock{Text=ConfigurationWarning,TextWrapping=TextWrapping.Wrap,Foreground=(Brush)Application.Current.Resources["BodyBrush"],Margin=new Thickness(0,16,0,16)});
        foreach(var item in new[]{(".NET 10 Desktop Runtime","https://dotnet.microsoft.com/download/dotnet/10.0"),("Microsoft Edge WebView2","https://developer.microsoft.com/microsoft-edge/webview2/")})
        {
            var button=new Button{Content=Tr("Abrir sitio oficial: ","Open official website: ")+item.Item1,Margin=new Thickness(0,8,0,0),Padding=new Thickness(12,8,12,8)};
            string url=item.Item2;button.Click+=(_,_)=>{try{Process.Start(new ProcessStartInfo(url){UseShellExecute=true});}catch(Exception error){MessageBox.Show(error.Message,"Scout");}};panel.Children.Add(button);
        }
        details.Content=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};details.SourceInitialized+=(_,_)=>WindowAppearance.RequestRoundedCorners(details);details.ShowDialog();
    }
    void SetFinishDescription()=>Get<TextBlock>("FinishDescription").Text=Tr("Archivos instalados y verificados. Tus índices y modelos se conservan.\n","Files installed and verified. Your indexes and models are preserved.\n")+
        (ntfsPrepared?Tr("Componente NTFS preparado; Scout comprobará el journal de tus carpetas al abrir.","NTFS component prepared; Scout checks your folders' journal access on launch."):Tr("Preparación NTFS pendiente; puedes completarla desde Scout.","NTFS preparation is pending; complete it from Scout."))+(!keyboardPrepared?Tr("\nIntegración de teclado pendiente.","\nKeyboard integration pending."):"")+(configurationWarnings.Count>0?"\n"+ConfigurationWarning:"");
    static Brush BrushOf(string hex)=>(Brush)new BrushConverter().ConvertFromString(hex);
    internal static void AnimateBlink(ScaleTransform target)
    {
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
            window.Resources["Accent"] = BrushOf(shades[3]);
            window.Resources["Mark"] = BrushOf(shades[4]);
        }

        private void UpdateScaleStatus()
        {
            window.ToolTip = Tr("Texto de Windows: ", "Windows text size: ") + Math.Round(textScale*100)+"%";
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
            Get<Button>("MaximizeButton").ToolTip = maximized ? Tr("Restaurar", "Restore") : Tr("Maximizar", "Maximize");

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
            if (page == ViewState.Finish) { motion.Found(); SetFinishDescription(); }
        }


}
