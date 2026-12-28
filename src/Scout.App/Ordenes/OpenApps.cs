using System;
using System.Collections.Generic;
using System.Linq;
using Scout.Core;
namespace Scout;

/// <summary>Which of the open windows are the application that was named: «cierra Chrome», «cambia a Word».
/// No WPF, so it can be checked anywhere.</summary>
internal static class OpenApps
{
    /// <param name="Exe">Its program, with its folder.</param>
    /// <param name="Name">What the program calls itself: «Google Chrome».</param>
    internal sealed record Open(string Title,string Exe,string Name);

    /// <summary>The windows of one application, or none. What is installed with that name goes first, then what the program calls
    /// itself and last the end of the title, which is where the applications of the Store have theirs.</summary>
    internal static IReadOnlyList<int> Find(string named,IReadOnlyList<Open> windows,string? installed=null)
    {
        string wanted=Ranking.Normalize(named).Trim();
        if(wanted.Length<2)return [];
        foreach(var fits in new Func<Open,bool>[]
        {
            one=>installed is {Length:>0}&&string.Equals(one.Exe,installed,StringComparison.OrdinalIgnoreCase),
            one=>Ranking.Normalize(one.Name).Trim()==wanted||Letters(Stem(one.Exe))==Letters(wanted),
            one=>Says(one.Name,wanted),
            one=>Says(Ending(one.Title),wanted)
        })
        {
            int first=Enumerable.Range(0,windows.Count).FirstOrDefault(index=>fits(windows[index]),-1);
            if(first<0)continue;
            // The windows of the Store share a program, and there each title is another application.
            return Enumerable.Range(0,windows.Count).Where(index=>fits(windows[index])&&string.Equals(windows[index].Exe,windows[first].Exe,StringComparison.OrdinalIgnoreCase)).ToArray();
        }
        return [];
    }

    static bool Says(string text,string wanted)=>$" {Ranking.Normalize(text).Trim()} ".Contains($" {wanted} ",StringComparison.Ordinal);
    static string Letters(string text)=>new([..Ranking.Normalize(text).Where(char.IsLetterOrDigit)]);
    static string Stem(string exe)
    {
        string file=exe[(exe.LastIndexOfAny(['\\','/'])+1)..];
        return file.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)?file[..^4]:file;
    }
    /// <summary>«Informe - Word» is Word.</summary>
    internal static string Ending(string title)
    {
        int cut=new[]{" - "," – "," — "}.Max(mark=>title.LastIndexOf(mark,StringComparison.Ordinal));
        return cut<0?title:title[(cut+3)..];
    }

    /// <summary>What is said of each program: how much memory all its processes use together, the most first.</summary>
    internal static IReadOnlyList<(string Name,long Bytes)> Heaviest(IEnumerable<(string Name,long Bytes)> processes,int most)
        =>[..processes.GroupBy(one=>one.Name,StringComparer.OrdinalIgnoreCase).Select(group=>(group.Key,group.Sum(one=>one.Bytes))).OrderByDescending(one=>one.Item2).Take(most)];
}
