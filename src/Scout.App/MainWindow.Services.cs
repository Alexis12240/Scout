using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Scout.Core;
namespace Scout;

/// <summary>Signing in to the web pages: the last step of the wizard, and what Settings says about each one.</summary>
public partial class MainWindow
{
    WebAccounts? webAccounts;
    ServicesList? servicesList;

    WebAccounts Accounts
    {
        get
        {
            if(webAccounts is not null)return webAccounts;
            webAccounts=new(Path.Combine(WebWidgetProfile,"accounts.json"),webWidgetSizes.Opened);
            webAccounts.Changed+=RefreshServices;
            return webAccounts;
        }
    }

    void RefreshServices()
    {
        if(exiting)return;
        servicesList?.Refresh();
        activePreferences?.RefreshAccounts();
    }

    /// <summary>The last step of the wizard. Signing in turns the page on.</summary>
    ServicesList MakeServices()
    {
        pageIcons.Load(WebWidgetCatalog.Presets);
        return servicesList=new(WebWidgetCatalog.Presets,pageIcons.Find,Accounts.Of,EnterPage);
    }

    void ConnectAccounts(PreferencesWindow dialog)
    {
        dialog.AccountOf=Accounts.Of;
        dialog.PageIcon=pageIcons.Find;
        dialog.PressAccount=id=>
        {
            dialog.Flush();
            if(WebWidgetCatalog.FindById(id) is not {} page)return;
            if(Accounts.Of(id)==WebAccount.In)LeaveAccount(page).Observe("web-account-leave");
            else EnterPage(page);
        };
        pageIcons.Load(WebWidgetCatalog.Presets);
        dialog.RefreshAccounts();
    }

    /// <summary>The user signs in on the page itself, in its own window.</summary>
    void EnterPage(WebWidgetDescriptor page)
    {
        if(exiting)return;
        if(!settings.EnabledWebWidgets.Contains(page.Id,StringComparer.OrdinalIgnoreCase))
        {
            settings.EnabledWebWidgets.Add(page.Id);
            try{settings.Save();}
            catch(Exception error) when(error is IOException or UnauthorizedAccessException){FailureLog.RecordTolerated(error,"web-account-save");}
            RefreshOwnWidgets();
        }
        Accounts.Retry(page.Id);
        WebWindowFor(page).SigningIn=true;
        OpenWebWindow(page).Observe("web-account-enter");
        // A page whose session cannot be told changes only because it was opened.
        RefreshServices();
    }

    void WatchAccount(WebWidgetWindow window)
    {
        window.AccountSeen+=session=>Accounts.Saw(window.Page.Id,session);
        window.Refused+=refused=>{if(refused)Accounts.Refuse(window.Page.Id);else Accounts.Retry(window.Page.Id);};
    }

    /// <summary>Closes the account, with everything that uses it, and says what that is first.</summary>
    async Task LeaveAccount(WebWidgetDescriptor page)
    {
        var together=WebSession.Together(page.Id,settings.EnabledWebWidgets).Where(other=>Accounts.Of(other.Id) is WebAccount.In or WebAccount.Opened).ToArray();
        string after=UiText.Get(UiStrings.AccountAskOutAfter);
        if(together.Length>0)after+=" "+UiText.Get(UiStrings.AccountAskOutToo,string.Join(", ",together.Select(other=>other.Title)));
        if(!ConfirmDialog.Ask(this,new Question(UiText.Get(UiStrings.AccountAskOut,page.Title),AlsoInBrowser(after),UiText.Get(UiStrings.AccountSignOut))))return;
        foreach(var other in together)if(webWidgets.TryGetValue(other.Id,out var open))open.Finish();
        foreach(var closing in together.Prepend(page))CloseLargeTab(closing.Id,evenPlaying:true);
        var window=WebWindowFor(page);
        window.Announces=false;
        bool erased=await window.Erase(WebSession.All(page.Id));
        if(exiting)return;
        if(!erased){NotifyFailure(UiText.Get(UiStrings.AccountOutFailed,page.Title));return;}
        foreach(var closed in together.Prepend(page)){webWidgetSizes.Forget(closed.Id);Accounts.Forget(closed.Id);}
        RefreshServices();
    }

    static string AlsoInBrowser(string after)=>WebSession.SharedWithBrowser?after+" "+UiText.Get(UiStrings.AccountAskOutBrowser):after;

    internal static void OpenOutside(WebWidgetDescriptor page)
    {
        try{Launcher.Open(page.Url);}
        catch(Exception error) when(error is Win32Exception or IOException or InvalidOperationException){FailureLog.RecordTolerated(error,"web-account-outside");}
    }
}
