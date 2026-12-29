using System;
using System.Text.RegularExpressions;
using Scout.Core;
namespace Scout;

internal enum Following{More,Less,Again,Undo,Move}

/// <summary>What only makes sense after another order: «más», «otra vez», «deshazlo», «mejor a las 9». Whoever asks knows whether there was one.</summary>
internal static class OrderFollow
{
    const RegexOptions Plain=RegexOptions.CultureInvariant;
    static readonly (Following Way,Regex Says)[] Ways=
    [
        (Following.More,new(@"^(?:(?:un )?(?:poco|poquito) mas|(?:todavia |aun )?mas|(?:a )?(?:bit|little) more|more)$",Plain)),
        (Following.Less,new(@"^(?:(?:(?:un|otro) )?(?:poco|poquito) menos|(?:todavia |aun )?menos|(?:a )?(?:bit|little) less|less)$",Plain)),
        (Following.Again,new(@"^(?:(?:hazlo )?(?:otra vez|de nuevo|una vez mas)|otro (?:poco|poquito)(?: mas)?|repitelo|repite|(?:do it )?again|repeat(?: it| that)?)$",Plain)),
        (Following.Undo,new(@"^(?:deshaz(?:lo|la)?|deshacer(?:lo)?|regresalo|dejalo como estaba|undo(?: it| that)?)$",Plain))
    ];
    static readonly Regex Moves=new(@"^[\s¿¡]*(?:no[\s,]+)?(?:mejor|c[aá]mbi?alo|p[aá]salo|mu[eé]velo|que sea|make it|change it(?: to)?|better)[\s,]+(?:que sea\s+)?",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant),
        Marks=new(@"[\s¿?¡!.,;:]+",Plain);

    /// <summary>Null for almost everything.</summary>
    internal static Following? Of(string text)
    {
        if(text.Length>60)return null;
        string said=Marks.Replace(Ranking.Normalize(text)," ").Trim();
        foreach(var (way,says) in Ways)if(says.IsMatch(said))return way;
        return Moves.IsMatch(text)&&ReminderText.When(Moves.Replace(text,"",1),DateTime.Now,DateTime.Now) is not null?Following.Move:null;
    }

    /// <summary>When it is moved to. With only a day, at the same hour.</summary>
    internal static DateTime? To(string text,DateTime before,DateTime now)=>ReminderText.When(Moves.Replace(text,"",1),before,now);
}
