using System.Windows;
using System.Windows.Markup;

namespace Scout;

public partial class MainWindow
{
    internal void ApplyUiLanguage()
    {
        UiText.Configure(settings.UILanguage);
        Language=XmlLanguage.GetLanguage(UiText.Language);
        if(tray is not null)tray.Text="Scout · "+PrimaryShortcut;
        trayMenu?.Dismiss();actionPanel?.Close();
        if(RootFilter.Items.Count>0)RootFilter.Items[0]=UiText.Get("Search.AllFolders");
        foreach(var item in visibleResults)item.RefreshLanguage();
        visibleResultsView?.Refresh();
        UpdateResultSelection();UpdateStatus();
    }
}
