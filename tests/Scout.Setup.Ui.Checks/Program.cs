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
        foreach(string language in new[]{"Es","En"})
        foreach(double scale in new[]{1.0,1.25,1.5})
        {
            var window=Scout.Setup.Program.LoadWindow("ScoutInstaller.xaml");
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
            if(language=="Es"&&scale==1.0&&SystemParameters.ClientAreaAnimation&&!SystemParameters.HighContrast)
            {
                var pose=typeof(InstallerController).GetField("pose",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(controller)!;
                pose.GetType().GetMethod("InstallBegin",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(pose,null);
                pose.GetType().GetMethod("InstallFinished",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(pose,null);
                double smiled=0;var smile=(UIElement)window.FindName("EyeSmile");
                for(int i=0;i<60&&smiled<0.3;i++){System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(System.Windows.Threading.DispatcherPriority.Background,new Action(()=>{}));System.Threading.Thread.Sleep(15);smiled=Math.Max(smiled,smile.Opacity);}
                Check(smiled>=0.3,"the installer mascot shares the app reaction model: a finished install makes it smile");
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
            window.Close();
        }
        app.Shutdown();Console.WriteLine($"{checks} WPF layout/control checks passed; no installation or preference write. Renders: {output}");return 0;
    }
}
