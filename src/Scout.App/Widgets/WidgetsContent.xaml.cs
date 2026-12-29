using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Scout.Core;
namespace Scout;

/// <summary>A page with something new, and how much.</summary>
internal sealed record PageNews(WebWidgetDescriptor Page,string Text);

/// <summary>What is inside the widgets window. A section only shows when it has something to say; the row of shortcuts is
/// always there. It draws what it is given and knows nothing about where it comes from.</summary>
public partial class WidgetsContent : UserControl
{
    const double UnknownShare=0.25,TurnSeconds=1.6;
    static readonly TimeSpan CopiedFor=TimeSpan.FromSeconds(1.6),CopiedNoticeTime=TimeSpan.FromSeconds(6);
    static readonly TimeSpan[] TimerTimes=[TimeSpan.FromMinutes(5),TimeSpan.FromMinutes(10),TimeSpan.FromMinutes(25),TimeSpan.FromHours(1)];
    bool turning,ringShown;

    internal event Action<ScoutTask>? TaskAction;
    internal event Action<ReadingItem>? ReadingOpened;
    internal event Action<WebWidgetDescriptor>? WebOpened;
    internal event Action? AddRequested,CloseRequested;
    /// <summary>Copies the text again and says whether it could.</summary>
    internal Func<string,System.Threading.Tasks.Task<bool>>? CopyAgain;
    internal event Action? CopiedCleared,CopiedTurnedOn;
    internal event Action<string>? CopiedRemoved;
    internal event Action? CalendarRequested;
    internal event Action<Appointment>? AppointmentOpened,AppointmentPostponed;
    internal event Action<TimeSpan>? TimerStartRequested;
    internal event Action? TimerPauseRequested,TimerRestartRequested,TimerRemoveRequested;

    internal ScoutTask? Task{get;private set;}
    internal ReadingItem? Reading{get;private set;}
    Appointment? appointment;

    static bool English=>UiText.Language.StartsWith("en",StringComparison.OrdinalIgnoreCase);

    public WidgetsContent()
    {
        InitializeComponent();
        Heading.Text="Widgets";
        PrepareArranging();PrepareCopiedNotice();
        AutomationProperties.SetName(CloseButton,English?"Close the widgets":"Cerrar los widgets");
        CloseButton.ToolTip=English?"Close (Esc)":"Cerrar (Esc)";
        TaskLabel.Text=English?"What Scout is doing":"Lo que Scout está haciendo";
        TimerLabel.Text=English?"Timer":"Temporizador";
        AutomationProperties.SetName(TimerRestart,English?"Start the timer again":"Volver a empezar el temporizador");
        TimerRestart.ToolTip=English?"Start again":"Volver a empezar";
        AutomationProperties.SetName(TimerRemove,English?"Remove the timer":"Quitar el temporizador");
        TimerRemove.ToolTip=English?"Remove":"Quitar";
        TimerHint.Text=English?"Or type “25 min study” in the bar":"O escribe «25 min estudio» en la barra";
        foreach(var time in TimerTimes)
        {
            var choice=new Button{Style=(Style)FindResource("SecondaryButton"),Content=OwnWidgets.Span(time),Margin=new Thickness(3,0,3,0),Padding=new Thickness(0),MinWidth=0};
            AutomationProperties.SetName(choice,TimerWords.Offer(time,English));
            choice.Click+=(_,_)=>TimerStartRequested?.Invoke(time);
            TimerChoices.Children.Add(choice);
        }
        ReadingLabel.Text=English?"Keep reading":"Seguir leyendo";
        ReadingHint.Text=English?"The PDF you leave halfway shows here.":"Aquí sale el PDF que dejes a medias.";
        MachineLabel.Text=English?"This computer":"Estado del equipo";
        OpenLabel.Text=English?"Open":"Abrir";
        BatteryName.Text=English?"Battery":"Batería";
        NewsLabel.Text=English?"What is new":"Novedades";
        NotesLabel.Text=English?"Reminders and notes":"Recordatorios y notas";
        CopiedLabel.Text=English?"Last things you copied":"Lo último que copiaste";
        CopiedClear.Content=English?"Clear":"Vaciar";
        AutomationProperties.SetName(CopiedClear,English?"Clear what you copied":"Vaciar lo que copiaste");
        CopiedTurnOn.Content=English?"Turn on":"Encender";
        AutomationProperties.SetName(CopiedTurnOn,English?"Turn on the last things you copied":"Encender lo último que copiaste");
        AgendaLabel.Text=English?"Your next appointment":"Tu siguiente cita";
        AgendaPostpone.Content=English?"Postpone":"Posponer";
        AgendaConnect.Content=English?"Connect":"Conectar";
        AutomationProperties.SetName(AgendaConnect,English?"Connect your calendar":"Conectar tu calendario");
        NewsSection.Visibility=AgendaSection.Visibility=CopiedSection.Visibility=NotesSection.Visibility=TaskSection.Visibility=TimerSection.Visibility=ReadingSection.Visibility=MachineSection.Visibility=Visibility.Collapsed;
        Unloaded+=(_,_)=>Turn(false);
    }

