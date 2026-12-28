using System.Text.RegularExpressions;
namespace Scout.Core;

// Explicit media descriptions select evidence channels, never a path/name blacklist.
// Technical questions retain the ordinary mixed-document search.
public static class MediaQuery
{
    const float NeutralMediaLeadThreshold = 0.25f;

    public static bool WantsAudio(string query)
    {
        var text = Ranking.Normalize(query);
        if (IsTechnicalDocumentQuery(query, text)) return false;
        // Note: "grabacion"/"recording" are intentionally excluded here so screen/video recordings
        // keep both visual (video_frame) and audio/transcript semantic lanes active.
        return Regex.IsMatch(text, @"\b(audio|voz|voces|hablando|hablar|cantando|cantar|sonido|sonidos|musica|voice|speech|speaking|singing|sound|music)\b");
    }

    public static MediaQueryIntent DetectIntent(string query, SearchQuery? parsed = null)
    {
        if (parsed is not null && parsed.SoftHints.MediaIntent != MediaQueryIntent.None)
        {
            return parsed.SoftHints.MediaIntent;
        }

        if (string.IsNullOrWhiteSpace(query))
        {
            return MediaQueryIntent.None;
        }

        var text = Ranking.Normalize(query);
        if (IsTechnicalDocumentQuery(query, text))
        {
            return MediaQueryIntent.None;
        }

        if (Regex.IsMatch(text, @"\b(video|videos|clip|clips|grabacion|grabaciones|pelicula|escena|escenas|footage|movie|recording|recordings)\b"))
        {
            return MediaQueryIntent.Video;
        }

        if (Regex.IsMatch(text, @"\b(foto|fotos|imagen|imagenes|captura|capturas|pantallazo|screenshot|screenshots|photo|photos|picture|pictures|diagrama|grafica)\b"))
        {
            return MediaQueryIntent.Image;
        }

        return WantsAudio(query) ? MediaQueryIntent.Audio : MediaQueryIntent.None;
    }

    static bool IsTechnicalDocumentQuery(string rawQuery, string normalized) =>
        Queries.IsQuestion(rawQuery)
        || Regex.IsMatch(normalized, @"\b(documento|codigo|code|manual|tutorial|programar|configurar|como|how)\b");

