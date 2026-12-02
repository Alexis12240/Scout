using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Scout.Core;

namespace Scout;

/// <summary>Optional row metadata exposed for selection protection without changing ResultShape callers.</summary>
internal interface IResultRowMetadata
{
    string Title {get;}
    CommandSpec? Command {get;}
}

/// <summary>How the publisher reads a result row without knowing its UI type.</summary>
internal sealed record ResultShape<T>(
    Func<T,string> Path,
    Func<T,string> Group,
    Func<T,string> Kind,
    Func<T,T,bool> Equivalent,
    Func<T,string>? Title=null,
    Func<T,CommandSpec?>? Command=null);

/// <summary>The query a publication belongs to: mode, root filter position and normalized text.</summary>
internal readonly record struct ResultQuery(string Mode,int RootIndex,string Text)
{
    internal string Key=>Mode+"|"+RootIndex+"|"+Text;
}

/// <summary>An ordered publication ready to reconcile into the visible list.</summary>
internal sealed class ResultPlan<T> where T:class
{
    internal required IReadOnlyList<T> Items {get;init;}
    internal required ResultQuery Query {get;init;}
    internal required bool QueryChanged {get;init;}
    /// <summary>The row the user chose for this same query, to keep selected after reconciliation.</summary>
    internal required T? Retained {get;init;}
    /// <summary>Rows that are neither a web search nor a meaning-search prompt.</summary>
    internal required int LocalCount {get;init;}
    internal required int DocumentCount {get;init;}
    internal required bool HasWeb {get;init;}
    /// <summary>A non-empty local query in a local mode that produced no local row.</summary>
    internal bool NoLocal=>Query.Text.Length>0&&Query.Mode is not (SearchModes.Web or SearchModes.Semantic)&&LocalCount==0;
}

/// <summary>
/// Owns the list of visible results and the publication rules: group order,
/// path de-duplication, the trailing web search, selection retention for the
/// same query and the publication counters. The window binds <see cref="Visible"/>
/// and applies scrolling, empty state and selection to its controls. UI thread
/// only: <see cref="Visible"/> is an ObservableCollection bound to a WPF view.
/// </summary>
internal sealed class ResultPublisher<T> where T:class
{
    readonly ResultShape<T> shape;
    readonly Func<string,T> webSearch;

    internal ResultPublisher(ResultShape<T> shape,Func<string,T> webSearch)
    {
        this.shape=shape;
        this.webSearch=webSearch;
    }

    internal ObservableCollection<T> Visible {get;}=new();
    internal string QueryKey {get;private set;}="";
    internal bool UserSelected {get;private set;}
    /// <summary>True while a publication rewrites the list; selection events then come from Scout, not the user.</summary>
    internal bool Reconciling {get;private set;}
    internal long Publications {get;private set;}
    internal long Changes {get;private set;}

    internal void ResetUserSelection()
    {
        UserSelected=false;
    }

    /// <summary>Records a selection change; returns true when it came from the user.</summary>
    internal bool NoteSelectionChanged()
    {
        if(Reconciling)
        {
            return false;
        }
        UserSelected=true;
        return true;
    }

    /// <summary>
    /// Orders <paramref name="hits"/> by group, keeps the first row per path and,
    /// for a non-empty query in the All mode, moves the web search to the end so
    /// local results stay first. Records the query as the current one.
    /// </summary>
    internal ResultPlan<T> Plan(IEnumerable<T> hits,ResultQuery query,IComparer<string> groupOrder,T? currentSelection)
    {
        var key=query.Key;
        bool queryChanged=key!=QueryKey;
        var retained=!queryChanged&&UserSelected?currentSelection:null;
        QueryKey=key;
        var items=hits.OrderBy(shape.Group,groupOrder).DistinctBy(shape.Path,StringComparer.OrdinalIgnoreCase).ToList();
        if(query.Mode==SearchModes.All&&query.Text.Length>0)
        {
            var web=webSearch(query.Text);
            var url=shape.Path(web);
            items.RemoveAll(h=>shape.Kind(h)==HitKinds.Web&&shape.Path(h)==url);
            items.Add(web);
        }
        if(retained is null
            &&!queryChanged
            &&currentSelection is not null
            &&Visible.Count>0
            &&shape.Path(Visible[0]).Equals(shape.Path(currentSelection),StringComparison.OrdinalIgnoreCase)
            &&shape.Kind(currentSelection) is HitKinds.Command or HitKinds.App
            &&items.Count>0
            &&shape.Kind(items[0]) is HitKinds.File or HitKinds.Folder
            &&!shape.Path(items[0]).Equals(shape.Path(currentSelection),StringComparison.OrdinalIgnoreCase)
            &&items.Any(h=>shape.Path(h).Equals(shape.Path(currentSelection),StringComparison.OrdinalIgnoreCase))
            &&!ShouldAllowDocumentSteal(query.Text,currentSelection,items[0]))
        {
            retained=currentSelection;
        }
        return new ResultPlan<T>
        {
            Items=items,
            Query=query,
            QueryChanged=queryChanged,
            Retained=retained,
            LocalCount=items.Count(h=>shape.Kind(h) is not (HitKinds.Web or HitKinds.Semantic)),
            DocumentCount=items.Count(h=>shape.Kind(h) is HitKinds.File or HitKinds.Folder),
            HasWeb=items.Any(h=>shape.Kind(h)==HitKinds.Web),
        };
    }

