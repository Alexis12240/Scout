using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Scout;
using Scout.Core;
using Scout.Glass;
internal static partial class Program
{
    /// <summary>The first time in the real window: the wizard, the voice, the last step and the services, and going on
    /// after closing it halfway.</summary>
    static async Task RunFirstRunChecks(MainWindow window)
    {
        if(!window.IsVisible)Call(window,"ShowScout");
        var settings=(ScoutSettings)Get(window,"settings")!;var host=(Border)Get(window,"InternalPageHost")!;
        string mark=Path.Combine(ScoutSettings.DataDirectory,"first-run");
        object? Page()=>(bool)Get(window,"internalPageOpen")!?((ScrollViewer)((DockPanel)host.Child).Children[0]).Content:null;
        string Marked()=>File.Exists(mark)?File.ReadAllText(mark):"";
        async Task Press(FrameworkElement page,string name){((Button)page.FindName(name)).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));await Task.Delay(100);}
        void Raise(object page,string name,params object[] said)=>((Delegate)page.GetType().GetField(name,BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(page)!).DynamicInvoke(said);
        MascotWizardView Wizard()=>Page() as MascotWizardView??throw new InvalidOperationException("The wizard is not open: "+Page());
        void Continue()=>Call(window,"ShowMascotWizard",(int)Call(window,"FirstRunStep")!);

        settings.OnboardingCompleted=false;settings.WakeWordProfileJson="";
        window.ShowMascotWizard();
        Check(Wizard().CurrentStep==0&&Marked()=="0","first run: it starts at the first step and remembers it");
        await Press(Wizard(),"NextButton");await Press(Wizard(),"NextButton");
        Check(Wizard().CurrentStep==2&&Marked()=="2","first run: it remembers each step");

        await Press(Wizard(),"EnrollVoiceButton");Check(Page() is VoiceEnrollmentView,"first run: the voice opens from its step");
        Call(window,"BackInternalPage");Check(Wizard().CurrentStep==2,"first run: going back from the voice returns to its step");
        await Press(Wizard(),"EnrollVoiceButton");await Press((VoiceEnrollmentView)Page()!,"CancelButton");
        Check(Wizard().CurrentStep==2&&settings.WakeWordProfileJson=="","first run: cancelling the voice returns to its step");
        await Press(Wizard(),"EnrollVoiceButton");
        var vector=new float[VoiceWakeProfile.DefaultFeatureLength];vector[0]=1;
        var samples=Enumerable.Range(0,3).Select(_=>new VoiceEnrollmentSample(vector,20,0.1f,DateTimeOffset.UtcNow)).ToArray();
        Raise(Page()!,"EnrollmentCompleted",new VoiceWakeProfile("prueba","Hey Scout",VoiceWakeProfile.DefaultTimeSlots,VoiceWakeProfile.DefaultMelBands,vector,1,samples,DateTimeOffset.UtcNow));
        await Task.Delay(100);
        Check(Wizard().CurrentStep==3&&Marked()=="3"&&settings.WakeWordProfileJson.Length>0,"first run: with the voice saved it goes on to the last step");
        Check(ScoutSettings.Load().WakeWordProfileJson==settings.WakeWordProfileJson,"first run: the voice is kept in the settings of the user");

        Call(window,"CloseInternalPage",true);Check(Page() is null&&Marked()=="3","first run: closed halfway, it is still pending");
        Continue();Check(Wizard().CurrentStep==3,"first run: it goes on where it was");
        Check(((ContentControl)Wizard().FindName("Step4Panel")).Content is ServicesList,"first run: the last step has the services");
        await Press(Wizard(),"NextButton");
        Check(Page() is null&&settings.OnboardingCompleted&&Marked()==""&&Call(window,"FirstRunStep") is null,"first run: finishing ends it, without signing in to anything");
        window.ShowMascotWizard();Check(Wizard().CurrentStep==0&&Marked()=="","first run: opening the wizard again leaves nothing pending");
        await Press(Wizard(),"SkipButton");Check(Page() is null&&Marked()=="","first run: skipping closes it");

        settings.OnboardingCompleted=false;window.ShowMascotWizard();await Press(Wizard(),"NextButton");await Press(Wizard(),"SkipButton");
        Check(Page() is null&&Marked()==""&&settings.OnboardingCompleted,"first run: skipped the first time, it does not come back");
        File.WriteAllText(mark,"9");Check(Call(window,"FirstRunStep") is null,"first run: a damaged mark is ignored");File.Delete(mark);

        // After an update: once for each version, whatever way it is closed, and the wizard does not come with it.
        string version=(string)typeof(MainWindow).GetMethod("CurrentAppVersion",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,null)!;
        void OpenAgain(){Set(window,"interactiveWelcomeChecked",false);Call(window,"HandleFirstInteractiveOpen");}
        UpdateGreeting Hello()=>Page() as UpdateGreeting??throw new InvalidOperationException("The greeting is not open: "+Page());
        settings.OnboardingCompleted=true;settings.LastSeenVersion="0.13.55";OpenAgain();
        Check(Hello().Title.Text.Length>0&&settings.LastSeenVersion=="0.13.55","update: the greeting comes by itself the first time it opens");
        Hello().Everything.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));await Task.Delay(100);Check(Page() is WhatsNewView,"update: everything new opens from the greeting");
        Call(window,"BackInternalPage");Hello().Start.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));await Task.Delay(100);
        Check(Page() is null&&settings.LastSeenVersion==version&&ScoutSettings.Load().LastSeenVersion==version,"update: it is remembered");
        OpenAgain();Check(Page() is null,"update: the same version does not greet twice");
        settings.LastSeenVersion="0.13.55";OpenAgain();Hello();Call(window,"CloseInternalPage",true);OpenAgain();
        Check(Page() is null,"update: closing it any other way counts too");
        // The trial downloads of a version share its number: another one greets once too.
        string greeted=Path.Combine(ScoutSettings.DataDirectory,"greeted-build");string build=File.ReadAllText(greeted);
        Check(build.Length>0,"update: it knows which build it is");
        File.WriteAllText(greeted,"another");OpenAgain();Hello();Call(window,"CloseInternalPage",true);
        Check(File.ReadAllText(greeted)==build,"update: another download of the same version greets, and is remembered");
        OpenAgain();Check(Page() is null,"update: the same download does not greet twice");
        File.Delete(greeted);OpenAgain();Hello();Call(window,"CloseInternalPage",true);
        File.WriteAllText(greeted,"another");File.WriteAllText(mark,"1");OpenAgain();
        Check(Page() is not UpdateGreeting,"update: a first time left halfway goes before the greeting of a download");
        if(Page() is not null)Call(window,"CloseInternalPage",true);File.Delete(mark);
        // Someone who comes from before the wizard existed gets the whole tour, once.
        settings.OnboardingCompleted=false;settings.LastSeenVersion="";OpenAgain();
        Check(App.SuppressAutomaticStartup?Page() is null:Wizard().CurrentStep==0,"update: from a version without a wizard, the tour");
        Check(settings.LastSeenVersion==version&&File.ReadAllText(greeted)==build,"update: and the greeting of this version is not left for later");
        if(Page() is not null)await Press(Wizard(),"SkipButton");
        settings.OnboardingCompleted=true;settings.WakeWordEnabled=false;settings.WakeWordProfileJson="";settings.Save();window.Hide();
    }
}
