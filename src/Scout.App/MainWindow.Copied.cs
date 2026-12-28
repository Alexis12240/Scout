using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Windows;
using Scout.Core;
namespace Scout;

public partial class MainWindow
{
    readonly CopiedTexts copiedTexts=new();
    ClipboardWatch? clipboardWatch;

    IReadOnlyList<string>? pagesOn;

    /// <summary>After Settings are saved, and when Scout starts.</summary>
    void RefreshOwnWidgets()
    {
        WatchCopies();
        var before=pagesOn;pagesOn=[..settings.EnabledWebWidgets];
        if(before is null)return;
        foreach(string id in before.Except(pagesOn,StringComparer.OrdinalIgnoreCase))
            if(webWidgetSizes.Opened(id)&&WebWidgetCatalog.FindById(id) is {} page)EraseSession(page).Observe("web-widget-erase");
        WatchPages();
        RefreshAgenda();
        RefreshTimerCapsule();
        RefreshShortcuts();
        AskPageIcons().Observe("web-widget-icons");
    }

    async Task EraseSession(WebWidgetDescriptor page)
    {
        // Left open it could write its session again.
        CloseLargeTab(page.Id,evenPlaying:true);
        var window=WebWindowFor(page);
        window.Announces=false;
        bool erased=await window.Erase(WebSession.Leaving(page.Id,settings.EnabledWebWidgets));
        if(erased){webWidgetSizes.Forget(page.Id);Accounts.Forget(page.Id);RefreshServices();}
        if(exiting)return;
        if(!erased)NotifyFailure(EnglishLevels?$"The session of {page.Title} could not be closed. Turn it on and off again.":$"No se pudo cerrar la sesión de {page.Title}. Enciéndela y apágala otra vez.");
    }

    /// <summary>Turning a page off closes its session, and that is said first.</summary>
    bool MayTurnOffPage(string id,IReadOnlyList<string> on)
    {
        if(!webWidgetSizes.Opened(id)||WebWidgetCatalog.FindById(id) is not {} page)return true;
        string after=WebSession.Shared(id,on) is {} other?UiText.Get(UiStrings.AskPageOffShared,other.Title):AlsoInBrowser(UiText.Get(UiStrings.AskPageOffAfter));
        return ConfirmDialog.Ask(this,new Question(UiText.Get(UiStrings.AskPageOff,page.Title),after,UiText.Get(UiStrings.AskPageOffAction)));
    }

    /// <summary>Listens only while the widget is on. What was copied before turning it on is not read, and turning it off
    /// forgets everything.</summary>
    void WatchCopies()
    {
        bool on=WidgetOn(ScoutSettings.CopiedWidget)&&!exiting;
        if(on==(clipboardWatch is not null))return;
        if(!on)
        {
            clipboardWatch!.Dispose();clipboardWatch=null;
            copiedTexts.Changed-=RefreshCopied;copiedTexts.Clear();
            RefreshCopied();
            return;
        }
        copiedTexts.Changed+=RefreshCopied;
        ClipboardWatch? watch=null;
        watch=clipboardWatch=new((text,moment)=>Dispatcher.BeginInvoke(()=>{if(ReferenceEquals(watch,clipboardWatch))copiedTexts.Heard(text,moment);}));
    }

    void RefreshCopied(){if(widgetsPanel is {} panel)ShowCopiedTexts(panel.Widgets);}

    void ShowCopiedTexts(WidgetsContent widgets)
    {
        bool on=WidgetOn(ScoutSettings.CopiedWidget);
        widgets.ShowCopied(copiedTexts.Items,on?EnglishLevels?"Nothing yet. What you copy shows here.":"Nada todavía. Aquí sale lo que copias.":EnglishLevels?"Off: Scout does not look at what you copy.":"Apagado: Scout no mira lo que copias.",off:!on);
    }

    void TurnOnCopied()
    {
        // Settings keep their own copy while they are open and would write over this.
        if(activePreferences is not null){widgetsPanel?.Leave();OpenPreferences(PreferenceSection.Widgets);return;}
        if(WidgetOn(ScoutSettings.CopiedWidget))return;
        settings.EnabledOwnWidgets.Add(ScoutSettings.CopiedWidget);
        try{settings.Save();}
        catch(Exception error)
        {
            settings.EnabledOwnWidgets.Remove(ScoutSettings.CopiedWidget);
            NotifyFailure(PlainError.Text(error,UiText.Language));
            return;
        }
        WatchCopies();
        RefreshCopied();
    }

    void ShowCopied(WidgetsContent widgets)
    {
        ShowCopiedTexts(widgets);
        widgets.CopiedTurnedOn+=TurnOnCopied;
        widgets.CopyAgain=CopyAgain;
        widgets.CopiedCleared+=AskToClearCopied;
        widgets.CopiedRemoved+=text=>
        {
            int at=copiedTexts.Remove(text);
            if(at>=0)widgets.OfferCopiedBack(()=>copiedTexts.Restore(text,at));
        };
    }

    /// <summary>All of them at once cannot be taken back, so it asks first.</summary>
    void AskToClearCopied()
    {
        int count=copiedTexts.Items.Count;
        if(count==0)return;
        var question=count==1?new Question(UiText.Get(UiStrings.AskClearCopiedOne),UiText.Get(UiStrings.AskClearCopiedAfterOne),UiText.Get(UiStrings.AskClearCopiedAction),Destroys:true)
            :new Question(UiText.Get(UiStrings.AskClearCopied,count),UiText.Get(UiStrings.AskClearCopiedAfter),UiText.Get(UiStrings.AskClearCopiedAction),Destroys:true);
        if(ConfirmDialog.Ask(this,question))copiedTexts.Clear();
    }

    async Task<bool> CopyAgain(string text)
    {
        try
        {
            var written=await SharedClipboard.SetText(text);
            copiedTexts.PutBack(written.Before,written.After);
            return true;
        }
        catch(ExternalException){NotifyFailure(UiText.Get(UiStrings.ClipboardBusyTryAgain),()=>CopyAgain(text).Observe("copy"));return false;}
    }
}
