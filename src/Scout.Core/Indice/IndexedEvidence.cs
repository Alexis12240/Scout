using System.Text.Json;

namespace Scout.Core;

public sealed record IndexedContentEvidence(string State, string Profile, string Coverage, string Reason,
    IReadOnlyList<ExtractionUnit> Units, IReadOnlyList<MediaEvidence> Media);

public sealed partial class IndexStore
{
    /// <summary>Only persisted, revision-bound evidence; never infer a page/time from a score.</summary>
    /// <summary>The page or slide where the excerpt of a result was read, or null when it is not known.
    /// It also answers for a scanned page, which has no letters of its own to look in.</summary>
    public int? IndexedPageOf(string path, string? excerpt, string? query, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(excerpt) || !CanAccessPath(path) || !IsObservedPathCurrent(path)) return null;
        string body;
        ExtractionUnit[] units;
        using (var db = Open())
        using (var command = db.CreateCommand())
        {
            command.CommandText = "SELECT f.body,e.units_json FROM files f JOIN catalog_extraction e ON e.path=f.path AND e.stamp=f.stamp AND e.bytes=f.bytes AND e.body_version=f.body_version WHERE f.path=$p AND f.stamp=f.body_stamp";
            command.Parameters.AddWithValue("$p", path);
            using var row = command.ExecuteReader();
            if (!row.Read() || row.IsDBNull(0) || row.IsDBNull(1)) return null;
            body = row.GetString(0);
            try { units = JsonSerializer.Deserialize<ExtractionUnit[]>(row.GetString(1)) ?? []; }
            catch (JsonException) { return null; }
        }
        var pages = units.Where(u => u.Page is > 0 && u.StartUtf16 >= 0 && u.LengthUtf16 > 0 && u.StartUtf16 + u.LengthUtf16 <= body.Length).OrderBy(u => u.StartUtf16).ToArray();
        return PassageLocator.Find(pages.Select(u => body.Substring(u.StartUtf16, u.LengthUtf16)).ToArray(), excerpt, query, token) is { } found ? pages[found.Piece].Page : null;
    }

    public IndexedContentEvidence ContentEvidenceFor(string path, string excerpt)
    {
        IndexedContentEvidence Empty(string state) => new(state, "", "", "", [], []);
        if (!CanAccessPath(path)) return Empty("unavailable");
        if (!IsObservedPathCurrent(path)) return Empty("changed");
        using var db = Open(); using var command = db.CreateCommand();
        command.CommandText = """
            SELECT f.body,f.stamp,f.body_stamp,f.body_version,e.profile,e.coverage,e.reason,e.units_json,e.media_json,
              e.stamp,e.bytes,f.bytes,e.body_version
            FROM files f LEFT JOIN catalog_extraction e ON e.path=f.path WHERE f.path=$p
            """;
        command.Parameters.AddWithValue("$p",path);
        using var row = command.ExecuteReader();
        if (!row.Read()) return Empty("unavailable");
        if (row.GetInt64(1) != row.GetInt64(2)) return Empty("changed");
        if (row.IsDBNull(4)) return Empty("legacy");
        if(row.GetInt64(9)!=row.GetInt64(1)||row.GetInt64(10)!=row.GetInt64(11)||row.GetInt32(12)!=row.GetInt32(3)) return Empty("changed");
        var profile=row.GetString(4);var version=row.GetInt32(3);
        var expected=Path.GetExtension(path).Equals(".pdf",StringComparison.OrdinalIgnoreCase)&&profile.StartsWith("pdf-geometric",StringComparison.Ordinal)?1:ContentReader.CurrentVersion(path);
        if(version!=expected)return new("needs_refresh",profile,row.GetString(5),row.GetString(6),[],[]);
        try
        {
            var units=JsonSerializer.Deserialize<ExtractionUnit[]>(row.GetString(7))??[];
            var media=JsonSerializer.Deserialize<MediaEvidence[]>(row.GetString(8))??[];
            var body=row.GetString(0);
            // Full semantic passages are exact strings. FTS snippets may contain
            // highlights/ellipses; leave their locations unknown rather than guess.
            int start=string.IsNullOrWhiteSpace(excerpt)?-1:body.IndexOf(excerpt,StringComparison.Ordinal);
            if(start<0||body.IndexOf(excerpt,start+excerpt.Length,StringComparison.Ordinal)>=0)
                return new("current",profile,row.GetString(5),row.GetString(6),[],[]);
            int end=start+excerpt.Length;
            return new("current",profile,row.GetString(5),row.GetString(6),
                units.Where(u=>u.StartUtf16<end&&u.StartUtf16+u.LengthUtf16>start).ToArray(),
                media.Where(u=>u.StartUtf16<end&&u.StartUtf16+u.LengthUtf16>start).ToArray());
        }
        catch(JsonException){return Empty("evidence_invalid");}
    }
}
