using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
namespace Scout;

/// <param name="Stays">Waits to be touched instead of leaving by itself.</param>
internal sealed record Notice(string Icon,string Title,string Detail,string Action,bool Stays=false);

/// <summary>What a notice says. The button does what it reads; a click anywhere else only dismisses it.</summary>
public partial class NoticeContent : UserControl
{
    internal event Action? Acted;
    internal event Action? Dismissed;

    public NoticeContent()
    {
        InitializeComponent();
        AutomationProperties.SetLiveSetting(this,AutomationLiveSetting.Assertive);
        MouseLeftButtonUp+=(_,e)=>{e.Handled=true;Dismissed?.Invoke();};
        Cursor=Cursors.Hand;
    }

    internal void Show(Notice notice)
    {
        Icon.Data=(Geometry)Resources[notice.Icon];
        Title.Text=notice.Title;
        Detail.Text=notice.Detail;
        Action.Content=notice.Action;
        AutomationProperties.SetName(this,notice.Title+", "+notice.Detail);
        AutomationProperties.SetName(Action,notice.Action+", "+notice.Title);
    }

    void Action_Click(object sender,RoutedEventArgs e){e.Handled=true;Acted?.Invoke();}
}
