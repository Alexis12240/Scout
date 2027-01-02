using System.Windows;
using Scout.Core;
namespace Scout;

/// <summary>The card of Status that says how the changes of the disk reach Scout.</summary>
internal static class StatusDisk
{
    internal static void Show(StatusView page, NtfsRuntimeSnapshot now, bool preparing)
    {
        bool component = now.Installed && !now.AlwaysOn;
        bool repair = now.State is NtfsRuntimeState.Degraded or NtfsRuntimeState.Faulted;
        bool missing = now.State is NtfsRuntimeState.AuthorizationRequired or NtfsRuntimeState.ComponentMissing;
        bool working = preparing || now.State is NtfsRuntimeState.Preparing or NtfsRuntimeState.Checking or NtfsRuntimeState.NotChecked;
        var (headline, detail) = preparing || now.State == NtfsRuntimeState.Preparing ? (UiStrings.DiskPreparing, UiStrings.DiskPreparingWhy)
            : now.State switch
            {
                NtfsRuntimeState.Ready => (UiStrings.DiskReady, now.CompatibleRoots > 0 ? UiStrings.DiskReadySome : UiStrings.DiskReadyWhy),
                NtfsRuntimeState.NoRoots => (UiStrings.DiskNoFolders, UiStrings.DiskNoFoldersWhy),
                NtfsRuntimeState.Compatible => (UiStrings.DiskCompatible, UiStrings.DiskCompatibleWhy),
                _ when repair => (UiStrings.DiskRepair, UiStrings.DiskMissingWhy),
                _ when missing => (UiStrings.DiskMissing, UiStrings.DiskMissingWhy),
                _ => (UiStrings.DiskChecking, UiStrings.DiskCheckingWhy)
            };
        page.DiskTitle.Text = UiText.Get(UiStrings.DiskTitle); page.DiskHeadline.Text = UiText.Get(headline);
        page.DiskDetail.Text = UiText.Get(detail) + (now.AuthorizationDeclined && missing && !preparing ? "\n" + UiText.Get(UiStrings.DiskDeclined) : "");
        page.DiskRing.Fraction = now.State is NtfsRuntimeState.Ready or NtfsRuntimeState.Compatible && !preparing ? 1 : -1;
        page.DiskRing.IsActive = working; page.DiskRing.IsDimmed = !working && page.DiskRing.Fraction < 0;
        page.DiskAction.Visibility = (missing || repair) && !preparing ? Visibility.Visible : Visibility.Collapsed;
        object label = UiText.Get(repair ? UiStrings.DiskRepairAction : UiStrings.DiskPrepareAction);
        if (!Equals(page.DiskAction.Content, label)) page.DiskAction.Content = label;
        // Reading the changes already works without the component: it is only offered with the technical details.
        // A test download does not bring it, and then the button would do nothing.
        object install = UiText.Get(now.AlwaysOn ? UiStrings.DiskComponentUpdate : UiStrings.DiskComponent);
        if (!Equals(page.DiskComponent.Content, install)) page.DiskComponent.Content = install;
        page.DiskComponent.Visibility = now.State == NtfsRuntimeState.Ready && now.PayloadAvailable && !component ? Visibility.Visible : Visibility.Collapsed;
        page.DiskComponent.IsEnabled = page.DiskCheck.IsEnabled = !preparing;
    }
}