    internal void ShowNews(IReadOnlyList<PageNews> news,Func<WebWidgetDescriptor,BitmapSource?> pageIcon)
    {
        NewsSection.Visibility=news.Count>0?Visibility.Visible:Visibility.Collapsed;
        NewsRows.Children.Clear();
        foreach(var (page,text) in news)
        {
            FrameworkElement icon;
            if(pageIcon(page) is {} own)
            {
                icon=new Image{Source=own,Width=24,Height=24};
                RenderOptions.SetBitmapScalingMode(icon,BitmapScalingMode.HighQuality);
            }
            else
            {
                var drawing=new System.Windows.Shapes.Path{Data=(Geometry)Resources[page.IconKey=="calendar"?"CalendarGlyph":"ChatGlyph"],Width=22,Height=22,Stretch=Stretch.Uniform};
                drawing.SetResourceReference(System.Windows.Shapes.Shape.FillProperty,"Ink");
                icon=drawing;
            }
            var words=new StackPanel{Margin=new Thickness(14,0,0,0),Children={new TextBlock{Text=page.Title,Style=(Style)Resources["CardTitle"]},new TextBlock{Text=text,Style=(Style)Resources["CardText"]}}};
            var row=new DockPanel{Children={icon,words}};
            var button=new Button{Style=(Style)Resources["CardButton"],Content=row,Margin=new Thickness(0,NewsRows.Children.Count>0?8:0,0,0)};
            AutomationProperties.SetName(button,page.Title+", "+text);
            button.Click+=(_,_)=>WebOpened?.Invoke(page);
            NewsRows.Children.Add(button);
        }
    }

    internal void HideAgenda(){appointment=null;AgendaSection.Visibility=Visibility.Collapsed;}

    internal void AskForCalendar(string text)
    {
        appointment=null;
        AgendaSection.Visibility=AgendaAsk.Visibility=Visibility.Visible;AgendaCard.Visibility=Visibility.Collapsed;
        AgendaAskText.Text=text;AgendaConnect.Visibility=Visibility.Visible;
    }

    /// <summary>Connected, with nothing coming: it says so, and there is nothing to connect.</summary>
    internal void ShowFreeAgenda(string text){AskForCalendar(text);AgendaConnect.Visibility=Visibility.Collapsed;}

