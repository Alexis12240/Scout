using System;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Scout.Core;
using Scout.Glass;
namespace Scout;

/// <summary>The first time Scout opens: the wizard, with the voice and the services in it. Everything can be skipped, and
/// what was left halfway goes on where it was. After an update, a short greeting, once for each version.</summary>
public partial class MainWindow
{
    const int VoiceStep=2,LastStep=3;
    static string FirstRunMark=>Path.Combine(ScoutSettings.DataDirectory,"first-run");

    /// <summary>From Settings and the menu, from the beginning.</summary>
    internal void ShowMascotWizard()=>ShowMascotWizard(0);

    /// <summary>Goes on with a first time that was not finished.</summary>
    bool ResumeFirstRun()
    {
        if(ManualInitialization||App.SuppressAutomaticStartup||internalPageOpen||FirstRunStep() is not {} step)return false;
        ShowMascotWizard(step);
        return true;
    }

    /// <summary>Records the voice and comes back to the wizard: to the next step with the voice saved, or to the same one
    /// if the user went back.</summary>
    void EnrollFromWizard()
    {
        ShowVoiceEnrollment();
        if(activeVoiceEnrollmentView is not {} view)return;
        internalPageBack=()=>{CloseInternalPage(false);ShowMascotWizard(VoiceStep);return true;};
        // The page is still open if the voice could not be saved; then it stays there, with its message.
        view.EnrollmentCompleted+=_=>{if(!internalPageOpen)ShowMascotWizard(VoiceStep+1);};
        view.Cancelled+=()=>ShowMascotWizard(VoiceStep);
    }

    int? FirstRunStep()
    {
        try{return File.Exists(FirstRunMark)&&int.TryParse(File.ReadAllText(FirstRunMark),NumberStyles.None,CultureInfo.InvariantCulture,out int step)&&step<=LastStep?step:null;}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException){return null;}
    }

    /// <summary>Only the first time; opening the wizard again later leaves nothing pending.</summary>
    void RememberStep(int step)
    {
        if(settings.OnboardingCompleted)return;
        try{Directory.CreateDirectory(ScoutSettings.DataDirectory);File.WriteAllText(FirstRunMark,step.ToString(CultureInfo.InvariantCulture));}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException){FailureLog.RecordTolerated(error,"first-run-mark");}
    }

    static void ForgetFirstRun()
    {
        try{File.Delete(FirstRunMark);}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException){FailureLog.RecordTolerated(error,"first-run-mark");}
    }

    /// <summary>The greeting after an update. It asks for nothing that was already set up.</summary>
    internal void ShowWhatsNew()
    {
        if(exiting)return;
        string version=CurrentAppVersion();
        var view=new UpdateGreeting(version,settings.UILanguage);
        view.SetMascotColor(settings.BrandColor);
        view.Started+=()=>CloseInternalPage();
        view.EverythingWanted+=ShowEverythingNew;
        ShowInternalPage(UiText.Get(UiStrings.WhatsNewTitle),PageCard.Page(view),()=>MarkVersionSeen(version));
    }

    /// <summary>The whole list of what changed; going back returns to the greeting.</summary>
    void ShowEverythingNew()
    {
        if(exiting)return;
        string version=CurrentAppVersion();
        var view=new WhatsNewView();
        view.LoadForVersion(string.IsNullOrEmpty(version)?ReleaseNotesCatalog.CurrentBuiltInVersion:version,null,settings.UILanguage);
        view.SetMascotColor(settings.BrandColor);
        view.Dismissed+=()=>CloseInternalPage();
        ShowInternalPage(UiText.Get(UiStrings.WhatsNewTitle),PageCard.Page(view));
        internalPageBack=()=>{CloseInternalPage(false);ShowWhatsNew();return true;};
    }

    static string GreetedBuild=>Path.Combine(ScoutSettings.DataDirectory,"greeted-build");

    /// <summary>The exact build, which tells apart two downloads of the same version; empty when it was built without it.</summary>
    static string CurrentBuild()
    {
        string info=System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(typeof(MainWindow).Assembly)?.InformationalVersion??"";
        int plus=info.IndexOf('+');
        return plus<0?"":info[(plus+1)..].Trim();
    }

    /// <summary>The trial downloads of a version share its number: each one greets once too. A first time left halfway goes
    /// before.</summary>
    bool AnotherBuildOf(string version)
    {
        if(!string.Equals(settings.LastSeenVersion,version,StringComparison.OrdinalIgnoreCase)||FirstRunStep() is not null)return false;
        string build=CurrentBuild();
        try{return build.Length>0&&(!File.Exists(GreetedBuild)||File.ReadAllText(GreetedBuild).Trim()!=build);}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException){return false;}
    }

    static void RememberBuild()
    {
        try{Directory.CreateDirectory(ScoutSettings.DataDirectory);File.WriteAllText(GreetedBuild,CurrentBuild());}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException){FailureLog.RecordTolerated(error,"greeted-build");}
    }

    void MarkVersionSeen(string version)
    {
        RememberBuild();
        if(string.IsNullOrEmpty(version)||string.Equals(settings.LastSeenVersion,version,StringComparison.OrdinalIgnoreCase))return;
        settings.LastSeenVersion=version;
        try{settings.Save();}
        catch(Exception error){FailureLog.RecordTolerated(error,"whatsnew-save");}
    }
}
