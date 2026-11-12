using Microsoft.Data.Sqlite;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Scout.Core;

public sealed partial class IndexStore
{
    // Read evidence only for admitted lexical hits. Matching the original body
    // avoids trying to derive a page, timestamp or region from an FTS snippet.
    MediaEvidence? ReadContentMediaEvidence(SqliteConnection db,long id,string query,CancellationToken token)
    {
        using var command=db.CreateCommand();
        command.CommandText="""
            SELECT f.path,f.body,e.media_json FROM files f JOIN catalog_extraction e ON e.path=f.path
            WHERE f.id=$id AND f.body_stamp=f.stamp AND e.stamp=f.stamp AND e.bytes=f.bytes
              AND e.body_version=f.body_version AND e.media_json!='[]'
            """;
        command.Parameters.AddWithValue("$id",id);using var cancel=token.Register(command.Cancel);
        using var row=command.ExecuteReader();if(!row.Read())return null;
        string path=row.GetString(0);if(!IsObservedPathCurrent(path))return null;
        string body=row.GetString(1),json=row.GetString(2);
        if(json.Length>32*1024*1024)return null;
        var terms=Regex.Matches(Ranking.Normalize(query),@"[\p{L}\p{N}_]+").Select(m=>m.Value).Take(16).ToArray();
        try
        {
            var evidence=JsonSerializer.Deserialize<MediaEvidence[]>(json)??[];
            MediaEvidence? best=null;int bestScore=0;
            foreach(var item in evidence)
            {
                token.ThrowIfCancellationRequested();
                if(item is null||item.StartUtf16<0||item.LengthUtf16<=0||item.StartUtf16>body.Length-item.LengthUtf16)continue;
                var words=Regex.Matches(Ranking.Normalize(body.Substring(item.StartUtf16,item.LengthUtf16)),@"[\p{L}\p{N}_]+").Select(m=>m.Value).ToArray();
                int score=terms.Count(term=>words.Any(word=>word.StartsWith(term,StringComparison.Ordinal)));
                if(score<=bestScore)continue;
                best=item;bestScore=score;if(score==terms.Length)break;
            }
            return best;
        }
        catch(JsonException){return null;}
    }
}
