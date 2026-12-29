using System;
using System.Collections.Generic;
using System.Windows.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Scout.Core;
namespace Scout;
// Reuse the existing editors as content, without creating extra native windows.
internal class InternalPageWindow : Window
{
    internal Action<bool>? Completed;
    internal virtual bool GoBack()=>false;
    internal void Complete(bool accepted){if(Completed is not null)Completed(accepted);else DialogResult=accepted;}
    internal Window DialogOwner=>Owner??this;
}
public partial class MainWindow
{
    internal bool ActionScrolling=>settings.SmoothScrolling&&settings.UseAnimations;
    bool actionPanelOpen,actionPanelWasCompact;
    Rect actionPanelBounds;
    internal void AttachActionPanel(ActionPanel panel,bool top)
    {
        SettleClosing();FinishCompactMenu();
        actionPanelBounds=new Rect(Left,Top,Width,Height);
        actionPanelWasCompact=compact;actionPanelOpen=true;UpdateLauncherLayout();
        panel.UseOverlaySurface(!actionPanelWasCompact);
        if(actionPanelWasCompact){PausePreviewUpdates();HidePreviewCard();}else CoverPages(true);
        // With a selection card open, the panel takes the card's whole column: a shorter
        // popover would leave a slice of the card (a white page) showing above it.
        bool overCard=!actionPanelWasCompact&&PreviewHost.Visibility==Visibility.Visible&&Grid.GetColumn(PreviewHost)==1&&PreviewColumn.ActualWidth>0;
        Grid.SetColumn(ActionHost,overCard?1:0);Grid.SetColumnSpan(ActionHost,overCard?1:2);Grid.SetRowSpan(ActionHost,overCard?1:2);
        ActionHost.HorizontalAlignment=overCard?HorizontalAlignment.Stretch:HorizontalAlignment.Right;
        ActionHost.Children.Clear();ActionHost.VerticalAlignment=overCard?VerticalAlignment.Stretch:top||actionPanelWasCompact?VerticalAlignment.Top:VerticalAlignment.Bottom;ActionHost.Children.Add(panel);
        // Fill the compact bar's body instead of leaving a blank column to the left.
        if(actionPanelWasCompact){panel.Width=double.NaN;ActionHost.HorizontalAlignment=HorizontalAlignment.Stretch;}
        else if(overCard)panel.Width=double.NaN;
        var available=actionPanelWasCompact?Math.Min(394,CurrentWorkArea().Height-CompactHeight-48):overCard?PreviewHost.ActualHeight-16:ActualHeight-82;
        panel.LimitHeight(Math.Max(100,available));
        ResizeActionPanel(panel);
    }
    void ResizeActionPanel(ActionPanel panel)
    {
        if(!actionPanelOpen||!actionPanelWasCompact||!ActionHost.Children.Contains(panel))return;
        // Keep the search field and the window stationary while filtering.
        double height=CompactHeight+Glass.NowPlayingBar.IslandGap+ResultsSurface.Padding.Top+ResultsSurface.Padding.Bottom+panel.MaxHeight;
        if(Math.Abs(Height-height)>0.5){Height=height;ClampWindow();}
    }
    internal void DetachActionPanel(ActionPanel panel)
    {
        if(!FoldCompactMenu(panel))RemoveActionPanel(panel);
    }
    void RemoveActionPanel(ActionPanel panel)
    {
        // The panel is already closed for the launcher; what may stay is only its shape going back into the button.
        if(actionPanelWasCompact||!IsActive||!panel.FoldAway(()=>ActionHost.Children.Remove(panel)))ActionHost.Children.Remove(panel);
        if(actionPanelWasCompact){StopResultsIslandReveal();Width=actionPanelBounds.Width;Height=actionPanelBounds.Height;Left=actionPanelBounds.Left;Top=actionPanelBounds.Top;}
        actionPanelOpen=false;actionPanelWasCompact=false;UpdateLauncherLayout();CoverPages(false);
    }
    void PageBack_Click(object sender,RoutedEventArgs e)=>BackInternalPage();
    bool internalPageOpen;
    Action? internalPageClosed;
    Func<bool>? internalPageBack;
    bool BackInternalPage(){if(internalPageBack?.Invoke()==true)return true;CloseInternalPage();return true;}
    readonly List<SmoothScroll> pageScrollers=[];
    Visibility pagePreviewVisibility,pageBrowserVisibility;
    GridLength pagePreviewWidth;
    void ShowScoutInformation()
    {
        var page=AboutPage.Build(settings.BrandColor,typeof(MainWindow).Assembly.GetName().Version?.ToString(3)??"dev",ShowReleaseUpdates,ShowLegal,()=>BackInternalPage());
        // About is an internal page, never a file preview layered underneath an
        // existing preferences editor. This also flushes/closes that editor.
        ShowInternalPage(UiText.Get(UiStrings.AboutTitle),page);
    }
    void ShowLegal()
    {
        ShowInternalPage(UiText.Get(UiStrings.LegalTitle),LegalPage.Build());
        internalPageBack=()=>{CloseInternalPage(false);ShowScoutInformation();return true;};
    }
    const double PageHeight=620;
    double? previousPageHeight,previousPageWidth;
    internal void ShowInternalPage(string title,UIElement content,Action? closed=null)
    {
        CloseInternalPage(false);actionPanel?.Close();FinishCompactMenu();
        internalPageOpen=true;internalPageClosed=closed;
        if(panelLegibility is not null)panelLegibility.Cards=true;
        searchTimer.Stop();InvalidateSearch();queryCancellation?.Cancel();
        UpdateLauncherLayout();LauncherPanel.Visibility=Visibility.Collapsed;
        // Every page has the same room: Scout does not change size from one to another.
        previousPageHeight=Height;
        Height=Math.Clamp(Math.Max(Height,PageHeight),MinHeight,Math.Max(MinHeight,CurrentWorkArea().Height-24));
        ClampWindow();
        // With large text a page needs more room than the results.
        if(Glass.TextScale.IsLarge)
        {
            previousPageWidth=Width;
            Width=Math.Clamp(Width*Glass.TextScale.Row,MinWidth,Math.Max(MinWidth,CurrentWorkArea().Width-24));
            ClampWindow();
        }
        pagePreviewVisibility=PreviewHost.Visibility;pageBrowserVisibility=BrowserPanel.Visibility;pagePreviewWidth=PreviewColumn.Width;PausePreviewUpdates();HidePreviewCard();BrowserPanel.Visibility=Visibility.Collapsed;
        var root=new DockPanel{Margin=new Thickness(12,4,12,12)};
        SearchHeader.Visibility=Visibility.Collapsed;QueryBox.IsEnabled=false;
        PageTitle.Text=title;PageHeader.Visibility=Visibility.Visible;
        root.Children.Add(content);InternalPageHost.Child=root;InternalPageHost.Visibility=Visibility.Visible;ScoutMotion.Reveal(root);
        Dispatcher.BeginInvoke(new Action(()=>{if(!ReferenceEquals(InternalPageHost.Child,root))return;AttachPageScrollers(root);if(content is ScrollViewer {Content:Glass.WhatsNewView} notes){notes.Focus();notes.ScrollToTop();return;}root.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));}),System.Windows.Threading.DispatcherPriority.Input);
    }
    void ShowInternalWindow(InternalPageWindow editor,Action<bool> completed)
    {
        bool accepted=false;
        var content=(UIElement)editor.Content;editor.Content=null;
        ShowInternalPage(editor.Title.Replace("Scout · ",""),content,()=>{editor.Completed=null;editor.Close();completed(accepted);});
        internalPageBack=editor.GoBack;
        editor.Completed=value=>{accepted=value;CloseInternalPage();};
    }
    void CloseInternalPage(bool restore=true)
    {
        if(!internalPageOpen)return;
        foreach(var scroll in pageScrollers)scroll.Dispose();pageScrollers.Clear();
        internalPageOpen=false;if(panelLegibility is not null)panelLegibility.Cards=false;internalPageBack=null;PageHeader.Visibility=Visibility.Collapsed;SearchHeader.Visibility=Visibility.Visible;QueryBox.IsEnabled=true;PageTitle.Text="";PreviewHost.Visibility=pagePreviewVisibility;PreviewColumn.Width=pagePreviewWidth;BrowserPanel.Visibility=pageBrowserVisibility;InternalPageHost.Visibility=Visibility.Collapsed;InternalPageHost.Child=null;
        if(previousPageHeight is double previous){previousPageHeight=null;Height=previous;ClampWindow();}
        if(previousPageWidth is double wide){previousPageWidth=null;Width=wide;ClampWindow();}
        var closed=internalPageClosed;internalPageClosed=null;closed?.Invoke();
        if(restore){UpdateLauncherLayout();if(previewOpen&&!webVisible&&PreviewHost.Visibility==Visibility.Visible)preview?.ResumePlayback();QueryBox.Focus();if(!compact&&!webVisible&&!previewOpen)RefreshSelectionPreview();}
    }
    void AttachPageScrollers(DependencyObject node)
    {
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
        {
            var child=VisualTreeHelper.GetChild(node,i);
            if(child is ScrollViewer viewer)pageScrollers.Add(new SmoothScroll(viewer){Enabled=settings.SmoothScrolling});
            AttachPageScrollers(child);
        }
    }
    void SetHotkeyCapture(bool capturing)
    {
        if(capturing){if(hotkeys.SuspendForCapture()){StopKeyBridge();StopLocalWindowsKey();}}
        else if(hotkeys.ResumeAfterCapture(settings.HotkeyModifiers,settings.HotkeyKey)){RegisterFavoriteKeys(settings.Favorites);ApplyShortcuts();ApplyWindowsKey();}
    }
}
