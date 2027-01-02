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
    /// <summary>The icon of the row when the song will sound by itself; with the other one it is only looked for.</summary>
    internal const string PlayIcon="PlayMaterialIcon",LookIcon="MusicNoteIcon";
    const int Longest=160;
    const RegexOptions Loose=RegexOptions.IgnoreCase|RegexOptions.CultureInvariant;

    /// <param name="Page">The page that was named, or null when none was.</param>
    /// <param name="Plays">It was asked to sound: «busca» only looks for it.</param>
    /// <param name="Own">Their own music, and then there is nothing to look for among everybody's.</param>
    internal sealed record Asked(string Song,WebWidgetDescriptor? Page,bool Plays=true,OwnMusic? Own=null);

    const string Start=@"^(?:(?:por favor|oye|hey|hola|bueno|ahora|entonces|y|please|(?:quiero|quisiera|necesito|me gustar[ií]a) que|(?:me )?(?:puedes?|podr[ií]as?)|(?:can|could|would) you|i want to)[\s,¿¡]+)*",
        End=@"(?:[\s,]+(?:por favor|porfa|please|gracias))?$",Gap=@"[\s,:]+";
    const string Listen=@"(?:(?:quiero |quisiera |me gustar[ií]a )?(?:escuchar|o[ií]r)|listen to)";
    const string Reproduce=@"(?:reproduce(?:me|s)?|reprod[uú]ceme|reproducir|reproduzcas?|(?:te|el|él|pero|e) produces?|preproduce)";
    const string Play=@"(?:"+Reproduce+@"|pon(?:me|er(?:me)?|gas?|es)?|toca(?:me|r|s)?|toques?|"+Listen+"|play|put on)";
    const string Look=@"(?:busca(?:me|r)?|b[uú]scame|search(?: for)?|find)";
    // The same verbs as the dictation hears them. They are words of any sentence, so they only count with a page or with a known artist.
    const string Unsure=@"(?:(?:(?:se|lo|y|de) )?produces?|pone|pona|pong|con|kon|come|conme|forme|f[oó]n(?:me)?|bon|ponde|pome|colme|por|tome|pon (?:de|mi)|bona|cona|jona|una|tocan|toco|tocaba|poca|quieren escuchar|quiero escucharle)";
    // As they are written, and as the dictation writes them.
    const string Pages=@"(?:(?<spotify>[e]?s[pc]otif(?:y|ai|i))|(?<apple>apple(?: ?music| ?m[uú]sica?)?|(?:g?a[cbkp]{1,2}le|n?ap[oe]l[ei]?|naple|nple) ?music|(?:por|paul|poem) music)|(?<youtube>(?:[yl]o?[uo]?t[uú]b?[em]? ?|you ?tube,? ?|yt ?)m(?:usic|[uú]sica?)))";
    const string At=@"[\s,]+(?:(?:que\s+)?(?:en|on|in|con|with|desde|el)\s+)?";
    const string Noun=@"(?:canci[oó]n(?:es)?|m?[uú]sica|rolas?|tema|[aá]lbum|disco|songs?|music|album|track)";

    [GeneratedRegex(Start+"(?:(?<verb>"+Play+")|"+Look+")"+Gap+@"(?<song>.+?)"+At+Pages+End,Loose)]
    private static partial Regex Named();
    [GeneratedRegex(Start+@"(?:(?:abre|abrir|open)\s+"+Pages+@"[\s,]+(?:y|and)\s+(?:(?<verb>"+Play+")|"+Look+@")|(?:en|on)\s+"+Pages+@"[\s,]+(?:(?<verb>"+Play+")|"+Look+")|(?:(?<verb>"+Play+")|"+Look+@")\s+(?:en|on)\s+"+Pages+")"+Gap+"(?<song>.+?)"+End,Loose)]
    private static partial Regex Opened();
    // «Con noche de verano en Apple Music», when «pon» was said.
    [GeneratedRegex(Start+"(?<verb>"+Unsure+")"+Gap+@"(?<song>.+?)[\s,]+(?:en|on|in|el)\s+"+Pages+End,Loose)]
    private static partial Regex Overheard();
    // Without a page only what can be nothing but music: «pon» alone opens applications and «busca» looks for files.
    [GeneratedRegex(Start+@"(?:(?<verb>"+Reproduce+"|"+Listen+")"+Gap+"(?<song>.+?)|"+Play+Gap+@"(?<song>(?:(?:la|el|una?|the|a|some|algo de)\s+)?"+Noun+@"\s+.+?)|(?<verb>"+Unsure+@")\s+(?<song>m?[uú]sica\s+del?\s+(?!fondo).+?))"+End,Loose)]
    private static partial Regex Unnamed();
    // Their own music leaves no doubt, whatever verb was heard. «Mis favoritos de Apple Music»
    [GeneratedRegex(Start+"(?:(?<verb>"+Play+"|"+Look+@"|abre(?:me)?|abrir|open|(?<unsure>"+Unsure+"))"+Gap+@")?(?<song>.+?)(?:[\s,]+(?:(?:que (?:tengo|est[aá]n?) )?(?:en|on|in|de|del|from|con|desde)\s+)?"+Pages+")?"+End,Loose)]
    private static partial Regex Theirs();
    // With a known artist, any of the verbs will do.
    [GeneratedRegex(Start+"(?<verb>"+Play+"|"+Unsure+")"+Gap+"(?<song>.+?)"+End,Loose)]
    private static partial Regex Performed();
    [GeneratedRegex(@"^(?:(?:la|el|las|los|una?|mi|de|the|a|some)\s+)?"+Noun+@"(?:\s+(?:llamad[ao]|called|que se llama))?(?:\s+(?:de|del|by|from)(?=\s))?(?:\s+|$)|^algo de\s+",Loose)]
    private static partial Regex Preface();
    // Another player, or something that is on this computer.
    [GeneratedRegex(@"\b(?:v[ií]deos?|pel[ií]culas?|archivos?|grabaci[oó]n(?:es)?|audios?|notas? de voz|movies?|files?|recordings?)\b|\.\w{2,4}$|\s(?:en|on)\s+(?:youtube|deezer|tidal|amazon(?: music)?|soundcloud|vlc|netflix)$",Loose)]
    private static partial Regex Elsewhere();
    // What the music island already does, or nothing in particular.
    [GeneratedRegex(@"^(?:(?:la|el|lo|mi|the|my|otra|another)\s+)?(?:m?[uú]sica|music|canci[oó]n|song|reproducci[oó]n|playback|siguiente|anterior|pr[oó]xima|next|previous|pista|track|algo|something|eso|esto|it|this|that|[uú]ltima?|de|del|a)(?:\s+(?:canci[oó]n|pista|song|track|siguiente|anterior))?$",Loose)]
    private static partial Regex Nothing();

    /// <summary>Null when it does not ask for a song.</summary>
    internal static Asked? Parse(string? text)
    {
        if(string.IsNullOrWhiteSpace(text)||text.Length>Longest)return null;
        string said=VoiceIntentPolicy.ExtractCommandAfterWakePhrase(text).Trim(Around);
        var named=Opened().Match(said);
        if(Own(named.Success?named:Theirs().Match(said)) is {} own)return own;
        if(!named.Success)named=Named().Match(said);
        if((named.Success?named:Overheard().Match(said)) is {Success:true} vague&&Something(vague)&&PageOf(vague) is {} where)return new("",where,Own:new(null,Any:true));
        if(!named.Success)
        {
            named=Overheard().Match(said);
            // «Una factura en Spotify» may be anything; «una Shakira en Spotify» was «pon a Shakira».
            if(named.Success&&named.Groups["verb"].Value.ToLowerInvariant() is "una" or "por" or "de"&&Artist(named) is null)return null;
        }
        if(named.Success)
        {
            return Song(named) is {} one&&PageOf(named) is {} page?new(one,page,named.Groups["verb"].Success):null;
        }
        if(Elsewhere().IsMatch(said))return null;
        var free=Unnamed().Match(said);
        if(free.Success&&Song(free) is {} song)return new(song,null); // Without a page, all of these ask for it to sound.
        free=Performed().Match(said);
        return free.Success&&Artist(free) is {} artist?new(artist,null):null;
    }

    /// <summary>«Algo de música», «cualquier cosa»: to sound, and nothing in particular. «La música» is the one that was playing.</summary>
    [GeneratedRegex(@"^(?:(?:un poco|algo|cualquier(?:a| cosa)?|lo que (?:sea|quieras)|some|any|something|anything|una?s?|algun[ao]s?)(?:\s+de)?(?:\s+|$))?(?:(?:m?[uú]sica|canci[oó]n(?:es)?|rolas?|music|songs?)(?:\s+(?:de|del|que (?:sea|quieras)))?(?:\s+|$))?(?:(?:buen[oa]s?|chid[oa]s?|bonit[oa]s?|good|nice))?$",Loose)]
    private static partial Regex Vague();
    static bool Something(Match match)
        =>match.Groups["song"].Value.Trim(Around) is {Length:>0} song&&song.ToLowerInvariant() is not ("un" or "una" or "unos" or "unas" or "de")&&match.Groups["verb"].Value.ToLowerInvariant() is {Length:>0} verb&&verb is not ("una" or "por" or "de" or "la" or "se produce")&&Vague().IsMatch(song);

    [GeneratedRegex(Start+"(?:"+Play+@")\s+(?<song>.+?)"+End,Loose)]
    private static partial Regex Bare();
    /// <summary>«Pon música», with no page: what was paused goes on, and with nothing to go on with, <see cref="Anywhere"/>.</summary>
    internal static bool Anything(string? text)=>text is {Length:<Longest}&&Bare().Match(VoiceIntentPolicy.ExtractCommandAfterWakePhrase(text).Trim(Around)) is {Success:true} bare&&bare.Groups["song"].Value is var song
        &&Vague().IsMatch(song)&&Sounds().IsMatch(song);
    [GeneratedRegex(@"\b(?:m?[uú]sica|canci[oó]n(?:es)?|rolas?|music|songs?)\b",Loose)]
    private static partial Regex Sounds();
    internal static Asked Anywhere=>new("",null,Own:new(null,Any:true));

    static Asked? Own(Match match)
    {
        if(!match.Success)return null;
        var page=PageOf(match);
        // «Mis favoritos» alone may be those of Scout, and «abre mis favoritos» too.
        string verb=match.Groups["verb"].Value;
        if(page is null&&(verb.Length==0||match.Groups["unsure"].Success||verb.StartsWith("ab",StringComparison.OrdinalIgnoreCase)||verb.StartsWith("op",StringComparison.OrdinalIgnoreCase)||Looks().IsMatch(verb)))return null;
        return OwnMusic.Of(match.Groups["song"].Value,page is not null) is {} own?new(own.Playlist??"",page,!Looks().IsMatch(verb),own):null;
    }

    [GeneratedRegex("^"+Look+"$",Loose)]
    private static partial Regex Looks();

    static WebWidgetDescriptor? PageOf(Match named)
        =>named.Groups["spotify"].Success?WebWidgetCatalog.FindById("spotify-web"):named.Groups["apple"].Success?WebWidgetCatalog.FindById("apple-music-web"):named.Groups["youtube"].Success?WebWidgetCatalog.FindById("youtube-music"):null;

    static string? Song(Match match)
    {
        string whole=match.Groups["song"].Value.Trim(Around);
        if(Nothing().IsMatch(whole))return null;
        if(Artist(match) is {} artist)return artist;
        string song=Preface().Replace(whole,"").Trim(Around);
        // «Pon a Los Faroles», but «reproduce A Dios le pido».
        if(!match.Groups["verb"].Value.StartsWith("rep",StringComparison.OrdinalIgnoreCase))song=To().Replace(song,"");
        if(song.Length==0||Nothing().IsMatch(song))return null;
        // «Noche de verano de Los Faroles»
        int by=song.LastIndexOf(" de ",StringComparison.OrdinalIgnoreCase);
        return by>0&&ArtistNames.Meant(song[(by+4)..]) is {} author?song[..(by+4)]+author:song;
    }

    /// <summary>The artist, when that is all that was asked for.</summary>
    static string? Artist(Match match)
    {
        string whole=match.Groups["song"].Value.Trim(Around);
        // «Reproduce Eslabon» is heard as «reproduces la bon».
        return ArtistNames.Meant(To().Replace(Preface().Replace(whole,"").Trim(Around),""),match.Groups["verb"].Value.EndsWith('s'));
    }

    [GeneratedRegex(@"^(?:a|al)\s+",Loose)]
    private static partial Regex To();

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
