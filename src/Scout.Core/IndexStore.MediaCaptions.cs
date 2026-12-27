namespace Scout.Core;

public sealed partial class IndexStore
{
    /// <summary>A semantic audio or video-frame hit only knew its time window, so the
    /// result read "Audio · 25.0–55.0 s · cobertura partial" with nothing of what was said.
    /// When the current revision has a transcript, the hit carries the spoken segment of
    /// that moment as its preview and the segment's own times as its position.</summary>
    public List<SemanticHit> AttachMediaCaptions(IReadOnlyList<SemanticHit> hits)
    {
        var result = new List<SemanticHit>(hits.Count);
        string transcriptPath = ResolveTranscriptPath();
        var transcripts = hits.Any(Timed) ? GetReadOnlyTranscriptStore(transcriptPath) : null;
        if (transcripts is null) return [.. hits];
        using var db = Open();
        using var lookup = db.CreateCommand();
        lookup.CommandText = "SELECT name,root,stamp,bytes,content_epoch FROM files WHERE path=$path";
        var path = lookup.Parameters.Add("$path", Microsoft.Data.Sqlite.SqliteType.Text);
        foreach (var hit in hits)
        {
            if (!Timed(hit) || hit.Hit.Media is not { StartSeconds: double start } media)
            {
                result.Add(hit);
                continue;
            }
            path.Value = hit.Hit.Path;
            IndexedDocument? document = null;
            using (var row = lookup.ExecuteReader())
                if (row.Read())
                    document = new(hit.Hit.Path, row.GetString(0), row.GetString(1), row.GetInt64(2), row.GetInt64(3), RevisionEpoch: row.GetInt32(4));
            var caption = document is null ? null : transcripts.CaptionAt(document, start, media.EndSeconds ?? start);
            // For video_frame hits, preserve the exact visual frame timestamp (StartSeconds) so clicking
            // jumps directly to the matching visual instant instead of drifting back to the start of a 30s speech window.
            // For audio_native / transcript_text windows, narrow to the exact spoken caption span.
            result.Add(caption is null ? hit : hit with
            {
                Hit = hit.Hit with
                {
                    Preview = caption.Text,
                    Media = media.Channel == "video_frame"
                        ? media
                        : media with { StartSeconds = caption.StartSeconds, EndSeconds = caption.EndSeconds }
                }
            });
        }
        return result;
    }

    static bool Timed(SemanticHit hit) => hit.Hit.Media is { StartSeconds: not null, Channel: "audio_native" or "video_frame" or "transcript_text" }
        && MediaFormats.IsAudioVideo(hit.Hit.Path);
}
