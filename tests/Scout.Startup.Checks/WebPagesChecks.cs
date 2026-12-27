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
            Check(await inside.Erase(["scout-probe.invalid"]).WaitAsync(limit),"turning a page off erases its session");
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
}