    internal void ShowAgenda(Appointment one,DateTimeOffset now,string note,bool postpone)
    {
        appointment=one;
        AgendaSection.Visibility=AgendaCard.Visibility=Visibility.Visible;AgendaAsk.Visibility=Visibility.Collapsed;
        string title=AgendaWords.Title(one,English),action=AgendaWords.Action(one,English);
        AgendaTitle.Text=title;
        AgendaDetail.Text=AgendaWords.Detail(one,now,CultureInfo.GetCultureInfo(UiText.Language));
        AgendaNote.Text=note;AgendaNote.Visibility=note.Length>0?Visibility.Visible:Visibility.Collapsed;
        AgendaOpen.Content=action;AgendaOpen.Visibility=action.Length>0?Visibility.Visible:Visibility.Collapsed;
        AgendaPostpone.Visibility=postpone?Visibility.Visible:Visibility.Collapsed;
        AgendaPostpone.ToolTip=English?"Tells you 5 minutes later. The appointment does not change.":"Te avisa 5 minutos después. La cita no cambia.";
        AgendaActions.Visibility=action.Length>0||postpone?Visibility.Visible:Visibility.Collapsed;
        AutomationProperties.SetName(AgendaOpen,action+", "+title);
        AutomationProperties.SetName(AgendaPostpone,(English?"Postpone the notice, ":"Posponer el aviso, ")+title);
    }

    internal void ShowTask(ScoutTask? task,bool animate)
    {
        Task=task;
        TaskSection.Visibility=task is null?Visibility.Collapsed:Visibility.Visible;
        if(task is null){Turn(false);ringShown=false;return;}
        TaskTitle.Text=task.Title;
        TaskDetail.Text=task.Detail;TaskDetail.Visibility=task.Detail.Length>0?Visibility.Visible:Visibility.Collapsed;
        TaskOthers.Text=task.Others==1?(English?"and 1 more":"y 1 más"):(English?$"and {task.Others} more":$"y {task.Others} más");
        TaskOthers.Visibility=task.Others>0?Visibility.Visible:Visibility.Collapsed;
        // Without a real figure the ring turns and there is no number.
        TaskPercent.Text=task.Share is double share?$"{Math.Floor(Math.Clamp(share,0,1)*100):0} %":"";
        TaskRing.Show(task.Failed?0:task.Share??UnknownShare,animate&&ringShown&&task.Share is not null);
        TaskRing.Opacity=task.Paused||task.Failed?0.5:1;
        ringShown=true;
        Turn(animate&&task is{Share:null,Paused:false,Failed:false});
        string action=task switch
        {
            {Failed:true}=>English?"Retry":"Reintentar",
            {Paused:true}=>English?"Resume":"Reanudar",
            {Kind:ScoutTaskKind.Download}=>English?"Stop":"Detener",
            _=>English?"Pause":"Pausar"
        };
        TaskButton.Content=action;
        AutomationProperties.SetName(TaskButton,action+", "+task.Title);
    }

    void Turn(bool on)
    {
        if(turning==on)return;
        turning=on;
        if(!on){TaskTurn.BeginAnimation(RotateTransform.AngleProperty,null);return;}
        var spin=new DoubleAnimation(0,360,TimeSpan.FromSeconds(TurnSeconds)){RepeatBehavior=RepeatBehavior.Forever};
        Timeline.SetDesiredFrameRate(spin,60);
        TaskTurn.BeginAnimation(RotateTransform.AngleProperty,spin);
    }

    /// <summary>With nothing running it offers to start one; null when the widget is off.</summary>
    internal void ShowTimer(ScoutTimer? timer)
    {
        TimerSection.Visibility=timer is null?Visibility.Collapsed:Visibility.Visible;
        TimerRunning.Visibility=timer is{Active:true}?Visibility.Visible:Visibility.Collapsed;
        TimerIdle.Visibility=timer is{Active:true}?Visibility.Collapsed:Visibility.Visible;
        if(timer is not{Active:true})return;
        TimerLeft.Text=TimerWords.Clock(timer.Left);
        TimerDetail.Text=timer.Due?TimerWords.Over(timer,English):TimerWords.Detail(timer,English);
        TimerPause.IsEnabled=!timer.Due;
        TimerPause.Content=Resources[timer.Paused?"PlayGlyph":"PauseGlyph"];
        string action=timer.Paused?English?"Resume":"Reanudar":English?"Pause":"Pausar";
        TimerPause.ToolTip=action;
        AutomationProperties.SetName(TimerPause,action+(English?" the timer":" el temporizador"));
    }

