using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Scout.Core;
using Scout.Glass;
namespace Scout;

public partial class MainWindow
{
    /// <summary>What Scout keeps about the pages. Their sessions are in <see cref="BrowserProfile"/>.</summary>
    static string WebWidgetProfile=>Path.Combine(ScoutSettings.DataDirectory,"WebWidgetProfile");
    readonly PageIcons pageIcons=new(Path.Combine(WebWidgetProfile,"icons"));
    readonly PageIconSource iconSource=new();
    /// <summary>When each page was last asked for its icon, so one that does not answer is not asked every time.</summary>
    readonly Dictionary<string,DateTime> iconsAsked=new(StringComparer.OrdinalIgnoreCase);
    static readonly TimeSpan IconRetry=TimeSpan.FromHours(1);
    readonly WebWidgetState webWidgetSizes=new(Path.Combine(WebWidgetProfile,"sizes.json"));
    /// <summary>What each page asks for, kept so that it opens whole the next time.</summary>
    readonly PageNeeds pageNeeds=PageNeeds.Shared=new(Path.Combine(WebWidgetProfile,"widths.json"));
    /// <summary>Each page with its own browser, also the ones asleep out of sight.</summary>
    readonly Dictionary<string,WebWidgetWindow> webWidgets=new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The page on screen that was opened last.</summary>
    WebWidgetWindow? webWidget;
    bool webWidgetsWatched;

    /// <param name="address">Another place of the same page, instead of the one it starts in.</param>
    Task OpenWebWindow(WebWidgetDescriptor page,string? address=null)
    {
        if(exiting||!WebWidgetCatalog.IsAllowedWidgetUrl(page.Url))return Task.CompletedTask;
        lastMusicPage.Use(page);
        // On screen or playing in the large panel, it goes on there: opening it again would cut the music.
        string? there=PlaceOf(page,webTabs.GetValueOrDefault(page.Id)?.CoreWebView2);
        if(InLargePanel(page)||!CloseLargeTab(page.Id))
        {
            widgetsPanel?.Leave(atOnce:true);
            if(!IsVisible)ShowScout();
            return address is null?OpenWebWidgetAsync(page):Navigate(address,windowTitle:page.Title,tabId:page.Id);
        }
        // One at a time beside the bar; a pinned one stays where it is.
        if(webWidget is {Pinned:false} other&&other.Page.Id!=page.Id)other.Leave(atOnce:true);
        var window=WebWindowFor(page);
        webWidget=window;
        // The widgets turn into the page, in the same glass: they go once it is on screen in their place.
        var widgets=widgetsPanel;
        if(!window.IsVisible)window.Born=widgets is {GlassBounds:{IsEmpty:false} glass}?glass:null;
        var from=window.TakesOver?widgets?.HandOver(page.Id):null;
        if(from is null)widgets?.Leave(atOnce:true);
        var (live,material,edge)=SmallGlass(window);
        window.Opening=WidgetSpring;
        window.Open(live,material,edge,address??there,from);
        if(from is not null)window.OnceDrawn(()=>widgets!.Leave(atOnce:true));
        RefreshSmallGlass();
        newsNotice?.Leave();
        return Task.CompletedTask;
    }

    /// <summary>Asks the pages that are on for their icon, so the shortcuts have it without opening them.</summary>
    async Task AskPageIcons()
    {
        var pages=WebWidgetCatalog.ResolveEnabled(settings.EnabledWebWidgets);
        pageIcons.Load(pages);
        var now=DateTime.UtcNow;
        var wanted=pages.Where(page=>pageIcons.Wants(page)&&!(iconsAsked.TryGetValue(page.Id,out var at)&&now-at<IconRetry)).ToArray();
        foreach(var page in wanted)iconsAsked[page.Id]=now;
        await Task.WhenAll(wanted.Select(Ask));

        async Task Ask(WebWidgetDescriptor page)
        {
            var icon=await iconSource.Find(page);
            // It may have been turned off while the answer was on its way.
            if(icon is null||exiting||!settings.EnabledWebWidgets.Contains(page.Id,StringComparer.OrdinalIgnoreCase)||!pageIcons.Keep(page,icon,asked:true))return;
            RefreshShortcuts();RefreshServices();
        }
    }

    void RefreshShortcuts()
    {
        if(widgetsPanel is not {} panel)return;
        panel.Widgets.ShowShortcuts(WebWidgetCatalog.ResolveEnabled(settings.EnabledWebWidgets),pageIcons.Find);
        panel.Refresh();
    }

    /// <summary>How the widgets come: the user chooses how much they bounce.</summary>
    internal Scout.Glass.Spring WidgetSpring=>settings.WidgetBounce==WidgetBounces.Lively?Scout.Glass.Spring.Floating:Scout.Glass.Spring.Opening;

