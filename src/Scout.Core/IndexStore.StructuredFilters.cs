using Microsoft.Data.Sqlite;
namespace Scout.Core;

public sealed partial class IndexStore
{
    /// <summary>Register once on the query connection. Apply
    /// scout_filter(path,stamp,bytes)=1 before ORDER/LIMIT, never after top-k.
    /// Snapshot the filter list so callbacks cannot change an active SQL query.</summary>
    public static void RegisterStructuredFilter(SqliteConnection database,SearchQuery? query)
    {
        ArgumentNullException.ThrowIfNull(database);
        var captured=query is null?null:query with{Filters=Array.AsReadOnly(query.Filters.ToArray())};
        database.CreateFunction<string,long,long,int>("scout_filter",(path,stamp,bytes)=>captured?.Matches(path,stamp,bytes)!=false?1:0,isDeterministic:true);
    }
}
