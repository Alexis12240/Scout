using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using Scout.Core;
namespace Scout;

public partial class MainWindow
{
    static readonly TimeSpan WatchStart=TimeSpan.FromSeconds(45),WatchEvery=TimeSpan.FromMinutes(1);
    readonly NewsBell newsBell=new();
    DispatcherTimer? newsWatch;
    NoticeWindow? newsNotice;
    WebWidgetDescriptor? newsPage;

    protected override void OnInitialized(EventArgs e)
    {
        base.OnInitialized(e);
        NewsHost.Child=newsBell;
        newsBell.Pressed+=OpenNews;
        // Scout opens first; the pages can wait.
        newsWatch=new(DispatcherPriority.Background){Interval=WatchStart};
        newsWatch.Tick+=(_,_)=>
        {
            if(exiting){newsWatch.Stop();return;}
            newsWatch.Interval=WatchEvery;
            WatchPages();
        };
        newsWatch.Start();
        BrowserPopupWindow.Heard+=OnPopupHeard;Closed+=(_,_)=>BrowserPopupWindow.Heard-=OnPopupHeard;
        RefreshOwnWidgets();
        WatchAgenda();
        WatchOwn();
        ResumeCountdown();
        WatchDictation();WatchTalk();WatchFacts();
        IsVisibleChanged+=(_,_)=>RefreshSmallGlass();
        Closed+=(_,_)=>{newsWatch.Stop();newsNotice?.Leave(atOnce:true);clipboardWatch?.Dispose();DropAwayGlass();};
    }

    void OnPopupHeard(Microsoft.Web.WebView2.Core.CoreWebView2 core)=>OnPageHeard("",core);

    /// <summary>Keeps a browser asleep for each page that may announce something, and lets go of the ones turned off.</summary>
    void WatchPages()
    {
        var watched=WebNap.Watched(WebWidgetCatalog.ResolveEnabled(settings.EnabledWebWidgets),page=>webWidgetSizes.Opened(page)&&!settings.QuietWidgets.Contains(page));
        foreach(var window in webWidgets.Values.ToArray()){window.Announces=watched.Any(page=>page.Id==window.Page.Id);window.Quotes=settings.QuotingWidgets.Contains(window.Page.Id);}
        if(WebWidgetPage.Paused){RefreshNews();return;}
        foreach(var page in watched)
        {
            if(webWidgets.ContainsKey(page.Id)||InLargePanel(page)&&!LargePanelSleeps||!CloseLargeTab(page.Id))continue;
            var window=WebWindowFor(page);
            window.Announces=true;window.Quotes=settings.QuotingWidgets.Contains(page.Id);
            window.StartAsleep();
        }
        RefreshNews();
    }

    /// <summary>Some pages only work in one place at a time, and the large panel uses the same session.</summary>
    bool InLargePanel(WebWidgetDescriptor page)=>webVisible&&PageIcons.Owner(browser?.Source?.ToString())?.Id==page.Id;

    /// <summary>With Scout hidden the large panel goes to sleep after a while, and asleep it hears nothing: from then on its page
    /// is watched like the others.</summary>
    bool LargePanelSleeps
    {
        get
        {
            try{return !IsVisible&&browser?.CoreWebView2 is {IsSuspended:true};}
            catch(Exception error) when(Gone(error)){return false;}
        }
    }

    IReadOnlyList<WebWidgetWindow> PagesWithNews()=>webWidgets.Values.Where(window=>window.Announces&&window.News.Any).ToArray();

    void OnWebNews(WebWidgetWindow window,bool announce)
    {
        if(exiting)return;
        RefreshNews();
        if(!announce||!window.News.Any||!Interruptible())return;
        newsPage=window.Page;
        var said=NewsNotice(window);
        if(newsNotice is {} shown){shown.Update(said);return;}
        var notice=new NoticeWindow(said,scale=>NoticePlace(scale,CountdownRows));
        newsNotice=notice;
        notice.Dropped+=AskTimerRoom;
        notice.Landing=(dropped,thrown)=>LandNotice(notice,dropped,thrown);
        notice.Finished+=()=>{if(ReferenceEquals(newsNotice,notice))newsNotice=null;RefreshSmallGlass();};
        notice.Said.Dismissed+=()=>notice.Leave();
        notice.Said.Acted+=()=>{notice.Leave();if(newsPage is {} page)OpenWebWindow(page).Observe("web-news");};
        var (live,material,edge)=SmallGlass(notice);
        notice.Open(live,material,edge);
        RefreshSmallGlass();
    }

    Notice NewsNotice(WebWidgetWindow window)=>new(window.Page.IconKey=="calendar"?"CalendarGlyph":"ChatGlyph",window.Page.Title,
        window.Quote??WebNap.Words(window.Page,window.News.Unread,EnglishLevels),EnglishLevels?"Open":"Abrir",Own:pageIcons.Find(window.Page),Whole:true);

    /// <summary>The fifth icon of the bar, and the news inside the widgets when they are open.</summary>
    void RefreshNews()
    {
        var news=PagesWithNews();
        if(news.Count==0)newsNotice?.Leave();
        else newsBell.Show(news.Count==1?news[0].Page:null,news.Count==1?pageIcons.Find(news[0].Page):null,news.Sum(window=>window.News.Unread),EnglishLevels);
        NewsHost.Visibility=news.Count>0?Visibility.Visible:Visibility.Collapsed;
        if(widgetsPanel is {} panel)ShowNews(panel.Widgets);
    }

    void ShowNews(WidgetsContent widgets)=>widgets.ShowNews([..PagesWithNews().Select(window=>new PageNews(window.Page,WebNap.Words(window.Page,window.News.Unread,EnglishLevels)))],pageIcons.Find);

    void OpenNews()
    {
        var news=PagesWithNews();
        if(news.Count==1)OpenWebWindow(news[0].Page).Observe("web-news");
        else if(widgetsPanel is null)ToggleWidgets().Observe("web-news");
    }

    /// <summary>Not over a presentation, a game or a film in full screen, nor when Windows asks for quiet: then there is
    /// only the icon.</summary>
    static Func<bool> Interruptible=()=>SHQueryUserNotificationState(out int state)!=0||state==AcceptsNotifications;
    const int AcceptsNotifications=5;
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("shell32.dll")]static extern int SHQueryUserNotificationState(out int state);
}
