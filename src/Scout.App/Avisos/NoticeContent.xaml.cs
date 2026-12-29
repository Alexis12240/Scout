using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Scout.Core;
namespace Scout;

/// <param name="Own">The icon of the page it is about, instead of the drawing.</param>
/// <param name="Stays">Waits to be touched instead of leaving by itself.</param>
/// <param name="Whole">A touch anywhere does the same as the button. Only for what shows something or tries again, never for what postpones, cancels or undoes.</param>
internal sealed record Notice(string Icon,string Title,string Detail,string Action,bool Stays=false,ImageSource? Own=null,bool Warns=false,bool Whole=false);

/// <summary>What a notice says. The button does what it reads, and so does a touch anywhere else when it is harmless; the X only dismisses it.</summary>
public partial class NoticeContent : UserControl
{
    /// <summary>Of the whole capsule.</summary>
    internal const double CapsuleWidth=384;
    internal event Action? Acted;
    internal event Action? Dismissed;
    bool whole;

    public NoticeContent()
    {
        InitializeComponent();
        // The notice is round, so its button is a capsule too.
        Resources["RoundButtons"]=true;
        AutomationProperties.SetLiveSetting(this,AutomationLiveSetting.Assertive);
        AutomationProperties.SetName(Dismiss,UiText.Get(UiStrings.SetupClose));
    }

    /// <summary>The icon on its own, without the circle around it.</summary>
    internal FrameworkElement Drawing=>Own.Source is null?Icon:Own;

    /// <summary>The drawing, when it is the check of something that is done.</summary>
    internal System.Windows.Shapes.Path? Check=>Own.Source is null&&ReferenceEquals(Icon.Data,Resources["CheckGlyph"])?Icon:null;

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
        whole=notice.Whole;Cursor=whole?Cursors.Hand:null;
        AutomationProperties.SetName(this,notice.Title+", "+notice.Detail);
        AutomationProperties.SetName(Action,notice.Action+", "+notice.Title);
    }

    void Action_Click(object sender,RoutedEventArgs e){e.Handled=true;Acted?.Invoke();}
    void Dismiss_Click(object sender,RoutedEventArgs e){e.Handled=true;Close();}
    /// <summary>Touched outside its button and its X.</summary>
    internal void Touch(){if(whole)Acted?.Invoke();else Close();}
    internal void Close()=>Dismissed?.Invoke();
}
