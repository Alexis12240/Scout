using System;
using System.Windows;
using System.Windows.Media.Animation;
using Scout.Glass;
namespace Scout;

/// <summary>How Scout goes once a result is chosen: its row lights up while the window fades, so it is clear that the choice
/// was understood. It delays nothing, because the result is already opening. Esc closes at once.</summary>
public partial class MainWindow
{
    static readonly Duration LeaveTime=TimeSpan.FromMilliseconds(90);
    int leaving;

    void HideAfterChoosing(ResultItem chosen)
    {
        if(!Motion.Enabled||!IsVisible||exiting||leaving!=0){Hide();return;}
        if(Results.IsVisible&&Results.ItemContainerGenerator.ContainerFromItem(chosen) is FrameworkElement {IsVisible:true} row)
            ResultsAnswer.Choose(new Rect(row.TranslatePoint(new Point(),ResultsIsland),row.RenderSize));
        int mine=leaving=++leavingTurn;
        var fade=new DoubleAnimation(0,LeaveTime);
        fade.Completed+=(_,_)=>
        {
            if(leaving!=mine)return;
            Hide();
            StopLeaving();
        };
        Stage.BeginAnimation(OpacityProperty,fade);
    }
    int leavingTurn;

    /// <summary>Asked for again before it had gone, or already hidden: everything is as it was.</summary>
    void StopLeaving()
    {
        if(leaving==0)return;
        leaving=0;
        Stage.BeginAnimation(OpacityProperty,null);
        ResultsAnswer.Clear();
    }
}
