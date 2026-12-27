using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;
using Scout.Core;
namespace Scout;

/// <summary>The icon each web page gives itself, kept so the shortcuts can show it before the page is opened.
/// It comes from the page itself: asked for when the page is on (<see cref="PageIconSource"/>), or given when it is opened.</summary>
internal sealed class PageIcons(string folder)
{
    const int LargestFile=1<<20;
    static readonly TimeSpan Fresh=TimeSpan.FromDays(30),FreshSmall=TimeSpan.FromDays(1);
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

    /// <summary>Whether to ask the page for its icon: there is none, or it is old enough that the page may
    /// have changed it. One too small to look sharp is asked for again sooner.</summary>
    internal bool Wants(WebWidgetDescriptor page)
    {
        if(Find(page) is not {} icon)return true;
        try{return DateTime.UtcNow-File.GetLastWriteTimeUtc(PathOf(page))>(icon.PixelWidth<PageIconSource.Enough?FreshSmall:Fresh);}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException){return false;}
    }

    /// <summary>The one a page gives when it is opened is often small, and does not replace a larger one that was asked for.</summary>
    internal bool Keep(WebWidgetDescriptor page,byte[] png,bool asked=false)
    {
        if(png.Length is 0 or >LargestFile||Decode(png) is not {} icon)return false;
        if(!asked&&Find(page) is {} kept&&kept.PixelWidth>icon.PixelWidth)return false;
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
    internal static bool HasCount(string? title)=>WebNews.CountFrom(title)>0;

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
