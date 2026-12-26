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
            return tabs[id].CoreWebView2;
        }
        async Task Until(Func<Task<bool>> ready,string what)
        {
            var end=DateTime.UtcNow+limit;
            while(!await ready()){if(DateTime.UtcNow>end)throw new TimeoutException(what);await Task.Delay(100);}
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
        large.NavigateToString($"<audio loop preload='auto' src='data:audio/wav;base64,{Convert.ToBase64String(wave)}'></audio>");
        Task<string> Ask(string script)=>large.ExecuteScriptAsync(script);
        await Until(async()=>await Ask("document.querySelector('audio')?.duration>0")=="true","audio ready");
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

        foreach(string id in new[]{"one","two","three","four"})await Large(id);
        Check(tabs.Count==3&&!tabs.ContainsKey("one"),"no more than three pages stay alive, and the oldest one leaves");
        Check((await tabs["four"].CoreWebView2.CookieManager.GetCookiesAsync(site)).Count==0,"a session erased in the small window is gone from the large panel too");
        Call(window,"DisposeBrowser");
        Check(tabs.Count==0,"closing the browser lets every page go");
        window.Hide();
    }
}
