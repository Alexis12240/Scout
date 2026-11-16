using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Scout.Core;
internal static partial class Program
{
    static int RunSearchReadOnly(string[] args)
    {
        string source=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Scout");
        string output=Path.Combine(Environment.CurrentDirectory,".evaluation","storage-0137","live-search-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(output);
        var settings=JsonSerializer.Deserialize<ScoutSettings>(File.ReadAllText(Path.Combine(source,"settings.json")))!;
        settings.SemanticEnabled=false;settings.UseWindowsKey=false;settings.UseAnimations=false;settings.StartWithWindows=false;settings.UseBackdrop=false;settings.QueryLearningEnabled=args.Contains("--learning");
        ScoutSettings.ConfigureDataDirectory(Path.Combine(output,"profile"));settings.Save();if(settings.QueryLearningEnabled)_ = new QueryAffinityStore(Path.Combine(ScoutSettings.DataDirectory,"query-preferences.sqlite"));
        typeof(Scout.App).GetProperty("SuppressAutomaticStartup",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic)!.SetValue(null,true);
        var app=new Scout.App();app.InitializeComponent();int code=0;
        Dispatcher.CurrentDispatcher.BeginInvoke(new Action(async()=>
        {
            Scout.MainWindow? window=null;
            try
            {
                var index=new IndexStore(Path.Combine(source,"index.sqlite"),readOnly:true);index.ConfigureAccess(settings.Roots,settings.ExcludedFolders);
                window=new Scout.MainWindow();Set(window,"<ManualInitialization>k__BackingField",true);window.Opacity=0;window.ShowActivated=false;window.ShowInTaskbar=false;
                ((System.Windows.Forms.NotifyIcon)Get(window,"tray")!).Visible=false;Set(window,"store",index);Set(window,"indexReady",true);Set(window,"indexInitialization",Task.CompletedTask);window.Show();
                foreach(string text in new[]{"scout","pdf","tortuga","ignis","un error","almacenamiento","eno","reporte",".pdf","mala","edg","device man.","captura de pantalla"})
                {
                    ((TextBox)Get(window,"QueryBox")!).Text=text;((DispatcherTimer)Get(window,"searchTimer")!).Stop();
                    var timer=System.Diagnostics.Stopwatch.StartNew();await ((Task)Call(window,"RefreshResults",false)!).WaitAsync(TimeSpan.FromSeconds(45));
                    if(File.Exists(Path.Combine(ScoutSettings.DataDirectory,"last-search-error.json")))throw new Exception(File.ReadAllText(Path.Combine(ScoutSettings.DataDirectory,"last-search-error.json")));
                    Console.WriteLine($"PASS actual WPF read-only query {text}: {Hits(window).Count} results in {timer.ElapsedMilliseconds} ms; first publication={Get(window,"searchFirstMs")} ms");
                    await (Task)Call(window,"LoadMoreResults")!;
                }
            }
            catch(Exception error){Console.Error.WriteLine(error);code=1;}
            finally{if(window is not null)await (Task)Call(window,"ExitScoutAsync")!;app.Shutdown(code);Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Background);}
        }));Dispatcher.Run();return code;
    }
}
