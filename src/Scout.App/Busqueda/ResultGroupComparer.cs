using System.Collections;
using System.Windows.Data;
using Scout.Core;
namespace Scout;
internal sealed class ResultGroupComparer : IComparer
{
    readonly bool question,home;
    internal ResultGroupComparer(bool question=false,bool home=false){this.question=question;this.home=home;}
    int Rank(string name)=>name switch
    {
        ResultGroups.Calculator=>-3,
        ResultGroups.BestMatch=>-2,
        ResultGroups.AlsoIn=>-1,
        ResultGroups.Web=>question?-1:90,
        ResultGroups.Opened=>0,
        ResultGroups.Scout=>home?4:0,
        ResultGroups.Favorites or ResultGroups.Pinned=>1,
        ResultGroups.AutomaticFavorites or ResultGroups.Frequent=>2,
        ResultGroups.Applications or ResultGroups.Suggestions=>3,
        ResultGroups.Commands=>home?5:4,
        ResultGroups.AudioVideo=>9,
        ResultGroups.TextMatches=>20,
        ResultGroups.Documents=>10,
        ResultGroups.FileNames=>10,
        ResultGroups.FilePaths=>11,
        ResultGroups.ContentMatches=>20,
        ResultGroups.Libraries=>30,
        ResultGroups.ProgramFiles=>40,
        _=>5
    };
    public int Compare(object? a,object? b)
    {
        string Name(object? value)=>(value as CollectionViewGroup)?.Name?.ToString()??value?.ToString()??"";
        var left=Name(a);var right=Name(b);
        int order=Rank(left).CompareTo(Rank(right));
        return order!=0?order:System.StringComparer.Ordinal.Compare(left,right);
    }
}
