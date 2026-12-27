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
        if(widgetsPanel is {} panel){panel.Widgets.ShowShortcuts(WebWidgetCatalog.ResolveEnabled(settings.EnabledWebWidgets),pageIcons.Find);panel.Refresh();}
    }

    async Task EraseSession(WebWidgetDescriptor page)
    {
        var window=WebWindowFor(page);
        window.Announces=false;
        bool erased=await window.Erase(WebSession.Leaving(page.Id,settings.EnabledWebWidgets));
        if(erased)webWidgetSizes.Forget(page.Id);
        if(exiting)return;
        if(!erased)Notify(EnglishLevels?$"The session of {page.Title} could not be closed. Turn it on and off again.":$"No se pudo cerrar la sesión de {page.Title}. Enciéndela y apágala otra vez.");
    }

    /// <summary>Turning a page off closes its session, and that is said first.</summary>
    bool MayTurnOffPage(string id,IReadOnlyList<string> on)
    {
        if(!webWidgetSizes.Opened(id)||WebWidgetCatalog.FindById(id) is not {} page)return true;
        string text=EnglishLevels?$"Turning off {page.Title} closes its session in Scout.":$"Al apagar {page.Title} se cierra su sesión en Scout.";
        if(WebSession.Shared(id,on) is {} other)text+=EnglishLevels?$" The account stays open for {other.Title}.":$" La cuenta sigue abierta para {other.Title}.";
        return ConfirmDialog.Ask(this,text);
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

    void RefreshCopied(){if(widgetsPanel is {} panel)panel.Widgets.ShowCopied(copiedTexts.Items);}

    void ShowCopied(WidgetsContent widgets)
    {
        widgets.ShowCopied(copiedTexts.Items);
        widgets.CopyAgain=CopyAgain;
        widgets.CopiedCleared+=copiedTexts.Clear;
    }

    bool CopyAgain(string text)
    {
        uint before=ClipboardWatch.Moment;
        try{Clipboard.SetText(text);return true;}
        catch(ExternalException){Notify(UiText.Get(UiStrings.ClipboardBusyTryAgain));return false;}
        finally{copiedTexts.PutBack(before,ClipboardWatch.Moment);}
    }
}
