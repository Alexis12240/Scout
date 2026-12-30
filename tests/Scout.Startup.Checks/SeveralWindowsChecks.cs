using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Scout.Core;

internal static partial class Program
{
    /// <summary>The first bar of the day, and several pages of Scout that leave and come back together.</summary>
    static async Task RunSeveralWindowsChecks(Scout.MainWindow window,bool startsHidden)
    {
        var faults=new List<string>();
        void Check(bool right,string what){if(right)Program.Check(true,what);else{faults.Add(what);Console.WriteLine("FAIL "+what);}}
        var limit=TimeSpan.FromSeconds(30);
        async Task Until(Func<bool> ready,string what){for(var end=DateTime.UtcNow+limit;!ready();await Task.Delay(15))if(DateTime.UtcNow>end)throw new TimeoutException(what);}
        object? motion=Application.Current.Resources["UseAnimations"];Application.Current.Resources["UseAnimations"]=true;
        var settings=(ScoutSettings)Get(window,"settings")!;var enabled=settings.EnabledWebWidgets;string[] ids=["spotify-web","youtube-music","whatsapp"];
        settings.EnabledWebWidgets=[..ids];settings.UseAnimations=true;settings.UseBackdrop=true;settings.BackdropTint=30;settings.SemanticEnabled=false;
        ((TextBox)Get(window,"QueryBox")!).Clear();
        var folder=Directory.CreateTempSubdirectory("scout-several-");var pages=new List<Scout.WebWidgetWindow>();
        File.WriteAllText(Path.Combine(folder.FullName,"index.html"),"<meta charset=utf-8><title>Prueba</title><body style='background:#0b141a;color:#e9edef'>"+string.Concat(Enumerable.Range(1,60).Select(i=>$"<p>Mensaje {i} de prueba</p>")));
        using var pace=new WindowPace(window.Dispatcher);
        async Task Step(string name,Action act,Func<bool> done)
        {
            await pace.Part(name,async()=>
            {
                var watch=Stopwatch.StartNew();act();double at=watch.Elapsed.TotalMilliseconds;
                await Until(done,name);Console.WriteLine($"INFO several {name}: asked in {at:F0} ms, done after {watch.ElapsedMilliseconds}");
                await Task.Delay(700);
            });
        }
        try
        {
            if(startsHidden){_=(Task)Call(window,"StartHidden")!;Call(window,"PrepareWhileHidden");await Until(()=>!(bool)Get(window,"preparingHidden")!,"ready behind");await Task.Delay(2500);}
            await Step("first bar",()=>Call(window,"ShowScout"),()=>window.IsVisible);
            await Started(window);Application.Current.Resources["UseAnimations"]=true;
            Check(Scout.ScoutMotion.Enabled,"several: Windows lets things move in this session");
            for(int i=0;i<3;i++)
            {
                await Step("leave alone "+i,()=>Call(window,"LeaveScout"),()=>!window.IsVisible);
                await Step("bar "+i,()=>Call(window,"ShowScout"),()=>window.IsVisible);
            }
            // Left alone, as when nobody uses the computer for a moment.
            await Task.Delay(7000);
            for(int turn=0;turn<3;turn++)
            {
                await Step($"settings {turn}",()=>Call(window,"Preferences"),()=>(bool)Get(window,"internalPageOpen")!);
                foreach(var section in new[]{PreferenceSection.Status,PreferenceSection.Widgets})
                    await Step($"settings {turn} {section}",()=>Call(Get(window,"activePreferences")!,"SelectSection",section,true),()=>true);
                await Step($"settings back {turn}",()=>Call(window,"CloseInternalPage",true),()=>!(bool)Get(window,"internalPageOpen")!);
            }
            foreach(string id in ids)
            {
                string host=id+"-several.invalid";
                var page=new WebWidgetDescriptor(id,"Prueba",$"https://{host}/index.html","music",WebWidgetCatalog.DefaultUnloadAfterIdleSeconds,true);
                var small=(Scout.WebWidgetWindow)Call(window,"WebWindowFor",page)!;pages.Add(small);
                Call(small,"Prepare");
                var inside=(Scout.WebWidgetPage)Get(small,"page")!;
                inside.Wake();await inside.Start().WaitAsync(limit);
                inside.Core!.SetVirtualHostNameToFolderMapping(host,folder.FullName,CoreWebView2HostResourceAccessKind.Allow);
                inside.Go(page.Url);
                await Until(()=>inside.State==Scout.WebPageState.Ready,"the page is ready");
                await Step("open "+id,()=>((Task)Call(window,"OpenWebWindow",page,page.Url)!).Wait(0),()=>(bool)Get(small,"AtRest")!);
                typeof(Scout.WebWidgetWindow).GetProperty("Pinned",Fields)!.SetValue(small,true);
            }
            Check(pages.All(page=>page.IsVisible),"several: the three pages are on screen");
            void Pin(bool on){foreach(var page in pages)typeof(Scout.WebWidgetWindow).GetProperty("Pinned",Fields)!.SetValue(page,on);}
            var all=new[]{(Window)window}.Concat(pages).Select(one=>new System.Windows.Interop.WindowInteropHelper(one).Handle).ToArray();
            for(int turn=0;turn<2;turn++)
            {
                Pin(true);
                await Step($"minimize all {turn}",()=>{foreach(var handle in all)ShowWindowAsync(handle,6);},()=>all.All(IsIconic));
                await Step($"restore all {turn}",()=>{foreach(var handle in all)ShowWindowAsync(handle,9);},()=>!all.Any(IsIconic));
                await Step($"leave with pinned {turn}",()=>Call(window,"LeaveScout"),()=>!window.IsVisible);
                await Step($"bar with pinned {turn}",()=>Call(window,"ShowScout"),()=>window.IsVisible);
                Pin(false);
                await Step($"leave with all {turn}",()=>Call(window,"LeaveScout"),()=>!window.IsVisible&&pages.All(page=>!page.IsVisible));
                await Step($"bar again {turn}",()=>Call(window,"ShowScout"),()=>window.IsVisible);
                Pin(true);
                foreach(var page in pages)await Step($"back {page.Page.Id} {turn}",()=>((Task)Call(window,"OpenWebWindow",page.Page,page.Page.Url)!).Wait(0),()=>(bool)Get(page,"AtRest")!);
                await Step($"close all {turn}",()=>{foreach(var page in pages)page.Leave();},()=>pages.All(page=>!page.IsVisible));
                foreach(var page in pages)await Step($"back {page.Page.Id} {turn}",()=>((Task)Call(window,"OpenWebWindow",page.Page,page.Page.Url)!).Wait(0),()=>(bool)Get(page,"AtRest")!);
            }
            foreach(var page in pages)
            {
                // What the last frame of a page that closes is made of.
                var inside=(Scout.WebWidgetPage)Get(page,"page")!;var watch=Stopwatch.StartNew();
                inside.Hide(sleep:false);double hidden=watch.Elapsed.TotalMilliseconds;
                inside.Hide(sleep:true);double asleep=watch.Elapsed.TotalMilliseconds;
                Call(page,"Away");Console.WriteLine($"INFO several away {page.Page.Id}: page hidden {hidden:F1}, asleep {asleep-hidden:F1}, the rest {watch.Elapsed.TotalMilliseconds-asleep:F1} ms");
                await Task.Delay(500);
            }
        }
        finally
        {
            foreach(var page in pages)page.Finish();
            settings.EnabledWebWidgets=enabled;settings.UseBackdrop=false;settings.UseAnimations=false;Call(window,"ApplyWindowMaterials");
            Application.Current.Resources["UseAnimations"]=motion;window.Hide();try{folder.Delete(true);}catch(IOException){}
        }
        if(faults.Count>0)throw new Exception("several: "+string.Join(" | ",faults));
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]static extern bool ShowWindowAsync(IntPtr window,int command);
}
