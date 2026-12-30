using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
namespace Scout;

/// <param name="Events">What comes next, in order.</param>
/// <param name="Said">What is said when there is none to show.</param>
/// <param name="Note">Under the events, when they may be old.</param>
/// <param name="Connect">There is no link of this calendar, or it no longer works: Settings is where it goes.</param>
internal sealed record CalendarGlance(IReadOnlyList<Appointment> Events,string Said="",string Note="",bool Connect=false);

/// <summary>What Scout shows before the page of a calendar: what comes next, from the link the user connected, and two shortcuts.
/// It draws what it is given; of the page itself it reads nothing.</summary>
public partial class CalendarWelcome : UserControl
{
    static bool English=>UiText.Language.StartsWith("en",StringComparison.OrdinalIgnoreCase);
    static readonly Brush Later=Frozen(Color.FromArgb(0x59,255,255,255));
    static SolidColorBrush Frozen(Color color){var brush=new SolidColorBrush(color);brush.Freeze();return brush;}

    internal event Action? OpenRequested,NewRequested,ConnectRequested;
    /// <summary>It takes more or less room than before.</summary>
    internal event Action? Resized;

    public CalendarWelcome()
    {
        InitializeComponent();
        OpenName.Text=English?"Open calendar":"Abrir calendario";
        NewName.Text=English?"New event":"Evento nuevo";
        Connect.Content=English?"Connect":"Conectar";
        AutomationProperties.SetName(OpenPage,OpenName.Text);
        AutomationProperties.SetName(NewEvent,NewName.Text);
        OpenPage.Click+=(_,_)=>OpenRequested?.Invoke();
        NewEvent.Click+=(_,_)=>NewRequested?.Invoke();
        Connect.Click+=(_,_)=>ConnectRequested?.Invoke();
    }

    /// <summary>Enter opens the calendar.</summary>
    internal void FocusFirst()=>OpenPage.Focus();

    internal void Show(CalendarGlance glance,DateTimeOffset now)
    {
        var culture=CultureInfo.GetCultureInfo(UiText.Language);
        var before=(Events.Children.Count,Said.Text,Note.Text,Connect.Visibility);
        Events.Children.Clear();
        foreach(var one in glance.Events)Events.Children.Add(Row(one,now,culture,first:Events.Children.Count==0));
        Say(Said,glance.Events.Count==0?glance.Said:"");
        Say(Note,glance.Note);
        Connect.Visibility=glance.Connect?Visibility.Visible:Visibility.Collapsed;
        if(before!=(Events.Children.Count,Said.Text,Note.Text,Connect.Visibility))Resized?.Invoke();

        static void Say(TextBlock line,string text){line.Text=text;line.Visibility=text.Length>0?Visibility.Visible:Visibility.Collapsed;}
    }

    static DockPanel Row(Appointment one,DateTimeOffset now,CultureInfo culture,bool first)
    {
        var bar=new Border{Width=4,CornerRadius=new CornerRadius(2),Margin=new Thickness(0,2,12,2)};
        // Only the next one takes the color.
        if(first)bar.SetResourceReference(Border.BackgroundProperty,"Accent");else bar.Background=Later;
        DockPanel.SetDock(bar,Dock.Left);
        var title=new TextBlock{Text=AgendaWords.Title(one,English),FontSize=15,FontWeight=FontWeights.SemiBold,TextTrimming=TextTrimming.CharacterEllipsis};
        var when=new TextBlock{Text=CalendarPlaces.When(one,now,culture),FontSize=12.5,Margin=new Thickness(0,3,0,0),TextTrimming=TextTrimming.CharacterEllipsis};
        when.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        return new DockPanel{Margin=new Thickness(0,first?0:14,0,0),Children={bar,new StackPanel{Children={title,when}}}};
    }
}
