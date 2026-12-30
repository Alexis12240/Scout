using System.IO;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Scout.Core;

internal static partial class Program
{
    /// <summary>The large panel and the small windows, with pages that exist nowhere: nothing goes out to the internet.</summary>
    static async Task RunWebPagesChecks(Scout.MainWindow window)
    {
        const string site="https://scout-probe.invalid/";
        var limit=TimeSpan.FromSeconds(40);
        var tabs=(Dictionary<string,WebView2>)Get(window,"webTabs")!;
        window.Show();
        async Task<CoreWebView2> Large(string id)
        {
            // The same way a page opens for real: the browser only starts once it can be seen.
            await ((Task)Call(window,"Navigate",site,"WebProfile",null,false,id)!).WaitAsync(limit);
            var core=tabs[id].CoreWebView2;
            // The site exists nowhere: wait for that failure, or it would arrive on top of what comes next.
            await Until(async()=>await core.ExecuteScriptAsync("location.protocol+document.readyState")=="\"chrome-error:complete\"","the first load ends");
            return core;
        }
        async Task Until(Func<Task<bool>> ready,string what,Func<Task<string>>? state=null)
        {
            var end=DateTime.UtcNow+limit;
            while(!await ready()){if(DateTime.UtcNow>end)throw new TimeoutException(what+(state is null?"":": "+await state()));await Task.Delay(100);}
        }

        var large=await Large("probe");
        CheckPageOutOfGlass(window);
        var signedIn=large.CookieManager.CreateCookie("session","open","scout-probe.invalid","/");
        signedIn.IsSecure=true;signedIn.Expires=DateTime.Now.AddDays(1);
        large.CookieManager.AddOrUpdateCookie(signedIn);
        await Until(async()=>(await large.CookieManager.GetCookiesAsync(site)).Count==1,"session kept");

        // One second of silence, so there is something to play and pause.
        var wave=new byte[44+8000];
        using(var writer=new BinaryWriter(new MemoryStream(wave)))
        {
            writer.Write("RIFF"u8);writer.Write(36+8000);writer.Write("WAVEfmt "u8);writer.Write(16);writer.Write((short)1);writer.Write((short)1);
            writer.Write(8000);writer.Write(8000);writer.Write((short)1);writer.Write((short)8);writer.Write("data"u8);writer.Write(8000);
        }
        Array.Fill(wave,(byte)128,44,8000);
        // Served from a folder under the name of the site: the browser refuses anything that is not a secure address.
        var folder=Directory.CreateTempSubdirectory("scout-pages-");
        File.WriteAllBytes(Path.Combine(folder.FullName,"silence.wav"),wave);
        File.WriteAllText(Path.Combine(folder.FullName,"index.html"),"<title>Prueba</title><audio loop preload='auto' src='silence.wav'></audio>");
        void Serve(CoreWebView2 core,string host)
        {
            core.SetVirtualHostNameToFolderMapping(host,folder.FullName,CoreWebView2HostResourceAccessKind.Allow);
            core.Navigate($"https://{host}/index.html");
        }
        Serve(large,"scout-probe.invalid");
        Task<string> Ask(string script)=>large.ExecuteScriptAsync(script);
        await Until(async()=>await Ask("document.querySelector('audio')?.duration>0")=="true","audio ready",async()=>window.IsVisible+" "+await Ask("location.href+' '+document.readyState+' '+document.querySelector('audio')?.readyState+' '+document.querySelector('audio')?.error?.message"));
        Task<bool> Toggle()=>((Task<bool>)Call(window,"TryTogglePlayPauseWebTabAsync")!).WaitAsync(limit);
        Check(await Toggle()&&await Ask("document.querySelector('audio').paused")=="false","the page itself plays when Windows cannot ask it");
        Check(await Toggle()&&await Ask("document.querySelector('audio').paused")=="true","the page itself pauses when Windows cannot ask it");

        var page=new WebWidgetDescriptor("probe","Prueba",site,"music",WebWidgetCatalog.DefaultUnloadAfterIdleSeconds,true);
        Check((bool)Call(window,"CloseLargeTab",page.Id,true)!&&!tabs.ContainsKey(page.Id),"a page leaves the large panel before it opens in a small window");
        var small=(Scout.WebWidgetWindow)Call(window,"WebWindowFor",page)!;
        try
        {
            small.StartAsleep();
            var inside=(Scout.WebWidgetPage)Get(small,"page")!;
            await inside.Start().WaitAsync(limit);
            var core=((CoreWebView2Controller)Get(inside,"controller")!).CoreWebView2;
            Check((await core.CookieManager.GetCookiesAsync(site)).Any(cookie=>cookie.Name=="session"&&cookie.Value=="open"),"signing in once is enough for the large panel and the small window");
            // What the place where the account signs in had kept has to go too, not only what the page had.
            const string door="login.scout-probe.invalid",kept="document.cookie='trace=1;path=/;secure';localStorage.setItem('account','open');localStorage.length";
            const string look="location.host+localStorage.length+document.cookie";
            async Task Visit()
            {
                Serve(core,door);
                await Until(async()=>(await core.ExecuteScriptAsync(look)).StartsWith("\""+door)&&await core.ExecuteScriptAsync("document.title")=="\"Prueba\"","the page where the account signs in",()=>core.ExecuteScriptAsync(look));
            }
            await Visit();
            Check(await core.ExecuteScriptAsync(kept)=="1","signing in leaves something in its own site");
            Check(await inside.Erase(["scout-probe.invalid"]).WaitAsync(limit),"turning a page off erases its session");
            await Visit();
            Check(await core.ExecuteScriptAsync(look)==$"\"{door}0\"","and what the place where it signs in had kept");
        }
        finally{small.Finish();}

        // The same page, now on its own site, asks for something that needs permission.
        var asked=new List<Scout.Question>();bool allow=false;
        var answer=Scout.PagePermission.Answer;
        Scout.PagePermission.Answer=(_,question)=>{asked.Add(question);return allow;};
        try
        {
            var tab=await Large("permission");
            Serve(tab,"scout-permission.invalid");
            await Until(async()=>await tab.ExecuteScriptAsync("location.host+document.title")=="\"scout-permission.invalidPrueba\"","page with its own site");
            async Task<string> Request()=>await tab.CallDevToolsProtocolMethodAsync("Runtime.evaluate","{\"expression\":\"Notification.requestPermission()\",\"awaitPromise\":true,\"userGesture\":true}").WaitAsync(limit);
            string no=await Request();
            Check(asked.Count==1&&asked[0].Title.Contains("scout-permission.invalid")&&no.Contains("\"denied\""),"a page asks before it sends notices, by its name, and a no is a no");
            allow=true;
            Check((await Request()).Contains("\"denied\"")&&asked.Count==1,"the answer is remembered and the page cannot insist");

            // The same «no», changed from Settings while the page is open.
            const string its="https://scout-permission.invalid";
            var kept=Scout.PagePermission.Kept;
            Check(kept.Of(its,Scout.PageAsk.Notices)==false,"the answer can be seen in Settings");
            kept.Change(its,Scout.PageAsk.Notices,true);
            await ((Task)Call(window,"SyncPermissions")!).WaitAsync(limit);
            Check(kept.Waiting.Count==0&&(await Request()).Contains("\"granted\"")&&asked.Count==1,"a no turned into a yes in Settings reaches the page without asking");
            kept.Change(its,Scout.PageAsk.Notices,null);
            await ((Task)Call(window,"SyncPermissions")!).WaitAsync(limit);
            allow=false;
            Check((await Request()).Contains("\"denied\"")&&asked.Count==2,"asking again in Settings makes the page ask again");
            // Changed with no page open: it waits, and it is there before the next page loads.
            Call(window,"CloseLargeTab","permission",true);
            kept.Change(its,Scout.PageAsk.Notices,true);
            if(tabs.Count==0)Check(kept.Waiting.Count==1,"with no page open, the change waits");
            tab=await Large("permission");
            Serve(tab,"scout-permission.invalid");
            await Until(async()=>await tab.ExecuteScriptAsync("location.host+document.title")=="\"scout-permission.invalidPrueba\"","the page opens again");
            Check(kept.Waiting.Count==0&&await tab.ExecuteScriptAsync("Notification.permission")=="\"granted\""&&asked.Count==2,"a change made with the page closed is there when it opens");

            // A page of messages, never on screen.
            var chat=new WebWidgetDescriptor("chat","Mensajes","https://scout-chat.invalid/","message-circle",WebWidgetCatalog.DefaultUnloadAfterIdleSeconds,true);
            var talk=(Scout.WebWidgetWindow)Call(window,"WebWindowFor",chat)!;
            try
            {
                talk.Announces=true;
                var inside=(Scout.WebWidgetPage)Get(talk,"page")!;
                await inside.Start().WaitAsync(limit);
                var core=inside.Core!;
                Serve(core,"scout-chat.invalid");
                await Until(async()=>await core.ExecuteScriptAsync("location.host+document.title")=="\"scout-chat.invalidPrueba\"","the page of messages opens");
                bool told=false;talk.NewsChanged+=announce=>told|=announce;
                await core.ExecuteScriptAsync("ServiceWorkerRegistration.prototype.showNotification.call({},'Ana',{body:'Hola',actions:[{action:'reply',title:'Responder'}]})");
                await Until(()=>Task.FromResult(told),"a notice for the background reaches Scout");
                Check(inside.News is {Any:true,Unread:1},"a notice the page hands to its background part reaches Scout, with Scout out of sight");
                inside.Hide(sleep:true);
                await Task.Delay(1500);
                Check(!core.IsSuspended,"a page of messages stays connected out of sight");
                inside.Announces=false;inside.Hide(sleep:true);
                await Until(()=>Task.FromResult(core.IsSuspended),"without notices it sleeps");
                Check(core.IsSuspended,"with its notices off it sleeps like any other");
            }
            finally{talk.Finish();}
            await CheckOpening(window,folder.FullName,limit,Until);
            await CheckAhead(window,limit,Until);
            await CheckRest(window,Large,Serve,limit,Until);
        }
        finally
        {
            Scout.PagePermission.Answer=answer;
            Call(window,"CloseLargeTab","permission",true);
            try{folder.Delete(true);}catch(IOException){}
        }

        foreach(string id in new[]{"one","two","three","four"})await Large(id);
        Check(tabs.Count==3&&!tabs.ContainsKey("one"),"no more than three pages stay alive, and the oldest one leaves");
        Check((await tabs["four"].CoreWebView2.CookieManager.GetCookiesAsync(site)).Count==0,"a session erased in the small window is gone from the large panel too");
        Call(window,"DisposeBrowser");
        Check(tabs.Count==0,"closing the browser lets every page go");
        window.Hide();
    }

