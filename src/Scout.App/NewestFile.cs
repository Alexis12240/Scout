using System;
using System.IO;
using System.Linq;
using Scout.Core;
namespace Scout;

/// <summary>The last file that reached a folder. No WPF, so it can be checked anywhere.</summary>
internal static class NewestFile
{
    // What a browser is still writing, and what Windows keeps for itself.
    static readonly string[] Unfinished=[".crdownload",".part",".partial",".tmp",".download",".opdownload"];
    static readonly string[] Programs=[".exe",".msi",".msix",".msixbundle",".appx",".appinstaller",".bat",".cmd",".com",".scr",".ps1",".vbs",".vbe",".js",".jse",".wsf",".hta",".reg",".lnk",".url",".jar",".cpl",".iso"];

    /// <param name="type">«pdf», «image»… or null for any.</param>
    internal static FileInfo? In(string? folder,string? type=null)
    {
        if(folder is null||!Directory.Exists(folder))return null;
        var only=type is null?null:SearchQuery.Parse("type:"+type);
        // A download keeps the date its author gave it: what counts is when it got here.
        return new DirectoryInfo(folder).EnumerateFiles("*",new EnumerationOptions{IgnoreInaccessible=true,AttributesToSkip=FileAttributes.Hidden|FileAttributes.System})
            .Where(file=>!Unfinished.Contains(file.Extension,StringComparer.OrdinalIgnoreCase)&&(only is null||only.Matches(file.FullName)))
            .MaxBy(file=>file.CreationTimeUtc);
    }

    /// <summary>It would run: it is shown in its folder, and the user decides.</summary>
    internal static bool Runs(string path)=>Programs.Contains(Path.GetExtension(path),StringComparer.OrdinalIgnoreCase);
}
