using System;
using System.Collections.Generic;
using System.Linq;
using Scout.Core;
namespace Scout;

/// <summary>Tells which page of Scout is behind what Windows says is playing. Windows only names the browser, and Scout's
/// pages and the user's own Edge look alike there.</summary>
internal static class PlayingPages
{
    /// <param name="Song">What the page says it plays, or its title.</param>
    internal sealed record Heard(string Page,string Song,bool Playing);

    internal static bool MayBePage(string appId)
        =>appId.Contains("webview",StringComparison.OrdinalIgnoreCase)||appId.Contains("edge",StringComparison.OrdinalIgnoreCase)||appId.Contains("scout",StringComparison.OrdinalIgnoreCase);

    /// <summary>An application made for music. What the user watches in a browser or in a video player is none of its business.</summary>
    internal static bool IsMusicApp(string appId)=>!MayBePage(appId)&&WidgetMath.FriendlyMediaAppName(appId) is "Spotify" or "Apple Music" or "iTunes" or "YouTube Music";

    /// <param name="last">The page that was playing this before, for when none can say.</param>
    internal static string? Find(NowPlayingSnapshot track,IReadOnlyList<Heard> pages,string? last)
    {
        string title=track.Title.Trim();
        if(title.Length>0&&pages.OrderByDescending(page=>page.Playing).FirstOrDefault(page=>page.Song.Contains(title,StringComparison.OrdinalIgnoreCase)) is {} same)return same.Page;
        // Only the browser inside an application says so by its name; plain Edge may be the one of the user.
        if(track.SourceAppId.Contains("webview",StringComparison.OrdinalIgnoreCase)||title.Length==0)
        {
            var playing=pages.Where(page=>page.Playing).ToArray();
            if(playing.Length==1&&track.IsPlaying)return playing[0].Page;
        }
        return !track.IsPlaying&&last is not null&&pages.Any(page=>page.Page==last)?last:null;
    }
}