    /// <summary>«Opening» stays while the page draws itself, and never for ever.</summary>
    static async Task CheckOpening(Scout.MainWindow window,string folder,TimeSpan limit,Func<Func<Task<bool>>,string,Func<Task<string>>?,Task> until)
    {
        const string drawn="document.body.innerHTML='<input><button>Uno</button><button>Dos</button>'";
        File.WriteAllText(Path.Combine(folder,"slow.html"),$"<title>Lenta</title><progress></progress><script>setTimeout(()=>{{{drawn}}},3000)</script>");
        File.WriteAllText(Path.Combine(folder,"never.html"),"<title>Nunca</title><progress></progress>");
        File.WriteAllText(Path.Combine(folder,"links.html"),"<title>Enlaces</title><h1>Inicio</h1><input style='width:90%;height:200px'><p><a href='/library'>Biblioteca</a><script>document.querySelector('a').addEventListener('click',e=>{e.preventDefault();history.pushState(0,'','/library')})</script>");
        const string host="scout-opening.invalid";
        var page=new WebWidgetDescriptor("opening","Lenta",$"https://{host}/slow.html","message-circle",WebWidgetCatalog.DefaultUnloadAfterIdleSeconds,true);
        var open=(Scout.WebWidgetWindow)Call(window,"WebWindowFor",page)!;
        try
        {
            Call(open,"Prepare");
            var inside=(Scout.WebWidgetPage)Get(open,"page")!;
            inside.Wake();
            await inside.Start().WaitAsync(limit);
            var core=inside.Core!;
            // The first try finds no such site; from here on it is served from the folder.
            await until(()=>Task.FromResult(inside.State is Scout.WebPageState.Offline or Scout.WebPageState.Failed),"a site that is not there says so",()=>Task.FromResult(inside.State.ToString()));
            core.SetVirtualHostNameToFolderMapping(host,folder,CoreWebView2HostResourceAccessKind.Allow);
            open.Show();
            async Task<TimeSpan> Ready(string address)
            {
                inside.Go(address);
                Check(inside.State==Scout.WebPageState.Opening,"asked for a page, it is opening");
                var from=System.Diagnostics.Stopwatch.StartNew();
                await until(()=>Task.FromResult(inside.State==Scout.WebPageState.Ready),"the page opens",async()=>inside.State+" "+await core.ExecuteScriptAsync(Scout.PageCalm.Script));
                return from.Elapsed;
            }
            var took=await Ready($"https://{host}/slow.html");
            Check(await core.ExecuteScriptAsync("document.querySelectorAll('button').length")=="2",$"it is still opening until the page has drawn itself ({took.TotalSeconds:0.0} s)");
            Check(took<Scout.PageCalm.Longest,"and it does not wait for the limit once it can be used");
            await core.ExecuteScriptAsync("location.href='never.html'");
            await until(async()=>await core.ExecuteScriptAsync("document.title")=="\"Nunca\"","it goes on by itself",null);
            Check(inside.State==Scout.WebPageState.Ready,"moving inside the page does not bring «Opening» back");
            // A place the page has a link of its own to: the page takes it there, and what was playing goes on.
            await Ready($"https://{host}/links.html");
            await core.ExecuteScriptAsync("window.playing=true");
            took=await Ready($"https://{host}/library");
            Check(await core.ExecuteScriptAsync("window.playing===true&&location.pathname==='/library'")=="true",$"the page goes to its own link without loading again ({took.TotalSeconds:0.0} s)");
            inside.Go($"https://{host}/library");await Task.Delay(700);
            Check(inside.State==Scout.WebPageState.Ready&&await core.ExecuteScriptAsync("window.playing===true")=="true","and stays as it is when it is already there");
            took=await Ready($"https://{host}/never.html?1");
            bool opening=false;inside.StateChanged+=state=>opening|=state==Scout.WebPageState.Opening;
            Check(inside.Back(),"there is a page to go back to");
            await until(()=>Task.FromResult(opening),"back to a page that loads again, it is opening and not empty",()=>Task.FromResult(inside.State.ToString()));
            Check(took>=Scout.PageCalm.Longest-TimeSpan.FromSeconds(1)&&took<Scout.PageCalm.Longest+TimeSpan.FromSeconds(8),$"a page that never finishes is shown at the limit ({took.TotalSeconds:0.0} s)");
        }
        finally{open.Finish();}
    }

