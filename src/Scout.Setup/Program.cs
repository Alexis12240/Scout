using System;
using System.IO;
using System.Reflection;
using System.Windows;

namespace Scout.Setup;

internal sealed record SetupArguments(string ManifestPath,string Destination,bool Update=false,bool StayClosed=false)
{
    internal static string ResolveDefaultPayload(string baseDirectory)
    {
        string direct = Path.Combine(baseDirectory, "payload");
        if (File.Exists(Path.Combine(direct, "scout-package.json")))
        {
            return direct;
        }

        string sibling = Path.GetFullPath(Path.Combine(baseDirectory, "..", "payload"));
        if (File.Exists(Path.Combine(sibling, "scout-package.json")))
        {
            return sibling;
        }

        return direct;
    }

    internal static SetupArguments Parse(string[] args)
    {
        string payload = ResolveDefaultPayload(AppContext.BaseDirectory), destination = null; bool update = false, stayClosed = false;
        for(int i=0;i<args.Length;i++)
        {
            // --update: started by Scout's updater after it downloaded and verified this
            // package; installs with the existing preferences and reopens Scout.
            if(args[i]=="--update"){update=true;continue;}
            // The user chose to install it when Scout closed, so it stays closed.
            if(args[i]=="--stay-closed"){stayClosed=true;continue;}
            if(args[i] is not ("--payload" or "--destination")||i+1>=args.Length)throw new ArgumentException("Uso: Scout.Setup.exe [--payload carpeta-o-scout-package.json] [--destination carpeta]");
            string name=args[i++];if(name=="--payload")payload=args[i];else destination=args[i];
        }
        string full=Path.GetFullPath(payload);
        string manifest=Directory.Exists(full)?Path.Combine(full,"scout-package.json"):full;
        if(destination is null)
        {
            destination=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","Scout");
            // Keep one product destination. A legacy/unmanaged directory must be
            // reviewed explicitly; never silently create a second Scout installation.
        }
        return new(manifest,Path.GetFullPath(destination),update,stayClosed);
    }
}

internal static class Program
{
    static bool brandLoaded;
    [STAThread]
    static int Main(string[] args)
    {
        AssetLifetime assets=null;
        try
        {
            if(args.Length==2&&args[0]=="--prepare-keyboard")return WindowsKeyboardComponent.PrepareAsync(args[1]).GetAwaiter().GetResult()?0:1223;
            if(args.Length>0&&args[0]=="--uninstall")return WindowsUninstaller.Run(args);
            var options=SetupArguments.Parse(args);
            assets=new AssetLifetime();assets.Prepare();
            var app=new Application{ShutdownMode=ShutdownMode.OnMainWindowClose};
            ScoutTheme.RefreshFromWindows();
            var window=LoadWindow("ScoutInstaller.xaml");
            var area=SystemParameters.WorkArea;
            window.Width=Math.Min(1080,Math.Max(320,area.Width-48));window.Height=Math.Min(690,Math.Max(280,area.Height-48));
            window.MinWidth=Math.Min(720,window.Width);window.MinHeight=Math.Min(440,window.Height);
            window.FontFamily=assets.LoadScoutFont();
            using var controller=new InstallerController(window,options);
            app.Run(window);return 0;
        }
        catch(Exception error)
        {
            string lang=Scout.Core.ScoutLocalization.SystemLanguage();
            MessageBox.Show(Scout.Core.ScoutLocalization.Text(Scout.Core.UiStrings.SetupStartupErrorPrefix,lang)+error.Message,Scout.Core.ScoutLocalization.Text(Scout.Core.UiStrings.SetupInstallerWindowTitle,lang),MessageBoxButton.OK,MessageBoxImage.Error);return 1;
        }
        finally
        {
            try{assets?.Dispose();}
            catch(Exception error)
            {
                string lang=Scout.Core.ScoutLocalization.SystemLanguage();
                MessageBox.Show(Scout.Core.ScoutLocalization.Text(Scout.Core.UiStrings.SetupCleanupFontsFailed,lang)+error.Message,Scout.Core.ScoutLocalization.Text(Scout.Core.UiStrings.SetupCleanupPendingTitle,lang),MessageBoxButton.OK,MessageBoxImage.Warning);
            }
        }
    }
    internal static Window LoadWindow(string name)
    {
        if(!brandLoaded)
        {
            foreach(string shared in new[]{"ScoutBrand.xaml","SetupStyles.xaml"})
            {
                using var file=OpenResource(shared);
                Application.Current.Resources.MergedDictionaries.Add((ResourceDictionary)System.Windows.Markup.XamlReader.Load(file));
            }
            brandLoaded=true;
        }
        using var stream=OpenResource(name);var window=(Window)System.Windows.Markup.XamlReader.Load(stream);
        window.SourceInitialized+=(_,_)=>WindowAppearance.RequestRoundedCorners(window);return window;
    }
    internal static Stream OpenResource(string file)
    {
        foreach(string name in Assembly.GetExecutingAssembly().GetManifestResourceNames())
            if(name.Equals(file,StringComparison.OrdinalIgnoreCase)||name.EndsWith("."+file,StringComparison.OrdinalIgnoreCase))return Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
        throw new FileNotFoundException("No está empaquetado el recurso "+file);
    }
}
