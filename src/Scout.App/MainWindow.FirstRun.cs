using System;
using System.Globalization;
using System.IO;
using Scout.Core;
namespace Scout;

/// <summary>The first time Scout opens: the wizard, the voice and the services, one after another. Every part can be
/// skipped, and what was left halfway goes on where it was.</summary>
public partial class MainWindow
{
    const int VoiceStep=2,ServicesStep=4;
    static string FirstRunMark=>Path.Combine(ScoutSettings.DataDirectory,"first-run");

    /// <summary>From Settings and the menu, from the beginning.</summary>
    internal void ShowMascotWizard()=>ShowMascotWizard(0);

    /// <summary>Goes on with a first time that was not finished.</summary>
    bool ResumeFirstRun()
    {
        if(ManualInitialization||App.SuppressAutomaticStartup||internalPageOpen||FirstRunStep() is not {} step)return false;
        ContinueFirstRun(step);
        return true;
    }

    void ContinueFirstRun(int step)
    {
        if(step>=ServicesStep)OfferServices();
        else ShowMascotWizard(step);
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
        try{return File.Exists(FirstRunMark)&&int.TryParse(File.ReadAllText(FirstRunMark),NumberStyles.None,CultureInfo.InvariantCulture,out int step)&&step<=ServicesStep?step:null;}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException){return null;}
    }

    /// <summary>Only the first time; opening the wizard again later leaves nothing pending.</summary>
    void RememberStep(int step){if(!settings.OnboardingCompleted)MarkFirstRun(step);}

    static void MarkFirstRun(int step)
    {
        try{Directory.CreateDirectory(ScoutSettings.DataDirectory);File.WriteAllText(FirstRunMark,step.ToString(CultureInfo.InvariantCulture));}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException){FailureLog.RecordTolerated(error,"first-run-mark");}
    }

    static void ForgetFirstRun()
    {
        try{File.Delete(FirstRunMark);}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException){FailureLog.RecordTolerated(error,"first-run-mark");}
    }
}
