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
    bool actionPanelOpen,actionPanelWasCompact;
    Rect actionPanelBounds;
    internal void AttachActionPanel(ActionPanel panel,bool top)
    {
        actionPanelBounds=new Rect(Left,Top,Width,Height);
        actionPanelWasCompact=compact;actionPanelOpen=true;UpdateLauncherLayout();
        panel.UseOverlaySurface(!actionPanelWasCompact);
        if(actionPanelWasCompact){PausePreviewUpdates();HidePreviewCard();}
        // With a selection card open, the panel takes the card's whole column: a shorter
        // popover would leave a slice of the card (a white page) showing above it.
        bool overCard=!actionPanelWasCompact&&PreviewHost.Visibility==Visibility.Visible&&Grid.GetColumn(PreviewHost)==1&&PreviewColumn.ActualWidth>0;
        Grid.SetColumn(ActionHost,overCard?1:0);Grid.SetColumnSpan(ActionHost,overCard?1:2);Grid.SetRowSpan(ActionHost,overCard?1:2);
        ActionHost.HorizontalAlignment=overCard?HorizontalAlignment.Stretch:HorizontalAlignment.Right;
        ActionHost.Children.Clear();ActionHost.VerticalAlignment=overCard?VerticalAlignment.Stretch:top||actionPanelWasCompact?VerticalAlignment.Top:VerticalAlignment.Bottom;ActionHost.Children.Add(panel);
        // Fill the compact bar's body instead of leaving a blank column to the left.
        if(actionPanelWasCompact)panel.Width=Math.Max(1,ActualWidth-18);
        else if(overCard)panel.Width=double.NaN;
        var available=actionPanelWasCompact?Math.Min(360,CurrentWorkArea().Height-80):overCard?PreviewHost.ActualHeight-16:ActualHeight-82;
        panel.LimitHeight(Math.Max(100,available));
        ResizeActionPanel(panel);
    }
    internal void ResizeActionPanel(ActionPanel panel)
    {
        if(!actionPanelOpen||!actionPanelWasCompact||!ActionHost.Children.Contains(panel))return;
        panel.InvalidateMeasure();panel.Measure(new Size(panel.Width,panel.MaxHeight));
        Height=62+panel.DesiredSize.Height+16;ClampWindow();
    }
    internal void DetachActionPanel(ActionPanel panel)
    {
        ActionHost.Children.Remove(panel);
        if(actionPanelWasCompact){Width=actionPanelBounds.Width;Height=actionPanelBounds.Height;Left=actionPanelBounds.Left;Top=actionPanelBounds.Top;}
        actionPanelOpen=false;actionPanelWasCompact=false;UpdateLauncherLayout();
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
        var page=AboutPage.Build(settings.BrandColor,typeof(MainWindow).Assembly.GetName().Version?.ToString(3)??"dev",ShowReleaseUpdates,()=>BackInternalPage());
        // About is an internal page, never a file preview layered underneath an
        // existing preferences editor. This also flushes/closes that editor.
        ShowInternalPage(UiText.Get(UiStrings.AboutTitle),page);
    }
    internal void ShowInternalPage(string title,UIElement content,Action? closed=null)
    {
        CloseInternalPage(false);actionPanel?.Close();
        internalPageOpen=true;internalPageClosed=closed;
        searchTimer.Stop();InvalidateSearch();queryCancellation?.Cancel();
        UpdateLauncherLayout();LauncherPanel.Visibility=Visibility.Collapsed;
        pagePreviewVisibility=PreviewHost.Visibility;pageBrowserVisibility=BrowserPanel.Visibility;pagePreviewWidth=PreviewColumn.Width;PausePreviewUpdates();HidePreviewCard();BrowserPanel.Visibility=Visibility.Collapsed;
        var root=new DockPanel{Margin=new Thickness(12,4,12,12)};
        SearchHeader.Visibility=Visibility.Collapsed;QueryBox.IsEnabled=false;
        PageTitle.Text=title;PageHeader.Visibility=Visibility.Visible;
        root.Children.Add(content);InternalPageHost.Child=root;InternalPageHost.Visibility=Visibility.Visible;ScoutMotion.Reveal(root);
        Dispatcher.BeginInvoke(new Action(()=>{if(!ReferenceEquals(InternalPageHost.Child,root))return;AttachPageScrollers(root);root.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));}),System.Windows.Threading.DispatcherPriority.Input);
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
        internalPageOpen=false;internalPageBack=null;PageHeader.Visibility=Visibility.Collapsed;SearchHeader.Visibility=Visibility.Visible;QueryBox.IsEnabled=true;PageTitle.Text="";PreviewHost.Visibility=pagePreviewVisibility;PreviewColumn.Width=pagePreviewWidth;BrowserPanel.Visibility=pageBrowserVisibility;InternalPageHost.Visibility=Visibility.Collapsed;InternalPageHost.Child=null;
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
        else if(hotkeys.ResumeAfterCapture(settings.HotkeyModifiers,settings.HotkeyKey)){RegisterFavoriteKeys(settings.Favorites);ApplyWindowsKey();}
    }
}
