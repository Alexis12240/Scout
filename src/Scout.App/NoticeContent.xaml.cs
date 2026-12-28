using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
namespace Scout;

/// <param name="Own">The icon of the page it is about, instead of the drawing.</param>
/// <param name="Stays">Waits to be touched instead of leaving by itself.</param>
internal sealed record Notice(string Icon,string Title,string Detail,string Action,bool Stays=false,ImageSource? Own=null,bool Warns=false);

/// <summary>What a notice says. The button does what it reads; a click anywhere else only dismisses it.</summary>
public partial class NoticeContent : UserControl
{
    internal event Action? Acted;
    internal event Action? Dismissed;

    public NoticeContent()
    {
        InitializeComponent();
        // The notice is round, so its button is a capsule too.
        Resources["RoundButtons"]=true;
        AutomationProperties.SetLiveSetting(this,AutomationLiveSetting.Assertive);
        MouseLeftButtonUp+=(_,e)=>{e.Handled=true;Dismissed?.Invoke();};
        Cursor=Cursors.Hand;
    }

    /// <summary>The icon on its own, without the circle around it.</summary>
    internal FrameworkElement Drawing=>Own.Source is null?Icon:Own;

    internal void Show(Notice notice)
    {
        Icon.Data=(Geometry)Resources[notice.Icon];
        // The colour goes in the icon, never in the letters.
        Icon.SetResourceReference(System.Windows.Shapes.Shape.FillProperty,notice.Warns?"AmberBrush":"Ink");
        Own.Source=notice.Own;
        Icon.Visibility=notice.Own is null?Visibility.Visible:Visibility.Collapsed;
        Title.Text=notice.Title;
        Detail.Text=notice.Detail;
        Action.Content=notice.Action;
        AutomationProperties.SetName(this,notice.Title+", "+notice.Detail);
        AutomationProperties.SetName(Action,notice.Action+", "+notice.Title);
    }

    void Action_Click(object sender,RoutedEventArgs e){e.Handled=true;Acted?.Invoke();}
}
