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
using Scout.Core;

namespace Scout.Setup;

/// <summary>Uninstall/repair panel in the installer's visual language. Three
/// choices: repair (verify files, re-register with Windows), uninstall keeping
/// personal data (the previous default), and uninstall erasing Scout's own data
/// folder after an explicit confirmation. The operations themselves are passed in
/// by WindowsUninstaller so the panel never decides what is safe to delete.</summary>
internal sealed class UninstallerController : IDisposable
{
    internal enum Choice { Repair, Uninstall, Erase }
    /// <summary>What to tell the person. Not complete means it ended, but something still needs them.</summary>
    internal sealed record Result(string Detail,bool Complete=true);
    internal delegate Task<Result> Operation(IProgress<(string Stage,double Fraction)> progress);

    readonly Window window;readonly bool english;readonly MascotMotion motion;
    readonly Operation repair;readonly Func<bool,Operation> uninstall;readonly Func<long?> measureData;
    readonly SetupPalette palette;readonly GlowRing ring=new(){Radius=86,Stroke=12};
    enum Page { Choose, Working, Done }
    Page page=Page.Choose;bool running,finished;ScoutAccessibility? accessibility;
    internal string Outcome {get;private set;}="Canceled";

    internal UninstallerController(Window window,bool english,string destination,Operation repair,Func<bool,Operation> uninstall,Func<long?> measureData,string color=SetupPalette.Default)
    {
        this.window=window;this.english=english;this.repair=repair;this.uninstall=uninstall;this.measureData=measureData;
        palette=new(window.Resources);palette.Choose(color,false);
        ring.SetResourceReference(GlowRing.ColorBrushProperty,"Accent");Get<Border>("ProgressRingHost").Child=ring;
        SystemParameters.StaticPropertyChanged+=ContrastChanged;
        WindowAppearance.AttachFrame(window);ScrollFade.Attach(window);
        motion=new(Get<ScaleTransform>("UninstallerBlink"),Get<TranslateTransform>("UninstallerGaze"),Get<RotateTransform>("UninstallerRotation"),Get<TranslateTransform>("UninstallerMove"));
        window.Title=Tr(UiStrings.SetupUninstallerWindowTitle);
        Get<Button>("UninstallerClose").ToolTip=Tr(UiStrings.SetupClose);
        System.Windows.Automation.AutomationProperties.SetName(Get<Button>("UninstallerClose"),Tr(UiStrings.SetupClose));
        Text("UninstallerLabel",UiStrings.SetupUninstallerLabel);
        Text("ChoiceHeadline",UiStrings.SetupUninstallerHeadline);
        Get<TextBlock>("ChoiceLocation").Text=destination;Get<TextBlock>("ChoiceLocation").ToolTip=destination;
        Text("RepairTitle",UiStrings.SetupRepairTitle);
        Text("RepairDetail",UiStrings.SetupRepairDetail);
        Text("UninstallTitle",UiStrings.SetupUninstallTitle);
        Text("UninstallDetail",UiStrings.SetupUninstallDetail);
        Text("EraseTitle",UiStrings.SetupEraseTitle);
        Text("EraseDetail",UiStrings.SetupEraseDetail);
        Text("EraseConfirmText",UiStrings.SetupEraseConfirm);
        foreach(string name in new[]{"ChoiceRepair","ChoiceUninstall","ChoiceErase"})Get<RadioButton>(name).Checked+=(_,_)=>{motion.AttendChoice();Refresh();};
        Get<CheckBox>("EraseConfirm").Checked+=(_,_)=>Refresh();Get<CheckBox>("EraseConfirm").Unchecked+=(_,_)=>Refresh();
        Get<Button>("UninstallerClose").Click+=(_,_)=>window.Close();
        Get<Button>("SecondaryAction").Click+=(_,_)=>window.Close();
        Get<Button>("PrimaryAction").Click+=async(_,_)=>await Primary();
        window.Closing+=(_,e)=>{if(running)e.Cancel=true;};
        window.MouseLeftButtonDown+=(_,e)=>{if(e.ButtonState==MouseButtonState.Pressed&&e.OriginalSource is not (Button or RadioButton or CheckBox))try{window.DragMove();}catch(InvalidOperationException){}};
        ApplyTextScale(ScoutAccessibility.ReadWindowsTextScale());
        window.Loaded+=(_,_)=>{motion.StartIdle();motion.Blink();_=MeasureDataAsync();};
        Show(Page.Choose);
    }
    /// <summary>The text size chosen in Windows. The window has a fixed size, so it grows with its text as far as the screen allows.</summary>
    internal void ApplyTextScale(double scale)
    {
        accessibility??=new(window);
        if(!accessibility.Apply(scale))return;
        window.Width=Math.Min(780*(1+(scale-1)*0.45),Math.Max(780,SystemParameters.WorkArea.Width-40));
        window.Height=Math.Min(500*(1+(scale-1)*0.45),Math.Max(500,SystemParameters.WorkArea.Height-40));
    }
    string Tr(UiString text,params object[] args)=>ScoutLocalization.Get(text,english?"en-US":"es-MX",args);
    T Get<T>(string name) where T:DependencyObject=>(T)window.FindName(name);
    void Text(string name,UiString text,params object[] args)=>Get<TextBlock>(name).Text=Tr(text,args);
    Choice Selected=>Get<RadioButton>("ChoiceRepair").IsChecked==true?Choice.Repair:Get<RadioButton>("ChoiceErase").IsChecked==true?Choice.Erase:Choice.Uninstall;

