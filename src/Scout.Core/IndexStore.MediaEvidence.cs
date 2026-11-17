using Microsoft.Data.Sqlite;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Scout.Core;

public sealed partial class IndexStore
{
    static readonly Regex MediaEvidenceWordRegex = new(@"[\p{L}\p{N}_]+", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // Read evidence only for admitted lexical hits. Matching the original body
    // avoids trying to derive a page, timestamp or region from an FTS snippet.
    MediaEvidence? ReadContentMediaEvidence(SqliteConnection db, long id, string query, CancellationToken token)
    {
        var normalizedQuery = Ranking.Normalize(query);
        var termList = new List<string>(16);
        foreach (var match in MediaEvidenceWordRegex.EnumerateMatches(normalizedQuery.AsSpan()))
        {
            termList.Add(normalizedQuery.Substring(match.Index, match.Length));
            if (termList.Count == 16)
            {
                break;
            }
        }
        if (termList.Count == 0)
        {
            return null;
        }

        using var command = db.CreateCommand();
        command.CommandText = """
            SELECT f.path,f.body,e.media_json,f.stamp,f.bytes,i.native_id,i.created,v.native_serial
            FROM files f
            JOIN catalog_extraction e ON e.path=f.path
            LEFT JOIN catalog_location l ON l.path=f.path
            LEFT JOIN catalog_instance i ON i.id=l.file_id
            LEFT JOIN catalog_volume v ON v.id=i.volume_id
            WHERE f.id=$id AND f.body_stamp=f.stamp AND e.stamp=f.stamp AND e.bytes=f.bytes
              AND e.body_version=f.body_version AND e.media_json!='[]'
            """;
        command.Parameters.AddWithValue("$id", id);
        using var cancel = token.Register(command.Cancel);
        using var row = command.ExecuteReader();
        if (!row.Read())
        {
            return null;
        }

        string path = row.GetString(0);
        long stamp = row.GetInt64(3);
        long bytes = row.GetInt64(4);
        string? nativeId = row.IsDBNull(5) ? null : row.GetString(5);
        long created = nativeId is null ? 0 : row.GetInt64(6);
        string? nativeSerial = nativeId is null || row.IsDBNull(7) ? null : row.GetString(7);
        // Verify observed file identity against the open query row without opening a second connection.
        if (!IsObservedFileCurrent(path, stamp, bytes, nativeId, created, nativeSerial))
        {
            return null;
        }

        string body = row.GetString(1);
        string json = row.GetString(2);
        if (json.Length > 32 * 1024 * 1024)
        {
            return null;
        }

        try
        {
            var evidence = JsonSerializer.Deserialize<MediaEvidence[]>(json) ?? [];
            MediaEvidence? best = null;
            int bestScore = 0;
            Span<bool> matched = stackalloc bool[termList.Count];
            foreach (var item in evidence)
            {
                token.ThrowIfCancellationRequested();
                if (item is null || item.StartUtf16 < 0 || item.LengthUtf16 <= 0 || item.StartUtf16 > body.Length - item.LengthUtf16)
                {
                    continue;
                }

                string normalizedSnippet = Ranking.Normalize(body.Substring(item.StartUtf16, item.LengthUtf16));
                matched.Clear();
                int score = 0;
                foreach (var match in MediaEvidenceWordRegex.EnumerateMatches(normalizedSnippet.AsSpan()))
                {
                    var word = normalizedSnippet.AsSpan(match.Index, match.Length);
                    for (int i = 0; i < termList.Count; i++)
                    {
                        if (!matched[i] && word.StartsWith(termList[i], StringComparison.Ordinal))
                        {
                            matched[i] = true;
                            score++;
                        }
                    }
                }
                if (score <= bestScore)
                {
                    continue;
                }

                best = item;
                bestScore = score;
                if (score == termList.Count)
                {
                    break;
                }
            }
            return best;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    static bool IsObservedFileCurrent(string path, long stamp, long bytes, string? nativeId, long created, string? nativeSerial)
    {
        try
        {
            var actual = FileIdentity.Read(path);
            var info = new FileInfo(path);
            if (!info.Exists || info.LastWriteTimeUtc.Ticks != stamp || info.Length != bytes)
            {
                return false;
            }

            return nativeId is null
                || (actual is not null && actual.NativeId == nativeId && actual.Created == created && actual.Volume == nativeSerial);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