    /// <param name="hint">With nothing to go on with, says what will be here instead of hiding.</param>
    internal void ShowReading(ReadingItem? item,DateTime now,bool hint=false)
    {
        Reading=item;
        ReadingSection.Visibility=item is null&&!hint?Visibility.Collapsed:Visibility.Visible;
        ReadingCard.Visibility=item is null?Visibility.Collapsed:Visibility.Visible;
        ReadingEmpty.Visibility=item is null?Visibility.Visible:Visibility.Collapsed;
        if(item is null)return;
        ReadingTitle.Text=item.Name;
        ReadingDetail.Text=OwnWidgets.Page(item,English)+" · "+OwnWidgets.When(item.ReadAt.ToLocalTime(),now,CultureInfo.GetCultureInfo(UiText.Language));
        ReadingBar.Value=item.Share;
        ReadingCard.ToolTip=item.Path;
        AutomationProperties.SetName(ReadingCard,$"{ReadingLabel.Text}: {item.Name}, {ReadingDetail.Text}");
    }

    /// <param name="hint">What to say with nothing copied, or null to hide.</param>
    /// <param name="off">It is not listening, and can be turned on from here.</param>
    internal void ShowCopied(IReadOnlyList<string> texts,string? hint=null,bool off=false)
    {
        CopiedSection.Visibility=texts.Count>0||hint is not null?Visibility.Visible:Visibility.Collapsed;
        CopiedEmpty.Visibility=texts.Count==0?Visibility.Visible:Visibility.Collapsed;
        CopiedClear.Visibility=texts.Count>0?Visibility.Visible:Visibility.Collapsed;
        CopiedTurnOn.Visibility=off?Visibility.Visible:Visibility.Collapsed;
        CopiedHint.Text=hint??"";
        if(off)HideCopiedNotice();
        CopiedRows.Children.Clear();
        foreach(string text in texts)
        {
            string kind=CopiedTexts.Name(CopiedTexts.Kind(text),English),preview=CopiedTexts.Preview(text);
            var glyph=new System.Windows.Shapes.Path{Data=(Geometry)Resources["CopyGlyph"],Width=16,Height=16,Stretch=Stretch.Uniform,Margin=new Thickness(12,0,0,0)};
            glyph.SetResourceReference(System.Windows.Shapes.Shape.FillProperty,"Muted");
            DockPanel.SetDock(glyph,Dock.Right);
            var detail=new TextBlock{Text=kind,Style=(Style)Resources["CardText"],FontSize=12,Margin=new Thickness(0)};
            var words=new StackPanel{Children={new TextBlock{Text=preview,FontSize=14.5,TextTrimming=TextTrimming.CharacterEllipsis},detail}};
            var button=new Button{Style=(Style)Resources["CopiedButton"],Content=new DockPanel{Children={glyph,words}},Margin=new Thickness(0)};
            AutomationProperties.SetName(button,(English?"Copy again: ":"Volver a copiar: ")+preview);
            button.Click+=async(_,_)=>
            {
                if(CopyAgain is not {} copy||!await copy(text))return;
                detail.Text=English?"Copied":"Copiado";Glass.IconSwap.Turn(glyph,()=>glyph.Data=(Geometry)Resources["CheckGlyph"]);Glass.CheckTrace.Draw(glyph);
                var back=new DispatcherTimer{Interval=CopiedFor};
                back.Tick+=(_,_)=>{back.Stop();detail.Text=kind;Glass.IconSwap.Turn(glyph,()=>glyph.Data=(Geometry)Resources["CopyGlyph"]);};
                back.Start();
            };
            CopiedRows.Children.Add(Removable(button,glyph,(English?"Remove what you copied: ":"Quitar de lo copiado: ")+preview,()=>CopiedRemoved?.Invoke(text),first:CopiedRows.Children.Count==0));
        }
    }

