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
        filters.Chosen+=wanted=>{if(wanted!=mode)ChangeMode(wanted);};
        filters.Closed+=()=>{if(IsVisible&&FilterHost.Visibility==Visibility.Visible)QueryBox.Focus();};
        QueryBox.TextChanged+=(_,_)=>{if(QueryBox.Text.Trim().Length==0)LeaveFilters();ShowFilters();};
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
