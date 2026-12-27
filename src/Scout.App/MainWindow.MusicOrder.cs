using System.IO;
using System.Runtime.CompilerServices;
using Scout.Core;
namespace Scout;

/// <summary>A song asked for by its name: its page opens with the search done, and the user plays the one they want.</summary>
public partial class MainWindow
{
    readonly LastMusicPage lastMusicPage=new(Path.Combine(WebWidgetProfile,"music.txt"));
    readonly ConditionalWeakTable<ResultItem,MusicOrder.Asked> songOffers=[];

    MusicOrder.Asked? AskedSong(string text)
        =>MusicOrder.Parse(text) is not {} asked?null:asked with{Page=asked.Page??MusicOrder.Usual(lastMusicPage.Id,settings.EnabledWebWidgets)};

    /// <summary>The tall first row that offers to look for the song, or null when none was asked for or there is nowhere to look.</summary>
    ResultItem? CreateSongItem(string text)
    {
        if(mode!=SearchModes.All||AskedSong(text) is not {Page:{} page} asked)return null;
        string detail=(EnglishLevels?"Search in ":"Buscar en ")+page.Title;
        var item=new ResultItem(new(asked.Song,"cmd:"+MusicOrder.Command,CommandCategories.Utilities,detail,HitKinds.Command),ResultGroups.BestMatch,
            new CommandSpec(MusicOrder.Command,asked.Song,CommandCategories.Utilities,"MusicNoteIcon",detail));
        item.SetFeedback(detail);
        pageIcons.Load([page]);
        if(pageIcons.Find(page) is {} icon)item.ShowIcon(icon);
        songOffers.Add(item,asked);
        return item;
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
        OpenWebWindow(page,address).Observe("music-order");
    }
}
