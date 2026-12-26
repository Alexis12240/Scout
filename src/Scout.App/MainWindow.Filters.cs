using System.Linq;
using System.Windows;
using System.Windows.Input;
using Scout.Core;
using Scout.Glass;
namespace Scout;

// The filters appear with Tab and leave with the search, so a normal search stays clean.
public partial class MainWindow
{
    readonly LiquidSegments filters=SearchFilters.Create();
    bool filtersOpen,modeReady;
    bool CanFilter=>QueryBox.Text.Trim().Length>0&&!compact&&!webVisible&&!previewOpen&&!internalPageOpen&&LevelPanel.Visibility!=Visibility.Visible;

    void PrepareFilters()
    {
        FilterHost.Child=filters;filters.SelectedKey=SearchModes.All;NameFilters();
        filters.SelectionChanged+=(_,wanted)=>{if(wanted!=mode)ChangeMode(wanted);};
        QueryBox.TextChanged+=(_,_)=>{if(QueryBox.Text.Trim().Length==0)LeaveFilters();ShowFilters();};
    }
    void NameFilters()=>SearchFilters.Name(filters);
    void EnsureMode(){if(modeReady)return;modeReady=true;ChangeMode(SearchModes.All);}
    void ShowFilters()
    {
        bool can=CanFilter;
        FilterHost.Visibility=can&&filtersOpen?Visibility.Visible:Visibility.Collapsed;
        FilterButton.Visibility=can&&!filtersOpen?Visibility.Visible:Visibility.Collapsed;
    }
    /// <summary>Tab shows the row, then walks it. Past either end it is the usual Tab, so every button can still be reached.</summary>
    bool StepFilter()
    {
        bool back=Keyboard.Modifiers==ModifierKeys.Shift;
        if(!CanFilter||!back&&Keyboard.Modifiers!=ModifierKeys.None)return false;
        if(!filtersOpen){if(back)return false;filtersOpen=true;ShowFilters();return true;}
        if(SearchFilters.Step(filters.SelectedKey,back) is {} next){filters.SelectedKey=next;return true;}
        return back&&LeaveFilters();
    }
    void Filter_Click(object sender,RoutedEventArgs e){if(CanFilter){filtersOpen=true;ShowFilters();}QueryBox.Focus();}
    /// <summary>Back to everything. False when there was nothing to leave.</summary>
    bool LeaveFilters()
    {
        if(!filtersOpen)return false;
        filtersOpen=false;filters.SelectedKey=SearchModes.All;ShowFilters();return true;
    }
    void ChooseFilter(string wanted){filtersOpen=true;filters.SelectedKey=wanted;ShowFilters();}
}
