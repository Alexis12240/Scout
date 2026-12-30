using System;
using System.Collections.Generic;
using System.Linq;
using Scout.Core;

namespace Scout;

/// <summary>How the best-match step reads and copies a launcher row without knowing its UI type.</summary>
internal sealed record BestMatchShape<T>(
    Func<T,Hit> Hit,
    Func<T,string> Group,
    Func<T,CommandSpec?> Command,
    Func<T,string,T> WithGroup,
    Func<T,T,bool>? SameState=null);

/// <summary>
/// Connects <see cref="LauncherSelection.BestMatch"/> to the launcher publication: picks the
/// strongest row among the favorites, applications, commands and documents already built for
/// the query and repeats it in the <see cref="ResultGroups.BestMatch"/> group, which sorts first.
/// The publisher's per-path de-duplication then keeps only that copy, so the row moves to the
/// top instead of appearing twice, and becomes the default selection. The candidates are the
/// rows Scout already produced, so filters, mode and root choice apply unchanged.
/// </summary>
internal sealed class LauncherBestMatchRow<T> where T:class
{
    readonly BestMatchShape<T> shape;
    T? last;
    string lastQuery="";

    internal LauncherBestMatchRow(BestMatchShape<T> shape)=>this.shape=shape;

    /// <summary>Returns <paramref name="rows"/> plus the best-match copy, or the rows unchanged
    /// outside the All mode, for an empty query or when no row is strong enough.</summary>
    /// <param name="moved">The user already moved the selection: from then on, and until the query changes, a better
    /// row that arrives late does not take the place of the one on screen.</param>
    internal IReadOnlyList<T> Apply(IReadOnlyList<T> rows,string mode,string query,bool moved=false)
    {
        bool keep=moved&&lastQuery==query;
        lastQuery=query;
        if(mode!=SearchModes.All||string.IsNullOrWhiteSpace(query))
        {
            last=null;
            return rows;
        }
        // An order that may also be the name of something gives way to what is called exactly that, and stays below.
        if(rows.FirstOrDefault(row=>shape.Group(row)==ResultGroups.BestMatch&&shape.Command(row)?.Id.StartsWith(WidgetOrders.Unsure,StringComparison.Ordinal)==true) is {} unsure
            &&rows.Any(row=>shape.Command(row) is null&&WidgetOrders.SameName(shape.Hit(row),query)))
            rows=[..rows.Select(row=>ReferenceEquals(row,unsure)?shape.WithGroup(row,ResultGroups.Commands):row)];
        // A time, a song or something of the widgets was asked for: that already is the best answer, and there is only one.
        if(rows.Any(row=>shape.Group(row)==ResultGroups.BestMatch&&shape.Command(row)?.Id is {} asked&&(asked is TimerText.Command or MusicOrder.Command||WidgetOrders.Of(asked) is not null)))
        {
            last=null;
            return rows;
        }
        // Rows are the publication's own sources; a best-match row from elsewhere is never a candidate or kept twice.
        if(rows.Any(row=>shape.Group(row)==ResultGroups.BestMatch))rows=rows.Where(row=>shape.Group(row)!=ResultGroups.BestMatch).ToList();
        if(keep)
        {
            if(last is null)return rows;
            if(rows.FirstOrDefault(row=>Same(row,last)) is {} shown)
            {
                if(!CanReuse(last,shown))last=shape.WithGroup(shown,ResultGroups.BestMatch);
                return [..rows,last];
            }
        }
        var favorites=new List<Favorite>();var apps=new List<Hit>();var commands=new List<CommandSpec>();var documents=new List<Hit>();
        foreach(var row in rows)
        {
            var hit=shape.Hit(row);var group=shape.Group(row);
            // Favorite rows carry their alias in the fourth field as "Favorito · alias".
            if(group==ResultGroups.Pinned)favorites.Add(new Favorite("",hit.Title,hit.Path,hit.Kind,hit.Project,FavoriteAlias(hit.Preview)));
            else if(shape.Command(row) is {} command){if(WidgetOrders.Of(command.Id) is null)commands.Add(command);}
            else if(hit.Kind==HitKinds.App)apps.Add(hit);
            else if(hit.Kind is HitKinds.File or HitKinds.Folder)documents.Add(hit);
        }
        var best=LauncherSelection.BestMatch(query,favorites,apps,commands,documents);
        // Two rows just as strong: neither is the best, and a wrong one costs more trust than none.
        if(best is not null&&Tied(best))best=null;
        if(best is null)
        {
            last=null;
            return rows;
        }
        var source=rows.FirstOrDefault(row=>Matches(row,best));
        if(source is null)
        {
            last=null;
            return rows;
        }
        // Reuse the previous copy while it still describes the same row and observable state:
        // no new icon load or row swap per stage, without leaking stale running or feedback state.
        if(last is null||!CanReuse(last,source))last=shape.WithGroup(source,ResultGroups.BestMatch);
        return [..rows,last];

        bool Tied(LauncherBestMatch winner)
        {
            bool Other(string path)=>!string.Equals(path,winner.Hit.Path,StringComparison.OrdinalIgnoreCase);
            var second=LauncherSelection.BestMatch(query,favorites.Where(favorite=>Other(favorite.Target)),apps.Where(app=>Other(app.Path)),
                commands.Where(command=>Other("cmd:"+command.Id)),documents.Where(document=>Other(document.Path)));
            return second is not null&&second.RankScore==winner.RankScore;
        }
    }

    bool Same(T row,T shown)
        =>ReferenceEquals(shape.Command(row),shape.Command(shown))&&string.Equals(shape.Hit(row).Path,shape.Hit(shown).Path,StringComparison.OrdinalIgnoreCase);

    bool CanReuse(T cached,T source)
        =>ReferenceEquals(shape.Command(cached),shape.Command(source))
        &&shape.Hit(cached)==shape.Hit(source)
        &&(shape.SameState is null||shape.SameState(cached,source));

    bool Matches(T row,LauncherBestMatch best)
    {
        var hit=shape.Hit(row);
        return best.Source switch
        {
            BestMatchSource.Favorite=>shape.Group(row)==ResultGroups.Pinned&&hit.Path==best.Hit.Path&&hit.Title==best.Hit.Title,
            BestMatchSource.Command=>shape.Command(row) is {} command&&"cmd:"+command.Id==best.Hit.Path&&shape.Group(row)!=ResultGroups.Pinned,
            _=>string.Equals(hit.Path,best.Hit.Path,StringComparison.OrdinalIgnoreCase)&&shape.Group(row)!=ResultGroups.Pinned&&shape.Command(row) is null,
        };
    }

    static string FavoriteAlias(string snippet)
    {
        int separator=snippet.IndexOf('·');
        return separator<0?"":snippet[(separator+1)..].Trim();
    }
}
