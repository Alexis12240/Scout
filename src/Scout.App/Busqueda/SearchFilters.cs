using System;
using System.Linq;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Scout.Core;
using Scout.Glass;
namespace Scout;

/// <summary>What kind of thing to look for, in the order Tab walks it. The first ones have their own part of the selector;
/// the rest share the last one, because with more than four the selector stops reading at a glance.</summary>
internal sealed class SearchFilters
{
    internal const int InSight=3;
    internal const string MoreKey="more";
    internal static readonly (string Mode,UiString Name)[] All=
        [(SearchModes.All,UiStrings.ModeAll),(SearchModes.Documents,UiStrings.GroupDocuments),(SearchModes.Photos,UiStrings.ModePhotos),
         (SearchModes.Apps,UiStrings.ModeApps),(SearchModes.Videos,UiStrings.ModeVideos),(SearchModes.Audio,UiStrings.MediaAudio),
         (SearchModes.Files,UiStrings.ModeAllFiles),(SearchModes.Web,UiStrings.ModeWeb)];

    /// <summary>Where Tab goes from <paramref name="mode"/>, or null past either end.</summary>
    internal static string? Step(string mode,bool back)
    {
        int next=Array.FindIndex(All,filter=>filter.Mode==mode)+(back?-1:1);
        return next>=0&&next<All.Length?All[next].Mode:null;
    }

    readonly ContextMenu rest=new(){Placement=PlacementMode.Bottom,VerticalOffset=6};
    string selected=SearchModes.All,shared="";
    bool syncing;
    internal LiquidSegments Row {get;}=new(){Focusable=false};
    internal ContextMenu Rest=>rest;
    /// <summary>Raised when another kind is chosen, by the person or through <see cref="Selected"/>.</summary>
    internal event Action<string>? Chosen;
    /// <summary>Raised when the list of the last part closes, so that the keys go back to the search box.</summary>
    internal event Action? Closed;

    internal SearchFilters()
    {
        rest.PlacementTarget=Row;
        Row.SelectedKey=SearchModes.All;
        Row.SelectionChanged+=(_,key)=>{if(syncing)return;if(key==MoreKey)OpenRest();else Selected=key;};
        Row.ChosenAgain+=()=>{if(Row.SelectedKey==MoreKey)OpenRest();};
        rest.Closed+=(_,_)=>{Show();Closed?.Invoke();};
        Name();
    }
    internal string Selected
    {
        get=>selected;
        set
        {
            if(value==selected||All.All(filter=>filter.Mode!=value))return;
            selected=value;
            Show();
            Chosen?.Invoke(value);
        }
    }
    internal void Name()
    {
        rest.Items.Clear();
        foreach(var (mode,name) in All.Skip(InSight))
        {
            var item=new MenuItem{Header=UiText.Get(name),Tag=mode};
            item.Click+=(_,_)=>Selected=mode;
            rest.Items.Add(item);
        }
        AutomationProperties.SetName(Row,UiText.Get(UiStrings.SearchMode));
        Row.ToolTip=UiText.Get(UiStrings.SearchModeHint);
        Show();
    }
    void OpenRest(){rest.HorizontalOffset=Math.Max(0,Row.PartWidth*InSight);rest.IsOpen=true;}
    // The last part takes the name of what was chosen in its list and gives it back when everything is shown again.
    void Show()
    {
        syncing=true;
        try
        {
            int at=Array.FindIndex(All,filter=>filter.Mode==selected);
            if(at>=InSight)shared=selected;else if(at==0)shared="";
            var name=All.FirstOrDefault(filter=>filter.Mode==shared).Name??UiStrings.PreviewMore;
            Row.SetItems([..All.Take(InSight).Select(filter=>(filter.Mode,UiText.Get(filter.Name))),(MoreKey,UiText.Get(name)+" ▾")]);
            Row.SelectedKey=at>=InSight?MoreKey:selected;
        }
        finally{syncing=false;}
    }
}
