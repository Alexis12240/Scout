namespace Scout.Core;

/// <summary>
/// USN records describe a whole volume. Classify them against the selected roots so
/// churn elsewhere on the volume (temp files, browser caches, updates) never forces a
/// root reconciliation. Only records that may touch a root, or that cannot be placed
/// at all, keep the conservative reconciliation path.
/// </summary>
public static class NtfsRecordScope
{
    public enum Kind {Unrelated,Relevant,RootAncestor,Unknown}
    public readonly record struct Placement(Kind Kind,string? Present,string? Prior);
    const uint Namespace=0x00011200;

    const uint DataChange=0x77;
    /// <summary>What can move or hide the folders above a root: creation, deletion, rename,
    /// links, permissions and reparse points. A new date on one of them is nothing.</summary>
    const uint AncestorChange=0x00113B00;

    /// <summary>True for a file-content change, the case where a hard link's other
    /// names must be consulted: the record carries only the name it was written through.</summary>
    public static bool NeedsLinks(NtfsRecord record)=>
        (record.Attributes&FileAttributes.Directory)==0&&(record.Reason&DataChange)!=0;

    /// <summary>The hard-link names of a file that lie inside the selected roots.</summary>
    public static string[] InScope(IReadOnlyList<string> links,IReadOnlyList<string> roots)=>
        links.Where(link=>roots.Any(root=>ContentAccessPolicy.IsWithin(link,root))).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    /// <summary>Classifies a whole page; used where every record is resolved up front.
    /// With <paramref name="links"/>, a content change written through an out-of-root
    /// hard link is still relevant when another link of the file lies inside a root.</summary>
    /// <param name="outside">Files already known to lie outside every root, accumulated by
    /// the caller across the pages of one session; this page's placements are added.</param>
    /// <param name="inaccessible">True when a folder exists but the caller cannot open it.
    /// A record whose folder the caller cannot open is outside the catalog: the catalog is
    /// built by listing folders as the caller, so nothing in that folder can be in it.
    /// Without this, such records (system temp, other profiles) could never be placed and
    /// each became a reconciliation gap on every root.</param>
    public static Placement[] Classify(IReadOnlyList<NtfsRecord> records,IReadOnlyList<string> roots,Func<ulong,string?> resolve,Func<ulong,IReadOnlyList<string>>? links=null,HashSet<ulong>? outside=null,Func<ulong,bool>? inaccessible=null)
    {
        ArgumentNullException.ThrowIfNull(records);ArgumentNullException.ThrowIfNull(roots);ArgumentNullException.ThrowIfNull(resolve);
        var cache=new Dictionary<ulong,string?>();
        string? Resolve(ulong id){if(!cache.TryGetValue(id,out var path))cache[id]=path=resolve(id);return path;}
        var result=new Placement[records.Count];
        outside??=new HashSet<ulong>();var unknown=new List<int>();
        for(int i=0;i<records.Count;i++)
        {
            var record=records[i];
            string? present=Resolve(record.File),parent=Resolve(record.Parent);
            string? prior=parent is null?null:Path.Combine(parent,record.Name);
            var kind=Place(record,present,prior,roots);
            if(kind==Kind.Unknown&&parent is null&&inaccessible is not null&&inaccessible(record.Parent))kind=Kind.Unrelated;
            if(kind==Kind.Unrelated&&links is not null&&NeedsLinks(record)&&InScope(links(record.File),roots) is [var alias,..])
            {
                kind=Kind.Relevant;present=alias;
            }
            result[i]=new(kind,present,prior);
            if(kind==Kind.Unrelated)outside.Add(record.File);
            else if(kind==Kind.Unknown)unknown.Add(i);
        }
        foreach(int i in Settle(unknown,index=>records[index],outside).Settled)
            result[i]=result[i] with{Kind=Kind.Unrelated};
        return result;
    }

    /// <summary>Places one record from its current path and its parent-derived path.</summary>
    public static Kind Place(NtfsRecord record,string? present,string? prior,IReadOnlyList<string> roots)
    {
        if(present is null&&prior is null)return Kind.Unknown;
        // Something gone that nobody can name: prior is only the folder it was in. Beside a root,
        // a file is nothing to it. A folder could have been the one that held the root.
        if(present is null&&record.Name.Length==0&&!roots.Any(root=>ContentAccessPolicy.IsWithin(prior!,root)))
            return (record.Attributes&FileAttributes.Directory)!=0&&roots.Any(root=>ContentAccessPolicy.IsWithin(root,prior!))?Kind.Unknown:Kind.Unrelated;
        foreach(var candidate in new[]{present,prior})
        {
            if(candidate is null)continue;
            if(roots.Any(root=>ContentAccessPolicy.IsWithin(candidate,root)))return Kind.Relevant;
            if(roots.Any(root=>ContentAccessPolicy.IsWithin(root,candidate)))
            {
                if((record.Reason&AncestorChange)!=0)return Kind.RootAncestor;
                return Kind.Unrelated;
            }
        }
        // A namespace change whose previous location is unknown may have left a root.
        if(prior is null&&(record.Reason&Namespace)!=0)return Kind.Unknown;
        return Kind.Unrelated;
    }

    /// <summary>
    /// A deleted folder tree is logged child-first, so its children cannot be placed
    /// until the outermost folder's record shows it lived outside every root.
    /// </summary>
    public static (List<T> Settled,List<T> Unresolved) Settle<T>(IReadOnlyList<T> unknown,Func<T,NtfsRecord> record,HashSet<ulong> outside)
    {
        var pending=new List<T>(unknown);var settled=new List<T>();
        for(bool changed=true;changed;)
        {
            changed=false;
            for(int i=pending.Count-1;i>=0;i--)
            {
                var item=record(pending[i]);if(!outside.Contains(item.Parent))continue;
                outside.Add(item.File);settled.Add(pending[i]);pending.RemoveAt(i);changed=true;
            }
        }
        return (settled,pending);
    }
}
