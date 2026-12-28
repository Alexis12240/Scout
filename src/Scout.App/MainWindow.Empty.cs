using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Scout.Core;
using Scout.Glass;
namespace Scout;

/// <summary>What the panel says when nothing of the user's matched: a sentence that helps, not an apology.</summary>
public partial class MainWindow
{
    string announced="";

    /// <summary>Tells a screen reader how many results there are and which is the first, without moving the focus.</summary>
    void AnnounceResults(int count)
    {
        if(!AutomationPeer.ListenerExists(AutomationEvents.Notification))return;
        string text=EmptyStateTitle.Text;
        if(count>0)
        {
            text=count==1?UiText.Get(UiStrings.ResultsOne):UiText.Get(UiStrings.ResultsMany,count);
            if(Results.SelectedItem is ResultItem first)text+=" "+first.Title+", "+first.Kind;
        }
        // The same search is published again when something changes; it is only said again if what it says did.
        if(text==announced)return;
        announced=text;
        UIElementAutomationPeer.CreatePeerForElement(Results)?.RaiseNotificationEvent(AutomationNotificationKind.ActionCompleted,AutomationNotificationProcessing.MostRecent,text,"results");
    }

    string? emptyMeant;
    string? emptyMeantFor;

    void ShowEmptyState(bool nothing,bool complete)
    {
        var empty=LauncherSurface.Empty(SurfaceState(),complete);
        string query=SearchQuery.Parse(QueryBox.Text.Trim()).Text.Trim();
        bool finished=ReferenceEquals(empty.Title,UiStrings.EmptyTitle)&&query.Length>0;
        EmptyStateTitle.Text=finished?UiText.Get(UiStrings.EmptyNothingWith,query):UiText.Get(empty.Title);
        EmptyStateDetail.Text=UiText.Get(empty.Detail);
        if(nothing&&finished&&emptyMeantFor!=query)
        {
            emptyMeantFor=query;
            // What is used the most goes first: it wins when two words are just as near.
            emptyMeant=NearName.Find(query,settings.Favorites.Select(favorite=>favorite.Title)
                .Concat(SmartSuggestions(200).Select(item=>item.Title))
                .Concat(apps.Select(app=>app.Title))
                .Concat(CommandCatalog.All.Select(command=>command.Title)));
        }
        bool elsewhere=ShowElsewhere(nothing&&query.Length>0,finished&&complete,query);
        bool offers=nothing&&finished&&emptyMeant is not null&&!elsewhere;
        EmptyMeantButton.Visibility=offers?Visibility.Visible:Visibility.Collapsed;
        if(offers)EmptyMeantButton.Content=UiText.Get(UiStrings.EmptyMeant,emptyMeant!);
        // Halfway through a search it stays as it was, so it does not open and close with every key.
        if(!nothing||complete)foundNothing=nothing&&finished;
        FitPanel(allowMotion:true);
    }

    bool foundNothing,panelShort;

    /// <summary>With nothing to list, the panel is only as tall as the sentence and its buttons. The window keeps its size:
    /// what is left of it is clear and lets clicks through.</summary>
    void FitPanel(bool allowMotion)
    {
        if(compact)
        {
            foundNothing=false;
            if(!resultsRevealFolding)SetPanelHeight(double.NaN,false);
            return;
        }
        bool fits=foundNothing&&EmptyState.Visibility==Visibility.Visible&&LauncherPanel.Visibility==Visibility.Visible
            &&!actionPanelOpen&&!internalPageOpen&&!webVisible&&!previewOpen&&PreviewHost.Visibility!=Visibility.Visible;
        if(!fits){SetPanelHeight(double.NaN,allowMotion&&!actionPanelOpen&&!internalPageOpen&&!webVisible&&!previewOpen);return;}
        double width=LauncherPanel.ActualWidth;
        if(width<=0){Dispatcher.BeginInvoke(()=>{if(!exiting&&LauncherPanel.ActualWidth>0)FitPanel(allowMotion);},DispatcherPriority.Loaded);return;}
        LauncherPanel.Measure(new Size(width,double.PositiveInfinity));
        var around=ResultsSurface.Padding;var edge=ResultsSurface.BorderThickness;
        double height=ResultsIsland.Margin.Top+around.Top+around.Bottom+edge.Top+edge.Bottom+FooterRow.Height.Value+LauncherPanel.DesiredSize.Height;
        LauncherPanel.InvalidateMeasure();
        SetPanelHeight(Math.Ceiling(height),allowMotion);
    }

    double panelTarget=double.NaN;
    SpringRun? panelRun;

    /// <param name="height">With the gap above it, or not a number for all the room there is.</param>
    void SetPanelHeight(double height,bool allowMotion)
    {
        if(panelTarget.Equals(height))return;
        var slot=(FrameworkElement)ResultsIsland.Parent;
        double from=panelRun?.Running==true?panelRun.At:slot.ActualHeight,room=BodyRow.ActualHeight,to=double.IsNaN(height)?room:Math.Min(height,room);
        panelTarget=height;panelShort=!double.IsNaN(height);
        slot.VerticalAlignment=double.IsNaN(height)?VerticalAlignment.Stretch:VerticalAlignment.Top;
        if(allowMotion&&Motion.Enabled&&IsVisible&&!panelMoving&&from>0&&to>0&&Math.Abs(to-from)>1)
        {
            slot.VerticalAlignment=VerticalAlignment.Top;
            panelRun??=new(now=>slot.Height=Math.Max(0,now),near:.3,arrived:()=>
            {
                slot.Height=panelTarget;
                if(double.IsNaN(panelTarget))slot.VerticalAlignment=VerticalAlignment.Stretch;
                PlaceNotice();
            });
            // It may change with each letter: it turns round without stopping.
            panelRun.To(to,Spring.Shape with{Bounce=0},from);
        }
        else{panelRun?.Stop();slot.Height=height;slot.UpdateLayout();}
        PlaceNotice();
    }

    void EmptyMeant_Click(object sender,RoutedEventArgs e)
    {
        if(emptyMeant is not {} meant)return;
        QueryBox.Text=meant;QueryBox.CaretIndex=meant.Length;QueryBox.Focus();
    }
}
