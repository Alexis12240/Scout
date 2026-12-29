using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
namespace Scout;

/// <summary>Keeps one page whole in its place, in the large panel and in the small windows. It only reads how wide the page is
/// and uses the zoom of the browser; nothing of the page is touched.</summary>
internal sealed class PageFitter
{
    // A page goes on arranging itself after it has loaded, and more so when it opens a session.
    static readonly double[] Looks=[0.4,2,6,20];
    const double Same=0.01,Narrow=200;

    readonly CoreWebView2 core;
    readonly Func<double> width,zoom;
    readonly Action<double> apply;
    readonly Func<bool> seen;
    readonly PageFit fit=new();
    readonly DispatcherTimer timer=new(DispatcherPriority.Background);
    int look;
    double asked=1;

    /// <param name="width">Of the place, in units of the page with no zoom.</param>
    /// <param name="seen">Whether it is on screen; out of sight it is left alone.</param>
    internal PageFitter(CoreWebView2 core,Func<double> width,Func<double> zoom,Action<double> apply,Func<bool> seen)
    {
        this.core=core;this.width=width;this.zoom=zoom;this.apply=apply;this.seen=seen;
        timer.Tick+=(_,_)=>Look().Observe("page-fit");
        core.SourceChanged+=(_,_)=>{Visit();Placed();};
        core.NavigationCompleted+=(_,_)=>{Visit();Placed();LookAgain();};
    }

    /// <summary>Whether this site has been measured in a place of its own; until then it may still be cut.</summary>
    internal bool Measured{get;private set;}

    void Visit(){if(fit.Visit(core.Source))Measured=false;}

    /// <summary>Its place may have changed.</summary>
    internal void Placed()
    {
        Apply();
        if(!timer.IsEnabled)LookAgain();
    }

    /// <summary>The zoom changed; unless it was Scout, it was the user.</summary>
    internal void Zoomed()=>Tolerate(()=>
    {
        double now=zoom();
        if(Math.Abs(now-asked)<Same)return;
        asked=now;fit.Choose(now,width());
    });

    /// <summary>Back to the size that fits.</summary>
    internal void Restore(){fit.Restore();Apply();}

    internal double Wanted(double place)=>asked=fit.Zoom(place);

    void Apply()=>Tolerate(()=>
    {
        double place=width();
        if(place<=0)return;
        double now=Wanted(place);
        if(Math.Abs(zoom()-now)>=Same)apply(now);
    });

    void LookAgain(){look=0;timer.Stop();timer.Interval=TimeSpan.FromSeconds(Looks[0]);timer.Start();}

    /// <summary>Takes its size before it is seen, so it does not change in sight. True when it did change.</summary>
    internal async Task<bool> Measure()
    {
        try
        {
            // Without its place yet, everything sticks out.
            if(width()<Narrow)return false;
            string source=core.Source,answer=await core.ExecuteScriptAsync(PageFit.Script);
            if(core.Source!=source)return false;
            Measured=true;
            if(!fit.Learn(answer))return false;
            Apply();
            return true;
        }
        catch(Exception error) when(Gone(error)){return false;}
    }

    async Task Look()
    {
        timer.Stop();
        int mine=look;
        try
        {
            if(!seen()||width()<Narrow)return;
            string source=core.Source;
            string answer=await core.ExecuteScriptAsync(PageFit.Script);
            if(core.Source==source){Measured=true;if(fit.Learn(answer))Apply();}
        }
        catch(Exception error) when(Gone(error)){return;}
        // Another round may have started meanwhile.
        if(timer.IsEnabled||mine!=look||++look>=Looks.Length)return;
        timer.Interval=TimeSpan.FromSeconds(Looks[look]-Looks[look-1]);timer.Start();
    }

    // The browser may go away between two calls.
    static void Tolerate(Action ask){try{ask();}catch(Exception error) when(Gone(error)){}}
    static bool Gone(Exception error)=>error is COMException or InvalidOperationException or ObjectDisposedException;
}
