using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Scout.Core;
namespace Scout;

// With one kind chosen and nothing in it, what is searched may well be in another one.
public partial class MainWindow
{
    internal readonly record struct Elsewhere(string Mode,int Count);
    const int ElsewhereLimit=100;
    static readonly string[] kindsOfFile=[SearchModes.Documents,SearchModes.Photos,SearchModes.Videos,SearchModes.Audio];

    (string Query,string Mode,string? Root)? elsewhereFor;
    CancellationTokenSource? elsewhereSearch;
    Elsewhere? elsewhere;

    /// <summary>Says where the results are and offers to go there. The first time it only starts to look.</summary>
    /// <param name="settled">The search has ended. The same one is repeated by itself now and then, and what was already said stays meanwhile.</param>
    bool ShowElsewhere(bool nothing,bool settled,string query)
    {
        var asked=(query,mode,RootFilter.SelectedIndex>0?RootFilter.SelectedItem as string:null);
        if(!nothing||!settled&&(elsewhere is null||elsewhereFor!=asked)||mode is SearchModes.All or SearchModes.Web or SearchModes.System or SearchModes.Semantic)
        {
            if(elsewhereFor is not null&&(!nothing||elsewhereFor!=asked)){elsewhereSearch?.Cancel();elsewhereSearch=null;elsewhereFor=null;elsewhere=null;}
            EmptyElsewhereButton.Visibility=Visibility.Collapsed;EmptyStateDetail.Visibility=Visibility.Visible;
            return false;
        }
        string here=ElsewhereName(mode);
        EmptyStateTitle.Text=UiText.Get(UiStrings.EmptyInFilter,here);
        if(elsewhereFor!=asked)
        {
            elsewhereSearch?.Cancel();
            elsewhereFor=asked;elsewhere=null;
            var search=elsewhereSearch=new();
            LookElsewhere(QueryBox.Text,asked.query,asked.Item2,asked.Item3,search).Observe("elsewhere");
        }
        if(elsewhere is {} found)
        {
            string there=ElsewhereName(found.Mode);
            EmptyStateTitle.Text+=" "+(found.Count==1?UiText.Get(UiStrings.EmptyElsewhereOne,there):found.Count>=ElsewhereLimit?UiText.Get(UiStrings.EmptyElsewhereMany,ElsewhereLimit-1,there):UiText.Get(UiStrings.EmptyElsewhere,found.Count,there));
            EmptyElsewhereButton.Content=found.Count==1?UiText.Get(UiStrings.EmptySeeIt):found.Count>=ElsewhereLimit?UiText.Get(UiStrings.EmptySeeMany):UiText.Get(UiStrings.EmptySeeThem,found.Count);
        }
        EmptyElsewhereButton.Visibility=elsewhere is null?Visibility.Collapsed:Visibility.Visible;
        EmptyStateDetail.Visibility=elsewhere is null?Visibility.Visible:Visibility.Collapsed;
        return elsewhere is not null;
    }

    static string ElsewhereName(string mode)=>UiText.Get(SearchFilters.All.FirstOrDefault(filter=>filter.Mode==mode).Name??UiStrings.ModeAll);

    async Task LookElsewhere(string text,string query,string from,string? root,CancellationTokenSource search)
    {
        var token=search.Token;
        int ofApps=from==SearchModes.Apps?0:LauncherSelection.Applications(apps,query,SearchModes.Apps,settings.UseCounts,settings.RecentPaths).Count;
        Elsewhere? best;
        try{best=await Task.Run(()=>
        {
            int Count(string kind)
            {
                token.ThrowIfCancellationRequested();
                var plan=LauncherQueryPlan.Resolve(text,kind);
                if(!plan.Documents)return 0;
                return store.SearchNames(plan.Query,root,token,plan.Filter,ElsewhereLimit)
                    .Concat(store.SearchContent(plan.Query,root,token,null,plan.Filter,ElsewhereLimit))
                    .Where(hit=>plan.Filter.Matches(hit.Path)).Select(hit=>hit.Path).Distinct(StringComparer.OrdinalIgnoreCase).Take(ElsewhereLimit).Count();
            }
            return BestElsewhere(from,ofApps,Count);
        },token);}
        catch(OperationCanceledException){return;}
        if(exiting||!ReferenceEquals(search,elsewhereSearch))return;
        elsewhere=best;
        if(best is null)return;
        ShowEmptyState(EmptyState.Visibility==Visibility.Visible,complete:true);
    }

    /// <summary>The kind with the most results. Every kind of file together is only offered when none of them has any by itself.</summary>
    internal static Elsewhere? BestElsewhere(string from,int ofApps,Func<string,int> count)
    {
        var found=new List<Elsewhere>{new(SearchModes.Apps,ofApps)};
        // All the files already include each kind.
        if(from!=SearchModes.Files)found.AddRange(kindsOfFile.Where(kind=>kind!=from).Select(kind=>new Elsewhere(kind,count(kind))));
        var best=found.MaxBy(kind=>kind.Count);
        if(best.Count==0&&from!=SearchModes.Files)best=new(SearchModes.Files,count(SearchModes.Files));
        return best.Count>0?best:null;
    }

    void EmptyElsewhere_Click(object sender,RoutedEventArgs e)
    {
        if(elsewhere is {} found)ChooseFilter(found.Mode);
    }
}
