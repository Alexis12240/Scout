using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Scout.Setup;

internal static class UiChecks
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool SystemParametersInfo(uint action,uint number,nint value,uint notify);
    [STAThread]
    static int Main(string[] args)
    {
        // The machines of Actions come with the animations of Windows off, and people have them on. Never touched elsewhere.
        if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")=="true"){SystemParametersInfo(0x1043,0,1,0);Console.WriteLine("Windows animations: "+SystemParameters.ClientAreaAnimation);}
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        ScoutTheme.RefreshFromWindows();
        int checks=0;
        const BindingFlags Hidden=BindingFlags.Instance|BindingFlags.NonPublic;
        int capsules=0;
        void Save(Window window,string path)
        {
            window.UpdateLayout();LookAtButtons(window,Path.GetFileNameWithoutExtension(path));
            var picture=new RenderTargetBitmap((int)window.Width*2,(int)window.Height*2,192,192,PixelFormats.Pbgra32);picture.Render(window);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(picture));using var stream=File.Create(path);encoder.Save(stream);
        }
        // Every button of every drawing: a capsule whose ends are half of its height, or a corner of 9 in 32 for the medium ones
        // inside a card, with its words inside. The buttons of the window and the rows of the menu have corners of their own.
        void LookAtButtons(Window window,string name)
        {
            foreach(var button in Under(window).OfType<Button>().Where(b=>b.IsVisible&&b.ActualHeight>0))
            {
                if(new[]{"ChromeButton","ChromeCloseButton","MenuRow"}.Any(key=>button.Style==window.TryFindResource(key)))continue;
                bool medium=button.Style==window.TryFindResource("CardButton")||button.Style==window.TryFindResource("Quiet");double part=medium?9.0/32:0.5;
                var ends=Under(button).OfType<Capsule>().ToArray();
                string which=$"{name}: {button.Name} ({button.ActualWidth:0} x {button.ActualHeight:0})";
                if(ends.Length==0||ends.Any(end=>Math.Abs(end.CornerRadius.TopLeft-button.ActualHeight*part)>0.5||button.ActualWidth<button.ActualHeight))throw new Exception(which+(medium?" does not have the corner of a medium button":" is not a capsule"));
                foreach(var words in Under(button).OfType<TextBlock>())
                {
                    var place=words.TransformToAncestor(button).TransformBounds(new Rect(words.RenderSize));
                    if(place.Left<8||place.Right>button.ActualWidth-8||place.Top<0||place.Bottom>button.ActualHeight)throw new Exception(which+" does not hold its words");
                }
                capsules++;
            }
        }
        IEnumerable<DependencyObject> Under(DependencyObject root)
        {
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            {
                var child=VisualTreeHelper.GetChild(root,i);yield return child;
                foreach(var deeper in Under(child))yield return deeper;
            }
        }
        ScrollContentPresenter? Part(DependencyObject root)
        {
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            {
                var child=VisualTreeHelper.GetChild(root,i);
                if((child as ScrollContentPresenter??Part(child)) is {} found)return found;
            }
            return null;
        }
        // WCAG contrast between two opaque colours.
        double Contrast(Color a,Color b)
        {
            double Part(byte v){double c=v/255.0;return c<=0.03928?c/12.92:Math.Pow((c+0.055)/1.055,2.4);}
            double Light(Color c)=>0.2126*Part(c.R)+0.7152*Part(c.G)+0.0722*Part(c.B);
            double x=Light(a),y=Light(b);return (Math.Max(x,y)+0.05)/(Math.Min(x,y)+0.05);
        }
        Color Steady(object brush)=>((SolidColorBrush)brush).Color;
        // The colour takes a moment to change: turn the messages of the window until it arrives.
        void Settle(Func<bool> arrived)
        {
            var frame=new System.Windows.Threading.DispatcherFrame();var spent=System.Diagnostics.Stopwatch.StartNew();
            var clock=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(20)};
            clock.Tick+=(_,_)=>{if(arrived()||spent.ElapsedMilliseconds>3000){clock.Stop();frame.Continue=false;}};
            clock.Start();System.Windows.Threading.Dispatcher.PushFrame(frame);
        }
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
        foreach(double scale in new[]{1.0,1.25,1.5,2.25})
        {
            var window=Scout.Setup.Program.LoadWindow("ScoutInstaller.xaml");window.FontFamily=font;
            using var controller=new InstallerController(window,new SetupArguments(Path.Combine(output,"absent-payload.json"),Path.Combine(output,"not-installed")));
            T Get<T>(string name)where T:DependencyObject=>(T)window.FindName(name);
            Get<Button>("Language"+language).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Get<Button>("WelcomeContinue").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            // Simulated effective DIP area and Windows text enlargement. The
            // checks do not change desktop DPI, registry or user preferences.
            window.MinWidth=0;window.MinHeight=0;// The largest text is only text: the screen keeps its size.
            window.Width=1080/(scale>2?1:scale);window.Height=690/(scale>2?1:scale);
            window.WindowStartupLocation=WindowStartupLocation.Manual;window.Left=-10000;window.Top=-10000;window.ShowActivated=false;window.ShowInTaskbar=false;window.Show();
            var accessibility=new ScoutAccessibility(window);accessibility.Apply(scale);
            typeof(InstallerController).GetField("textScale",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(controller,scale);
            window.Measure(new Size(window.Width,window.Height));window.Arrange(new Rect(0,0,window.Width,window.Height));window.UpdateLayout();
            typeof(InstallerController).GetMethod("UpdateResponsiveLayout",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(controller,null);
            window.UpdateLayout();
            Get<Grid>("ConfigScreen").BeginAnimation(UIElement.OpacityProperty,null);
            var startup=Get<CheckBox>("StartWithWindows");bool previous=startup.IsChecked==true;startup.IsChecked=!previous;
            Check(startup.IsEnabled&&startup.IsChecked!=previous,$"{language} {scale:P0}: startup is editable even with an existing profile");
            foreach(var pair in new[]{("Violet","#FFB98AFF"),("Cyan","#FF46D9EE"),("Coral","#FFFF887E"),("Amber","#FFFFC05A")})
            {
                var choice=Get<RadioButton>("Color"+pair.Item1);choice.IsChecked=true;
                Settle(()=>Steady(window.Resources["Accent"]).ToString()==pair.Item2);
                Check(choice.IsEnabled&&Steady(window.Resources["Accent"]).ToString()==pair.Item2,$"{language} {scale:P0}: {pair.Item1} applies to the actual palette");
                Check(Contrast(Steady(window.Resources["Accent"]),Steady(window.Resources["AccentText"]))>=4.5,$"{language} {scale:P0}: the main button reads over {pair.Item1}");
            }
            Check(window.Icon is not null,$"{language} {scale:P0}: the installer window carries the mascot icon for the taskbar");
            Check(window.ToolTip is null,$"{language} {scale:P0}: the installer window does not show a scale tooltip");
            var stageText=Get<TextBlock>("StageText");
            Check(stageText.TextTrimming==TextTrimming.CharacterEllipsis,$"{language} {scale:P0}: a long stage trims instead of leaving the window");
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
                Check(bounds.Width>40&&bounds.Height>=44&&bounds.Top>=0&&bounds.Bottom<=window.Height+1&&bounds.Right<=window.Width+1,$"{language} {scale:P0}: {name} remains visible outside the scrollable content");
            }
            var hint=Get<TextBlock>("IndexHint");hint.BringIntoView();window.UpdateLayout();
            Check(hint.ActualWidth>100&&hint.ActualHeight>0,$"{language} {scale:P0}: NTFS explanation participates in wrapping layout");
            var show=typeof(InstallerController).GetMethod("Show",Hidden)!;
            void Page(string name)=>show.Invoke(controller,new[]{Enum.Parse(show.GetParameters()[0].ParameterType,name),(object)false});
            void Run(string name,params object[] args)=>typeof(InstallerController).GetMethod(name,Hidden)!.Invoke(controller,args.Length==0?null:args);
            void Shot(string name)=>Save(window,Path.Combine(output,$"setup-{name}-{language}-{scale*100:0}.png"));
            Rect Bounds(FrameworkElement element)=>element.TransformToAncestor(window).TransformBounds(new Rect(element.RenderSize));
            Get<RadioButton>("ColorViolet").IsChecked=true;
            // The row of buttons does not move between pages.
            Page("Welcome");window.UpdateLayout();Shot("1-welcome");
            var rows=new List<Rect>{Bounds(Get<Button>("WelcomeContinue"))};
            Get<Button>("LanguageButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Shot("1-welcome-language");
            Page("Config");window.UpdateLayout();Shot("2-config");rows.Add(Bounds(Get<Button>("ConfigInstall")));
            Page("Finish");window.UpdateLayout();Shot("4-finish");rows.Add(Bounds(Get<Button>("FinishRestart")));
            Check(rows.All(r=>Math.Abs(r.Right-rows[0].Right)<1&&Math.Abs(r.Bottom-rows[0].Bottom)<1),$"{language} {scale:P0}: the main button keeps its place on every page");
            Check(rows.All(r=>r.Height>=44),$"{language} {scale:P0}: main buttons are at least 44 tall");
            Check(new[]{"WelcomeContinue","ConfigInstall","FinishRestart","PermissionStandard","CanceledRestart"}.All(n=>Get<Button>(n).IsDefault)&&new[]{"WelcomeCancel","ConfigBack","FinishClose","PermissionQuit","CanceledClose"}.All(n=>Get<Button>(n).IsCancel)&&!Get<Button>("ProgressCancel").IsCancel,$"{language} {scale:P0}: Enter and Esc answer on every page, and Esc never cancels an installation under way");
            Check(new[]{"WelcomeContinue","WelcomeCancel","ColorCyan","StartWithWindows","LanguageButton","CloseButton"}.All(n=>Get<Control>(n).FocusVisualStyle is not null),$"{language} {scale:P0}: the keyboard focus has a ring");
            // The progress screen: one mascot, inside the ring, and its figure beside it.
            Page("Progress");
            var progressRing=(Scout.GlowRing)Get<Border>("ProgressRingHost").Child;
            Run("ShowUnmeasured",Scout.Core.UiStrings.SetupStageValidating,false);window.UpdateLayout();
            Check(progressRing.Turning&&Get<TextBlock>("PercentText").Visibility==Visibility.Collapsed,$"{language} {scale:P0}: without a measure an arc turns and no percentage is written");
            Shot("3-validating");
            typeof(InstallerController).GetField("percent",Hidden)!.SetValue(controller,67);
            Run("ShowPercent");progressRing.Show(0.67,false);
            Get<TextBlock>("StageText").Text=language=="Es"?"Verificando archivos":"Verifying files";Get<TextBlock>("ProgressDescription").Text=language=="Es"?"1226/2163 archivos · 433.6 MiB / 764.8 MiB":"1226/2163 files · 433.6 MiB / 764.8 MiB";
            window.UpdateLayout();
            // At rest: Continue and the colours leave the mascot in the middle of a gesture.
            var gestures=typeof(InstallerController).GetField("pose",Hidden)!.GetValue(controller)!;var moving=gestures.GetType().GetField("renderingSubscribed",Hidden)!;
            Settle(()=>moving.GetValue(gestures) is false);window.UpdateLayout();
            Rect ring=Bounds(progressRing),figure=Bounds(Get<TextBlock>("PercentText")),cancel=Bounds(Get<Button>("ProgressCancel")),stage=Bounds(stageText),mascot=Bounds(Get<Canvas>("MascotRig"));
            Check(!progressRing.Turning&&progressRing.Share==0.67&&ring.Width>100&&ring.Bottom<=window.Height&&figure.Left>=ring.Right-30&&figure.Right<=window.Width&&!figure.IntersectsWith(cancel)&&!stage.IntersectsWith(cancel),$"{language} {scale:P0}: the progress ring stands beside its figure and clear of Cancel");
            Check(ring.Contains(mascot)&&Math.Abs(ring.Left+ring.Width/2-mascot.Left-mascot.Width/2)<2&&Math.Abs(ring.Top+ring.Height/2-mascot.Top-mascot.Height/2)<2,$"{language} {scale:P0}: the only mascot is in the middle of the ring ({ring}; {mascot})");
            Shot("3-progress");
            Run("ShowUnmeasured",Scout.Core.UiStrings.SetupStageRollingBack,true);Shot("5-restoring");
            // Something pending: a card for each notice, with its way out in the panel.
            var notices=(List<SetupNotice>)typeof(InstallerController).GetField("configurationWarnings",Hidden)!.GetValue(controller)!;
            notices.Add(SetupNotice.Missing("WebView2",Scout.Core.UiStrings.SetupMissingWebView2,"https://developer.microsoft.com/microsoft-edge/webview2/"));
            notices.Add(SetupNotice.FromException(new SetupIntegrationException(Scout.Core.UiStrings.SetupKeyboardPendingCode,1223),Scout.Core.UiStrings.SetupKeyboardPrefix) with{Kind=SetupNoticeKind.Keyboard});
            Page("Permission");Shot("5-pending");
            string Words(DependencyObject root)=>root is TextBlock text?text.Text:string.Join(" ",LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>().Select(Words));
            Check(Get<StackPanel>("PermissionNotices").Children.Count==2&&!Words(Get<StackPanel>("PermissionNotices")).Contains("http"),$"{language} {scale:P0}: each pending item has its card, without web addresses written out");
            Run("ShowDetails");Shot("5-details");
            Check(Get<Grid>("DetailsLayer").Visibility==Visibility.Visible&&!Get<Grid>("PageHost").IsEnabled&&Bounds(Get<Button>("DetailsDone")).Bottom<=window.Height,$"{language} {scale:P0}: the details open inside the same window and hold the keyboard");
            Get<Button>("DetailsDone").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(Get<Grid>("DetailsLayer").Visibility==Visibility.Collapsed&&Get<Grid>("PageHost").IsEnabled,$"{language} {scale:P0}: closing the details gives the page back");
            notices.Clear();
            // The terms, the privacy and the licenses: one step from Install, without another page.
            Page("Config");window.UpdateLayout();
            var line=Get<TextBlock>("LegalLine");var legal=line.Inlines.OfType<System.Windows.Documents.Hyperlink>().ToArray();
            Check(legal.Length==3&&line.ActualHeight>0&&Bounds(line).Top>0&&Bounds(line).Bottom<=Bounds(Get<Button>("ConfigInstall")).Top,$"{language} {scale:P0}: the line that leads to the terms is in sight, over Install");
            Rect first=default;for(int i=0;i<legal.Length;i++)
            {
                legal[i].RaiseEvent(new RoutedEventArgs(System.Windows.Documents.Hyperlink.ClickEvent));window.UpdateLayout();Shot("8-legal-"+(i+1));
                Check(Get<Grid>("LegalLayer").Visibility==Visibility.Visible&&!Get<Grid>("PageHost").IsEnabled&&Get<RadioButton>("LegalTab"+i).IsChecked==true&&Get<StackPanel>("LegalList").Children.Count==Scout.LegalText.Pages[i].Parts.Length*2&&Bounds(Get<Button>("LegalDone")).Bottom<=window.Height,$"{language} {scale:P0}: link {i+1} opens its text in the same window");
                if(i==0)first=Bounds(Get<Border>("LegalPanel"));
                Check(Bounds(Get<Border>("LegalPanel"))==first,$"{language} {scale:P0}: the panel keeps its place and size on text {i+1}");
                Get<Button>("LegalDone").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(Get<Grid>("LegalLayer").Visibility==Visibility.Collapsed&&Get<Grid>("PageHost").IsEnabled,$"{language} {scale:P0}: closing text {i+1} gives the page back");
            }
            Run("ShowStopped",Scout.Core.UiStrings.SetupCanceledTitle,Scout.Core.ScoutLocalization.Text(Scout.Core.UiStrings.SetupCanceledDescription,language=="Es"?"es-MX":"en-US"),false);Page("Canceled");Shot("5-canceled");
            Check(Get<System.Windows.Shapes.Path>("FailedIcon").Visibility==Visibility.Collapsed,$"{language} {scale:P0}: a cancelled installation shows no warning");
            Run("ShowStopped",Scout.Core.UiStrings.SetupInstallFailedTitle,Scout.Core.ScoutLocalization.Text(Scout.Core.UiStrings.SetupExitScoutFirst,language=="Es"?"es-MX":"en-US"),true);Page("Canceled");Shot("5-failed");
            Check(Get<System.Windows.Shapes.Path>("FailedIcon").Visibility==Visibility.Visible&&Get<Button>("CanceledClose").IsVisible,$"{language} {scale:P0}: a failed installation says why and offers Close");
            Color Floor()=>((LinearGradientBrush)window.Resources["FloorBrush"]).GradientStops[^1].Color;
            var grey=Color.FromRgb(0x23,0x23,0x2B);Settle(()=>Floor()==grey);
            Check(Floor()==grey,$"{language} {scale:P0}: the floor loses its colour when it did not finish");
            if(scale==1.0&&language=="Es")
            {
                foreach(string name in new[]{"Cyan","Coral","Amber"}){Get<RadioButton>("Color"+name).IsChecked=true;typeof(InstallerController).GetMethod("SetPalette",Hidden)!.Invoke(controller,new object[]{name,false});Page("Config");Shot("6-config-"+name);Page("Finish");Shot("6-finish-"+name);}
                typeof(InstallerController).GetMethod("SetPalette",Hidden)!.Invoke(controller,new object[]{"Violet",false});Get<RadioButton>("ColorViolet").IsChecked=true;
                window.Width=720;window.Height=540;window.UpdateLayout();Page("Progress");typeof(InstallerController).GetField("percent",Hidden)!.SetValue(controller,67);Run("ShowPercent");progressRing.Show(0.67,false);
                Get<TextBlock>("StageText").Text="Verificando archivos";Get<TextBlock>("ProgressDescription").Text="1226/2163 archivos · 433.6 MiB / 764.8 MiB";Shot("7-small-progress");Page("Config");Shot("7-small-config");
                var cut=Part(Get<Grid>("ConfigScreen"));
                Check(cut is {OpacityMask:LinearGradientBrush},"what does not fit in a small installer window dissolves at the edge");
                Get<TextBlock>("InstallPathText").Text=@"C:\Una carpeta con un nombre bastante largo\Otra carpeta más adentro\Programas\Scout";Shot("7-small-long-path");
            }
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
            UninstallerController.Operation Done(string name)=>progress=>{ran=name;progress.Report(("fixture",1));return System.Threading.Tasks.Task.FromResult(new UninstallerController.Result("ok"));};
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
            string tongue=english?"En":"Es";
            void Shot(string name)=>Save(window,Path.Combine(output,$"uninstall-{name}-{tongue}.png"));
            void Call(string name,params object[] args)=>typeof(UninstallerController).GetMethod(name,Hidden)!.Invoke(panel,args.Length==0?null:args);
            Settle(()=>((LinearGradientBrush)window.Resources["FloorBrush"]).GradientStops[^1].Color==Color.FromRgb(0x23,0x23,0x2B));Shot("2-erase");
            Check(primary.Content is StackPanel{Children:[System.Windows.Shapes.Path,TextBlock]}&&System.Windows.Automation.AutomationProperties.GetName(primary)==((TextBlock)((StackPanel)primary.Content).Children[1]).Text,tongue+": the button that erases carries the bin and still says its name");
            Check(primary.Style==window.FindResource("Danger")&&!primary.IsDefault,tongue+": erasing is light red over a red veil and Enter does not trigger it");
            Get<RadioButton>("ChoiceUninstall").IsChecked=true;window.UpdateLayout();Shot("1-choose");
            Check(primary.Style==window.FindResource("Secondary")&&!primary.IsDefault,tongue+": uninstalling has no colour and Enter does not trigger it");
            Get<RadioButton>("ChoiceRepair").IsChecked=true;window.UpdateLayout();Shot("3-repair");
            Check(primary.Style==window.FindResource("Primary")&&primary.IsDefault,tongue+": repairing is the coloured button and answers to Enter");
            var ring=(Scout.GlowRing)Get<Border>("ProgressRingHost").Child;
            var show=typeof(UninstallerController).GetMethod("Show",Hidden)!;
            void Page(string name)
            {
                show.Invoke(panel,new[]{Enum.Parse(show.GetParameters()[0].ParameterType,name)});
                foreach(string moved in new[]{"ProgressPage","ResultPage","ChoicePage","ProgressRingHost","RingPool","MascotPool"})Get<UIElement>(moved).BeginAnimation(UIElement.OpacityProperty,null);
                foreach(var part in new[]{ScaleTransform.ScaleXProperty,ScaleTransform.ScaleYProperty})Get<ScaleTransform>("AreaScale").BeginAnimation(part,null);
                foreach(var part in new[]{TranslateTransform.XProperty,TranslateTransform.YProperty})Get<TranslateTransform>("AreaMove").BeginAnimation(part,null);
            }
            Get<TextBlock>("ProgressHeadline").Text=english?"Repairing Scout":"Reparando Scout";Get<TextBlock>("ProgressStage").Text=english?"Checking files":"Comprobando archivos";
            Page("Working");Call("SetProgress",0.48);ring.Show(0.48,false);Shot("4-progress");
            Check(ring.Share==0.48&&!ring.Turning,tongue+": repairing fills the ring with its real share");
            Call("ShowUnmeasured");Check(ring.Turning&&Get<TextBlock>("ProgressPercent").Visibility==Visibility.Collapsed,tongue+": uninstalling turns without inventing a percentage");
            Get<System.Windows.Shapes.Path>("ResultIcon").Visibility=Visibility.Collapsed;Get<TextBlock>("ResultHeadline").Text=english?"Scout was uninstalled":"Scout se desinstaló";Get<TextBlock>("ResultDetail").Text=english?"Your indexes, models and preferences were kept.":"Tus índices, modelos y preferencias se conservaron.";
            Page("Done");Shot("5-result");
            Page("Choose");
            foreach(double scale in new[]{1.5,2.25})
            {
                panel.ApplyTextScale(scale);Get<RadioButton>("ChoiceErase").IsChecked=true;window.UpdateLayout();Shot($"6-text-{scale*100:0}");
                foreach(string name in new[]{"SecondaryAction","PrimaryAction"})
                {
                    var button=Get<Button>(name);var place=button.TransformToAncestor(window).TransformBounds(new Rect(button.RenderSize));
                    Check(button.FontSize>15*scale-0.1&&place.Left>=0&&place.Top>=0&&place.Right<=window.Width+1&&place.Bottom<=window.Height+1,$"{tongue}: with Windows text at {scale:P0}, {name} grows and stays inside the uninstaller");
                }
            }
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

        Check(capsules>0,$"every button of the drawings is a capsule and holds its words, up to the text at 225 %: {capsules}");
        app.Shutdown();Console.WriteLine($"{checks} WPF layout/control checks passed; no installation or preference write. Renders: {output}");return 0;
    }
}
