using System;
using System.Runtime.InteropServices;
using System.Windows;
using Scout.Core;
namespace Scout;

public partial class MainWindow
{
    readonly CopiedTexts copiedTexts=new();
    ClipboardWatch? clipboardWatch;

    /// <summary>Listens only while the widget is on. What was copied before turning it on is not read, and turning it off
    /// forgets everything.</summary>
    void WatchCopies()
    {
        bool on=settings.EnabledOwnWidgets.Contains(ScoutSettings.CopiedWidget)&&!exiting;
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
