using System.Windows;
using System.Windows.Markup;
using Scout.Core;

namespace Scout;

public partial class MainWindow
{
    internal void ApplyUiLanguage()
    {
        UiText.Configure(settings.UILanguage);
        Language=XmlLanguage.GetLanguage(UiText.Language);
        if(tray is not null)tray.Text="Scout · "+PrimaryShortcut;
        trayMenu?.Dismiss();actionPanel?.Close();
        if(RootFilter.Items.Count>0)RootFilter.Items[0]=UiText.Get(UiStrings.SearchAllFolders);
        foreach(var item in results.Visible)item.RefreshLanguage();
        visibleResultsView?.Refresh();
        ApplyBackdrop();
        UpdateResultSelection();UpdateStatus();UpdateProgressChip();
    }
}
