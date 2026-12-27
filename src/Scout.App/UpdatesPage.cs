using System;
using System.Windows;
using System.Windows.Controls;
using Scout.Core;
namespace Scout;

/// <summary>Whether there is a new version, in one card with the one thing to do about it.</summary>
internal sealed class UpdatesPage : UserControl
{
    internal Button Check { get; } = new() { MinWidth = 120 };
    internal Button Install { get; } = new() { MinWidth = 120 };
    internal Button Notes { get; } = new() { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(PageCard.TextLine - PageCard.QuietPadding, 8, 0, 0) };
    internal PageCard Card { get; }
    readonly string version;

    internal UpdatesPage(string version)
    {
        this.version = version;
        Check.Content = UiText.Get(UiStrings.UpdatesCheckShort); System.Windows.Automation.AutomationProperties.SetName(Check, UiText.Get(UiStrings.UpdatesCheck));
        Install.Content = UiText.Get(UiStrings.UpdatesInstall); Install.SetResourceReference(StyleProperty, "PrimaryButton");
        Notes.Content = UiText.Get(UiStrings.UpdatesOpenRelease); Notes.SetResourceReference(StyleProperty, "QuietButton");
        Card = new(Check, Install);
        var promise = new TextBlock { Text = UiText.Get(UiStrings.UpdatesPromise), FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(PageCard.TextLine, 12, PageCard.TextLine, 0) }.UseTheme(TextBlock.ForegroundProperty, "Muted");
        Content = PageCard.Page(new StackPanel { Children = { Card, promise, Notes } });
        Show(null, null);
    }

    /// <param name="download">The one of this same offer, when it has started.</param>
    internal void Show(ScoutUpdateSnapshot? snapshot, UpdateDownload? download, bool canInstall = true)
    {
        var offer = snapshot?.Release; bool ready = snapshot?.State == ScoutUpdateState.Available && offer is not null, busy = snapshot?.State == ScoutUpdateState.Checking;
        Notes.Visibility = offer is null ? Visibility.Collapsed : Visibility.Visible;
        Install.Visibility = ready && canInstall ? Visibility.Visible : Visibility.Collapsed;
        // One card, one button: with a version to see, looking for another one can wait.
        Check.Visibility = Install.IsVisible || Install.Visibility == Visibility.Visible || snapshot?.State == ScoutUpdateState.SourceNotConfigured ? Visibility.Collapsed : Visibility.Visible;
        Check.IsEnabled = !busy;
        if (download is not null && download.Step != UpdateStep.Offered && offer?.OfferId == download.Release.OfferId)
        {
            var (title, note) = UpdaterWindow.Describe(download);
            Card.Say(title, note, download.Step == UpdateStep.Verifying ? -1 : download.Step == UpdateStep.Ready ? 1 : download.Share, download.Step is UpdateStep.Downloading or UpdateStep.Verifying, download.Step == UpdateStep.Failed);
            return;
        }
        string here = UiText.Get(UiStrings.UpdatesYours, version);
        switch (snapshot?.State)
        {
            case ScoutUpdateState.SourceNotConfigured: Card.Say(UiText.Get(UiStrings.UpdatesNoChannel), here, quiet: true); break;
            case ScoutUpdateState.Checking: Card.Say(UiText.Get(UiStrings.UpdatesChecking), here, working: true); break;
            case ScoutUpdateState.UpToDate: Card.Say(UiText.Get(UiStrings.UpdatesLatest), here, 1); break;
            case ScoutUpdateState.Available when offer is not null: Card.Say(UiText.Get(UiStrings.UpdatesIsOut, offer.Version), here, symbol: "RefreshMaterialIcon"); break;
            case ScoutUpdateState.Failed: Card.Say(UiText.Get(UiStrings.UpdatesCouldNot), UiText.Get(UiStrings.UpdatesCouldNotWhy), quiet: true); break;
            default: Card.Say(UiText.Get(UiStrings.UpdatesNotLooked), here, symbol: "RefreshMaterialIcon"); break;
        }
    }
}