    /// <summary>Marks the window's own list and selection updates; dispose to end.</summary>
    internal ReconcileScope BeginReconcile()
    {
        Reconciling=true;
        return new ReconcileScope(this);
    }

    /// <summary>
    /// Reconciles <see cref="Visible"/> with granular changes and returns whether
    /// it changed and which row to select: the retained row when it is still
    /// present, otherwise the first one.
    /// </summary>
    internal (bool Changed,T? Selection) Apply(ResultPlan<T> plan)
    {
        bool changed=ResultReconciler.Apply(Visible,plan.Items,shape.Path,shape.Equivalent);
        var retainedPath=plan.Retained is null?null:shape.Path(plan.Retained);
        var selection=Visible.FirstOrDefault(h=>shape.Path(h).Equals(retainedPath,StringComparison.OrdinalIgnoreCase))??Visible.FirstOrDefault();
        Publications++;
        if(changed)
        {
            Changes++;
        }
        return (changed,selection);
    }

    string RowTitle(T item)=>shape.Title?.Invoke(item)
        ??(item is IResultRowMetadata meta?meta.Title:System.IO.Path.GetFileName(shape.Path(item)));

    CommandSpec? RowCommand(T item)=>shape.Command?.Invoke(item)
        ??(item is IResultRowMetadata meta?meta.Command:LookupCommand(shape.Path(item)));

    static CommandSpec? LookupCommand(string path)
    {
        if(!path.StartsWith("cmd:",StringComparison.Ordinal))
        {
            return null;
        }
        string id=path[4..];
        foreach(var command in CommandCatalog.All)
        {
            if(string.Equals(command.Id,id,StringComparison.Ordinal))
            {
                return command;
            }
        }
        return null;
    }

    bool ShouldAllowDocumentSteal(string queryText,T previousTop,T newDocument)
    {
        if(string.IsNullOrWhiteSpace(queryText))
        {
            return false;
        }
        var previousCommand=shape.Kind(previousTop)==HitKinds.Command?RowCommand(previousTop):null;
        if(LauncherSelection.HasSystemCommandIntent(queryText,previousCommand))
        {
            return false;
        }
        string docTitle=RowTitle(newDocument);
        if(!DocumentNameRanking.Exact(docTitle,queryText))
        {
            return false;
        }
        var docHit=new Hit(docTitle,shape.Path(newDocument),"","",shape.Kind(newDocument));
        LauncherBestMatch? match;
        if(shape.Kind(previousTop)==HitKinds.Command)
        {
            CommandSpec[] commands=previousCommand is not null?[previousCommand]:[];
            match=LauncherSelection.BestMatch(queryText,[],[],commands,[docHit]);
        }
        else
        {
            string appTitle=RowTitle(previousTop);
            if(string.IsNullOrWhiteSpace(appTitle))
            {
                appTitle=System.IO.Path.GetFileNameWithoutExtension(shape.Path(previousTop));
            }
            var appHit=new Hit(appTitle,shape.Path(previousTop),"","",HitKinds.App);
            match=LauncherSelection.BestMatch(queryText,[],[appHit],[],[docHit]);
        }
        return match is{Source:BestMatchSource.Document};
    }

    internal readonly struct ReconcileScope(ResultPublisher<T> owner):IDisposable
    {
        public void Dispose()
        {
            owner.Reconciling=false;
        }
    }
}
