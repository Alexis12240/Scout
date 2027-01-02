using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
namespace Scout;

/// <summary>What the browser tells of the players of a page. No WPF nor browser, so it can be checked anywhere.</summary>
internal sealed class PagePlayerLog
{
    sealed class Player{internal bool Plays,Sound;internal double Length,Last=double.MinValue;}
    readonly Dictionary<string,Player> players=[];

    internal bool Playing=>players.Values.Any(player=>player is {Plays:true,Sound:true});
    internal double Longest=>players.Values.Where(player=>player is {Plays:true,Sound:true}).Select(player=>player.Length).DefaultIfEmpty(0).Max();

    /// <summary>True when one with sound has just started.</summary>
    internal bool Events(string told)=>Read(told,"events",(player,item)=>
    {
        // They come together every second, and not always in the order in which they happened.
        double at=item.TryGetProperty("timestamp",out var stamp)&&stamp.ValueKind==JsonValueKind.Number?stamp.GetDouble():player.Last;
        using var said=JsonDocument.Parse(item.GetProperty("value").GetString()??"{}");
        switch(said.RootElement.TryGetProperty("event",out var name)?name.GetString():null)
        {
            case "kPlay":if(at>=player.Last){player.Last=at;player.Plays=true;}return true;
            // Its end is not one of them: what repeats ends each time and goes on, and what does not is also paused.
            case "kPause":if(at>=player.Last){player.Last=at;player.Plays=false;}return false;
            case "kWebMediaPlayerDestroyed":player.Plays=false;return false;
            // Something without an end says it with a word, or with an enormous number.
            case "kDurationChanged":player.Length=said.RootElement.TryGetProperty("duration",out var length)?length.ValueKind==JsonValueKind.Number?length.GetDouble():double.PositiveInfinity:0;return false;
            default:return false;
        }
    });

    internal bool Properties(string told)=>Read(told,"properties",(player,item)=>
    {
        if(item.GetProperty("name").GetString()!="kAudioTracks")return false;
        bool before=player.Sound;
        player.Sound=item.GetProperty("value").GetString() is {Length:>2};
        return !before&&player.Sound;
    });

    bool Read(string told,string list,Func<Player,JsonElement,bool> each)
    {
        try
        {
            using var read=JsonDocument.Parse(told);
            string id=read.RootElement.GetProperty("playerId").GetString()??"";
            if(!players.TryGetValue(id,out var player))players[id]=player=new();
            bool news=false;
            foreach(var item in read.RootElement.GetProperty(list).EnumerateArray())news|=each(player,item);
            // Those that are gone are not kept.
            if(list=="events"&&told.Contains("kWebMediaPlayerDestroyed",StringComparison.Ordinal))players.Remove(id);
            return news&&player is {Plays:true,Sound:true};
        }
        catch(Exception error) when(error is JsonException or InvalidOperationException or KeyNotFoundException){return false;}
    }
}
