using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Scout.Core;
namespace Scout;

/// <summary>The words of the user that do several things: «modo estudio». What each one does is written like any other order.</summary>
internal static class OrderModes
{
    internal const int Most=12,LongestName=40;
    static readonly Regex Starts=new(@"^(?:(?:oye|hey|ok|scout|por favor|porfa|please) )*(?:(?:activa(?:r|me)?|pon(?:er|me|te en)?|inicia(?:r)?|empieza|enciende|entra(?:r)? (?:a|en)|turn on|start|activate) )?(?:(?:el|mi|the|my) )?(?<name>.+?)(?: (?:por favor|porfa|please))*$",RegexOptions.CultureInvariant),
        Marks=new(@"[\s¿?¡!.,;:«»""]+",RegexOptions.CultureInvariant);
    static string Plain(string text)=>Marks.Replace(Ranking.Normalize(text)," ").Trim();

    /// <summary>Null when it is not the whole name of one. With the name «Estudio», «modo estudio» is the same.</summary>
    internal static OrderMode? Find(string text,IEnumerable<OrderMode> modes)
    {
        if(text.Length>80)return null;
        string said=Plain(text);
        if(said.Length==0)return null;
        string named=Starts.Match(said).Groups["name"].Value;
        return modes.FirstOrDefault(mode=>Plain(mode.Name) is {Length:>1} name&&mode.Does.Trim().Length>0&&(name==said||name==named||"modo "+name==named||name+" mode"==named));
    }

    /// <summary>With a sentence at the beginning or at the end of a line, it is the same.</summary>
    internal static IReadOnlyList<string>? Steps(OrderMode mode,OrderPlan plan)=>plan.Steps(Lines(mode.Does));
    internal static string Lines(string does)=>string.Join(", ",does.Split(['\r','\n'],StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)).Trim(' ','.',',');
}