    /// <summary>A row with its X, which shows with the pointer or the keyboard on it.</summary>
    Grid Removable(Button button,System.Windows.Shapes.Path glyph,string name,Action gone,bool first)
    {
        var remove=new Button{Style=(Style)Resources["RoundButton"],Width=32,Height=32,MinHeight=32,Margin=new Thickness(0,0,8,0),HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Center,Content=Resources["CloseGlyph"],ToolTip=English?"Remove":"Quitar"};
        AutomationProperties.SetName(remove,name);
        remove.Click+=(_,_)=>gone();
        var row=new Grid{Margin=new Thickness(0,first?0:6,0,0),Children={button,remove}};
        // Out of sight it cannot be pressed either, so a tap on the row never removes it by mistake.
        void Show(bool on){remove.Visibility=on?Visibility.Visible:Visibility.Hidden;glyph.Margin=new Thickness(12,0,on?34:0,0);}
        row.MouseEnter+=(_,_)=>Show(true);row.MouseLeave+=(_,_)=>Show(row.IsKeyboardFocusWithin);
        row.IsKeyboardFocusWithinChanged+=(_,_)=>Show(row.IsMouseOver||row.IsKeyboardFocusWithin);
        Show(false);
        return row;
    }

    readonly DispatcherTimer copiedNotice=new(){Interval=CopiedNoticeTime};
    Action? copiedBack;

