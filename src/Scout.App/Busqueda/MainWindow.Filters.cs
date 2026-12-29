using System.Windows;
using System.Windows.Input;
using Scout.Core;
namespace Scout;

// The kinds of result are in sight with every search. Tab walks them without leaving the search box,
// unless there is a word to finish: that comes first.
public partial class MainWindow
{
    readonly SearchFilters filters=new();
    bool modeReady;
    bool CanFilter=>QueryBox.Text.Trim().Length>0&&!compact&&!webVisible&&!previewOpen&&!internalPageOpen&&LevelPanel.Visibility!=Visibility.Visible;

    void PrepareFilters()
    {
        FilterHost.Child=filters.Row;PreparePhotos();
        filters.Chosen+=wanted=>{if(!following)chosenByHand=askedKind is not null;if(wanted!=mode)ChangeMode(wanted);};
        filters.Closed+=()=>{if(IsVisible&&FilterHost.Visibility==Visibility.Visible)QueryBox.Focus();};
        QueryBox.TextChanged+=(_,_)=>{if(QueryBox.Text.Trim().Length==0)LeaveFilters();FollowRequest();ShowFilters();};
    }
    string? askedKind;
    bool following,chosenByHand;
    /// <summary>«Busca cocodrilo en mis fotos»: the kind to look among, when it is a search and not an order or a song.</summary>
    static string? KindAsked(string text)
        =>SearchQuery.Parse(text).AskedMode is {} kind&&WidgetOrders.Parse(text) is null&&MusicOrder.Parse(text) is null?kind:null;
    /// <summary>The selector goes to the kind that the words ask for, and back when they no longer do. Whatever is chosen by hand stays.</summary>
    void FollowRequest()
    {
        string text=QueryBox.Text.Trim();
        if(text.Length==0){askedKind=null;chosenByHand=false;return;}
        if(chosenByHand||filters.Selected!=(askedKind??SearchModes.All)||(AskedPlan(text) is null?KindAsked(text):null) is var wanted&&wanted==askedKind)return;
        askedKind=wanted;following=true;
        try{filters.Selected=wanted??SearchModes.All;}
        finally{following=false;}
    }
    /// <summary>The same, said: it is a search and never the name of an application. False when it is not one.</summary>
    bool TrySaidSearch(string utterance)
    {
        if(KindAsked(utterance) is null)return false;
        TalkToBar();
        // Whoever heard it may not have written it.
        string said=utterance.Trim();
        if(QueryBox.Text.Trim()!=said){QueryBox.Text=said;QueryBox.CaretIndex=said.Length;}
        return true;
    }
    void NameFilters(){filters.Name();NamePhotoShelf();}
    void EnsureMode(){if(modeReady)return;modeReady=true;ChangeMode(SearchModes.All);}
    void ShowFilters()=>FilterHost.Visibility=CanFilter?Visibility.Visible:Visibility.Collapsed;
    /// <summary>Past either end it is the usual Tab, so every button can still be reached.</summary>
    bool StepFilter()
    {
        bool back=Keyboard.Modifiers==ModifierKeys.Shift;
        if(!CanFilter||!back&&Keyboard.Modifiers!=ModifierKeys.None||SearchFilters.Step(filters.Selected,back) is not {} next)return false;
        filters.Selected=next;return true;
    }
    /// <summary>Back to everything. False when there was nothing to leave.</summary>
    bool LeaveFilters()
    {
        if(filters.Selected==SearchModes.All)return false;
        filters.Selected=SearchModes.All;return true;
    }
    void ChooseFilter(string wanted){filters.Selected=wanted;ShowFilters();}
}
