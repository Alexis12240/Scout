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
        ActionHost.Children.Clear();ActionHost.VerticalAlignment=top||actionPanelWasCompact?VerticalAlignment.Top:VerticalAlignment.Bottom;ActionHost.Children.Add(panel);
        // Fill the compact bar's body instead of leaving a blank column to the left.
        if(actionPanelWasCompact)panel.Width=Math.Max(1,ActualWidth-18);
        var available=actionPanelWasCompact?Math.Min(360,CurrentWorkArea().Height-80):ActualHeight-82;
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
        var panel=new StackPanel{Margin=new Thickness(18,8,18,18)};
        panel.Children.Add(new Image{Source=BrandArt.Vector(settings.BrandColor),Width=64,Height=64,Margin=new Thickness(0,12,0,16)});
        panel.Children.Add(new TextBlock{Text="Scout",FontSize=24,HorizontalAlignment=HorizontalAlignment.Center});
        var detail=new TextBlock{Text=UiText.Get("About.Description",typeof(MainWindow).Assembly.GetName().Version?.ToString(3)??"dev"),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,22,0,0)};detail.SetResourceReference(TextBlock.ForegroundProperty,"Muted");panel.Children.Add(detail);
        var updates=new Button{Content=UiText.Get("Updates.Check"),HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,18,0,0)};updates.Click+=(_,_)=>ShowReleaseUpdates();panel.Children.Add(updates);
        var done=new Button{Content=UiText.Get("About.Done"),MinWidth=108,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,24,0,0)};done.SetResourceReference(StyleProperty,"PrimaryButton");done.Click+=(_,_)=>BackInternalPage();panel.Children.Add(done);
        // About is an internal page, never a file preview layered underneath an
        // existing preferences editor. This also flushes/closes that editor.
        ShowInternalPage("Acerca de Scout",new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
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
        PageTitle.Text=UiText.TranslateLabel(title);PageHeader.Visibility=Visibility.Visible;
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
    bool hotkeyCapture;
    void SetHotkeyCapture(bool capturing)
    {
        if(source is null||hotkeyCapture==capturing)return;hotkeyCapture=capturing;
        if(capturing){Native.UnregisterHotKey(source.Handle,1);foreach(var id in favoriteKeys.Keys)Native.UnregisterHotKey(source.Handle,id);StopKeyBridge();windowsKey?.Dispose();windowsKey=null;}
        else{hotkeyAvailable=Native.RegisterHotKey(source.Handle,1,0x4000|settings.HotkeyModifiers,settings.HotkeyKey);RegisterFavoriteKeys(settings.Favorites);ApplyWindowsKey();}
    }
}
