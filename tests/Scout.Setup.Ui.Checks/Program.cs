using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Scout.Setup;

internal static class UiChecks
{
    [STAThread]
    static int Main(string[] args)
    {
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        ScoutTheme.RefreshFromWindows();
        int checks=0;
        void Check(bool value,string label){if(!value)throw new Exception(label);checks++;Console.WriteLine("PASS "+label);}
        string output=args.Length>0?Path.GetFullPath(args[0]):Path.Combine(Path.GetTempPath(),"Scout-Setup-Ui-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(output);
        string links=Path.Combine(output,"shortcut-fixture-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(links);
        string fixtureDestination=Path.Combine(output,"not-installed");
        WindowsIntegration.CreateShortcutAsync(fixtureDestination,false,links).GetAwaiter().GetResult();
        var linkBytes=File.ReadAllBytes(Path.Combine(links,"Scout.lnk"));
        WindowsIntegration.CreateShortcutAsync(fixtureDestination,true,links).GetAwaiter().GetResult();
        Check(Directory.GetFiles(links,"*.lnk").Length==1&&linkBytes.SequenceEqual(File.ReadAllBytes(Path.Combine(links,"Scout.lnk"))),"repair reuses equivalent existing desktop shortcut byte-for-byte");
        string foreign=Path.Combine(output,"foreign-shortcut-fixture-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(foreign);
        WindowsIntegration.CreateShortcutAsync(Path.Combine(output,"other-app"),false,foreign).GetAwaiter().GetResult();
        var foreignBytes=File.ReadAllBytes(Path.Combine(foreign,"Scout.lnk"));
        WindowsIntegration.CreateShortcutAsync(fixtureDestination,false,foreign).GetAwaiter().GetResult();
        WindowsIntegration.CreateShortcutAsync(fixtureDestination,false,foreign).GetAwaiter().GetResult();
        Check(Directory.GetFiles(foreign,"*.lnk").Length==2&&foreignBytes.SequenceEqual(File.ReadAllBytes(Path.Combine(foreign,"Scout.lnk"))),"repair preserves foreign link and reuses its previously created alternative");
        bool missingKeyboard=false;
        string missing=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","Scout-Keyboard-Fixture-"+Guid.NewGuid().ToString("N"));
        try{WindowsKeyboardComponent.PrepareAsync(missing).GetAwaiter().GetResult();}catch(SetupIntegrationException){missingKeyboard=true;}
        Check(missingKeyboard&&!Directory.Exists(missing),"incomplete Scout package reports missing keyboard integration before any UAC or filesystem mutation");
        bool profileRejected=false;
        try{WindowsKeyboardComponent.PrepareAsync(Path.GetDirectoryName(WindowsIntegration.SettingsPath)!).GetAwaiter().GetResult();}catch(SetupIntegrationException){profileRejected=true;}
        Check(profileRejected,"keyboard integration refuses to prepare from the personal data directory");
        Check(!WindowsKeyboardComponent.IsInstalledFor(missing),"WindowsKeyboardComponent.IsInstalledFor returns false cleanly when Scout.KeyBridge is not opted in");
        using var assets=new AssetLifetime();assets.Prepare();var font=assets.LoadScoutFont();
        foreach(string language in new[]{"Es","En"})
        foreach(double scale in new[]{1.0,1.25,1.5})
        {
            var window=Scout.Setup.Program.LoadWindow("ScoutInstaller.xaml");window.FontFamily=font;
            using var controller=new InstallerController(window,new SetupArguments(Path.Combine(output,"absent-payload.json"),Path.Combine(output,"not-installed")));
            T Get<T>(string name)where T:DependencyObject=>(T)window.FindName(name);
            Get<Button>("Language"+language).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Get<Button>("WelcomeContinue").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            // Simulated effective DIP area and Windows text enlargement. The
            // checks do not change desktop DPI, registry or user preferences.
            window.MinWidth=0;window.MinHeight=0;window.Width=1080/scale;window.Height=690/scale;
            window.WindowStartupLocation=WindowStartupLocation.Manual;window.Left=-10000;window.Top=-10000;window.ShowActivated=false;window.ShowInTaskbar=false;window.Show();
            var accessibility=new ScoutAccessibility(window);accessibility.Apply(scale);
            typeof(InstallerController).GetField("textScale",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(controller,scale);
            window.Measure(new Size(window.Width,window.Height));window.Arrange(new Rect(0,0,window.Width,window.Height));window.UpdateLayout();
            typeof(InstallerController).GetMethod("UpdateResponsiveLayout",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(controller,null);
            window.UpdateLayout();
            Get<Grid>("ConfigScreen").BeginAnimation(UIElement.OpacityProperty,null);
            var startup=Get<CheckBox>("StartWithWindows");bool previous=startup.IsChecked==true;startup.IsChecked=!previous;
            Check(startup.IsEnabled&&startup.IsChecked!=previous,$"{language} {scale:P0}: startup is editable even with an existing profile");
            foreach(var pair in new[]{("Violet","#FF793DF0"),("Cyan","#FF16B7D2"),("Coral","#FFF2737D"),("Amber","#FFDBA137")})
            {
                var choice=Get<RadioButton>("Color"+pair.Item1);choice.IsChecked=true;
                Check(choice.IsEnabled&&((SolidColorBrush)window.Resources["Accent"]).Color.ToString()==pair.Item2,$"{language} {scale:P0}: {pair.Item1} applies to the actual palette");
            }
            Check(window.Icon is not null,$"{language} {scale:P0}: the installer window carries the mascot icon for the taskbar");
            Check(window.ToolTip is null,$"{language} {scale:P0}: the installer window does not show a scale tooltip");
            var stageText=Get<TextBlock>("StageText");
            Check(stageText.TextTrimming==TextTrimming.CharacterEllipsis&&stageText.Margin.Right>=12,$"{language} {scale:P0}: StageText trims with margin before PercentText");
            if(language=="Es"&&scale==1.0&&SystemParameters.ClientAreaAnimation&&!SystemParameters.HighContrast)
            {
                var pose=typeof(InstallerController).GetField("pose",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(controller)!;
                pose.GetType().GetMethod("Start",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(pose,null);
                pose.GetType().GetMethod("InstallBegin",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(pose,null);
                pose.GetType().GetMethod("InstallFinished",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(pose,null);
                // Block 2 · Found B: the eyes look toward the result and return; the body never hops.
                double looked=0,hop=0;var eyes=(TranslateTransform)window.FindName("PoseEyes");var body=(TranslateTransform)window.FindName("PoseBob");
                for(int i=0;i<60;i++){System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(System.Windows.Threading.DispatcherPriority.Background,new Action(()=>{}));System.Threading.Thread.Sleep(15);looked=Math.Max(looked,eyes.X);hop=Math.Max(hop,Math.Abs(body.Y));}
                Check(looked>=3&&hop==0,"the installer mascot shares the approved reactions: a finished install glances at the result without a body hop");
                var applyMethod=pose.GetType().GetMethod("Apply",BindingFlags.Instance|BindingFlags.NonPublic)!;
                var normalEyes=(System.Windows.Shapes.Path)window.FindName("EyeShapes");
                var happyEyes=(System.Windows.Shapes.Path)window.FindName("HappyEyeShapes");
                applyMethod.Invoke(pose,new object[]{new Scout.Core.MascotPose(Happy:1)});
                Check(happyEyes.Visibility==Visibility.Visible&&happyEyes.Opacity==1&&normalEyes.Visibility==Visibility.Collapsed,"happy mascot pose switches to curved happy eye arcs");
                applyMethod.Invoke(pose,new object[]{Scout.Core.MascotPose.Neutral});
                Check(happyEyes.Visibility==Visibility.Collapsed&&normalEyes.Visibility==Visibility.Visible&&normalEyes.Opacity==1,"neutral mascot pose restores normal eyes");
                Check(Get<Button>("CloseButton").Style==window.FindResource("ChromeCloseButton"),"installer close button uses ChromeCloseButton style");
                // One owner per gesture: the older installer motion only blinks, so a choice,
                // Continue, progress or finish never plays twice on top of the shared model.
                var motion=typeof(InstallerController).GetField("motion",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(controller)!;
                void Call(string name,params object[] args)=>motion.GetType().GetMethod(name,BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(motion,args.Length==0?null:args);
                Call("AttendChoice");Call("CedeElPaso");Call("SetSearching",true);Call("InstallProgress",30);Call("InstallProgress",95);Call("Found");Call("SetSearching",false);
                var legacy=new System.Windows.Media.Animation.Animatable[]{(System.Windows.Media.Animation.Animatable)window.FindName("EyeGaze"),(System.Windows.Media.Animation.Animatable)window.FindName("BodyMove"),(System.Windows.Media.Animation.Animatable)window.FindName("BodyRotation")};
                Check(legacy.All(t=>!t.HasAnimatedProperties),"the installer's older motion no longer moves gaze, body or tilt on top of the shared reactions");
            }
            foreach(string name in new[]{"ConfigBack","ConfigInstall"})
            {
                var control=Get<Button>(name);var bounds=control.TransformToAncestor(window).TransformBounds(new Rect(control.RenderSize));
                Check(bounds.Width>40&&bounds.Height>=50&&bounds.Top>=0&&bounds.Bottom<=window.Height+1&&bounds.Right<=window.Width+1,$"{language} {scale:P0}: {name} remains visible outside the scrollable content");
            }
            var hint=Get<TextBlock>("IndexHint");hint.BringIntoView();window.UpdateLayout();
            Check(hint.ActualWidth>100&&hint.ActualHeight>0,$"{language} {scale:P0}: NTFS explanation participates in wrapping layout");
            var bitmap=new RenderTargetBitmap((int)window.Width,(int)window.Height,96,96,PixelFormats.Pbgra32);bitmap.Render(window);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using(var stream=File.Create(Path.Combine(output,$"setup-{language}-{scale*100:0}.png")))encoder.Save(stream);
            // The progress screen: the ring and its figure fit beside each other and stay clear of the button.
            var show=typeof(InstallerController).GetMethod("Show",BindingFlags.Instance|BindingFlags.NonPublic)!;
            show.Invoke(controller,new[]{Enum.Parse(show.GetParameters()[0].ParameterType,"Progress"),(object)false});
            typeof(InstallerController).GetField("percent",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(controller,67);
            typeof(InstallerController).GetMethod("ShowPercent",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(controller,null);
            var progressRing=(Scout.GlowRing)Get<Border>("ProgressRingHost").Child;progressRing.Show(0.67,false);
            window.UpdateLayout();
            Rect Bounds(FrameworkElement element)=>element.TransformToAncestor(window).TransformBounds(new Rect(element.RenderSize));
            Rect ring=Bounds(progressRing),figure=Bounds(Get<TextBlock>("PercentText")),cancel=Bounds(Get<Button>("ProgressCancel")),stage=Bounds(stageText);
            Check(progressRing.Share==0.67&&ring.Width>100&&ring.Bottom<=window.Height&&figure.Left>=ring.Right-20&&figure.Right<=window.Width&&!figure.IntersectsWith(cancel)&&!stage.IntersectsWith(cancel),$"{language} {scale:P0}: the progress ring stands beside its figure and clear of Cancel");
            var progressBitmap=new RenderTargetBitmap((int)window.Width,(int)window.Height,96,96,PixelFormats.Pbgra32);progressBitmap.Render(window);
            var progressEncoder=new PngBitmapEncoder();progressEncoder.Frames.Add(BitmapFrame.Create(progressBitmap));
            using(var stream=File.Create(Path.Combine(output,$"setup-progress-{language}-{scale*100:0}.png")))progressEncoder.Save(stream);
            window.Close();
        }
        // Start menu entry: Scout's own shortcut with its AppUserModelID; a targetless
        // entry is replaced, one the user pointed elsewhere is kept (temporary folders only).
        string start=Path.Combine(output,"start-menu-fixture");string installedFixture=Path.Combine(output,"installed-fixture");
        StartMenuShortcut.CreateAsync(installedFixture,false,start).GetAwaiter().GetResult();
        string startLink=Path.Combine(start,"Scout.lnk");
        Check(StartMenuShortcut.ReadTarget(startLink).Equals(Path.Combine(installedFixture,"Scout.exe"),StringComparison.OrdinalIgnoreCase)&&StartMenuShortcut.ReadAppUserModelId(startLink)=="Scout.Desktop","the installer writes a Start entry that targets Scout.exe and carries Scout's AppUserModelID");
        string foreignStart=Path.Combine(output,"start-foreign");Directory.CreateDirectory(foreignStart);
        WindowsIntegration.CreateShortcutAsync(Path.Combine(output,"other-app"),false,foreignStart).GetAwaiter().GetResult();
        StartMenuShortcut.CreateAsync(installedFixture,false,foreignStart).GetAwaiter().GetResult();
        Check(StartMenuShortcut.ReadTarget(Path.Combine(foreignStart,"Scout.lnk")).Contains("other-app",StringComparison.OrdinalIgnoreCase),"a Start entry the user pointed at another program is left untouched");
        string broken=Path.Combine(output,"start-broken");Directory.CreateDirectory(broken);
        {
            // Like the entry found on the user's PC: name and icon, no target.
            dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;dynamic lnk=shell.CreateShortcut(Path.Combine(broken,"Scout.lnk"));
            lnk.Description="Scout";lnk.Save();
        }
        Check(StartMenuShortcut.ReadTarget(Path.Combine(broken,"Scout.lnk")).Length==0,"fixture reproduces a targetless Start entry");
        StartMenuShortcut.CreateAsync(installedFixture,false,broken).GetAwaiter().GetResult();
        Check(StartMenuShortcut.ReadTarget(Path.Combine(broken,"Scout.lnk")).Equals(Path.Combine(installedFixture,"Scout.exe"),StringComparison.OrdinalIgnoreCase),"a targetless Start entry is replaced by Scout's real one");
        // Uninstall/repair panel: renders in both languages, erase needs explicit confirmation,
        // and the operations it runs are the ones passed in (fixtures here, nothing real).
        foreach(bool english in new[]{false,true})
        {
            var window=Scout.Setup.Program.LoadWindow("ScoutUninstaller.xaml");window.FontFamily=font;
            string? ran=null;
            UninstallerController.Operation Done(string name)=>progress=>{ran=name;progress.Report(("fixture",1));return System.Threading.Tasks.Task.FromResult("ok");};
            using var panel=new UninstallerController(window,english,Path.Combine(output,"not-installed"),Done("repair"),erase=>Done(erase?"erase":"uninstall"),()=>3L<<30);
            T Get<T>(string name)where T:DependencyObject=>(T)window.FindName(name);
            window.WindowStartupLocation=WindowStartupLocation.Manual;window.Left=-10000;window.Top=-10000;window.ShowActivated=false;window.ShowInTaskbar=false;window.Show();window.UpdateLayout();
            var primary=Get<Button>("PrimaryAction");
            Check(Get<RadioButton>("ChoiceUninstall").IsChecked==true&&primary.IsEnabled,(english?"En":"Es")+": uninstall panel defaults to keeping data and can continue");
            Get<RadioButton>("ChoiceErase").IsChecked=true;
            Check(!primary.IsEnabled&&Get<CheckBox>("EraseConfirm").Visibility==Visibility.Visible,(english?"En":"Es")+": erase stays disabled until its confirmation is ticked");
            Get<CheckBox>("EraseConfirm").IsChecked=true;
            Check(primary.IsEnabled,(english?"En":"Es")+": confirming enables uninstall and erase");
            Check(english?Get<TextBlock>("ChoiceHeadline").Text.StartsWith("What"):Get<TextBlock>("ChoiceHeadline").Text.StartsWith("¿Qué"),(english?"En":"Es")+": uninstall panel follows the app language");
            Check(Get<Button>("UninstallerClose").Style==window.FindResource("ChromeCloseButton"),(english?"En":"Es")+": uninstaller close button uses ChromeCloseButton style");
            var bitmap=new RenderTargetBitmap((int)window.Width,(int)window.Height,96,96,PixelFormats.Pbgra32);bitmap.Render(window);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using(var stream=File.Create(Path.Combine(output,english?"uninstall-En.png":"uninstall-Es.png")))encoder.Save(stream);
            window.Close();
        }
        string dataRoot=Path.Combine(output,"erase-fixture","Scout");Directory.CreateDirectory(Path.Combine(dataRoot,"models"));
        File.WriteAllText(Path.Combine(dataRoot,"index.sqlite"),"index");File.WriteAllText(Path.Combine(dataRoot,"models","m.gguf"),"model");
        string outside=Path.Combine(output,"erase-outside");Directory.CreateDirectory(outside);File.WriteAllText(Path.Combine(outside,"keep.txt"),"must survive");
        bool linked=false;try{Directory.CreateSymbolicLink(Path.Combine(dataRoot,"link-out"),outside);linked=true;}catch(IOException){}catch(UnauthorizedAccessException){}
        Check(ScoutDataEraser.Measure(dataRoot)==10,"data size counts only files inside the folder, never through links");
        bool refused=false;try{ScoutDataEraser.Erase(outside,dataRoot);}catch(UnauthorizedAccessException){refused=true;}
        Check(refused&&File.Exists(Path.Combine(outside,"keep.txt")),"erase refuses any folder other than Scout's own data folder");
        var left=ScoutDataEraser.Erase(dataRoot,dataRoot);
        Check(left.Count==0&&!Directory.Exists(dataRoot)&&File.Exists(Path.Combine(outside,"keep.txt")),"erase removes Scout's data folder"+(linked?" and removes a link without following it":" (link case skipped: no symlink privilege)"));

        // Direct executable launch without INSTALAR.cmd: resolves ./payload or ../payload.
        string directBase = Path.Combine(output, "direct-pkg");
        Directory.CreateDirectory(Path.Combine(directBase, "payload"));
        File.WriteAllText(Path.Combine(directBase, "payload", "scout-package.json"), "{}");
        Check(SetupArguments.ResolveDefaultPayload(directBase) == Path.Combine(directBase, "payload"), "SetupArguments finds payload beside Scout.Setup.exe");

        string splitBase = Path.Combine(output, "split-pkg");
        Directory.CreateDirectory(Path.Combine(splitBase, "setup"));
        Directory.CreateDirectory(Path.Combine(splitBase, "payload"));
        File.WriteAllText(Path.Combine(splitBase, "payload", "scout-package.json"), "{}");
        Check(SetupArguments.ResolveDefaultPayload(Path.Combine(splitBase, "setup")) == Path.Combine(splitBase, "payload"), "SetupArguments finds sibling ../payload when run directly from setup/ without INSTALAR.cmd");

        app.Shutdown();Console.WriteLine($"{checks} WPF layout/control checks passed; no installation or preference write. Renders: {output}");return 0;
    }
}