    WebWidgetWindow WebWindowFor(WebWidgetDescriptor page)
    {
        if(webWidgets.TryGetValue(page.Id,out var known))return known;
        WatchWebWidgets();
        pageIcons.Load([page]);
        var window=new WebWidgetWindow(page,BrowserProfile,pageIcons,webWidgetSizes,WebWidgetPlace);
        webWidgets[page.Id]=window;
        window.NewsChanged+=announce=>OnWebNews(window,announce);
        WatchAccount(window);
        window.ScoutDismissed+=()=>{if(IsVisible&&!exiting)LeaveScout();};
        window.Sounding+=()=>OnPageHeard(page.Id,window.Core);
        window.UseWelcome(()=>(mediaWidgetService,TogglePlayback));
        WelcomeCalendar(window);
        window.Slept+=()=>ForgetOnScreen(window);
        window.PageShown+=FollowPages;
        window.Finished+=()=>
        {
            if(webWidgets.TryGetValue(page.Id,out var kept)&&ReferenceEquals(kept,window))webWidgets.Remove(page.Id);
            ForgetOnScreen(window);
            if(!exiting)RefreshNews();
        };
        return window;
    }

    /// <summary>Where the user is inside a page, to go on there in another window. Null in its first place, and while signing in.</summary>
    static string? PlaceOf(WebWidgetDescriptor page,CoreWebView2? core)
    {
        try
        {
            return core?.Source is {} at&&Uri.TryCreate(at,UriKind.Absolute,out var place)&&place.Scheme==Uri.UriSchemeHttps
                &&string.Equals(place.Host,new Uri(page.Url).Host,StringComparison.OrdinalIgnoreCase)&&place.AbsoluteUri!=new Uri(page.Url).AbsoluteUri?at:null;
        }
        catch(Exception error) when(Gone(error)){return null;}
    }

    void ForgetOnScreen(WebWidgetWindow window)
    {
        if(!ReferenceEquals(webWidget,window))return;
        webWidget=webWidgets.Values.FirstOrDefault(other=>!ReferenceEquals(other,window)&&other.IsVisible&&!other.Leaving);
        if(!leavingTogether)RefreshSmallGlass();
    }

    /// <summary>Several pages go with Scout. Each one would give the glass to the next, which starts to read the desktop only to
    /// leave as well; now it is shared out once, when all of them have gone.</summary>
    bool leavingTogether;
    void LeaveTogether()
    {
        leavingTogether=true;
        try{foreach(var window in webWidgets.Values.Where(window=>!window.Pinned).ToArray())window.Leave(atOnce:true);}
        finally{leavingTogether=false;}
    }

    void WatchWebWidgets()
    {
        if(webWidgetsWatched)return;
        webWidgetsWatched=true;
        WatchPinnedPages();
        IsVisibleChanged+=(_,_)=>
        {
            if(!IsVisible)LeaveTogether();
            RefreshSmallGlass();
        };
        Closed+=(_,_)=>{foreach(var window in webWidgets.Values.ToArray())window.Finish();};
    }

    /// <summary>Beside the bar, on the side with room; under it when there is none.</summary>
    /// <param name="born">The widgets it was opened from: it stays where they were.</param>
    (Point Corner,bool FromRight,Size Size) WebWidgetPlace(Size size,double scale,Rect? born)
    {
        double gap=LiquidIslandMotion.Gap*scale;
        if(PresentationSource.FromVisual(this) is null||BarIsland.ActualWidth<=0)
        {
            var main=System.Windows.Forms.Screen.PrimaryScreen?.WorkingArea??new(0,0,1280,720);
            return (new(main.Left+(main.Width-size.Width)/2,main.Top+main.Height*0.12),false,size);
        }
        var bar=BarBounds;
        var start=PointToScreen(bar.TopLeft);var end=PointToScreen(bar.BottomRight);
        var area=System.Windows.Forms.Screen.FromPoint(new((int)((start.X+end.X)/2),(int)start.Y+1)).WorkingArea;
        var bounds=new Rect(start,end);var screen=new Rect(area.Left,area.Top,area.Width,area.Height);var taken=PinnedPages(except:webWidget);
        if(born is {} from&&screen.IntersectsWith(from))return BesideBar.InPlace(from,bounds,size,screen,gap,taken);
        var (corner,fromRight)=BesideBar.Place(bounds,size,screen,gap,taken);
        return (corner,fromRight,size);
    }

    /// <summary>The glass of the pinned pages on screen, in pixels.</summary>
    internal Rect[] PinnedPages(WebWidgetWindow? except=null)
        =>[..webWidgets.Values.Where(window=>window is {Pinned:true,IsVisible:true,Leaving:false}&&!ReferenceEquals(window,except)).Select(window=>window.GlassBounds)];
}
