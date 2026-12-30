using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Scout;
using Scout.Core;
internal static class Program
{
    [STAThread]static void Main()
    {
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};app.Resources["ScoutWindow"]=new Style(typeof(Window));app.Resources["PrimaryButton"]=new Style(typeof(Button));app.Resources["Muted"]=Brushes.LightGray;
        var window=new MainWindow();int checks=0;void Check(bool pass,string message){if(!pass)throw new Exception(message);checks++;Console.WriteLine("PASS "+message);}
        var editor=new ProbeEditor();int completed=0;window.OpenEditor(editor,_=>completed++);
        Check(window.PageOpen&&window.InternalPageHost.Visibility==Visibility.Visible,"Preferences editor uses the internal page host");
        window.OpenAbout();
        Check(completed==1&&editor.ClosedCount==1,"Opening About closes the previous preferences editor exactly once");
        Check(window.PageOpen&&window.PageTitle.Text=="Acerca de Scout"&&window.InternalPageHost.Child is DockPanel,"About replaces the active internal page and updates its header");
        Check(window.PreviewHost.Visibility==Visibility.Collapsed&&window.LauncherPanel.Visibility==Visibility.Collapsed&&window.BrowserPanel.Visibility==Visibility.Collapsed,"About has no simultaneously visible preview, launcher or browser underneath");
        Check(window.preview.ResumeCount==0,"Replacing one internal page with another does not prematurely resume the preview");
        Check(!editor.Body.IsDescendantOf(window.InternalPageHost),"Previous editor content is disconnected rather than layered under About");
        window.Back();
        Check(!window.PageOpen&&window.InternalPageHost.Child is null&&window.InternalPageHost.Visibility==Visibility.Collapsed&&window.QueryBox.IsEnabled,"Back removes About and restores launcher input");
        Check(window.PreviewHost.Visibility==Visibility.Visible,"Back restores the underlying preview visibility recorded before preferences");
        Check(window.preview.ResumeCount==1,"Returning to a visible open preview resumes its paused content");
        window.OpenAbout();window.OpenAbout();Check(window.PageTitle.Text=="Acerca de Scout"&&completed==1,"Repeated About navigation replaces content without reopening the old editor");
        window.Back();int resumes=window.preview.ResumeCount;window.SetPreviewState(false,false);window.OpenAbout();window.Back();Check(window.preview.ResumeCount==resumes,"Returning to a selection card does not resume a full preview");
        window.SetPreviewState(true,true);window.OpenAbout();window.Back();Check(window.preview.ResumeCount==resumes,"Returning to the web browser does not resume a covered file preview");
        window.SetPreviewState(true,false);window.OpenAbout();window.OpenLegal();
        Check(window.PageOpen&&window.PageTitle.Text!="Acerca de Scout","The legal texts replace About and update the header");
        window.Back();Check(window.PageOpen&&window.PageTitle.Text=="Acerca de Scout","Back from the legal texts returns to About");
        window.Back();Check(!window.PageOpen&&window.PreviewHost.Visibility==Visibility.Visible,"Back from that About closes the page and restores the preview");
        window.Close();app.Shutdown();Console.WriteLine($"{checks} navigation checks passed.");
    }
    sealed class ProbeEditor:InternalPageWindow
    {
        internal int ClosedCount;internal readonly StackPanel Body=new();
        internal ProbeEditor(){Title="Scout · Ajustes";Content=Body;Closed+=(_,_)=>ClosedCount++;}
    }
}
namespace Scout
{
    // Actual InternalPages.cs executes here. The shell omits native hooks,
    // databases, settings writes and workers; only its UI dependencies are supplied.
    public partial class MainWindow:Window
    {
        bool FoldCompactMenu(ActionPanel panel)=>false;
        void FinishCompactMenu(){}void SettleClosing(){}void CoverPages(bool covered){}
        sealed class PanelTint{internal bool Cards{get;set;}}readonly PanelTint? panelLegibility=new();
        internal readonly Panel ActionHost=new Grid();internal readonly Grid PreviewHost=new(){Visibility=Visibility.Visible},BrowserPanel=new(){Visibility=Visibility.Collapsed},LauncherPanel=new(),SearchHeader=new();
        internal readonly TextBox QueryBox=new();internal readonly TextBlock PageTitle=new();internal readonly DockPanel PageHeader=new();internal readonly Border InternalPageHost=new(),ResultsSurface=new();internal readonly ColumnDefinition PreviewColumn=new(){Width=new GridLength(82)};
        const double CompactHeight=82;
        readonly DispatcherTimer searchTimer=new();int searchRevision;System.Threading.CancellationTokenSource? searchCancellation,queryCancellation;readonly ScoutSettings settings=new();bool compact,webVisible,previewOpen=true;internal readonly PreviewPlayback preview=new();
        ActionPanel? actionPanel;object? activePreferences;readonly HotkeyRegistrations hotkeys=new();
        void InvalidateSearch(){searchRevision++;searchCancellation?.Cancel();}
        internal bool PageOpen=>internalPageOpen;
        internal void OpenEditor(InternalPageWindow editor,Action<bool> completed)=>ShowInternalWindow(editor,completed);
        internal void OpenAbout()=>ShowScoutInformation();internal void OpenLegal()=>ShowLegal();internal void Back()=>BackInternalPage();
        internal void SetPreviewState(bool open,bool web){previewOpen=open;webVisible=web;}
        Rect CurrentWorkArea()=>new(0,0,1280,900);void UpdateLauncherLayout(){}void PausePreviewUpdates(){}void HidePreviewCard(){PreviewHost.Visibility=Visibility.Collapsed;PreviewColumn.Width=new GridLength(0);}void ClampWindow(){}void RefreshSelectionPreview(){}void RegisterFavoriteKeys(IEnumerable<Favorite> favorites){}void ApplyWindowsKey(){}void ApplyShortcuts(){}void StopResultsIslandReveal(){}
        // Update checks and keyboard bridges are network/process-bound; navigation does not reach them.
        void ShowReleaseUpdates(){}void StopKeyBridge(){}void StopLocalWindowsKey(){}
    }
    internal sealed class PreviewPlayback{internal int ResumeCount;internal void ResumePlayback()=>ResumeCount++;}
    internal sealed class ActionPanel:UserControl{internal void Close(){}internal void LimitHeight(double height){MaxHeight=height;}internal void UseOverlaySurface(bool overlay){}internal bool FoldAway(Action done)=>false;}
    internal sealed class SmoothScroll:IDisposable{internal SmoothScroll(ScrollViewer view){}internal bool Enabled{get;set;}public void Dispose(){}}
    internal static class LegalPage{internal static FrameworkElement Build()=>new TabControl();}
    internal static class ScoutMotion{internal static void Reveal(FrameworkElement element){}}
    namespace Glass
    {
        internal sealed class NowPlayingBar{internal const double IslandGap=10;}
        internal sealed class MascotWizardView:UserControl{}
        internal sealed class WhatsNewView:UserControl{}
        internal sealed class VoiceEnrollmentView:UserControl{}
    }
}
