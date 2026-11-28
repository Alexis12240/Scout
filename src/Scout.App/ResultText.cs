using System;
using System.Linq;
using Scout.Core;
namespace Scout;

/// <summary>Display text for result data that producers store in Spanish (app descriptions and the media
/// label of multimodal hits). The stored text never changes; it is localized only when shown.</summary>
internal static class ResultText
{
    static string MediaSeparator=>ScoutLocalization.Text(UiStrings.MediaCoverage,"es-MX");
    /// <summary>Subtitle of a hit with media evidence: its localized label; a spoken caption
    /// with the moment it was said; or the preview when it has neither.</summary>
    internal static string MediaSubtitle(Hit hit)=>hit.Media is {} media&&hit.Preview.Contains(MediaSeparator,StringComparison.Ordinal)
        ?MediaChannels.Label(media.Channel,media.Page,media.StartSeconds,media.EndSeconds,UiText.Language)
        :hit.Media is {StartSeconds:double start}&&MediaFormats.IsAudioVideo(hit.Path)?MediaChannels.Clock(start)+" · «"+hit.Preview.Trim()+"»":hit.Preview;
    /// <summary>Preview text of a hit in the interface language.</summary>
    internal static string Preview(Hit hit)
    {
        if(hit.Kind==HitKinds.App)return AppPreviews.Display(hit.Preview);
        int separator=hit.Media is null?-1:hit.Preview.IndexOf(MediaSeparator,StringComparison.Ordinal);
        return separator<0?hit.Preview:MediaSubtitle(hit)+UiText.Get(UiStrings.MediaCoverage)+hit.Preview[(separator+MediaSeparator.Length)..];
    }
}

/// <summary>Descriptions of discovered applications, stored in their hits in Spanish.</summary>
internal static class AppPreviews
{
    internal static readonly string StartMenu=Stored(UiStrings.AppPreviewStartMenu),PowerShell=Stored(UiStrings.AppPreviewPowerShell),
        Registered=Stored(UiStrings.AppPreviewRegistered),Store=Stored(UiStrings.AppPreviewStore);
    static readonly UiString[] all=[UiStrings.AppPreviewStartMenu,UiStrings.AppPreviewPowerShell,UiStrings.AppPreviewRegistered,UiStrings.AppPreviewStore];
    static string Stored(UiString text)=>ScoutLocalization.Text(text,"es-MX");
    internal static string Display(string preview)=>all.FirstOrDefault(text=>Stored(text)==preview) is {} known?UiText.Get(known):preview;
}
