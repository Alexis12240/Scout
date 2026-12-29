using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Scout.Core;
namespace Scout;

/// <summary>The best photos of a search of everything, in one row under the results, instead of among the documents.</summary>
internal sealed class PhotoShelf : StackPanel
{
    /// <summary>With fewer photos than this they stay in the list, as any other file.</summary>
    internal const int Fewest=3;
    internal const int InSight=5;
    readonly TextBlock title=new(){FontSize=12.5,VerticalAlignment=VerticalAlignment.Center};
    readonly Button all=new(){Padding=new Thickness(8,2,8,2),Focusable=false,HorizontalAlignment=HorizontalAlignment.Right};
    readonly UniformGrid row=new(){Rows=1,Columns=InSight};
    string shown="";
    internal int Count {get;private set;}
    internal event Action<ResultItem>? Opened;
    internal event Action? AllAsked;

    internal PhotoShelf()
    {
        var head=new DockPanel{Margin=new Thickness(10,0,2,4)};
        title.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        all.SetResourceReference(StyleProperty,"QuietButton");all.Click+=(_,_)=>AllAsked?.Invoke();
        DockPanel.SetDock(all,Dock.Right);head.Children.Add(all);head.Children.Add(title);
        Children.Add(head);Children.Add(row);Name();
    }
    internal new void Name(){title.Text=UiText.Get(UiStrings.ModePhotos);all.Content=UiText.Get(UiStrings.PhotosSeeAll);}
    /// <summary>Takes the photos out of <paramref name="hits"/> when there are enough of them and something else to show.</summary>
    internal static List<ResultItem> Take(List<ResultItem> hits)
    {
        bool Photo(ResultItem item)=>item.Group==ResultGroups.Documents&&item.Hit.Kind==HitKinds.File&&SearchQuery.MatchesCanonicalType(item.Hit.Path,"image");
        var photos=hits.Where(Photo).DistinctBy(item=>item.Hit.Path,StringComparer.OrdinalIgnoreCase).ToList();
        if(photos.Count<Fewest||!hits.Any(item=>!Photo(item)&&item.Hit.Kind!=HitKinds.Web))return [];
        // The best match is already at the top of the list.
        var best=hits.Where(item=>item.IsBest).Select(item=>item.Hit.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        photos.RemoveAll(item=>best.Contains(item.Hit.Path));
        hits.RemoveAll(Photo);
        return photos;
    }
    internal void Show(List<ResultItem> photos)
    {
        Count=photos.Count;
        string key=string.Join('\n',photos.Take(InSight).Select(item=>item.Hit.Path));
        if(key==shown)return;
        shown=key;row.Children.Clear();
        foreach(var item in photos.Take(InSight))
        {
            var button=new Button{Content=PhotoTile.Small(item),Padding=new Thickness(3),Margin=new Thickness(1,0,1,0),Height=double.NaN,HorizontalContentAlignment=HorizontalAlignment.Stretch,Focusable=false};
            button.SetResourceReference(StyleProperty,"QuietButton");
            AutomationProperties.SetName(button,item.Title);
            button.Click+=(_,_)=>Opened?.Invoke(item);
            row.Children.Add(button);
        }
    }
}
