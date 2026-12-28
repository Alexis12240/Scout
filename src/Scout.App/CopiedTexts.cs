using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
namespace Scout;

internal enum CopiedKind{Text,Path,Link}

/// <summary>The last texts copied, newest first. They live here and nowhere else: never on the disk, in the index or in a
/// log. No WPF, so it can be checked anywhere.</summary>
internal sealed class CopiedTexts
{
    internal const int Kept=5,Longest=4000,Shown=160;
    readonly List<string> items=[];
    (uint Before,uint After) own;

    internal IReadOnlyList<string> Items=>items;
    internal event Action? Changed;

    /// <param name="moment">Number the clipboard had when it was read; Windows raises it with each change.</param>
    internal void Heard(string text,uint moment)
    {
        // What Scout put back is already in the list, and the list must not move under the pointer.
        if(moment-own.Before-1<own.After-own.Before)return;
        Add(text);
    }

    internal void Add(string text)
    {
        if(string.IsNullOrWhiteSpace(text)||text.Length>Longest)return;
        if(items.Count>0&&items[0]==text)return;
        // Selected again with one more space or line at the end, it is still the same text to whoever reads the list.
        string read=Read(text);
        items.RemoveAll(other=>Read(other)==read);
        items.Insert(0,text);
        if(items.Count>Kept)items.RemoveAt(Kept);
        Changed?.Invoke();
    }

    /// <summary>Between these two numbers it was Scout who wrote.</summary>
    internal void PutBack(uint before,uint after)=>own=(before,after);

    /// <returns>Where it was, so it can come back to the same place, or -1.</returns>
    internal int Remove(string text)
    {
        int at=items.IndexOf(text);
        if(at>=0){items.RemoveAt(at);Changed?.Invoke();}
        return at;
    }

    /// <summary>Takes back a <see cref="Remove"/>. If it was copied again in the meantime there is nothing to give back.</summary>
    internal void Restore(string text,int at)
    {
        string read=Read(text);
        if(items.Exists(other=>Read(other)==read))return;
        items.Insert(Math.Clamp(at,0,items.Count),text);
        if(items.Count>Kept)items.RemoveAt(Kept);
        Changed?.Invoke();
    }

    internal void Clear()
    {
        if(items.Count==0)return;
        items.Clear();
        Changed?.Invoke();
    }

    internal static CopiedKind Kind(string text)
    {
        string line=text.Trim();
        if(line.IndexOfAny(['\r','\n'])>=0)return CopiedKind.Text;
        if(Regex.IsMatch(line,@"^""?([A-Za-z]:[\\/]|\\\\[^\\\s])"))return CopiedKind.Path;
        return !line.Contains(' ')&&Uri.TryCreate(line,UriKind.Absolute,out var link)&&(link.Scheme is "http" or "https")?CopiedKind.Link:CopiedKind.Text;
    }

    internal static string Name(CopiedKind kind,bool english)=>kind switch
    {
        CopiedKind.Path=>english?"Path":"Ruta",
        CopiedKind.Link=>english?"Link":"Enlace",
        _=>english?"Text":"Texto"
    };

    static string Read(string text)=>Regex.Replace(text,@"\s+"," ").Trim();

    /// <summary>One line of it, enough to recognize it.</summary>
    internal static string Preview(string text)
    {
        string line=Regex.Replace(text.Length>Shown*4?text[..(Shown*4)]:text,@"\s+"," ").Trim();
        return line.Length>Shown?line[..Shown]+"…":line;
    }
}
