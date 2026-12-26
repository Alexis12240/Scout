using System.Windows;
using System.Windows.Controls;
using Scout.Core;
namespace Scout;

/// <summary>Whether Scout reads a file: one sentence, why, and the rest folded.</summary>
internal static class DocumentStatusPage
{
    internal static FrameworkElement Build(DocumentInspection file, string technical)
    {
        var (says, why, share) = Describe(file);
        var panel = new StackPanel();
        if (file.Name is { Length: > 0 } name)
            panel.Children.Add(new TextBlock { Text = name, ToolTip = file.Path, FontSize = 14.5, FontWeight = FontWeights.Medium, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(4, 4, 4, 12) });
        var card = new PageCard(); card.Say(UiText.Get(says), UiText.Get(why), share, quiet: share == 0, symbol: "DescriptionMaterialIcon"); panel.Children.Add(card);
        var details = PageCard.Technical(out var text); text.Text = technical; panel.Children.Add(details);
        return PageCard.Page(panel);
    }

    /// <returns>What to say, why, and the ring: full when it reads everything, a dash when it is not a matter of how much.</returns>
    internal static (UiString Says, UiString Why, double Share) Describe(DocumentInspection file) => file.State switch
    {
        DocumentInspectionState.NotIndexed => (UiStrings.FileStatusOutside, UiStrings.FileStatusOutsideWhy, -1),
        DocumentInspectionState.Restricted => (UiStrings.FileStatusRestricted, UiStrings.FileStatusRestrictedWhy, -1),
        DocumentInspectionState.Missing => (UiStrings.FileStatusMissing, UiStrings.FileStatusMissingWhy, -1),
        DocumentInspectionState.Offline => (UiStrings.FileStatusOffline, UiStrings.FileStatusOfflineWhy, -1),
        DocumentInspectionState.UnsupportedPath => (UiStrings.FileStatusNotFile, UiStrings.FileStatusNotFileWhy, -1),
        _ => file.TextState switch
        {
            DocumentTextState.Complete => (UiStrings.FileStatusComplete, UiStrings.FileStatusCompleteWhy, 1),
            DocumentTextState.Partial => (UiStrings.FileStatusPartial, Reason(file.Reason) ?? UiStrings.FileStatusPartialWhy, -1),
            DocumentTextState.Empty => (UiStrings.FileStatusEmpty, UiStrings.FileStatusByName, -1),
            DocumentTextState.Unsupported => (UiStrings.FileStatusUnsupported, UiStrings.FileStatusByName, -1),
            DocumentTextState.Skipped => (UiStrings.FileStatusSkipped, Reason(file.Reason) ?? UiStrings.FileStatusByName, -1),
            DocumentTextState.Stale or DocumentTextState.Unverified => (UiStrings.FileStatusStale, UiStrings.FileStatusStaleWhy, -1),
            _ => (UiStrings.FileStatusWaiting, UiStrings.FileStatusWaitingWhy, 0)
        }
    };

    static UiString? Reason(string code) => code switch
    {
        "char_limit" => UiStrings.FileStatusTooLong,
        "page_limit" => UiStrings.FileStatusTooManyPages,
        "file_limit" or "office_entry_limit" => UiStrings.FileStatusTooBig,
        "office_entry_missing" => UiStrings.FileStatusNoText,
        "binary" => UiStrings.FileStatusBinary,
        _ => null
    };
}
