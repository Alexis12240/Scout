using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Scout.Core;

internal static partial class Program
{
    /// <summary>What was seen going wrong on a real laptop: a page that opens cut and shrinks in sight, a question of the browser that
    /// leaves the page opening for ever, a place that is lost on the way, and windows that do not fit where they are.</summary>
    static async Task RunFragileFlowChecks(Scout.MainWindow window)
    {
        var limit=TimeSpan.FromSeconds(30);
        var folder=Directory.CreateTempSubdirectory("scout-flows-");
        var failures=new List<string>();
        const string use="<button>Uno</button><button>Dos</button><button>Tres</button>";
        // Wider than any small window, and it says so, like a chat with two columns.
        File.WriteAllText(Path.Combine(folder.FullName,"wide.html"),$"<title>Ancha</title><body style='margin:0'><div style='min-width:600px;height:400px;background:#234'>{use}</div>");
        File.WriteAllText(Path.Combine(folder.FullName,"index.html"),"<title>Inicio</title><body>"+use);
        File.WriteAllText(Path.Combine(folder.FullName,"other.html"),"<title>Otra</title><body>"+use);
        File.WriteAllText(Path.Combine(folder.FullName,"keeps.html"),$"<title>Pregunta</title><body>{use}<script>addEventListener('beforeunload',e=>{{e.preventDefault();e.returnValue='x'}})</script>");
        void Expect(bool good,string what){Console.WriteLine((good?"  ok: ":"  FAILS: ")+what);if(!good)failures.Add(what);}
        async Task<bool> Soon(Func<Task<bool>> ready,TimeSpan? patience=null)
        {
            for(var end=DateTime.UtcNow+(patience??limit);DateTime.UtcNow<end;await Task.Delay(15))if(await ready())return true;
            return false;
        }
        Task<bool> When(Func<bool> ready)=>Soon(()=>Task.FromResult(ready()));
        Scout.WebWidgetWindow Make(string id,string? site=null)
            =>(Scout.WebWidgetWindow)Call(window,"WebWindowFor",new WebWidgetDescriptor(id,"Prueba",$"https://{site??id}.invalid/index.html","music",WebWidgetCatalog.DefaultUnloadAfterIdleSeconds,true))!;
        Scout.WebWidgetPage Inside(Scout.WebWidgetWindow one){Call(one,"Prepare");return (Scout.WebWidgetPage)Get(one,"page")!;}
        async Task Serve(Scout.WebWidgetWindow one,string file)
        {
            var page=Inside(one);
            await page.Start().WaitAsync(limit);
            // The first try finds no such site; from here on it is served from the folder.
            await When(()=>page.State!=Scout.WebPageState.Opening);
            string host=new Uri(one.Page.Url).Host;
            page.Core!.SetVirtualHostNameToFolderMapping(host,folder.FullName,CoreWebView2HostResourceAccessKind.Allow);
            page.Go($"https://{host}/{file}");
        }
        async Task<double[]> Widths(CoreWebView2 core)=>System.Text.Json.JsonSerializer.Deserialize<double[]>(await core.ExecuteScriptAsync("[document.documentElement.scrollWidth,innerWidth]"))!;

        Call(window,"ShowScout");
        await When(()=>window.IsVisible);
        await Task.Delay(500);
        try
        {
            // It loads out of sight to watch for messages, and opens later.
            foreach(string time in new[]{"the first time","opened again from nothing"})
            {
                var wide=Make("flow-wide");
                try
                {
                    wide.StartAsleep();
                    await Serve(wide,"wide.html");
                    var page=Inside(wide);
                    await When(()=>page.State==Scout.WebPageState.Ready);
                    wide.Open(null,Brushes.Black,0);
                    bool seen=await When(()=>(bool)Get(page,"shown")!);
                    var at=await Widths(page.Core!);
                    Expect(seen&&at[1]>300&&at[0]<=at[1]+14,$"a wide page loaded out of sight is whole from the moment it is seen, {time} ({at[0]:0} in {at[1]:0})");
                }
                finally{wide.Finish();}
            }

            // The page asks not to be left; Scout takes it elsewhere because the user chose it.
            var asks=Make("flow-asks");
            try
            {
                await Serve(asks,"keeps.html");
                asks.Open(null,Brushes.Black,0);
                var page=Inside(asks);
                await When(()=>(bool)Get(page,"shown")!);
                // The browser only asks when somebody has used the page.
                await page.Core!.CallDevToolsProtocolMethodAsync("Runtime.evaluate","{\"expression\":\"document.title\",\"userGesture\":true}").WaitAsync(limit);
                await RunLeavingChecks(asks,page,Expect,Soon);
            }
            finally{asks.Finish();}

            // Large and back, with the page as it was; and from the large panel to a small window.
            var moves=Make("flow-moves");
            try
            {
                await Serve(moves,"other.html");
                moves.Open(null,Brushes.Black,0);
                var page=Inside(moves);
                await When(()=>(bool)Get(page,"shown")!);
                var frame=(Scout.WebWidgetFrame)Get(moves,"frame")!;
                var core=page.Core!;
                bool Still()=>(bool)Get(moves,"AtRest")!;
                void Press()=>((Button)frame.FindName("Expand")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                async Task<string> Mark()=>await core.ExecuteScriptAsync("String(window.scoutMark)+location.pathname");
                bool InSight(){var area=System.Windows.Forms.Screen.FromHandle(moves.Handle).WorkingArea;var at=moves.GlassBounds;return at.Left>=area.Left-1&&at.Top>=area.Top-1&&at.Right<=area.Right+1&&at.Bottom<=area.Bottom+1;}
                await When(Still);
                // A page that loads again forgets this.
                await core.ExecuteScriptAsync("window.scoutMark=7");
                var chosen=((Scout.WebWidgetState)Get(window,"webWidgetSizes")!).SizeOf("flow-moves");
                foreach(string place in new[]{"beside the bar","where the user left it"})
                {
                    if(place!="beside the bar"){Set(moves,"moved",true);Call(moves,"MoveTo",new Point(40,30));}
                    var started=moves.GlassBounds;
                    Press();await When(Still);
                    var large=moves.GlassBounds;double wide=(await Widths(core))[1];
                    Expect(large.Width>started.Width+100&&large.Height>=started.Height&&InSight(),$"made large {place}, it is the same window, whole on its screen ({started} to {large})");
                    Expect(ReferenceEquals(core,page.Core)&&await Mark()=="\"7/other.html\"",$"the page did not load again ({await Mark()})");
                    Press();await When(Still);
                    Expect(moves.GlassBounds==started&&(await Widths(core))[1]<wide,$"back in its size and its place ({started}, {moves.GlassBounds})");
                    Expect(ReferenceEquals(core,page.Core)&&await Mark()=="\"7/other.html\"",$"and the page did not load again either ({await Mark()})");
                }
                var after=((Scout.WebWidgetState)Get(window,"webWidgetSizes")!).SizeOf("flow-moves");
                Expect(after.Width==chosen.Width&&after.Height==chosen.Height,"the size the user had chosen is still the same");
                var rest=moves.GlassBounds;
                Press();await When(Still);moves.Leave(atOnce:true);
                moves.Open(null,Brushes.Black,0);await When(Still);
                Expect(moves.GlassBounds==rest,$"closed while it was large, it opens small and in its place ({rest}, {moves.GlassBounds})");
                string address=page.Core!.Source;
                moves.Finish();
                Call(window,"Navigate",address,"WebProfile","Prueba",false,"flow-moves");
                var tabs=(Dictionary<string,WebView2>)Get(window,"webTabs")!;
                string Large()=>tabs.TryGetValue("flow-moves",out var tab)?tab.CoreWebView2?.Source??"":"";
                bool there=await Soon(()=>Task.FromResult(Large().Contains(".invalid/")));
                Expect(there&&Large().EndsWith("/other.html"),$"the page is in the large panel ({Large()})");
                Call(window,"ReturnToLauncher");
                await ((Task)Call(window,"OpenWebWindow",moves.Page,null)!).WaitAsync(limit);
                var back=(Scout.WebWidgetPage)Get(Make("flow-moves"),"page")!;
                there=await Soon(()=>Task.FromResult(back.Core?.Source.Contains(".invalid/")==true));
                Expect(there&&back.Core!.Source.EndsWith("/other.html"),$"and goes on where it was in a small window ({back.Core?.Source})");
            }
            finally{Call(window,"CloseLargeTab","flow-moves",true);Make("flow-moves").Finish();}

            // A window as tall as with a large zoom of Windows, and one left on a screen that is no longer there.
            var sizes=(Scout.WebWidgetState)Get(window,"webWidgetSizes")!;
            sizes.MarkOpened("flow-tall");sizes.Keep("flow-tall",3000,3000);
            var tall=Make("flow-tall");
            try
            {
                System.Drawing.Rectangle Area()=>System.Windows.Forms.Screen.FromHandle(tall.Handle).WorkingArea;
                bool Whole(){var at=tall.GlassBounds;var area=Area();return at.Left>=area.Left-1&&at.Top>=area.Top-1&&at.Right<=area.Right+1&&at.Bottom<=area.Bottom+1;}
                tall.Open(null,Brushes.Black,0);
                await When(()=>Get(tall,"growth")! is 1.0);
                Expect(Whole(),$"a window larger than the screen becomes as large as the screen ({tall.GlassBounds} in {Area()})");
                Expect(sizes.SizeOf("flow-tall").Height==3000,"and keeps the size of the user for a larger one");
                Set(tall,"moved",true);
                Call(tall,"MoveTo",new Point(-9000,-9000));
                tall.Leave(atOnce:true);
                tall.Open(null,Brushes.Black,0);
                await When(()=>Get(tall,"growth")! is 1.0);
                Expect(Whole(),$"left where there is no screen any more, it opens in sight ({tall.GlassBounds})");
            }
            finally{tall.Finish();}

            // The pages of Scout have the same size, also when the results were left small.
            var kept=(ScoutSettings)Get(window,"settings")!;bool small=kept.CompactLauncher;
            kept.CompactLauncher=false;Call(window,"UpdateLauncherLayout");
            double left=window.Height;
            var pages=new List<double>();
            window.Height=500;
            foreach(string page in new[]{"ShowScoutInformation","Preferences"})
            {
                Call(window,page);
                pages.Add(window.Height);
                Call(window,"CloseInternalPage",true);
                Expect(Math.Abs(window.Height-500)<1,$"after a page, Scout goes back to its size ({window.Height:0})");
            }
            Expect(pages.Distinct().Count()==1,$"every page of Scout opens with the same height ({string.Join(" and ",pages)})");
            window.Height=left;kept.CompactLauncher=small;Call(window,"UpdateLauncherLayout");

            // The window of Scout, passing through a small screen.
            var settings=(ScoutSettings)Get(window,"settings")!;
            bool compact=settings.CompactLauncher;
            settings.CompactLauncher=false;Call(window,"UpdateLauncherLayout");
            double before=window.Height;
            var room=(Rect)Call(window,"CurrentWorkArea")!;
            window.Height=room.Height+60;
            Call(window,"ClampWindow");
            Expect(Math.Abs(window.Height-room.Height)<1,"Scout is never taller than its screen");
            Call(window,"SaveBounds");
            Expect(Math.Abs(settings.WindowHeight-(room.Height+60))<1,$"a small screen does not change the size that is kept ({settings.WindowHeight:0} of {room.Height+60:0})");
            window.Height=before;settings.CompactLauncher=compact;Call(window,"UpdateLauncherLayout");Call(window,"SaveBounds");
        }
        finally
        {
            window.Hide();
            try{folder.Delete(true);}catch(IOException){}
        }
        if(failures.Count>0)throw new InvalidOperationException("Flows that break:\n  "+string.Join("\n  ",failures));
        Check(true,"pages and windows keep their size and their place on the way");
    }

    static async Task RunLeavingChecks(Scout.WebWidgetWindow asks,Scout.WebWidgetPage page,Action<bool,string> expect,Func<Func<Task<bool>>,TimeSpan?,Task<bool>> soon)
    {
        // A dialog of Scout asks, and here the check answers for the user.
        var answer=Scout.PageDialogs.Answer;int asked=0;
        async Task<bool> Goes(string? said)
        {
            Scout.PageDialogs.Answer=(_,_,_)=>{asked++;return said;};
            page.Go("https://flow-asks.invalid/other.html");
            return await soon(()=>Task.FromResult(asked>0&&page.State==Scout.WebPageState.Ready),TimeSpan.FromSeconds(8));
        }
        try
        {
            expect(await Goes(null)&&page.Core!.Source.EndsWith("/keeps.html"),$"told to stay, the page stays and stops saying that it opens ({page.State})");
            expect(asked==1,$"and Scout asked once, in its own words ({asked})");
            asked=0;
            expect(await Goes("")&&await soon(()=>Task.FromResult(page.Core!.Source.EndsWith("/other.html")),TimeSpan.FromSeconds(8)),"told to leave, it goes where the user chose");
        }
        finally{Scout.PageDialogs.Answer=answer;}
    }
}
