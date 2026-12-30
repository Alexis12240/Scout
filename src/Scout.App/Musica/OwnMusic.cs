using System;
using System.Text.RegularExpressions;
using Scout.Core;
namespace Scout;

/// <summary>The user's own music, asked for: «mis favoritos», «lo que me gusta», «mi playlist del gym». It is never looked for among everybody's.</summary>
/// <param name="Playlist">Its name; null for what they like.</param>
/// <param name="Surely">Said to be theirs. «La playlist del gym» may also be one of somebody else.</param>
/// <param name="Any">«Algo de música»: nothing in particular was asked for, so it is something they like.</param>
internal sealed record OwnMusic(string? Playlist,bool Surely=true,bool Any=false)
{
    const RegexOptions Loose=RegexOptions.IgnoreCase|RegexOptions.CultureInvariant;
    const string Kind=@"(?:canci[oó]n(?:es)?|m[uú]sica|rolas?|temas?|songs?|music|tracks?)";
    // «Me gusta» is the name of the list too, and the dictation hears it in several ways.
    const string Likes=@"(?:me ?gust(?:a|as|an|ar[oó]n|aron|e|en)|likes?|liked(?: songs?| music)?|la[iy]ks?)";
    static readonly Regex Favorite=new($@"^(?:(?:toda |todas |todos |all )?(?:de |a )?(?:(?:mis?|tus?|las?|los?|el|my|the) )?(?:(?:playlist|lista(?: de reproducci[oó]n)?) (?:de )?(?:mis? |las |los |my )?)?(?:{Kind} )?(?:favorit[oa]s?|preferid[oa]s?|que (?:m[aá]s )?{Likes}(?: m[aá]s)?|(?:con|de|a las que (?:les )?di) {Likes}|{Likes}|favou?rites?(?: {Kind})?|i like)|(?:algo|{Kind}) (?:de lo )?que (?:m[aá]s )?{Likes}|lo que (?:m[aá]s )?{Likes}(?: m[aá]s)?|what i like)$",Loose),
        List=new(@"^(?:(?<mine>mis?|my) |(?:la|el|una|the) )?(?:play ?list|pleilist|lista de (?:reproducci[oó]n|canciones|m[uú]sica)|(?<plain>lista))(?: (?:de(?:l| la| los| las)?|para (?:el|la)|llamada|que se llama|called|named|con))? (?<name>\S.*)$",Loose),
        // «My gym playlist»
        Named=new(@"^(?<mine>my) (?<name>\S.*?) playlist$",Loose);

    /// <summary>Null when it is not their own music.</summary>
    /// <param name="what">What was asked to sound, without the verb or the page.</param>
    /// <param name="page">Whether a page was named: «mi lista del súper» alone is not music.</param>
    internal static OwnMusic? Of(string what,bool page)
    {
        what=what.Trim(' ',',','.',';',':','"','\'','«','»','“','”','¿','?','¡','!');
        if(Favorite.IsMatch(what))return new((string?)null);
        var list=Named.Match(what);
        if(!list.Success)list=List.Match(what);
        if(!list.Success||list.Groups["plain"].Success&&!page)return null;
        string name=list.Groups["name"].Value;
        return Favorite.IsMatch(name)?new((string?)null):new(name,list.Groups["mine"].Success);
    }

    internal string Name(bool english)=>Any?english?"Something from your favorites":"Algo de tus favoritos":Playlist is null?english?"Your favorites":"Tus favoritos":(english?"Your playlist ":"Tu playlist ")+Playlist;
}
