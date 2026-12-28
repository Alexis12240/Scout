using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Scout.Core;
namespace Scout;

/// <summary>Understands a song that is asked for, typed or said: «reproduce Noche de verano en Spotify», «pon música de Los Faroles».
/// Scout only opens the page with the search done; the user is the one who plays it.</summary>
internal static partial class MusicOrder
{
    /// <summary>Command of the row that offers to look for it.</summary>
    internal const string Command="scout.music";
    const int Longest=160;
    const RegexOptions Loose=RegexOptions.IgnoreCase|RegexOptions.CultureInvariant;

    /// <param name="Page">The page that was named, or null when none was.</param>
    internal sealed record Asked(string Song,WebWidgetDescriptor? Page);

    const string Start=@"^(?:(?:por favor|please|quiero que|puedes|podr[ií]as|can you)[\s,]+)?",End=@"(?:[\s,]+(?:por favor|porfa|please))?$",Gap=@"[\s,:]+";
    const string Play=@"(?:reproduce(?:me)?|reprod[uú]ceme|reproducir|reproduzcas|pon(?:me|er|gas)?|toca(?:me|r)?|(?:quiero |quisiera )?escuchar|play|put on|listen to)";
    const string Look=@"(?:busca(?:me|r)?|b[uú]scame|search(?: for)?|find)";
    // As they are written, and as the dictation writes them.
    const string Pages=@"(?:(?<spotify>[e]?spotif(?:y|ai|i))|(?<apple>apple(?: ?music| ?m[uú]sica?)?)|(?<youtube>(?:you ?tube|yt) ?m(?:usic|[uú]sica?)))";
    const string Noun=@"(?:canci[oó]n(?:es)?|m[uú]sica|rolas?|tema|[aá]lbum|disco|songs?|music|album|track)";

    [GeneratedRegex(Start+"(?:"+Play+"|"+Look+")"+Gap+@"(?<song>.+?)[\s,]+(?:en|on|in|con|with|desde)\s+"+Pages+End,Loose)]
    private static partial Regex Named();
    [GeneratedRegex(@"^(?:abre|abrir|open)\s+"+Pages+@"[\s,]+(?:y|and)\s+(?:"+Play+"|"+Look+")"+Gap+"(?<song>.+?)"+End,Loose)]
    private static partial Regex Opened();
    // Without a page only what can be nothing but music: «pon» alone opens applications and «busca» looks for files.
    [GeneratedRegex(Start+@"(?:(?:reproduce(?:me)?|reprod[uú]ceme|reproducir)"+Gap+"(?<song>.+?)|"+Play+Gap+@"(?<song>(?:(?:la|el|una?|the|a|some|algo de)\s+)?"+Noun+@"\s+.+?))"+End,Loose)]
    private static partial Regex Unnamed();
    [GeneratedRegex(@"^(?:(?:la|el|las|los|una?|the|a|some)\s+)?"+Noun+@"(?:\s+(?:llamad[ao]|called|que se llama))?(?:\s+(?:de|del|by|from)(?=\s))?(?:\s+|$)|^algo de\s+",Loose)]
    private static partial Regex Preface();
    // Another player, or something that is on this computer.
    [GeneratedRegex(@"\b(?:v[ií]deos?|pel[ií]culas?|archivos?|grabaci[oó]n(?:es)?|audios?|notas? de voz|movies?|files?|recordings?)\b|\.\w{2,4}$|\s(?:en|on)\s+(?:youtube|deezer|tidal|amazon(?: music)?|soundcloud|vlc|netflix)$",Loose)]
    private static partial Regex Elsewhere();
    // What the music island already does, or nothing in particular.
    [GeneratedRegex(@"^(?:(?:la|el|lo|mi|the|my|otra|another)\s+)?(?:m[uú]sica|music|canci[oó]n|song|reproducci[oó]n|playback|siguiente|anterior|pr[oó]xima|next|previous|pista|track|algo|something|eso|esto|it|this|that|[uú]ltima?)(?:\s+(?:canci[oó]n|pista|song|track|siguiente|anterior))?$",Loose)]
    private static partial Regex Nothing();

