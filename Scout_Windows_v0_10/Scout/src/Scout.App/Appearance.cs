using System;
using System.IO;
using System.Windows.Media;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media.Imaging;
namespace Scout;
public partial class MainWindow
{
    ResourceDictionary? iconDictionary;
    void ApplyAppearance()
    {
        var resources=Application.Current.Resources;
        if(iconDictionary is not null)resources.MergedDictionaries.Remove(iconDictionary);
        foreach(var key in new[]{"BackIcon","LauncherIcon","ReloadIcon","CloseIcon","SettingsIcon","ExternalIcon"})resources.Remove(key);
        var pack=settings.IconPack=="Tabler" ? "Tabler" : "Lucide";
        iconDictionary=new(){Source=new Uri($"pack://application:,,,/Assets/Controls/{pack}.xaml")};resources.MergedDictionaries.Add(iconDictionary);
        var shape=new[]{"Scout","Duo","Orbita","Nodo","Radar","Destello"}.Contains(settings.BrandShape)?settings.BrandShape:"Scout";
        var color=new[]{"ShellCyan","ShellViolet","Cyan","Violet","Amber","Coral"}.Contains(settings.BrandColor)?settings.BrandColor:"Cyan";
        var asset=$"pack://application:,,,/Assets/Brand/{shape}-{color}";
        BrandMascot.SetColor(color);BrandMascot.Visibility=shape=="Scout"?Visibility.Visible:Visibility.Collapsed;BrandImage.Visibility=shape=="Scout"?Visibility.Collapsed:Visibility.Visible;BrandImage.Source=shape=="Scout"?BrandArt.Vector(color):new BitmapImage(new Uri(asset+".png"));
        var decoder=BitmapDecoder.Create(new Uri(asset+".ico"),BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
        var windowIcon=decoder.Frames.OrderByDescending(f=>f.PixelWidth).First();windowIcon.Freeze();
        Application.Current.Resources["BrandWindowIcon"]=windowIcon;
        foreach(Window window in Application.Current.Windows)window.Icon=windowIcon;Icon=windowIcon;
        using var stream=Application.GetResourceStream(new Uri(asset+".ico"))!.Stream;
        var replacement=new System.Drawing.Icon(stream);tray.Icon=replacement;var old=trayIcon;trayIcon=replacement;old.Dispose();
        UpdateShellIdentity(asset);
    }
    async Task RefreshRunning()
    {
        ReleaseIdleModel();
        if(refreshingRunning || exiting || !IsVisible)return;refreshingRunning=true;
        try
        {
            var snapshot=await Task.Run(RunningApps.Snapshot);if(exiting)return;runningApps=snapshot;
            foreach(var item in Results.Items.OfType<ResultItem>().Where(i=>i.Hit.Kind=="App"))item.IsRunning=runningApps.ContainsKey(ShortcutMetadata.CachedTarget(item.Hit.Path));
        }
        finally{refreshingRunning=false;}
    }
    async Task ChooseIcon(ResultItem item)
    {
        var picker=new Microsoft.Win32.OpenFileDialog{Title="Elegir icono de "+item.Title,Filter="Iconos e imágenes|*.ico;*.png"};
        if(picker.ShowDialog(this)!=true)return;
        try
        {
            if(new FileInfo(picker.FileName).Length>8*1024*1024)throw new InvalidOperationException("Elige una imagen menor de 8 MB.");
            if(FileIcons.Custom(picker.FileName) is null)throw new InvalidOperationException("No se pudo leer esa imagen.");
            var directory=Path.Combine(Scout.Core.ScoutSettings.DataDirectory,"icons");Directory.CreateDirectory(directory);
            var name=Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(item.Hit.Path)));
            var path=Path.Combine(directory,name+Path.GetExtension(picker.FileName).ToLowerInvariant());File.Copy(picker.FileName,path,true);
            settings.IconOverrides[item.Hit.Path]=path;settings.Save();await RefreshResults();
        }
        catch(Exception ex){Notify(ex.Message);}
    }
}
