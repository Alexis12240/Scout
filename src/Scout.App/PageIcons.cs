using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;
using Scout.Core;
namespace Scout;

/// <summary>The icon each web page gives itself, kept so the shortcuts can show it before the page is opened again.
/// It comes from the page the user opened: Scout never goes out to look for one.</summary>
internal sealed partial class PageIcons(string folder)
{
    const int LargestFile=1<<20;
    readonly Dictionary<string,BitmapSource> icons=new(StringComparer.OrdinalIgnoreCase);

    internal BitmapSource? Find(WebWidgetDescriptor page)=>icons.GetValueOrDefault(page.Id);

    /// <summary>Reads what was kept. A file that is missing or damaged leaves the page with its drawing.</summary>
    internal void Load(IEnumerable<WebWidgetDescriptor> pages)
    {
        foreach(var page in pages)
        {
            if(icons.ContainsKey(page.Id))continue;
            try
            {
                var file=new FileInfo(PathOf(page));
                if(file.Exists&&file.Length<=LargestFile&&Decode(File.ReadAllBytes(file.FullName)) is {} icon)icons[page.Id]=icon;
            }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException){}
        }
    }

    internal bool Keep(WebWidgetDescriptor page,byte[] png)
    {
        if(png.Length is 0 or >LargestFile||Decode(png) is not {} icon)return false;
        icons[page.Id]=icon;
        try{Directory.CreateDirectory(folder);File.WriteAllBytes(PathOf(page),png);}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException){}
        return true;
    }

    /// <summary>The shortcut an address belongs to. A sign-in page on another site belongs to none, so its icon is not taken.</summary>
    internal static WebWidgetDescriptor? Owner(string? address)
    {
        if(!Uri.TryCreate(address,UriKind.Absolute,out var at))return null;
        foreach(var page in WebWidgetCatalog.Presets)
        {
            var home=new Uri(page.Url);
            if(string.Equals(at.Host,home.Host,StringComparison.OrdinalIgnoreCase)&&at.AbsolutePath.StartsWith(home.AbsolutePath.TrimEnd('/'),StringComparison.OrdinalIgnoreCase))return page;
        }
        return null;
    }

    /// <summary>With unread messages some pages draw the count on their icon; kept, it would show an old number.</summary>
    internal static bool HasCount(string? title)=>title is not null&&Count().IsMatch(title);

    [GeneratedRegex(@"^\s*\(\d+\+?\)")]
    private static partial Regex Count();

    string PathOf(WebWidgetDescriptor page)=>Path.Combine(folder,page.Id+".png");

    static BitmapSource? Decode(byte[] png)
    {
        try
        {
            using var stream=new MemoryStream(png);
            var icon=new BitmapImage();
            icon.BeginInit();icon.CacheOption=BitmapCacheOption.OnLoad;icon.StreamSource=stream;icon.EndInit();icon.Freeze();
            return icon;
        }
        catch(Exception error) when(error is NotSupportedException or IOException or ArgumentException or InvalidOperationException or COMException or OverflowException){return null;}
    }
}