    async Task MeasureDataAsync()
    {
        long? bytes=await Task.Run(measureData);
        if(bytes is long size&&size>0)
            Get<TextBlock>("EraseDetail").Text=Tr(UiStrings.SetupEraseDetailWithSize,Format(size));
    }
    internal static string Format(long bytes)=>bytes>=1L<<30?(bytes/(double)(1L<<30)).ToString("F1",CultureInfo.CurrentCulture)+" GB":(bytes/(double)(1L<<20)).ToString("F0",CultureInfo.CurrentCulture)+" MB";

    void Refresh()
    {
        if(page!=Page.Choose)return;
        bool erase=Selected==Choice.Erase;var confirm=Get<CheckBox>("EraseConfirm");
        confirm.Visibility=erase?Visibility.Visible:Visibility.Collapsed;if(!erase)confirm.IsChecked=false;
        var primary=Get<Button>("PrimaryAction");
        string label=Selected switch{Choice.Repair=>Tr(UiStrings.SetupRepairButton),Choice.Erase=>Tr(UiStrings.SetupEraseButton),_=>Tr(UiStrings.SetupUninstallTitle)};
        primary.Content=erase?WithTrash(primary,label):label;
        System.Windows.Automation.AutomationProperties.SetName(primary,label);
        primary.IsEnabled=!erase||confirm.IsChecked==true;
        // What removes something is never the recommended button, and Enter does not trigger it.
        Dress(primary,Selected switch{Choice.Repair=>"Primary",Choice.Erase=>"Danger",_=>"Secondary"});
        palette.Light(!erase,window.IsLoaded);
    }
    object WithTrash(Button button,string label)
    {
        var icon=new System.Windows.Shapes.Path{Data=(Geometry)window.FindResource("TrashGeometry"),Width=14,Height=16,Stretch=Stretch.Uniform,Margin=new Thickness(0,0,8,0),VerticalAlignment=VerticalAlignment.Center};
        icon.SetBinding(System.Windows.Shapes.Shape.FillProperty,new System.Windows.Data.Binding(nameof(Button.Foreground)){Source=button});
        var row=new StackPanel{Orientation=Orientation.Horizontal};
        row.Children.Add(icon);row.Children.Add(new TextBlock{Text=label,VerticalAlignment=VerticalAlignment.Center});
        return row;
    }
    void Dress(Button button,string style)
    {
        button.Style=(Style)window.FindResource(style);button.IsDefault=style=="Primary";
    }
    void Show(Page next)
    {
        page=next;
        Get<FrameworkElement>("ChoicePage").Visibility=next==Page.Choose?Visibility.Visible:Visibility.Collapsed;
        Get<FrameworkElement>("ProgressPage").Visibility=next==Page.Working?Visibility.Visible:Visibility.Collapsed;
        Get<FrameworkElement>("ResultPage").Visibility=next==Page.Done?Visibility.Visible:Visibility.Collapsed;
        var secondary=Get<Button>("SecondaryAction");var primary=Get<Button>("PrimaryAction");
        secondary.Visibility=next==Page.Choose?Visibility.Visible:Visibility.Collapsed;secondary.Content=Tr(UiStrings.Cancel);
        primary.Visibility=next==Page.Working?Visibility.Hidden:Visibility.Visible;
        if(next==Page.Choose)Refresh();
        if(next==Page.Done){primary.Content=Tr(UiStrings.SetupClose);System.Windows.Automation.AutomationProperties.SetName(primary,Tr(UiStrings.SetupClose));primary.IsEnabled=true;Dress(primary,"Primary");primary.IsCancel=true;if(window.IsLoaded){window.UpdateLayout();primary.Focus();}}
        bool move=SystemParameters.ClientAreaAnimation&&window.IsLoaded;
        PlaceMascot(next==Page.Working,move);
        var shown=next switch{Page.Working=>Get<FrameworkElement>("ProgressPage"),Page.Done=>Get<FrameworkElement>("ResultPage"),_=>Get<FrameworkElement>("ChoicePage")};
        if(move)shown.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(180)));
    }
    /// <summary>From 196 at (130, 260) to 110 at (189, 262), inside the ring.</summary>
    void PlaceMascot(bool inRing,bool move)
    {
        void Go(IAnimatable target,DependencyProperty property,double to,double wait,double time)
        {
            var owner=(DependencyObject)target;double from=(double)owner.GetValue(property);
            owner.SetValue(property,to);
            if(!move||Math.Abs(from-to)<0.0001){target.BeginAnimation(property,null);return;}
            var frames=new DoubleAnimationUsingKeyFrames{FillBehavior=FillBehavior.Stop};
            frames.KeyFrames.Add(new DiscreteDoubleKeyFrame(from,TimeSpan.Zero));frames.KeyFrames.Add(new DiscreteDoubleKeyFrame(from,TimeSpan.FromMilliseconds(wait)));
            frames.KeyFrames.Add(new EasingDoubleKeyFrame(to,TimeSpan.FromMilliseconds(wait+time),new CubicEase{EasingMode=EasingMode.EaseInOut}));
            target.BeginAnimation(property,frames);
        }
        var scale=Get<ScaleTransform>("AreaScale");var place=Get<TranslateTransform>("AreaMove");double size=inRing?110.0/196:1;
        Go(scale,ScaleTransform.ScaleXProperty,size,0,420);Go(scale,ScaleTransform.ScaleYProperty,size,0,420);
        Go(place,TranslateTransform.XProperty,inRing?59:0,0,420);Go(place,TranslateTransform.YProperty,inRing?2:0,0,420);
        double after=inRing?260:0,during=inRing?180:160;
        Go(Get<UIElement>("ProgressRingHost"),UIElement.OpacityProperty,inRing?1:0,after,during);
        Go(Get<UIElement>("RingPool"),UIElement.OpacityProperty,inRing?0.20:0,after,during);
        Go(Get<UIElement>("MascotPool"),UIElement.OpacityProperty,inRing?0:0.26,after,during);
    }
    void ContrastChanged(object? sender,System.ComponentModel.PropertyChangedEventArgs args)
    {
        if(args.PropertyName=="HighContrast"&&ScoutTheme.RefreshFromWindows())palette.Refresh();
    }
    async Task Primary()
    {
        if(finished||page==Page.Done){window.Close();return;}
        if(running||page!=Page.Choose)return;
        var choice=Selected;running=true;motion.SetSearching(true);
        Get<TextBlock>("ProgressHeadline").Text=choice==Choice.Repair?Tr(UiStrings.SetupRepairingHeadline):Tr(UiStrings.SetupUninstallingHeadline);
        Get<TextBlock>("ProgressStage").Text=Tr(UiStrings.SetupUninstallerPreparing);ShowUnmeasured();
        Show(Page.Working);
        var progress=new Progress<(string Stage,double Fraction)>(p=>{if(!running)return;Get<TextBlock>("ProgressStage").Text=p.Stage;
            // Uninstalling only reports three jumps; checking files and erasing data are measured.
            if(choice==Choice.Repair||choice==Choice.Erase&&p.Fraction>=0.7)SetProgress(p.Fraction);motion.InstallProgress((int)(p.Fraction*100));});
        string headline,detail,note="";bool failed=false,complete=true;
        try
        {
            var result=await (choice==Choice.Repair?repair:uninstall(choice==Choice.Erase))(progress);
            detail=result.Detail;complete=result.Complete;
            headline=choice==Choice.Repair?Tr(complete?UiStrings.SetupRepairFinished:UiStrings.SetupRepairDamaged):Tr(UiStrings.SetupUninstalledFinished);
            Outcome="Completed";motion.Found();
            if(!ring.Turning){SetProgress(1);await Task.Delay(SystemParameters.ClientAreaAnimation?280+450:450);}
        }
        catch(Exception error)
        {
            headline=choice==Choice.Repair?Tr(UiStrings.SetupRepairFailed):Tr(UiStrings.SetupUninstallFailed);
            detail=error.Message;note=Tr(UiStrings.SetupNothingUnverifiedDeleted);failed=true;
            Outcome="NotCompleted";motion.PermissionAttention();
        }
        finally{running=false;motion.SetSearching(false);}
        finished=true;palette.Light(!failed,true);
        var icon=Get<System.Windows.Shapes.Path>("ResultIcon");icon.Visibility=failed||!complete?Visibility.Visible:Visibility.Collapsed;
        icon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty,failed?"ErrorIcon":"WarningIcon");
        Get<TextBlock>("ResultNote").Text=note;Get<TextBlock>("ResultNote").Visibility=failed?Visibility.Visible:Visibility.Collapsed;
        Get<TextBlock>("ResultHeadline").Text=headline;Get<TextBlock>("ResultDetail").Text=detail;
        Show(Page.Done);
    }
    void SetProgress(double fraction)
    {
        fraction=Math.Clamp(fraction,0,1);
        ring.Show(fraction,SystemParameters.ClientAreaAnimation);
        Get<TextBlock>("ProgressPercent").Visibility=Visibility.Visible;
        Get<TextBlock>("ProgressPercent").Text=((int)Math.Round(fraction*100)).ToString(CultureInfo.CurrentCulture)+(english?"%":"\u00A0%");
    }
    void ShowUnmeasured()
    {
        ring.Turn(SystemParameters.ClientAreaAnimation);Get<TextBlock>("ProgressPercent").Visibility=Visibility.Collapsed;
    }
    public void Dispose(){SystemParameters.StaticPropertyChanged-=ContrastChanged;motion.Dispose();}
}
