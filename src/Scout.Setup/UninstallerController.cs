#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Scout.Setup;

/// <summary>Uninstall/repair panel in the installer's visual language. Three
/// choices: repair (verify files, re-register with Windows), uninstall keeping
/// personal data (the previous default), and uninstall erasing Scout's own data
/// folder after an explicit confirmation. The operations themselves are passed in
/// by WindowsUninstaller so the panel never decides what is safe to delete.</summary>
internal sealed class UninstallerController : IDisposable
{
    internal enum Choice { Repair, Uninstall, Erase }
    internal delegate Task<string> Operation(IProgress<(string Stage,double Fraction)> progress);

    readonly Window window;readonly bool english;readonly MascotMotion motion;
    readonly Operation repair;readonly Func<bool,Operation> uninstall;readonly Func<long?> measureData;
    enum Page { Choose, Working, Done }
    Page page=Page.Choose;bool running,finished;
    internal string Outcome {get;private set;}="Canceled";

    internal UninstallerController(Window window,bool english,string destination,Operation repair,Func<bool,Operation> uninstall,Func<long?> measureData)
    {
        this.window=window;this.english=english;this.repair=repair;this.uninstall=uninstall;this.measureData=measureData;
        motion=new(Get<ScaleTransform>("UninstallerBlink"),Get<TranslateTransform>("UninstallerGaze"),Get<RotateTransform>("UninstallerRotation"),Get<TranslateTransform>("UninstallerMove"));
        window.Title=Tr("Scout — Desinstalar","Scout — Uninstall");
        Text("UninstallerLabel","Desinstalador","Uninstaller");
        Text("ChoiceHeadline","¿Qué quieres hacer?","What would you like to do?");
        Get<TextBlock>("ChoiceLocation").Text=destination;Get<TextBlock>("ChoiceLocation").ToolTip=destination;
        Text("RepairTitle","Reparar Scout","Repair Scout");
        Text("RepairDetail","Comprueba los archivos y vuelve a registrar Scout en Windows.","Checks the files and registers Scout with Windows again.");
        Text("UninstallTitle","Desinstalar","Uninstall");
        Text("UninstallDetail","Quita la app. Tus índices, modelos y preferencias se conservan.","Removes the app. Your indexes, models and preferences are kept.");
        Text("EraseTitle","Desinstalar y borrar mis datos","Uninstall and erase my data");
        Text("EraseDetail","También borra índices, modelos y preferencias de Scout. Tus documentos no se tocan.","Also erases Scout's indexes, models and preferences. Your documents are not touched.");
        Text("EraseConfirmText","Entiendo que esto no se puede deshacer.","I understand this cannot be undone.");
        foreach(string name in new[]{"ChoiceRepair","ChoiceUninstall","ChoiceErase"})Get<RadioButton>(name).Checked+=(_,_)=>{motion.AttendChoice();Refresh();};
        Get<CheckBox>("EraseConfirm").Checked+=(_,_)=>Refresh();Get<CheckBox>("EraseConfirm").Unchecked+=(_,_)=>Refresh();
        Get<Button>("UninstallerClose").Click+=(_,_)=>window.Close();
        Get<Button>("SecondaryAction").Click+=(_,_)=>window.Close();
        Get<Button>("PrimaryAction").Click+=async(_,_)=>await Primary();
        window.Closing+=(_,e)=>{if(running)e.Cancel=true;};
        window.MouseLeftButtonDown+=(_,e)=>{if(e.ButtonState==MouseButtonState.Pressed&&e.OriginalSource is not (Button or RadioButton or CheckBox))try{window.DragMove();}catch(InvalidOperationException){}};
        window.Loaded+=(_,_)=>{motion.StartIdle();motion.Blink();_=MeasureDataAsync();};
        Show(Page.Choose);
    }
    string Tr(string es,string en)=>english?en:es;
    T Get<T>(string name) where T:DependencyObject=>(T)window.FindName(name);
    void Text(string name,string es,string en)=>Get<TextBlock>(name).Text=Tr(es,en);
    Choice Selected=>Get<RadioButton>("ChoiceRepair").IsChecked==true?Choice.Repair:Get<RadioButton>("ChoiceErase").IsChecked==true?Choice.Erase:Choice.Uninstall;

    async Task MeasureDataAsync()
    {
        long? bytes=await Task.Run(measureData);
        if(bytes is long size&&size>0)
            Get<TextBlock>("EraseDetail").Text=Tr("También borra índices, modelos y preferencias de Scout ({0}). Tus documentos no se tocan.","Also erases Scout's indexes, models and preferences ({0}). Your documents are not touched.").Replace("{0}",Format(size));
    }
    internal static string Format(long bytes)=>bytes>=1L<<30?(bytes/(double)(1L<<30)).ToString("F1",CultureInfo.CurrentCulture)+" GB":(bytes/(double)(1L<<20)).ToString("F0",CultureInfo.CurrentCulture)+" MB";