    // Native and text cosine distributions differ. Preserve the head of each
    // retrieval lane by rank, then let lexical/name RRF run over the combined list.
    // When both lanes return the same path, preserve MediaEvidence (exact PDF page / video timestamp)
    // and StampUtcTicks so deep navigation is never lost during deduplication.
    public static List<SemanticHit> Interleave(IReadOnlyList<SemanticHit> text, IReadOnlyList<SemanticHit> media, int limit = 100)
    {
        var result = new List<SemanticHit>();
        var indexByPath = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; result.Count < limit && (i < text.Count || i < media.Count); i++)
        {
            if (i < media.Count) AddOrMerge(result, indexByPath, media[i], limit);
            if (i < text.Count) AddOrMerge(result, indexByPath, text[i], limit);
        }
        return result;
    }

    /// <summary>Intent-aware lane interleaving: when the user explicitly or softly asks for video/audio/image,
    /// prioritizes the media lane (2:1); otherwise preserves strong media hits without flooding text queries.
    /// Always merges MediaEvidence (PDF page / video timestamp) when both lanes match the same file.</summary>
    public static List<SemanticHit> Interleave(
        IReadOnlyList<SemanticHit> text,
        IReadOnlyList<SemanticHit> media,
        MediaQueryIntent intent,
        int limit = 100)
    {
        if (limit <= 0) return [];
        if (media.Count == 0) return text.Take(limit).ToList();
        if (text.Count == 0) return media.Take(limit).ToList();

        var result = new List<SemanticHit>(Math.Min(limit, text.Count + media.Count));
        var indexByPath = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        if (intent != MediaQueryIntent.None)
        {
            // Prioritize media items matching the requested modality first, then remaining media, interleaved 2:1 with text.
            var orderedMedia = new List<SemanticHit>(media.Count);
            var secondaryMedia = new List<SemanticHit>();
            for (int i = 0; i < media.Count; i++)
            {
                if (MatchesIntent(media[i].Hit, intent)) orderedMedia.Add(media[i]);
                else secondaryMedia.Add(media[i]);
            }
            orderedMedia.AddRange(secondaryMedia);

            int m = 0, t = 0;
            while (result.Count < limit && (m < orderedMedia.Count || t < text.Count))
            {
                for (int k = 0; k < 2 && m < orderedMedia.Count; k++)
                {
                    AddOrMerge(result, indexByPath, orderedMedia[m++], limit);
                }
                if (t < text.Count)
                {
                    AddOrMerge(result, indexByPath, text[t++], limit);
                }
            }
            // Merge any remaining MediaEvidence (PDF pages / video timestamps) onto already-emitted text hits.
            while (m < orderedMedia.Count)
            {
                MergeEvidenceIfPresent(result, indexByPath, orderedMedia[m++]);
            }
            return result;
        }

        // Neutral query: lead with text (2:1), letting genuinely strong media hits compete at the top without flooding.
        int ti = 0, mi = 0;
        if (media[0].Score >= NeutralMediaLeadThreshold)
        {
            AddOrMerge(result, indexByPath, media[0], limit);
            mi = 1;
        }
        while (result.Count < limit && (ti < text.Count || mi < media.Count))
        {
            for (int k = 0; k < 2 && ti < text.Count; k++)
            {
                AddOrMerge(result, indexByPath, text[ti++], limit);
            }
            if (mi < media.Count)
            {
                AddOrMerge(result, indexByPath, media[mi++], limit);
            }
        }
        // Attach page/timestamp MediaEvidence from remaining media hits onto already-selected text hits.
        while (mi < media.Count)
        {
            MergeEvidenceIfPresent(result, indexByPath, media[mi++]);
        }
        return result;
    }

    static void AddOrMerge(List<SemanticHit> result, Dictionary<string, int> indexByPath, SemanticHit candidate, int limit)
    {
        if (indexByPath.TryGetValue(candidate.Hit.Path, out int existingIdx))
        {
            result[existingIdx] = MergeSemanticHits(result[existingIdx], candidate);
            return;
        }
        if (result.Count < limit)
        {
            indexByPath.Add(candidate.Hit.Path, result.Count);
            result.Add(candidate);
        }
    }

    static void MergeEvidenceIfPresent(List<SemanticHit> result, Dictionary<string, int> indexByPath, SemanticHit candidate)
    {
        if (candidate.Hit.Media is not null && indexByPath.TryGetValue(candidate.Hit.Path, out int existingIdx))
        {
            result[existingIdx] = MergeSemanticHits(result[existingIdx], candidate);
        }
    }

    static SemanticHit MergeSemanticHits(SemanticHit existing, SemanticHit incoming)
    {
        var mergedHit = existing.Hit;
        bool changed = false;
        if (mergedHit.Media is null && incoming.Hit.Media is not null)
        {
            mergedHit = mergedHit with { Media = incoming.Hit.Media };
            changed = true;
        }
        if (mergedHit.Code is null && incoming.Hit.Code is not null)
        {
            mergedHit = mergedHit with { Code = incoming.Hit.Code };
            changed = true;
        }
        if (mergedHit.StampUtcTicks <= 0 && incoming.Hit.StampUtcTicks > 0)
        {
            mergedHit = mergedHit with { StampUtcTicks = incoming.Hit.StampUtcTicks };
            changed = true;
        }
        // The same file found as text and as media keeps the stronger of the two.
        if (incoming.Standout is { } standout && !(existing.Standout >= standout))
        {
            existing = existing with { Standout = standout };
        }
        return changed ? existing with { Hit = mergedHit } : existing;
    }

    static bool MatchesIntent(Hit hit, MediaQueryIntent intent) => intent switch
    {
        MediaQueryIntent.Video => MediaFormats.IsVideo(hit.Path) || hit.Media?.Channel is "video_frame" or "transcript_text",
        MediaQueryIntent.Audio => MediaFormats.IsAudio(hit.Path) || hit.Media?.Channel is "audio_native" or "transcript_text",
        MediaQueryIntent.Image => MediaFormats.IsImage(hit.Path) || hit.Media?.Channel is "image_visual",
        _ => false
    };
}
