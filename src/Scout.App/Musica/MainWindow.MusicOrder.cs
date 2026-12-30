using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Scout.Core;
namespace Scout;

/// <summary>A song or an artist asked for by its name: its page opens with the search done and plays the first result; when it was
/// only to be looked for, the user plays the one they want.
/// Once it plays, the small window leaves and the music island stays.</summary>
public partial class MainWindow
{
    readonly LastMusicPage lastMusicPage=new(Path.Combine(WebWidgetProfile,"music.txt"));
    readonly ConditionalWeakTable<ResultItem,MusicOrder.Asked> songOffers=[];

    MusicOrder.Asked? AskedSong(string text)
        =>(MusicOrder.Parse(text)??(NothingToResume(text)?MusicOrder.Anywhere:null)) is not {} asked?null:asked with{Page=asked.Page??MusicOrder.Usual(lastMusicPage.Id,settings.EnabledWebWidgets)};
    /// <summary>«Pon música» goes on with what was paused; without anything, it is something they like.</summary>
    bool NothingToResume(string text)=>mediaWidgetService?.CurrentSnapshot is not {IsAvailable:true}&&MusicOrder.Anything(text);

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
            string detail=(asked.Plays?EnglishLevels?"Play on ":"Reproducir en ":EnglishLevels?"Search in ":"Buscar en ")+where.Title;
            // One path for each page: two rows with the same one would be taken for the same result.
            string title=asked.Own?.Name(EnglishLevels)??asked.Song;
            var item=new ResultItem(new(title,"cmd:"+MusicOrder.Command+":"+where.Id,CommandCategories.Utilities,detail,HitKinds.Command),group,
                new CommandSpec(MusicOrder.Command,title,CommandCategories.Utilities,asked.Plays?MusicOrder.PlayIcon:MusicOrder.LookIcon,detail));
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
        if(asked.Page is not {} page||(asked.Own is {} own?SongPress.Home(page.Id,own):MusicOrder.Address(page.Id,asked.Song)) is not {} address)return;
        QueryBox.Clear();
        if(!IsVisible)ShowScout();
        var known=webWidgets.GetValueOrDefault(page.Id);
        // Out of sight in the large panel, it comes to the small window: the search takes the place of what was playing anyway.
        if(!InLargePanel(page))CloseLargeTab(page.Id,evenPlaying:true);
        string? before=AddressOf(known);
        OpenWebWindow(page,address).Observe("music-order");
        songTurn++;
        lastOrder=(DateTime.UtcNow,()=>{LookForSong(asked);return Task.CompletedTask;});
        // Asked for again where it already was, what sounds there is what was asked for.
        if(webWidget is {} window&&window.Page.Id==page.Id)LeaveOncePlaying(window,asked.Plays&&before==address?null:before);
        if(asked.Own is not null)PlayOwn(asked,page,address,songTurn).Observe("music-own");
        else if(asked.Plays)PlayFirst(page,asked.Song,songTurn).Observe("music-play");
    }

    /// <summary>One for each song asked for: the one before no longer matters.</summary>
    int songTurn;

    /// <summary>The page is left with the search in sight when it has nothing to play, when it changed its shape or when the user goes on by hand.</summary>
    async Task PlayFirst(WebWidgetDescriptor page,string song,int mine)
    {
        // Without a result to follow, it is played where the search is.
        string? to=SongPress.First(page.Id,song) is null?song:null;
        int presses=0;
        bool signIn=false;
        DateTime end=DateTime.UtcNow+SongPress.Longest,pressed=default;
        while(DateTime.UtcNow<end)
        {
            await Task.Delay(SongPress.Look);
            if(exiting||mine!=songTurn)return;
            var window=webWidgets.GetValueOrDefault(page.Id);
            bool small=window is {IsVisible:true,Leaving:false};
            // Closed before it sounded, it is no longer wanted.
            if(!small&&!InLargePanel(page))return;
            if((small?window!.Core:webTabs.GetValueOrDefault(page.Id)?.CoreWebView2) is not {} core)continue;
            // Still going down because another music started: what it says of itself is about to change.
            if(fading.Contains(core))continue;
            try
            {
                if(to is null)
                {
                    if(await Answer(core,SongPress.First(page.Id,song)!) is not {Length:>0} first)continue;
                    if(!SongPress.Leads(page.Id,first))return;
                    to=first;
                    if(small)window!.Go(first);else core.Navigate(first);
                    continue;
                }
                if(DateTime.UtcNow-pressed<SongPress.Again)continue;
                if(presses>0&&core.IsDocumentPlayingAudio)return;
                if(presses==SongPress.Presses(page.Id))continue;
                bool outside=SongPress.Account(page.Id) is {} account&&await Answer(core,account)!="in";
                if(signIn&&outside)continue;
                string answer=await Answer(core,SongPress.Press(page.Id,to));
                // It says that it plays before it sounds.
                if(answer=="going"&&(core.IsDocumentPlayingAudio||SongPress.Account(page.Id) is null))return;
                if(answer!="pressed")continue;
                pressed=DateTime.UtcNow;
                if(outside)
                {
                    // Without an account the press opens its invitation to sign in; afterwards it comes back to the same search.
                    signIn=true;end=pressed+SongPress.SignIn;
                    Notify(EnglishLevels?$"Sign in to {page.Title} and it will play":$"Inicia sesión en {page.Title} y empieza a sonar");
                    continue;
                }
                // Its page starts it when it gets there, or there is nothing else to try.
                if(++presses==SongPress.Presses(page.Id)&&presses==1)return;
            }
            // In the middle of going from one page to the next there is nobody to answer.
            catch(Exception error) when(Gone(error)||error is TimeoutException or JsonException){}
        }
        if(presses>0)Notify(EnglishLevels?$"{page.Title} did not start. Press play in its window":$"{page.Title} no empezó a sonar. Toca reproducir en su ventanita");
    }

    static async Task<string> Answer(CoreWebView2 core,string script)
        =>JsonSerializer.Deserialize<string>(await core.ExecuteScriptAsync(script).WaitAsync(PageAnswer))??"";

    /// <summary>For a list to be in sight, once the page has been drawn.</summary>
    static readonly TimeSpan ListPatience=TimeSpan.FromSeconds(12);

    /// <summary>Their own music: goes to where the page keeps it, finds the list by its name and plays it. When it is not there or more than one could
    /// be, it says so and leaves the page in sight: another music is never put instead.</summary>
    async Task PlayOwn(MusicOrder.Asked asked,WebWidgetDescriptor page,string home,int mine)
    {
        bool english=EnglishLevels,told=false,away=false;
        string? find=SongPress.Find(page.Id,asked.Own!),lead=SongPress.Lead(page.Id,asked.Own!.Any),to=find is null?home:null;
        int presses=0;
        DateTime end=DateTime.UtcNow+SongPress.Longest+ListPatience,looking=default,pressed=default;
        while(DateTime.UtcNow<end)
        {
            await Task.Delay(SongPress.Look);
            if(exiting||mine!=songTurn)return;
            var window=webWidgets.GetValueOrDefault(page.Id);
            bool small=window is {IsVisible:true,Leaving:false};
            if(!small&&!InLargePanel(page))return;
            if((small?window!.Core:webTabs.GetValueOrDefault(page.Id)?.CoreWebView2) is not {} core||fading.Contains(core))continue;
            void Go(string address){if(small)window!.Go(address);else core.Navigate(address);}
            try
            {
                string signed=await Answer(core,SongPress.Signed(page.Id));
                if(signed=="out")
                {
                    away=true;looking=default;
                    if(told)continue;
                    told=true;end=DateTime.UtcNow+SongPress.SignIn;
                    Notify(english?$"Sign in to {page.Title} to hear your music":$"Inicia sesión en {page.Title} para oír tu música");
                    continue;
                }
                if(signed!="in")continue;
                // Without an account the page had gone somewhere else.
                if(away){away=false;Go(home);continue;}
                if(to is null)
                {
                    if(looking==default)looking=DateTime.UtcNow;
                    string found=await Answer(core,find!);
                    if(found.Length==0&&DateTime.UtcNow-looking<ListPatience)continue;
                    if(found.Length==0&&!asked.Own!.Surely)
                    {
                        // «La playlist de éxitos» is not one of theirs: it is looked for like any other.
                        LookForSong(asked with{Own=null,Song="playlist "+asked.Song,Plays=false});
                        return;
                    }
                    if(found.Length==0||!SongPress.Leads(page.Id,found))
                    {
                        if(asked.Own!.Any&&found.Length==0){Notify(english?$"You have no favorites in {page.Title} yet. Tell me a song or an artist":$"Todavía no tienes favoritos en {page.Title}. Dime una canción o un artista");return;}
                        string name=asked.Own!.Playlist??(english?"Favorite Songs":"Canciones favoritas");
                        Notify(found=="many"?english?$"Several playlists fit “{name}”. Choose one":$"Hay varias playlists con «{name}». Elige una"
                            :english?$"I can't find “{name}” among your playlists":$"No encuentro «{name}» entre tus playlists");
                        return;
                    }
                    to=found;end=DateTime.UtcNow+SongPress.Longest;
                    Go(to);
                    continue;
                }
                if(!asked.Plays)return;
                if(lead is not null)
                {
                    if(await Answer(core,lead) is not {Length:>0} first)continue;
                    if(SongPress.Leads(page.Id,first))Go(first);
                    return;
                }
                if(DateTime.UtcNow-pressed<SongPress.Again)continue;
                if(presses>0&&core.IsDocumentPlayingAudio)return;
                if(presses==SongPress.Presses(page.Id))continue;
                string answer=await Answer(core,SongPress.PressList(page.Id,to));
                if(answer=="going"&&core.IsDocumentPlayingAudio)return;
                if(answer=="pressed"){pressed=DateTime.UtcNow;presses++;}
            }
            catch(Exception error) when(Gone(error)||error is TimeoutException or JsonException){}
        }
        if(!told||presses>0)Notify(english?$"{page.Title} did not start. Press play in its window":$"{page.Title} no empezó a sonar. Toca reproducir en su ventanita");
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