    /// <summary>Out of sight, a page sleeps and leaves by itself, and one that plays goes on, also through a silence.</summary>
    static async Task CheckRest(Scout.MainWindow window,Func<string,Task<CoreWebView2>> large,Action<CoreWebView2,string> serve,TimeSpan limit,Func<Func<Task<bool>>,string,Func<Task<string>>?,Task> until)
    {
        var tabs=(Dictionary<string,WebView2>)Get(window,"webTabs")!;
        async Task<CoreWebView2> Film(string id)
        {
            var core=await large(id);
            serve(core,id+".invalid");
            await until(async()=>await core.ExecuteScriptAsync("location.host+(document.querySelector('audio')?.duration>0)")==$"\"{id}.invalidtrue\"","a page with something to play",null);
            return core;
        }
        var film=await Film("scout-film");
        // The recording is one of silence: the browser says that nothing sounds, though it is on its way.
        await film.CallDevToolsProtocolMethodAsync("Runtime.evaluate","{\"expression\":\"document.querySelector('audio').play()\",\"awaitPromise\":true,\"userGesture\":true}").WaitAsync(limit);
        await Film("scout-paused");
        await large("scout-idle");
        var front=await large("scout-front");
        // Three at most: the one that was least used has left, unless it can be heard.
        if(!tabs.ContainsKey("scout-film"))
        {
            film=await Film("scout-film");
            await film.CallDevToolsProtocolMethodAsync("Runtime.evaluate","{\"expression\":\"document.querySelector('audio').play()\",\"awaitPromise\":true,\"userGesture\":true}").WaitAsync(limit);
            front=await large("scout-front");
        }
        void Quiet(string id,double minutes,bool played){var rest=Call(window,"RestOf",id)!;Set(rest,"Since",DateTime.UtcNow.AddMinutes(-minutes));Set(rest,"Played",played);}
        async Task Look()=>await ((Task)Call(window,"LookAtPages")!).WaitAsync(limit);

        Quiet("scout-film",60,true);
        foreach(string id in tabs.Keys.Where(id=>id is not ("scout-film" or "scout-front")))Quiet(id,5,false);
        Quiet("scout-front",60,false);
        await Look();
        Check(tabs.ContainsKey("scout-film")&&!film.IsSuspended,"what goes on through a silence is neither put to sleep nor closed");
        Check(tabs.ContainsKey("scout-front")&&!front.IsSuspended,"nor the one on screen");
        Check(tabs.Count==2,"a page nobody uses leaves by itself, also with another one playing");
        await film.ExecuteScriptAsync("document.querySelector('audio').pause()");
        Quiet("scout-film",5,true);
        await Look();
        Check(tabs.ContainsKey("scout-film")&&film.IsSuspended,"in pause it sleeps");
        Quiet("scout-film",20,true);
        await Look();
        Check(!tabs.ContainsKey("scout-film")&&tabs.Count==1,"and later it leaves");

        if(Get(window,"browserOverlay") is Scout.Glass.HwndOverlayWindow over)
        {
            var handle=new System.Windows.Interop.WindowInteropHelper(over).Handle;
            var screen=System.Windows.Forms.Screen.FromHandle(new System.Windows.Interop.WindowInteropHelper(window).Handle).Bounds;
            bool Fills(){GetWindowRect(handle,out var at);return at.Left==screen.Left&&at.Top==screen.Top&&at.Right==screen.Right&&at.Bottom==screen.Bottom;}
            serve(front,"scout-front.invalid");
            await until(async()=>await front.ExecuteScriptAsync("location.host+document.readyState")=="\"scout-front.invalidcomplete\"","the page in front",null);
            Check(!Fills(),"the page is as large as the panel");
            // The browser only gives the screen to whoever presses in it.
            window.Activate();tabs["scout-front"].Focus();
            await front.ExecuteScriptAsync("document.body.innerHTML='<h1 style="height:100vh;background:teal">Video</h1>';window.said='';window.drawn=0;const draw=()=>{drawn++;requestAnimationFrame(draw);};draw();for(const kind of ['pointerdown','click','fullscreenchange','fullscreenerror'])addEventListener(kind,()=>said+=kind+' ',true);onclick=()=>document.documentElement.requestFullscreen().then(()=>said+='yes',e=>said+=e);0");
            await until(async()=>await front.ExecuteScriptAsync("drawn>5&&performance.getEntriesByType('paint').length>0")=="true","the page in front is drawn",()=>front.ExecuteScriptAsync("drawn+document.visibilityState"));
            // A press of the mouse itself, as the user would.
            GetWindowRect(handle,out var panel);
            int x=(panel.Left+panel.Right)/2,y=(panel.Top+panel.Bottom)/2;
            SetCursorPos(x,y);await Task.Delay(200);
            uint under=0;_=OwnerOf(WindowFromPoint(new(){X=x,Y=y}),out under);
            mouse_event(2,0,0,0,0);await Task.Delay(60);mouse_event(4,0,0,0,0);
            await until(()=>Task.FromResult(Fills()),"a film asked to fill the screen fills it",async()=>front.ContainsFullScreenElement+$" at {x},{y}, under it {under}, browser {front.BrowserProcessId}, "+await front.ExecuteScriptAsync("said+' '+drawn+document.visibilityState+innerWidth+'x'+innerHeight+document.elementFromPoint(60,60)?.tagName+' '+!!document.fullscreenElement+' '+document.hasFocus()"));
            await front.ExecuteScriptAsync("document.exitFullscreen()");
            await until(()=>Task.FromResult(!Fills()),"and goes back to the panel",null);
        }
        else Console.WriteLine("  no separate window for the page here: nothing to fill the screen with");
    }

