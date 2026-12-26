using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Scout.Core;

internal static partial class Program
{
    static async Task RunIncidentUiChecks(Scout.MainWindow window,string root)
    {
        foreach(string target in new[]{@"C:\Fixture\MATLAB.exe",@"C:\Fixture\App.lnk","https://example.com","shell:AppsFolder\\Fixture!App"})
        {
            var start=Scout.Launcher.OpenInfo(target);
            Check(start.FileName==target&&start.WorkingDirectory==Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)&&start.ArgumentList.Count==0,
                "external launch preserves target without inheriting Scout installation directory: "+target);
        }
        var query=(TextBox)Get(window,"QueryBox")!;
        var settings=(ScoutSettings)Get(window,"settings")!;
        var timer=(DispatcherTimer)Get(window,"searchTimer")!;
        async Task Search(string text)
        {
            query.Text=text;timer.Stop();
            await ((Task)Call(window,"RefreshResults",false)!).WaitAsync(TimeSpan.FromSeconds(20));
        }
        foreach(string text in new[]{"lupa","magnifier","magnify.exe","device manager","devmgmt.msc"})
        {
            await Search(text);
            var expected=text.Contains("device")||text.Contains("devmgmt")?"cmd:device-manager":"cmd:magnifier";
            Check(Hits(window).First(h=>h.Kind=="Sistema").Path==expected,"UI resolves local tool without semantic runtime: "+text);
            Check(((FrameworkElement)Get(window,"EmptyState")!).Visibility==Visibility.Collapsed,"local command is not hidden by empty-state hint");
        }
        Set(window,"indexingBusy",true);Set(window,"indexPhase","Comprobando cambios · 77.7% · 304 errores");
        await Search("zzincidente_sin_coincidencia_9f2aa11");
        Check(Hits(window).Any(h=>h.Kind=="Web"),"empty local query preserves web action");
        Check(((FrameworkElement)Get(window,"EmptyState")!).Visibility==Visibility.Visible,"web fallback does not suppress empty local explanation");
        Check(((TextBlock)Get(window,"EmptyStateTitle")!).Text.Contains("zzincidente_sin_coincidencia_9f2aa11"),"finished query has explicit local-empty title");
        Check(((TextBlock)Get(window,"EmptyStateDetail")!).Text.Contains("pendiente"),"empty result acknowledges pending content work");
        Check(!((TextBlock)Get(window,"Status")!).Text.Contains("Comprobando"),"routine background progress does not dominate search footer");
        Set(window,"indexingBusy",false);
        if(Environment.GetCommandLineArgs().Contains("--incident-hidden"))return;

        window.ManualInitialization=true;
        settings.UseBackdrop=true;settings.BackdropTint=30;
        window.WindowStartupLocation=WindowStartupLocation.Manual;window.Left=80;window.Top=80;
        window.Show();
        await Dispatcher.CurrentDispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
        // Loaded initializes the mode; reapply the test query after that event.
        await Search("zzincidente_sin_coincidencia_9f2aa11");
        window.UpdateLayout();
        var panel=(FrameworkElement)Get(window,"LauncherPanel")!;
        var empty=(FrameworkElement)Get(window,"EmptyState")!;
        var results=(FrameworkElement)Get(window,"Results")!;
        Check(results.TranslatePoint(new Point(),panel).Y>=empty.TranslatePoint(new Point(0,empty.ActualHeight),panel).Y,"empty explanation and web result have separate layout rows");
        var image=new RenderTargetBitmap((int)window.ActualWidth,(int)window.ActualHeight,96,96,PixelFormats.Pbgra32);
        image.Render(window);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(image));
        using(var output=File.Create(Path.Combine(root,"incident-empty.png")))png.Save(output);

        var surface=(Border)Get(window,"Surface")!;
        var before=((SolidColorBrush)surface.Background).Color;
        var other=new Window{Title="Scout isolated focus check",Width=220,Height=100,Left=900,Top=80,WindowStartupLocation=WindowStartupLocation.Manual};
        try
        {
            other.Show();other.Activate();
            await Dispatcher.CurrentDispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
            await Task.Delay(150);
            Check(other.IsActive&&!window.IsActive,"another window keeps input focus after Scout deactivates");
            Check(window.IsVisible,"Scout stays visible after losing input focus");
            Check(((SolidColorBrush)surface.Background).Color==before,"Scout retains its WPF tint on deactivation");
            Check(Scout.Native.GetForegroundWindow()==new WindowInteropHelper(other).Handle,"backdrop refresh does not steal foreground activation");
        }
        finally{other.Close();window.Hide();settings.UseBackdrop=false;}
    }
}
