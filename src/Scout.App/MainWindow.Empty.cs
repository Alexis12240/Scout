using System.Linq;
using System.Windows;
using Scout.Core;
namespace Scout;

/// <summary>What the panel says when nothing of the user's matched: a sentence that helps, not an apology.</summary>
public partial class MainWindow
{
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
        bool offers=nothing&&finished&&emptyMeant is not null;
        EmptyMeantButton.Visibility=offers?Visibility.Visible:Visibility.Collapsed;
        if(offers)EmptyMeantButton.Content=UiText.Get(UiStrings.EmptyMeant,emptyMeant!);
    }

    void EmptyMeant_Click(object sender,RoutedEventArgs e)
    {
        if(emptyMeant is not {} meant)return;
        QueryBox.Text=meant;QueryBox.CaretIndex=meant.Length;QueryBox.Focus();
    }
}
