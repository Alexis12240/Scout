using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using Scout.Core;
namespace Scout;
public partial class MainWindow
{
    int documentResultLimit=100;
    bool moreResultsLoading;
    string moreResultsKey="";
    string CurrentResultsKey=>QueryBox.Text.Trim()+"|"+mode+"|"+RootFilter.SelectedIndex;
    bool ExpandingCurrentResults=>moreResultsLoading&&moreResultsKey==CurrentResultsKey;
    void ResetResultPages(){documentResultLimit=100;if(MoreResultsButton is not null)MoreResultsButton.Visibility=Visibility.Collapsed;}
    void UpdateMoreResults(int count,bool complete)
    {
        MoreResultsButton.Content=UiText.Get(moreResultsLoading?UiStrings.SearchLoadingMore:UiStrings.SearchShowMore);
        MoreResultsButton.IsEnabled=!moreResultsLoading;
        if(complete)MoreResultsButton.Visibility=count>=documentResultLimit?Visibility.Visible:Visibility.Collapsed;
    }
    async void MoreResults_Click(object sender,RoutedEventArgs e)=>await LoadMoreResults();
    async Task LoadMoreResults()
    {
        if(moreResultsLoading||internalPageOpen||exiting)return;
        string query=QueryBox.Text.Trim();if(query.Length==0)return;
        moreResultsLoading=true;moreResultsKey=CurrentResultsKey;string key=moreResultsKey;documentResultLimit=checked(documentResultLimit+100);UpdateMoreResults(documentResultLimit,false);
        try{if(mode==SearchModes.Semantic)await SemanticSearch(Scout.Core.SearchQuery.Parse(query).Text);else await RefreshResults();}
        finally{moreResultsLoading=false;if(CurrentResultsKey==key)UpdateMoreResults(Results.Items.Cast<object>().OfType<ResultItem>().Count(item=>item.Hit.Kind is HitKinds.File or HitKinds.Folder),true);else{MoreResultsButton.IsEnabled=true;MoreResultsButton.Content=UiText.Get(UiStrings.SearchShowMore);}}
    }
}
