using System;
using System.IO;
using System.Windows.Media;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media.Imaging;
using Scout.Core;
namespace Scout;
public partial class MainWindow
{
    ResourceDictionary? iconDictionary;
    void ApplyAppearance()
    {
        var resources=Application.Current.Resources;
        if(iconDictionary is not null)resources.MergedDictionaries.Remove(iconDictionary);
        foreach(var key in new[]{"BackIcon","LauncherIcon","ReloadIcon","CloseIcon","SettingsIcon","ExternalIcon"})resources.Remove(key);
        UiIcons.PreferMaterial=settings.IconPack=="Material Symbols";
        var pack=settings.IconPack=="Tabler" ? "Tabler" : "Lucide";
        iconDictionary=new(){Source=new Uri($"pack://application:,,,/Assets/Controls/{pack}.xaml")};resources.MergedDictionaries.Add(iconDictionary);
        void SetControl(System.Windows.Controls.Button button,string name)
        {
            button.SetResourceReference(System.Windows.Controls.ContentControl.ContentProperty,name+(UiIcons.PreferMaterial?"MaterialIcon":"Icon"));
            if(UiIcons.PreferMaterial)button.SetResourceReference(System.Windows.Controls.ContentControl.ContentTemplateProperty,"MaterialSymbolIconTemplate");
            else button.ClearValue(System.Windows.Controls.ContentControl.ContentTemplateProperty);
        }
        SetControl(CloseLauncher,"Close");SetControl(SettingsButton,"Settings");SetControl(DictateButton,"Mic");SetControl(PageBackButton,"Back");
        foreach(var item in results.Visible)item.RefreshVectorIcon();
        var shape="Scout";
        var color=new[]{"ShellCyan","ShellViolet","Cyan","Violet","Amber","Coral"}.Contains(settings.BrandColor)?settings.BrandColor:"Cyan";
        ApplyTheme();
        var asset=$"pack://application:,,,/Assets/Brand/{shape}-{color}";
        BrandMascot.SetColor(color);BrandMascot.Visibility=shape=="Scout"?Visibility.Visible:Visibility.Collapsed;BrandImage.Visibility=shape=="Scout"?Visibility.Collapsed:Visibility.Visible;BrandImage.Source=shape=="Scout"?BrandArt.Vector(color):new BitmapImage(new Uri(asset+".png"));
        var decoder=BitmapDecoder.Create(new Uri(asset+".ico"),BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
        var windowIcon=decoder.Frames.OrderByDescending(f=>f.PixelWidth).First();windowIcon.Freeze();
        Application.Current.Resources["BrandWindowIcon"]=windowIcon;
        foreach(Window window in Application.Current.Windows)window.Icon=windowIcon;Icon=windowIcon;
        using var stream=Application.GetResourceStream(new Uri(asset+".ico"))!.Stream;
        var replacement=new System.Drawing.Icon(stream);tray.Icon=replacement;var old=trayIcon;trayIcon=replacement;old.Dispose();
        UpdateShellIdentity(asset);
        // WPF finishes assigning its native icons after SourceInitialized.
        Dispatcher.BeginInvoke(new Action(()=>{if(!exiting)UpdateShellIdentity(asset);}),System.Windows.Threading.DispatcherPriority.Loaded);
    }
    async Task RefreshRunning()
    {
        ReleaseIdleModel();
        if(refreshingRunning || exiting || !IsVisible || systemResume.IsSuspended)return;refreshingRunning=true;
        try
        {
            var snapshot=await Task.Run(RunningApps.Snapshot);if(exiting)return;runningApps=snapshot;
            foreach(var item in Results.Items.OfType<ResultItem>().Where(i=>i.Hit.Kind==HitKinds.App))item.IsRunning=RunningApps.TryMatch(runningApps,ShortcutMetadata.CachedTarget(item.Hit.Path),out _);
        }
        finally{refreshingRunning=false;}
    }
}
