using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows.Threading;
using Scout.Core;
namespace Scout;

/// <summary>A song asked for by its name: its page opens with the search done, and the user plays the one they want.
/// Once it plays, the small window leaves and the music island stays.</summary>
public partial class MainWindow
{
    readonly LastMusicPage lastMusicPage=new(Path.Combine(WebWidgetProfile,"music.txt"));
    readonly ConditionalWeakTable<ResultItem,MusicOrder.Asked> songOffers=[];

    MusicOrder.Asked? AskedSong(string text)
        =>MusicOrder.Parse(text) is not {} asked?null:asked with{Page=asked.Page??MusicOrder.Usual(lastMusicPage.Id,settings.EnabledWebWidgets)};

    /// <summary>The tall first row that offers to look for the song and, when no page was named, one more for each of the others
    /// that are on. None when no song was asked for or there is nowhere to look.</summary>
    IReadOnlyList<ResultItem> CreateSongItems(string text)
    {
        if(mode!=SearchModes.All||AskedSong(text) is not {Page:{} page} asked)return [];
        var others=MusicOrder.Parse(text)?.Page is null?MusicOrder.Others(page,settings.EnabledWebWidgets):[];
        pageIcons.Load([page,..others]);
        return [Offer(page,ResultGroups.BestMatch),..others.Select(other=>Offer(other,ResultGroups.AlsoIn))];

        ResultItem Offer(WebWidgetDescriptor where,string group)
        {
            string detail=(EnglishLevels?"Search in ":"Buscar en ")+where.Title;
            // One path for each page: two rows with the same one would be taken for the same result.
            var item=new ResultItem(new(asked.Song,"cmd:"+MusicOrder.Command+":"+where.Id,CommandCategories.Utilities,detail,HitKinds.Command),group,
                new CommandSpec(MusicOrder.Command,asked.Song,CommandCategories.Utilities,"MusicNoteIcon",detail));
            item.SetFeedback(detail);
            if(pageIcons.Find(where) is {} icon)item.ShowIcon(icon);
            songOffers.Add(item,asked with{Page=where});
            return item;
        }
    }

    bool TryLookForSong(ResultItem item)
    {
        if(item.Command?.Id!=MusicOrder.Command)return false;
        if(songOffers.TryGetValue(item,out var asked))LookForSong(asked);
        return true;
    }

    /// <summary>The same, said. False when no song was asked for, and then it may be another order.</summary>
    internal bool TrySongOrder(string utterance)
    {
        if(exiting||AskedSong(utterance) is not {} asked)return false;
        if(asked.Page is null)
        {
            Notify(EnglishLevels?"Where? Say “on Spotify”, “on Apple Music” or “on YouTube Music”":"¿En cuál? Di «en Spotify», «en Apple Music» o «en YouTube Music»");
            return true;
        }
        LookForSong(asked);
        return true;
    }

    void LookForSong(MusicOrder.Asked asked)
    {
        if(asked.Page is not {} page||MusicOrder.Address(page.Id,asked.Song) is not {} address)return;
        QueryBox.Clear();
        if(!IsVisible)ShowScout();
        var known=webWidgets.GetValueOrDefault(page.Id);
        // Out of sight in the large panel, it comes to the small window: the search takes the place of what was playing anyway.
        if(!InLargePanel(page))CloseLargeTab(page.Id,evenPlaying:true);
        string? before=AddressOf(known);
        OpenWebWindow(page,address).Observe("music-order");
        if(webWidget is {} window&&window.Page.Id==page.Id)LeaveOncePlaying(window,before);
    }

    // --- From the small window to the island

    static readonly TimeSpan SongPatience=TimeSpan.FromMinutes(5);
    DispatcherTimer? songLook;
    /// <summary>The island only takes over when it has something to show.</summary>
    Func<bool>? islandHasSong;
    bool IslandHasSong()=>islandHasSong?.Invoke()??mediaWidgetService?.CurrentSnapshot is {IsAvailable:true,IsPlaying:true};

    /// <summary>The window opened by an order leaves by itself when the song starts, once. Pinned, closed or after a while
    /// without playing anything, it is left alone.</summary>
    void LeaveOncePlaying(WebWidgetWindow window,string? before)
    {
        songLook?.Stop();
        // The island needs to know what is playing, also right after Scout starts.
        if(!ManualInitialization)InitializeMediaAndHardwareWidgets();
        var wait=new SongWait(before);
        var until=DateTime.UtcNow+SongPatience;
        var look=songLook=new DispatcherTimer(DispatcherPriority.Background){Interval=SongWait.Look};
        look.Tick+=(_,_)=>
        {
            if(exiting||!window.IsVisible||window.Leaving||window.Pinned||DateTime.UtcNow>until){look.Stop();return;}
            if(!wait.Plays(Plays(window.Core),AddressOf(window))||!IslandHasSong())return;
            look.Stop();
            ToIsland(window);
        };
        look.Start();
    }

    void ToIsland(WebWidgetWindow window)
    {
        Native.GetWindowThreadProcessId(Native.GetForegroundWindow(),out uint front);
        bool here=front==(uint)Environment.ProcessId;
        window.Leave();
        nowPlayingUserHidden=false;
        UpdateNowPlayingStripVisibility();
        // The keyboard goes back to the bar, unless the user is already somewhere else.
        if(here&&IsVisible&&!webVisible&&!internalPageOpen){Activate();QueryBox.Focus();}
    }

    static string? AddressOf(WebWidgetWindow? window)
    {
        try{return window?.Core?.Source;}
        catch(Exception error) when(Gone(error)){return null;}
    }
}