    /// <summary>What was just removed can come back for a few seconds, right where it was removed. The time stops while the pointer or
    /// the keyboard is on it.</summary>
    internal void OfferCopiedBack(Action back)
    {
        copiedBack=back;
        CopiedNoticeText.Text=UiText.Get(UiStrings.CopiedRemoved);CopiedUndo.Content=UiText.Get(UiStrings.PageUndo);
        bool entering=CopiedNotice.Visibility!=Visibility.Visible;
        CopiedNotice.Visibility=Visibility.Visible;
        if(entering)Glass.Motion.Reveal(CopiedNotice);
        copiedNotice.Stop();
        if(!CopiedNotice.IsMouseOver&&!CopiedNotice.IsKeyboardFocusWithin)copiedNotice.Start();
        if(AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            UIElementAutomationPeer.CreatePeerForElement(CopiedNoticeText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    void PrepareCopiedNotice()
    {
        void Wait(){copiedNotice.Stop();if(copiedBack is not null&&!CopiedNotice.IsMouseOver&&!CopiedNotice.IsKeyboardFocusWithin)copiedNotice.Start();}
        copiedNotice.Tick+=(_,_)=>HideCopiedNotice();
        CopiedNotice.MouseEnter+=(_,_)=>Wait();CopiedNotice.MouseLeave+=(_,_)=>Wait();
        CopiedNotice.IsKeyboardFocusWithinChanged+=(_,_)=>Wait();
        // Closed with the panel, the text is not kept anywhere.
        Unloaded+=(_,_)=>HideCopiedNotice();
    }

    void HideCopiedNotice(){copiedNotice.Stop();copiedBack=null;CopiedNotice.Visibility=Visibility.Collapsed;}
    void CopiedUndo_Click(object sender,RoutedEventArgs e){var back=copiedBack;HideCopiedNotice();back?.Invoke();}

    internal void ShowMachine(MachineState? state)
    {
        bool drive=state is{Total:>0},battery=state?.Battery is not null;
        MachineSection.Visibility=drive||battery?Visibility.Visible:Visibility.Collapsed;
        DriveRow.Visibility=drive?Visibility.Visible:Visibility.Collapsed;
        BatteryRow.Visibility=battery?Visibility.Visible:Visibility.Collapsed;
        if(state is null)return;
        DriveName.Text=(English?"Drive ":"Disco ")+state.Drive;
        DriveBar.Value=state.FreeShare;
        DriveText.Text=OwnWidgets.Free(state.Free,English);
        BatteryBar.Value=state.Battery??0;
        BatteryText.Text=battery?OwnWidgets.Battery(state,English):"";
        AutomationProperties.SetName(DriveBar,DriveName.Text+", "+DriveText.Text);
        AutomationProperties.SetName(BatteryBar,BatteryName.Text+", "+BatteryText.Text);
    }

    internal void ShowShortcuts(IReadOnlyList<WebWidgetDescriptor> pages,Func<WebWidgetDescriptor,BitmapSource?>? pageIcon=null)
    {
        Shortcuts.Children.Clear();
        foreach(var page in pages)
            Add(page.Title,page.Title,page.IconKey switch{"message-circle"=>"ChatGlyph","calendar"=>"CalendarGlyph",_=>"MusicGlyph"},()=>WebOpened?.Invoke(page),pageIcon?.Invoke(page)).Tag=page.Id;
        Add(English?"Choose pages":"Elegir páginas",English?"Choose":"Elegir","AddGlyph",()=>AddRequested?.Invoke()).Opacity=0.7;

        StackPanel Add(string name,string caption,string icon,Action run,BitmapSource? own=null)
        {
            var button=new Button{Style=(Style)Resources["ShortcutButton"],Content=Resources[icon],ToolTip=name};
            if(own is not null)
            {
                var image=new Image{Source=own,Width=22,Height=22,Stretch=Stretch.Uniform};
                RenderOptions.SetBitmapScalingMode(image,BitmapScalingMode.HighQuality);
                button.ContentTemplate=null;button.Content=image;
            }
            AutomationProperties.SetName(button,name);
            button.Click+=(_,_)=>run();
            // Until a page has given its own icon several share a drawing, so the name is always in sight. Long ones take a second line.
            var text=new TextBlock{Text=caption,Style=(Style)Resources["ShortcutName"]};
            var cell=new StackPanel{Children={button,text}};
            Shortcuts.Children.Add(cell);
            return cell;
        }
    }

    /// <summary>The round button of a page, if it has one.</summary>
    internal Button? ShortcutOf(string id)
    {
        foreach(var child in Shortcuts.Children)if(child is StackPanel{Tag:string its} cell&&its==id)return cell.Children[0] as Button;
        return null;
    }

    void Close_Click(object sender,RoutedEventArgs e)=>CloseRequested?.Invoke();
    void Task_Click(object sender,RoutedEventArgs e){if(Task is {} task)TaskAction?.Invoke(task);}
    void TimerPause_Click(object sender,RoutedEventArgs e)=>TimerPauseRequested?.Invoke();
    void TimerRestart_Click(object sender,RoutedEventArgs e)=>TimerRestartRequested?.Invoke();
    void AgendaOpen_Click(object sender,RoutedEventArgs e){if(appointment is {} one)AppointmentOpened?.Invoke(one);}
    void AgendaPostpone_Click(object sender,RoutedEventArgs e){if(appointment is {} one)AppointmentPostponed?.Invoke(one);}
    void AgendaConnect_Click(object sender,RoutedEventArgs e)=>CalendarRequested?.Invoke();
    void CopiedTurnOn_Click(object sender,RoutedEventArgs e)=>CopiedTurnedOn?.Invoke();
    void CopiedClear_Click(object sender,RoutedEventArgs e)=>CopiedCleared?.Invoke();
    void TimerRemove_Click(object sender,RoutedEventArgs e)=>TimerRemoveRequested?.Invoke();
    void Reading_Click(object sender,RoutedEventArgs e){if(Reading is {} item)ReadingOpened?.Invoke(item);}
}