    /// <summary>A page of music loads behind its welcome, unseen, and having loaded is not having been in it.</summary>
    static async Task CheckAhead(Scout.MainWindow window,TimeSpan limit,Func<Func<Task<bool>>,string,Func<Task<string>>?,Task> until)
    {
        var page=new WebWidgetDescriptor("apple-music-web","Apple Music","https://scout-ahead.invalid/","music",WebWidgetCatalog.DefaultUnloadAfterIdleSeconds,true);
        var open=(Scout.WebWidgetWindow)Call(window,"WebWindowFor",page)!;
        try
        {
            void Open()=>open.Open(null,System.Windows.Media.Brushes.Black,1);
            Open();
            Check((bool)Get(open,"welcoming")!,"a page of music starts with its welcome");
            var inside=(Scout.WebWidgetPage)Get(open,"page")!;
            await until(()=>Task.FromResult(inside.Started),"the page loads behind the welcome",()=>Task.FromResult($"paused {Scout.WebWidgetPage.Paused}, visible {open.IsVisible}"));
            await inside.Start().WaitAsync(limit);
            Check(!IsWindowVisible(inside.Handle),"and is not seen yet");
            open.Leave(atOnce:true);
            Check(!((CoreWebView2Controller)Get(inside,"controller")!).IsVisible,"closing the welcome puts it to sleep");
            Open();
            Check((bool)Get(open,"welcoming")!&&ReferenceEquals(Get(open,"page"),inside),"opened again it is still the welcome, with the same page behind");
            Call(open,"Enter",(object?)null);
            Check(((CoreWebView2Controller)Get(inside,"controller")!).IsVisible,"going in uses the page that was loading");
            open.Leave(atOnce:true);Open();
            Check(!(bool)Get(open,"welcoming")!,"and once the user has been in it, it opens as it was left");
        }
        finally{open.Finish();}
    }

