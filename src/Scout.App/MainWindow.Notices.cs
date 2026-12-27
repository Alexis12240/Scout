using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Shapes;
using System.Windows.Threading;
using Scout.Core;
using Scout.Glass;
namespace Scout;

/// <summary>
/// The short notice at the bottom of the panel. It leaves by itself, waits while the pointer or
/// the keyboard is on it, and offers to undo what was done or to try again what failed.
/// </summary>
public partial class MainWindow
{
    internal enum NoticeKind{Plain,Done,Failed}
    static readonly TimeSpan NoticeTime=TimeSpan.FromSeconds(3),NoticeTimeWithButton=TimeSpan.FromSeconds(6);
    readonly DispatcherTimer toastTimer=new(){Interval=NoticeTime};
    Action? noticeAction;

    /// <summary>Something to know that is neither a success nor a failure.</summary>
    void Notify(string message)=>ShowNotice(message,NoticeKind.Plain,null);
    /// <summary>What the user asked for is done. With <paramref name="undo"/>, it can be taken back.</summary>
    void NotifyDone(string message,Action? undo=null)=>ShowNotice(message,NoticeKind.Done,undo);
    /// <summary>It could not be done. With <paramref name="retry"/>, it can be tried again from here.</summary>
    void NotifyFailure(string message,Action? retry=null)=>ShowNotice(message,NoticeKind.Failed,retry);
    /// <summary>Something to know, with a button that leads to where it is solved.</summary>
    void NotifyOffer(string message,UiString label,Action open)=>ShowNotice(message,NoticeKind.Plain,open,label);

    void PrepareNotices()
    {
        toastTimer.Tick+=(_,_)=>HideNotice();
        ToastHost.MouseEnter+=(_,_)=>toastTimer.Stop();
        ToastHost.MouseLeave+=(_,_)=>ContinueNotice();
        ToastHost.IsKeyboardFocusWithinChanged+=(_,_)=>{if(ToastHost.IsKeyboardFocusWithin)toastTimer.Stop();else ContinueNotice();};
        ToastButton.Click+=(_,_)=>
        {
            var run=noticeAction;
            HideNotice();
            run?.Invoke();
        };
        // The document can come, grow or go while the notice is there.
        PreviewHost.SizeChanged+=(_,_)=>PlaceNotice();
        PreviewHost.IsVisibleChanged+=(_,_)=>PlaceNotice();
        BrowserPanel.IsVisibleChanged+=(_,_)=>PlaceNotice();
    }

    internal enum NoticeSpot{Panel,List,Footer}

    void PlaceNotice()
    {
        if(ToastHost.Visibility!=Visibility.Visible)return;
        bool document=PreviewHost.IsVisible;
        PutNotice(ToastHost,document&&Grid.GetColumn(PreviewHost)==1?NoticeSpot.List:BrowserPanel.IsVisible||document&&preview?.IsWindow==true?NoticeSpot.Footer:NoticeSpot.Panel);
    }

    /// <summary>Over the list when a document is at its side, so it never touches it. A page of the web and the preview of another
    /// program are windows of their own and cover whatever Scout draws: there the notice takes the place of the footer.</summary>
    internal static void PutNotice(FrameworkElement notice,NoticeSpot place)
    {
        Grid.SetColumnSpan(notice,place==NoticeSpot.List?1:2);
        Grid.SetRowSpan(notice,place==NoticeSpot.Footer?2:1);
        notice.Margin=place==NoticeSpot.Footer?new Thickness(16,0,16,-1):new Thickness(16,12,16,12);
        notice.MaxWidth=place==NoticeSpot.Footer?double.PositiveInfinity:560;
    }

