using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Scout;
using Scout.Core;

internal static partial class Program
{
    static int RunLanguageSurfaces(string[] args)
    {
        string root=Path.GetFullPath(args.Length>1?args[1]:Path.Combine(".evaluation","language-"+Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(root);
        ScoutSettings.ConfigureDataDirectory(Path.Combine(root,"profile"));
        new ScoutSettings{Roots=[],UILanguage="en-US",SemanticEnabled=false,StartWithWindows=false,UseWindowsKey=false,UseBackdrop=false,UseAnimations=false}.Save();
        App.SuppressAutomaticStartup=true;
        var app=new App();app.InitializeComponent();
        Dispatcher.CurrentDispatcher.BeginInvoke(new Action(async()=>
        {
            MainWindow? window=null;int code=0;
            try
            {
                window=new MainWindow{ManualInitialization=true,ShowInTaskbar=false,Left=-25000,Top=-25000};
                ((System.Windows.Forms.NotifyIcon)Get(window,"tray")!).Visible=false;new System.Windows.Interop.WindowInteropHelper(window).EnsureHandle();
                await ((Task)Call(window,"InitializeIndex")!).WaitAsync(TimeSpan.FromSeconds(15));
                foreach(var command in CommandCatalog.All)
                {
                    var item=new ResultItem(new(command.Title,"cmd:"+command.Id,command.Category,command.Detail,"Sistema"),command.Category,command);
                    Check(item.Title==CommandLocalization.Title(command,"en-US"),"Command result displays English catalog title: "+command.Id);
                    Check(CommandLocalization.Detail(command,"en-US").Length>0,"Command detail available: "+command.Id);
                    Check(ActionLanguageCatalog.Score(command,command.Title,0)>int.MinValue&&ActionLanguageCatalog.Score(command,CommandLocalization.Title(command,"en-US"),0)>int.MinValue,"Command keeps Spanish and English search aliases: "+command.Id);
                    Check(item.Hit.Title==command.Title&&item.Hit.Path=="cmd:"+command.Id,"Presentation preserves command identity: "+command.Id);
                }
                Check(CommandLocalization.Title(CommandCatalog.All.Single(c=>c.Id=="device-manager"),"en-US")=="Device Manager","Owned Windows tool uses English display title");
                Check(CommandLocalization.Category(CommandCatalog.All.Single(c=>c.Id=="win:display-resolution"),"en-US")=="Windows · System","Windows category uses English");
                Check(CommandLocalization.Detail(CommandCatalog.All.Single(c=>c.Id=="win:display-resolution"),"en-US")=="Open Windows Settings > System > Display resolution.","Windows settings breadcrumb uses English");
                var customCommand=CommandCatalog.All.Single(c=>c.Id=="scout-preferences");
                var customFavorite=new ResultItem(new("Mi configuración","cmd:"+customCommand.Id,"","","Sistema"),"Favoritos",customCommand);
                Check(customFavorite.Title=="Mi configuración","Custom favorite name is not translated");
                var userHit=new Hit("Preferencias",@"C:\Fixture\Configuración\Español.txt","Proyecto","Texto: archivo personal","Archivo");
                var untouched=new ResultItem(userHit,"Documentos");
                Check(untouched.Title==userHit.Title&&untouched.Subtitle==userHit.Path,"File title and path are not translated");
                Check(UiText.Get(UiStrings.SearchMeaning,userHit.Preview)=="Search by meaning: “"+userHit.Preview+"”","Formatting translates wrapper and preserves user content");
                Set(window,"mode","Sistema");var query=(TextBox)Get(window,"QueryBox")!;
                foreach(string search in new[]{"device manager","administrador de dispositivos"})
                {
                    query.Text=search;((DispatcherTimer)Get(window,"searchTimer")!).Stop();await (Task)Call(window,"RefreshResults",false)!;
                    var visible=((System.Collections.IEnumerable)((Scout.ResultPublisher<Scout.ResultItem>)Get(window,"results")!).Visible).Cast<ResultItem>().ToArray();
                    Check(visible.Any(r=>r.Command?.Id=="device-manager"&&r.Title=="Device Manager"),"Production search publishes English command for query: "+search);
                }
                SaveLanguageRender((FrameworkElement)window.Content,root,"command-results-en");
                Call(window,"ShowActions");
                var actions=(ActionPanel)Get(window,"actionPanel")!;
                var actionEntries=((System.Collections.IEnumerable)Get(actions,"actions")!).Cast<PanelAction>().ToArray();
                Check(actionEntries.Any(a=>a.Label=="Storage…")&&actionEntries.Any(a=>a.Label=="Progress and diagnostics…"),"Actual action menu uses English labels");
                Check(actionEntries.All(a=>a.Group is not ("Índice" or "Semántica" or "Aplicación")),"Actual action menu groups use English");
                SaveLanguageRender(actions,root,"actions-en");actions.Close();
                Call(window,"ShowDiagnostics");
                var status=LanguageWalk(((Border)Get(window,"InternalPageHost")!).Child).OfType<StatusView>().Single();
                Check(status.Phase.Text=="No active tasks · saved indexes remain available","Actual diagnostics headline uses English");
                Check(status.Actions.Children.OfType<Button>().Any(b=>(string)b.Content=="Copy diagnostics"),"Actual diagnostics controls use English");
                Check(status.EngineState.Text.StartsWith("Engine:")&&status.Timing.Text.StartsWith("Semantic search:"),"Actual diagnostics summaries use English");
                SaveLanguageRender(status,root,"diagnostics-en");Call(window,"CloseInternalPage",true);
                var folders=new FoldersWindow(new[]{@"C:\Datos\Español"},[]);var folderContent=(FrameworkElement)folders.Content;folders.Content=null;
                Check(LanguageWalk(folderContent).OfType<TabItem>().Any(t=>(string)t.Header=="Folders to search"),"Folders screen uses English");
                Check(LanguageWalk(folderContent).OfType<ListBox>().Any(l=>l.Items.Contains(@"C:\Datos\Español")),"Folders screen keeps original paths");SaveLanguageRender(folderContent,root,"folders-en");
                var favorites=new FavoritesWindow([],[],[],[],true);var favoriteContent=(FrameworkElement)favorites.Content;favorites.Content=null;
                Check(LanguageWalk(favoriteContent).OfType<Button>().Any(b=>b.Content?.ToString()=="Save changes"),"Favorites screen uses English");SaveLanguageRender(favoriteContent,root,"favorites-en");
                Call(window,"OpenPreferences",PreferenceSection.Semantic);
                var semanticContent=((Border)Get(window,"InternalPageHost")!).Child;
                Check(LanguageWalk(semanticContent).OfType<Expander>().Any(e=>Equals(e.Header,"Advanced engine configuration")&&!e.IsExpanded),"Semantic settings place custom paths under a collapsed advanced section");
                SaveLanguageRender((FrameworkElement)semanticContent,root,"semantic-en");
                Call(window,"CloseInternalPage",true);
                var preview=new PreviewView();Check(LanguageWalk(preview).OfType<Button>().Any(b=>b.Content?.ToString()=="Back · Esc"),"Preview navigation uses English");preview.Dispose();
                var settings=(ScoutSettings)Get(window,"settings")!;settings.UILanguage="es-MX";Call(window,"ApplyUiLanguage");
                var esRows=((System.Collections.IEnumerable)((Scout.ResultPublisher<Scout.ResultItem>)Get(window,"results")!).Visible).Cast<ResultItem>().ToArray();
                Check(esRows.Any(r=>r.Command?.Id=="device-manager"&&r.Title=="Administrador de dispositivos"),"Switching back updates existing command result title");
                Check(CommandCategories.Display(CommandCategories.WindowsSettingsPrefix+CommandCategories.System,UiText.Language)=="Windows · Sistema","Switching back preserves Spanish category");
                Check(untouched.Title==userHit.Title&&untouched.Subtitle==userHit.Path,"Switching languages never alters user content");
                SaveLanguageRender((FrameworkElement)window.Content,root,"command-results-es");
                File.WriteAllText(Path.Combine(root,"result.txt"),$"PASS {checks} checks; isolated profile; no system command executed.");
            }
            catch(Exception error){Console.Error.WriteLine(error);File.WriteAllText(Path.Combine(root,"error.txt"),error.ToString());code=1;}
            finally{if(window is not null){Call(window,"CloseInternalPage",true);Set(window,"exiting",true);window.Close();}app.Shutdown(code);}
        }));
        return app.Run();
    }
    static IEnumerable<DependencyObject> LanguageWalk(DependencyObject root)
    {
        yield return root;
        foreach(var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())foreach(var item in LanguageWalk(child))yield return item;
    }
    static void SaveLanguageRender(FrameworkElement content,string root,string name)
    {
        content.Measure(new Size(850,650));content.Arrange(new Rect(0,0,850,650));content.UpdateLayout();
        var visual=new DrawingVisual();using(var dc=visual.RenderOpen())dc.DrawRectangle((Brush)Application.Current.FindResource("SurfaceBrush"),null,new Rect(0,0,850,650));
        var bitmap=new RenderTargetBitmap(850,650,96,96,PixelFormats.Pbgra32);bitmap.Render(visual);bitmap.Render(content);
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var file=File.Create(Path.Combine(root,name+".png"));encoder.Save(file);
    }
}