    /// <summary>A page read as part of the desktop would make the glass blur and draw everything again with each of its frames.</summary>
    static void CheckPageOutOfGlass(Scout.MainWindow window)
    {
        static uint Affinity(System.Windows.Window one)
        {
            if(!GetWindowDisplayAffinity(new System.Windows.Interop.WindowInteropHelper(one).Handle,out uint value))throw new System.ComponentModel.Win32Exception();
            return value;
        }
        if(Get(window,"browserOverlay") is Scout.Glass.HwndOverlayWindow page&&Get(window,"liquidBackdrop") is Scout.Glass.LiquidBackdropCapture glass)
        {
            // The checks start with the glass off; without it there would be nothing to leave the page out of.
            bool on=glass.IsEnabled;
            glass.SetEnabled(true);
            Console.WriteLine($"  glass: {(glass.IsSuspended?"suspended, "+glass.SuspendReason+" "+glass.LastError:"live")}, window {Affinity(window)}, page {Affinity(page)}");
            Check(!glass.IsSuspended&&Affinity(window)!=0,"the glass reads the desktop here, without Scout in it");
            Check(Affinity(page)==Affinity(window),"the page in the large panel is out of the glass just like Scout");
            glass.ToggleSnipping();
            Check(Affinity(window)==0&&Affinity(page)==0,"both are in sight for a screenshot");
            glass.ToggleSnipping();
            Check(Affinity(window)!=0&&Affinity(page)==Affinity(window),"and out again after it");
            glass.SetEnabled(on);
        }
        else Console.WriteLine("  no separate window for the page here: nothing to compare");

        // What the glass may leave for later, and what it may not.
        var under=new System.Drawing.Rectangle(100,100,600,400);
        var deep=Scout.Glass.DesktopFrameStream.Inside(under,1.5);
        Check(deep==new System.Drawing.Rectangle(190,190,420,220),"60 DIP from the edge of a page are always read");
        Check(Scout.Glass.DesktopFrameStream.Inside(new(0,0,120,900),1).IsEmpty,"a narrow page hides nothing");
        int[] before=new int[20*10],after=new int[24*10];
        var skip=new System.Drawing.Rectangle(5,3,10,4);
        bool Same(System.Drawing.Rectangle left)=>Scout.Glass.DesktopFrameStream.Same(after,24,before,20,20,10,left);
        after[4*24+7]=1;
        Check(Same(skip)&&!Same(default),"a change far under a page waits for the next full look");
        after[4*24+7]=0;after[4*24+4]=1;
        Check(!Same(skip),"a change just outside is seen at once");
        after[4*24+4]=0;after[4*24+22]=1;
        Check(Same(default),"what lies past the end of each row does not count");
    }

    struct ScreenSpot{public int X,Y;}
    [System.Runtime.InteropServices.DllImport("user32.dll")]static extern bool SetCursorPos(int x,int y);
    [System.Runtime.InteropServices.DllImport("user32.dll")]static extern IntPtr WindowFromPoint(ScreenSpot at);
    [System.Runtime.InteropServices.DllImport("user32.dll",EntryPoint="GetWindowThreadProcessId")]static extern uint OwnerOf(IntPtr window,out uint process);
    [System.Runtime.InteropServices.DllImport("user32.dll")]static extern void mouse_event(uint what,int x,int y,uint data,nuint extra);
    [System.Runtime.InteropServices.DllImport("user32.dll",SetLastError=true)]
    static extern bool GetWindowDisplayAffinity(IntPtr window,out uint affinity);
}
