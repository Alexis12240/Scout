using Scout.Core;
namespace Scout;

public partial class MainWindow
{
    /// <summary>Every way out of Scout goes through here, so it asks the same from the tray, the menu and the results.</summary>
    void AskToExit()
    {
        if(!IsVisible)ShowScout();
        if(ConfirmDialog.Ask(this,new Question(UiText.Get(UiStrings.QuitScout),UiText.Get(UiStrings.AskQuitAfter),UiText.Get(UiStrings.AskQuit))))ExitScout();
    }

    void AskToForgetLearning()
    {
        if(ConfirmDialog.Ask(this,new Question(UiText.Get(UiStrings.AskForgetLearning),UiText.Get(UiStrings.AskForgetLearningAfter),UiText.Get(UiStrings.SettingsForget),Destroys:true)))
            ForgetQueryPreferencesAsync().Observe("forget-query-preferences");
    }
}