    void ShowNotice(string message,NoticeKind kind,Action? action,UiString? label=null)
    {
        if(exiting)return;
        bool entering=ToastHost.Visibility!=Visibility.Visible;
        Toast.Text=message;
        DressNotice(ToastSurface,ToastRim,ToastIcon,ToastButton,kind,action is not null);
        if(label is not null)ToastButton.Content=UiText.Get(label);
        noticeAction=action;
        ToastHost.Visibility=Visibility.Visible;
        UpdateLauncherLayout();
        PlaceNotice();
        if(entering)Motion.Reveal(ToastHost);
        toastTimer.Stop();
        toastTimer.Interval=action is null?NoticeTime:NoticeTimeWithButton;
        ContinueNotice();
        // Read aloud without moving the focus.
        AutomationProperties.SetLiveSetting(Toast,kind==NoticeKind.Failed?AutomationLiveSetting.Assertive:AutomationLiveSetting.Polite);
        if(AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            UIElementAutomationPeer.CreatePeerForElement(Toast)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    /// <summary>The material of a menu, the icon of its kind and the button it offers.</summary>
    internal static void DressNotice(Border surface,GlassRim rim,Path icon,Button button,NoticeKind kind,bool offers)
    {
        icon.SetResourceReference(Path.DataProperty,kind switch{NoticeKind.Done=>"CheckMaterialIcon",NoticeKind.Failed=>"ErrorMaterialIcon",_=>"InfoMaterialIcon"});
        // The red goes in the icon and never in the text.
        icon.SetResourceReference(Shape.FillProperty,kind==NoticeKind.Failed?"DangerIcon":"Ink");
        button.Visibility=offers?Visibility.Visible:Visibility.Collapsed;
        button.Content=UiText.Get(kind==NoticeKind.Failed?UiStrings.Retry:UiStrings.PageUndo);
        button.SetResourceReference(StyleProperty,kind==NoticeKind.Failed?"SecondaryButton":"QuietButton");
        bool contrast=LiquidBrushes.IsHighContrast;
        surface.Background=LiquidBrushes.CreateMenuGlass();
        surface.BorderBrush=SystemColors.WindowTextBrush;surface.BorderThickness=new Thickness(contrast?1:0);
        rim.Show(contrast?0:1);
    }

    void ContinueNotice()
    {
        if(ToastHost.Visibility==Visibility.Visible&&!ToastHost.IsMouseOver&&!ToastHost.IsKeyboardFocusWithin)toastTimer.Start();
    }

    void HideNotice()
    {
        toastTimer.Stop();
        noticeAction=null;
        if(ToastHost.Visibility!=Visibility.Visible)return;
        bool focused=ToastHost.IsKeyboardFocusWithin;
        ToastHost.Visibility=Visibility.Collapsed;
        if(focused)QueryBox.Focus();
        UpdateLauncherLayout();
    }

    /// <summary>Copies text and offers to leave the clipboard as it was, when what it had was also text.</summary>
    async System.Threading.Tasks.Task CopyWithUndo(string text,UiString done)
    {
        // Only text can be put back whole; anything else is left without the button.
        string? before=await SharedClipboard.OnlyText();
        uint copied;
        try{copied=(await SharedClipboard.SetText(text)).After;}
        catch(ExternalException){NotifyFailure(UiText.Get(UiStrings.ClipboardBusyTryAgain),()=>CopyWithUndo(text,done).Observe("copy"));return;}
        NotifyDone(UiText.Get(done),string.IsNullOrEmpty(before)||before==text?null:()=>
        {
            // Something copied since then, in Scout or anywhere else, is not lost.
            if(ClipboardWatch.Moment==copied)CopyAgain(before).Observe("copy-undo");
        });
    }

    async System.Threading.Tasks.Task RemoveFavorite(string path)
    {
        var before=settings.Favorites;
        var next=before.FindAll(favorite=>!favorite.Target.Equals(path,StringComparison.OrdinalIgnoreCase));
        if(!CommitFavorites(next))return;
        await RefreshResults();
        NotifyDone(UiText.Get(UiStrings.FavoriteRemoved),()=>
        {
            // If the list changed in the meantime, only what was removed comes back.
            var back=ReferenceEquals(settings.Favorites,next)?before:[..settings.Favorites,..before.FindAll(favorite=>favorite.Target.Equals(path,StringComparison.OrdinalIgnoreCase)&&!settings.Favorites.Contains(favorite))];
            if(CommitFavorites(back))RefreshResults().Observe("favorite-undo");
        });
    }

    async System.Threading.Tasks.Task HideSuggestion(string path)
    {
        settings.HiddenSuggestions.Add(path);settings.Save();
        await RefreshResults();
        NotifyDone(UiText.Get(UiStrings.SuggestionHidden),()=>
        {
            settings.HiddenSuggestions.Remove(path);
            try{settings.Save();}
            catch(Exception error) when(error is System.IO.IOException or UnauthorizedAccessException){settings.HiddenSuggestions.Add(path);FailureLog.RecordTolerated(error,"suggestion-undo");NotifyFailure(UiText.Get(UiStrings.UndoFailed));return;}
            RefreshResults().Observe("suggestion-undo");
        });
    }
}
