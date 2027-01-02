using System;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;
using Scout.Core;
namespace Scout;

/// <summary>«Opening» lasts until the page can be used, not only until it arrives.</summary>
internal sealed partial class WebWidgetPage
{
    static readonly TimeSpan StepAnswer=TimeSpan.FromSeconds(1);
    int turn,looks,steps;
    long openingAt,seenAt;
    /// <summary>What the opening is made of, in milliseconds since it was asked for: the browser ready, the page there, and plainly drawn.</summary>
    double? browserAt,thereAt,drawnAt;
    /// <summary>It was shown because the time was over, not because it was ready.</summary>
    bool limit;
    double Since=>System.Diagnostics.Stopwatch.GetElapsedTime(openingAt).TotalMilliseconds;
    /// <summary>Asked to go back or forward, and still not known whether that loads the page again.</summary>
    bool stepping;
    /// <summary>The page is there, though it may still be drawing itself.</summary>
    bool arrived;
    /// <summary>One for the whole opening: a page that goes from one address to another does not start over.</summary>
    DateTime? latest;

    void Set(WebPageState state)
    {
        turn++;looks++;
        if(state==WebPageState.Opening){openingAt=System.Diagnostics.Stopwatch.GetTimestamp();browserAt=thereAt=drawnAt=null;limit=false;}
        else if(openingAt!=0)
        {
            // Which of the pages Scout already brings, never an address.
            // Behind, nobody is waiting for it. What was waited is counted from when it was asked for, or from when it came in sight.
            PerformanceLog.Add("page",awake?page.Id:page.Id+"-behind",Since,state.ToString(),("waited",awake?Math.Min(Since,System.Diagnostics.Stopwatch.GetElapsedTime(seenAt).TotalMilliseconds):null),
                ("browser",browserAt),("there",thereAt),("drawn",drawnAt),("limit",limit?1:0));
            openingAt=0;
        }
        State=state;
        if(state==WebPageState.Opening){arrived=false;latest=null;Expect();}
        else Prepared();
        StateChanged?.Invoke(state);
    }

    /// <summary>A connection that never answers must not leave it opening for ever. If the page comes later, it is shown.</summary>
    void Expect()=>Limit(++turn).Observe("web-widget-limit");

    async Task Limit(int mine)
    {
        await Task.Delay(PageCalm.Arrival);
        if(disposed||mine!=turn||arrived||State!=WebPageState.Opening||Asleep)return;
        Set(NetworkInterface.GetIsNetworkAvailable()?WebPageState.Failed:WebPageState.Offline);
    }

    /// <summary>Closed while it was opening, it was left half way.</summary>
    void GoOnOpening()
    {
        if(State!=WebPageState.Opening||controller?.CoreWebView2 is not {} core)return;
        latest=null;
        if(arrived)WaitUntilCalm(core).Observe("web-widget-calm");else Expect();
    }

    async Task Step(CoreWebView2 core,string address)
    {
        int mine=++steps;
        string answer="";
        try{answer=await core.ExecuteScriptAsync(PageStep.Script(address)).WaitAsync(StepAnswer);}
        catch(Exception error) when(error is TimeoutException or COMException or InvalidOperationException or ObjectDisposedException){}
        // Somewhere else was asked for meanwhile.
        if(disposed||mine!=steps)return;
        if(answer=="\"here\""){wanted=null;Set(WebPageState.Ready);return;}
        if(answer!="\"going\""){Retry();return;}
        wanted=null;
        arrived=true;thereAt=Since;
        WaitUntilCalm(core).Observe("web-widget-calm");
    }

    void Arrive(CoreWebView2 core)
    {
        // On screen it moves on by itself, in sight of the user.
        if(disposed||State is WebPageState.Ready or WebPageState.Refused)return;
        arrived=true;thereAt??=Since;
        WaitUntilCalm(core).Observe("web-widget-calm");
    }

    async Task WaitUntilCalm(CoreWebView2 core)
    {
        int mine=++looks;
        var calm=new PageCalm();
        var end=latest??=DateTime.UtcNow+PageCalm.Longest;
        bool Current()=>!disposed&&mine==looks&&ReferenceEquals(controller?.CoreWebView2,core);
        while(Current())
        {
            var left=end-DateTime.UtcNow;
            bool ready=limit=left<=TimeSpan.Zero;
            if(!ready)
            {
                try
                {
                    if(PageCalm.Read(await core.ExecuteScriptAsync(PageCalm.Script).WaitAsync(calm.Drew&&PageCalm.Answer<left?PageCalm.Answer:left)) is {} page)
                    {
                        if(PageCalm.Missing(page))return;
                        ready=calm.Look(page);
                        if(calm.Drew)drawnAt??=Since;
                    }
                    // Smaller to be whole, it draws itself again: a moment more, still out of sight.
                    if(ready&&Current()&&fitter is {} fits&&await fits.Measure().WaitAsync(left))await Task.Delay(PageCalm.Every);
                }
                catch(TimeoutException){ready=true;limit=!calm.Drew;}
                catch(Exception error) when(error is COMException or InvalidOperationException or ObjectDisposedException){return;}
            }
            // Asleep it does not go on; it is looked at again when it wakes.
            if(!Current()||Asleep)return;
            if(ready){Set(WebPageState.Ready);return;}
            await Task.Delay(PageCalm.Every);
        }
    }

    bool Asleep
    {
        get
        {
            try{return controller?.CoreWebView2.IsSuspended==true;}
            catch(Exception error) when(error is COMException or InvalidOperationException or ObjectDisposedException){return false;}
        }
    }
}