    /// <summary>Null when it does not ask for a song.</summary>
    internal static Asked? Parse(string? text)
    {
        if(string.IsNullOrWhiteSpace(text)||text.Length>Longest)return null;
        string said=VoiceIntentPolicy.ExtractCommandAfterWakePhrase(text);
        var named=Named().Match(said);
        if(!named.Success)named=Opened().Match(said);
        if(named.Success)
        {
            string id=named.Groups["spotify"].Success?"spotify-web":named.Groups["apple"].Success?"apple-music-web":"youtube-music";
            return Song(named) is {} one&&WebWidgetCatalog.FindById(id) is {} page?new(one,page):null;
        }
        var free=Unnamed().Match(said);
        return free.Success&&!Elsewhere().IsMatch(free.Groups["song"].Value)&&Song(free) is {} song?new(song,null):null;
    }

    static string? Song(Match match)
    {
        string whole=match.Groups["song"].Value.Trim(Around);
        if(Nothing().IsMatch(whole))return null;
        string song=Preface().Replace(whole,"").Trim(Around);
        return song.Length==0||Nothing().IsMatch(song)?null:song;
    }

    static readonly char[] Around=[' ',',','.',';',':','"','\'','«','»','“','”','¿','?','¡','!'];

    /// <summary>The page with the search done; null for a page that is not of music.</summary>
    /// <param name="country">Two letters; Apple Music has a shop for each country.</param>
    internal static string? Address(string page,string song,string? country=null)
    {
        string words=Uri.EscapeDataString(song);
        return page switch
        {
            "spotify-web"=>"https://open.spotify.com/search/"+words,
            "apple-music-web"=>$"https://music.apple.com/{Country(country)}/search?term={words}",
            "youtube-music"=>"https://music.youtube.com/search?q="+words,
            _=>null
        };
    }

    internal static string Country(string? country)
    {
        try{country??=RegionInfo.CurrentRegion.TwoLetterISORegionName;}
        catch(ArgumentException){}
        return country is {Length:2}&&country.All(char.IsAsciiLetter)?country.ToLowerInvariant():"us";
    }

    internal static bool IsMusic(WebWidgetDescriptor page)=>Address(page.Id,"")is not null;

    /// <summary>The other pages of music that are on.</summary>
    internal static IReadOnlyList<WebWidgetDescriptor> Others(WebWidgetDescriptor page,IEnumerable<string>? enabled)
        =>[..WebWidgetCatalog.ResolveEnabled(enabled).Where(other=>IsMusic(other)&&other.Id!=page.Id)];

    /// <summary>Where to look when no page was named: the last one used, then the first one that is on.</summary>
    internal static WebWidgetDescriptor? Usual(string? last,IEnumerable<string>? enabled)
    {
        var on=WebWidgetCatalog.ResolveEnabled(enabled).Where(IsMusic).ToArray();
        return on.FirstOrDefault(page=>string.Equals(page.Id,last,StringComparison.OrdinalIgnoreCase))
            ??on.FirstOrDefault()
            ??(WebWidgetCatalog.FindById(last) is {} used&&IsMusic(used)?used:null);
    }
}

/// <summary>The page of music that was opened last. Only its name is kept, never what was looked for.</summary>
internal sealed class LastMusicPage(string file)
{
    string? id;
    bool read;

    internal string? Id
    {
        get
        {
            if(read)return id;
            read=true;
            try{if(new FileInfo(file) is {Exists:true,Length:<100})id=File.ReadAllText(file).Trim();}
            catch(Exception error) when(error is IOException or UnauthorizedAccessException){}
            return id;
        }
    }

    internal void Use(WebWidgetDescriptor page)
    {
        if(!MusicOrder.IsMusic(page)||Id==page.Id)return;
        id=page.Id;
        try{Directory.CreateDirectory(Path.GetDirectoryName(file)!);File.WriteAllText(file,id);}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException){}
    }
}
