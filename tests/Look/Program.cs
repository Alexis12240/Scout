using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Threading;
using Scout.Core;
internal static class Look
{
    static readonly BindingFlags Any=BindingFlags.Instance|BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
    [STAThread]static void Main(string[] args)
    {
        string output=Path.GetFullPath(args[0]);Directory.CreateDirectory(output);
        ScoutSettings.ConfigureDataDirectory(Path.Combine(output,"profile"));
        typeof(Scout.App).GetProperty("SuppressAutomaticStartup",Any)!.SetValue(null,true);
        var app=new Scout.App();app.InitializeComponent();app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        foreach(var mode in new[]{"Oscuro","Claro"})
        {
            Scout.ThemePalette.Apply(app.Resources,mode,"ShellCyan",new(false,false));
            var release=new ScoutUpdateRelease(1,"Scout","win-x64","0.14.0",new Uri("https://example.invalid/a.zip"),1,"","",new Uri("https://example.invalid/"),DateTimeOffset.Now,"## Novedades\n- Barra en cápsula\n- Resultados siempre oscuros\n- Luz al responder\n\n## Mejoras\n- Submenús en acciones");
            var updater=new Scout.UpdaterWindow(release,new ScoutUpdateSource(new Uri("https://example.invalid/"),["example.invalid"]),"ShellCyan",()=>Task.CompletedTask);
            typeof(Scout.UpdaterWindow).GetMethod("Show",Any,[typeof(ScoutUpdateProgress)])!.Invoke(updater,[new ScoutUpdateProgress(ScoutUpdateStage.Downloading,52_000_000,110_000_000)]);
            var ring=(Scout.GlowRing)updater.FindName("Ring");ring.Show(ring.Share,false);
            var frame=(FrameworkElement)updater.Content;Save(frame,680,480,Path.Combine(output,"updater-"+mode+".png"));updater.Close();
        }
        Scout.ThemePalette.Apply(app.Resources,"Oscuro","ShellCyan",new(false,false));
        var panel=(Scout.WidgetsPanel)Activator.CreateInstance(typeof(Scout.WidgetsPanel),Any,null,[null,null,null,WebWidgetCatalog.Presets.Take(6).ToArray(),(Action<WebWidgetDescriptor>)(_=>{})],null)!;
        void Tell(string name,params object[] values)=>typeof(Scout.WidgetsPanel).GetMethod(name,Any,values.Select(v=>v.GetType()).ToArray())!.Invoke(panel,values);
        Tell("ShowTrack",new NowPlayingSnapshot(true,"Spotify.exe","Spotify","Nombre de la canción","Artista","",MediaPlaybackState.Paused,true,true,true,TimeSpan.FromSeconds(84),TimeSpan.FromSeconds(232)));
        Tell("ShowLevels",new HardwareLevelsSnapshot(62,false,true,80,true));
        var body=(Grid)panel.FindName("Body");panel.Child=null;
        ((Border)panel.FindName("Tint")).Background=Scout.Glass.LiquidBrushes.CreateWidgetsGlass(60);((Scout.Glass.GlassRim)panel.FindName("Rim")).Show(1);
        var stage=new Border{Background=new LinearGradientBrush(Color.FromRgb(230,140,70),Color.FromRgb(60,50,110),60),Child=body};stage.Resources.MergedDictionaries.Add(panel.Resources);
        stage.Measure(new Size(460,900));stage.Arrange(new Rect(0,0,460,620));stage.UpdateLayout();
        Tell("Pose",1.0);
        Save(stage,460,620,Path.Combine(output,"widgets.png"));
        SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
        var view=new Scout.StorageView(_=>new StorageSnapshot([],[]){Volumes=[new(@"C:\",1000L<<30,310L<<30,300L<<20)]});
        ((Task)typeof(Scout.StorageView).GetMethod("Refresh",Any)!.Invoke(view,null)!).ContinueWith(_=>{},TaskScheduler.Default);
        var until=DateTime.Now.AddSeconds(3);while(DateTime.Now<until)System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.Background);
        Save(new Border{Background=new SolidColorBrush(Color.FromRgb(24,24,24)),Child=view},700,420,Path.Combine(output,"storage.png"));
        Environment.Exit(0);
    }
    static void Save(FrameworkElement element,double width,double height,string path)
    {
        element.Measure(new Size(width,height));element.Arrange(new Rect(0,0,width,height));element.UpdateLayout();
        var bitmap=new RenderTargetBitmap((int)(width*1.5),(int)(height*1.5),144,144,PixelFormats.Pbgra32);bitmap.Render(element);
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var file=File.Create(path);encoder.Save(file);
    }
}
