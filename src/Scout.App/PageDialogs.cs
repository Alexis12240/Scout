using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Scout.Core;
namespace Scout;

/// <summary>What a page asks or says in a box. The browser would draw it in its own way, in the language of Windows and over the
/// edge of the small windows; here it is a dialog of Scout.</summary>
internal static class PageDialogs
{
    /// <summary>The checks answer here in place of the user. Null is no; what is written only matters when the page asks for text.</summary>
    internal static Func<Window,Question,string?,string?> Answer=Ask;

    /// <summary>A page that does not stop asking is left without an answer until it goes elsewhere.</summary>
    const int Most=5;

    /// <param name="owner">The window that shows the page, or none when nobody is looking at it.</param>
    /// <param name="stayed">The user did not want to leave the page after all.</param>
    internal static void Watch(CoreWebView2 core,Func<Window?> owner,Action? stayed=null)
    {
        int asked=0;
        core.Settings.AreDefaultScriptDialogsEnabled=false;
        core.NavigationStarting+=(_,_)=>asked=0;
        core.ScriptDialogOpening+=(_,e)=>
        {
            bool leaving=e.Kind==CoreWebView2ScriptDialogKind.Beforeunload;
            // The welcome already says that going elsewhere stops the song, and there is nothing else to lose there. With nobody
            // looking, no one could answer.
            if(leaving&&(IsMusic(core.Source)||owner() is null)){e.Accept();return;}
            if(!leaving&&(owner() is null||++asked>Most))return;
            var question=About(e.Kind,Name(core.Source),e.Message);
            string? first=e.Kind==CoreWebView2ScriptDialogKind.Prompt?e.DefaultText:null;
            var wait=e.GetDeferral();
            // A dialog inside the event of the browser would stop the browser itself.
            Application.Current.Dispatcher.BeginInvoke(()=>
            {
                try
                {
                    string? answer=owner() is {IsVisible:true} window?Answer(window,question,first):leaving?"":null;
                    if(answer is null){if(leaving)stayed?.Invoke();return;}
                    if(first is not null)e.ResultText=answer;
                    e.Accept();
                }
                // The page may close with the question open.
                catch(Exception error) when(Gone(error)){}
                finally{try{wait.Complete();}catch(Exception error) when(Gone(error)){}}
            });
        };
    }

    static bool Gone(Exception error)=>error is COMException or InvalidOperationException or ObjectDisposedException;
    static bool IsMusic(string? address)=>PageIcons.Owner(address) is {} page&&MusicPlaces.Of(page).Count>0;
    static string Name(string? address)=>PageIcons.Owner(address)?.Title??WebAddress.Domain(address??"");

    internal static Question About(CoreWebView2ScriptDialogKind kind,string site,string message)=>kind switch
    {
        CoreWebView2ScriptDialogKind.Beforeunload=>new(UiText.Get(UiStrings.PageLeave,site),UiText.Get(UiStrings.PageLeaveAfter),UiText.Get(UiStrings.PageLeaveAction),Refuse:UiText.Get(UiStrings.PageStay)),
        CoreWebView2ScriptDialogKind.Alert=>new(UiText.Get(UiStrings.PageSays,site),message,UiText.Get(UiStrings.PageAccept),Refuse:""),
        _=>new(UiText.Get(UiStrings.PageSays,site),message,UiText.Get(UiStrings.PageAccept))
    };

    static string? Ask(Window owner,Question question,string? first)
    {
        TextBox? field=null;
        bool yes=ConfirmDialog.Ask(owner,question,first is null?null:()=>
        {
            field=new TextBox{Text=first,Margin=new Thickness(0,16,0,0)};
            AutomationProperties.SetName(field,question.Title);
            return field;
        });
        return yes?field?.Text??"":null;
    }
}
