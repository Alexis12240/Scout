using System.Text.Json;

namespace Scout.Core;

/// <summary>A transcript segment shown as the caption of a timed media result.</summary>
public sealed record MediaCaption(string Text, double StartSeconds, double EndSeconds);

public sealed partial class TranscriptStore
{
    /// <summary>The speech segment of the current revision that best covers
    /// [start, end] (an audio window, or the instant of a video frame), or null when
    /// nothing was said there. Segments of overlapping windows repeat; the segment with
    /// the largest overlap wins, then the earliest.</summary>
    public MediaCaption? CaptionAt(IndexedDocument doc, double start, double end)
    {
        if (!double.IsFinite(start) || !double.IsFinite(end) || end < start) return null;
        using var db = Open();
        if (!HasTranscriptSchema(db)) return null;
        using var c = db.CreateCommand();
        c.CommandText = """
            SELECT text,evidence FROM transcript_window
            WHERE path=$p AND signature=$s AND start<=$end AND end>=$start
            ORDER BY start
            """;
        c.Parameters.AddWithValue("$p", doc.Path);
        c.Parameters.AddWithValue("$s", Signature(doc));
        c.Parameters.AddWithValue("$start", start);
        c.Parameters.AddWithValue("$end", end);
        MediaCaption? best = null;
        double bestOverlap = -1;
        using var rows = c.ExecuteReader();
        while (rows.Read())
        {
            string text = rows.GetString(0);
            foreach (var item in JsonSerializer.Deserialize<MediaEvidence[]>(rows.GetString(1)) ?? [])
            {
                if (item.StartSeconds is not double from || item.EndSeconds is not double to) continue;
                if (item.StartUtf16 < 0 || item.LengthUtf16 <= 0 || item.StartUtf16 + item.LengthUtf16 > text.Length) continue;
                string spoken = text.Substring(item.StartUtf16, item.LengthUtf16).Trim();
                if (spoken.Length == 0 || NonSpeech(spoken)) continue;
                // A frame instant has no width: its overlap is 0 inside a segment, negative outside.
                double overlap = Math.Min(to, end) - Math.Max(from, start);
                if (overlap < 0) continue;
                if (overlap > bestOverlap || overlap == bestOverlap && from < best!.StartSeconds)
                {
                    best = new(spoken, from, to); bestOverlap = overlap;
                }
            }
        }
        return best;
    }

    /// <summary>whisper tags such as "[Música]" or "(Music)" describe sound, not speech.</summary>
    internal static bool NonSpeech(string text) =>
        text.Length >= 2 && (text[0] == '[' && text[^1] == ']' || text[0] == '(' && text[^1] == ')') && text.IndexOfAny(['[', '(', ']', ')'], 1, text.Length - 2) < 0;
}