    void Refresh()
    {
        if(page!=Page.Choose)return;
        bool erase=Selected==Choice.Erase;var confirm=Get<CheckBox>("EraseConfirm");
        confirm.Visibility=erase?Visibility.Visible:Visibility.Collapsed;if(!erase)confirm.IsChecked=false;
        var primary=Get<Button>("PrimaryAction");
        primary.Content=Selected switch{Choice.Repair=>Tr("Reparar","Repair"),Choice.Erase=>Tr("Desinstalar y borrar","Uninstall and erase"),_=>Tr("Desinstalar","Uninstall")};
        primary.IsEnabled=!erase||confirm.IsChecked==true;
        primary.SetResourceReference(Control.BackgroundProperty,erase?"Danger":"Accent");
    }
    void Show(Page next)
    {
        page=next;
        Get<FrameworkElement>("ChoicePage").Visibility=next==Page.Choose?Visibility.Visible:Visibility.Collapsed;
        Get<FrameworkElement>("ProgressPage").Visibility=next==Page.Working?Visibility.Visible:Visibility.Collapsed;
        Get<FrameworkElement>("ResultPage").Visibility=next==Page.Done?Visibility.Visible:Visibility.Collapsed;
        var secondary=Get<Button>("SecondaryAction");var primary=Get<Button>("PrimaryAction");
        secondary.Visibility=next==Page.Choose?Visibility.Visible:Visibility.Collapsed;secondary.Content=Tr("Cancelar","Cancel");
        primary.Visibility=next==Page.Working?Visibility.Hidden:Visibility.Visible;
        if(next==Page.Choose)Refresh();
        if(next==Page.Done){primary.Content=Tr("Cerrar","Close");primary.IsEnabled=true;primary.SetResourceReference(Control.BackgroundProperty,"Accent");}
        var shown=next switch{Page.Working=>Get<FrameworkElement>("ProgressPage"),Page.Done=>Get<FrameworkElement>("ResultPage"),_=>Get<FrameworkElement>("ChoicePage")};
        if(SystemParameters.ClientAreaAnimation)shown.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(180)));
    }
    async Task Primary()
    {
        if(finished||page==Page.Done){window.Close();return;}
        if(running||page!=Page.Choose)return;
        var choice=Selected;running=true;motion.SetSearching(true);
        Get<TextBlock>("ProgressHeadline").Text=choice==Choice.Repair?Tr("Reparando Scout","Repairing Scout"):Tr("Desinstalando Scout","Uninstalling Scout");
        Get<TextBlock>("ProgressStage").Text=Tr("Preparando…","Preparing…");SetProgress(0);
        Show(Page.Working);
        var progress=new Progress<(string Stage,double Fraction)>(p=>{Get<TextBlock>("ProgressStage").Text=p.Stage;SetProgress(p.Fraction);motion.InstallProgress((int)(p.Fraction*100));});
        string headline,detail;
        try
        {
            detail=await (choice==Choice.Repair?repair:uninstall(choice==Choice.Erase))(progress);
            headline=choice==Choice.Repair?Tr("Reparación terminada","Repair finished"):Tr("Scout se desinstaló","Scout was uninstalled");
            Outcome="Completed";motion.Found();
        }
        catch(Exception error)
        {
            headline=choice==Choice.Repair?Tr("No se completó la reparación","Repair did not complete"):Tr("No se completó la desinstalación","Uninstall did not complete");
            detail=error.Message+"\n\n"+Tr("No se borró nada que no se pudiera verificar.","Nothing that could not be verified was deleted.");
            Outcome="NotCompleted";motion.PermissionAttention();
        }
        finally{running=false;motion.SetSearching(false);}
        finished=true;SetProgress(1);
        Get<TextBlock>("ResultHeadline").Text=headline;Get<TextBlock>("ResultDetail").Text=detail;
        Show(Page.Done);
    }
    void SetProgress(double fraction)
    {
        double track=Get<Border>("ProgressTrack").ActualWidth;if(track<=0)return;
        var fill=Get<Border>("ProgressFill");double target=track*Math.Clamp(fraction,0,1);
        if(!SystemParameters.ClientAreaAnimation){fill.BeginAnimation(FrameworkElement.WidthProperty,null);fill.Width=target;}
        else fill.BeginAnimation(FrameworkElement.WidthProperty,new DoubleAnimation(fill.ActualWidth,Math.Max(fill.ActualWidth,target),TimeSpan.FromMilliseconds(360)){EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut}});
        Get<TextBlock>("ProgressPercent").Text=((int)Math.Round(Math.Clamp(fraction,0,1)*100)).ToString(CultureInfo.CurrentCulture)+"%";
    }
    public void Dispose()=>motion.Dispose();
}
