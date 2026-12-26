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
        return Regex.IsMatch(text, @"\b(audio|voz|voces|hablando|hablar|cantando|cantar|sonido|sonidos|grabacion|musica|voice|speech|speaking|singing|sound|recording|music)\b");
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
    public static List<SemanticHit> Interleave(IReadOnlyList<SemanticHit> text, IReadOnlyList<SemanticHit> media, int limit = 100)
    {
        var result = new List<SemanticHit>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; result.Count < limit && (i < text.Count || i < media.Count); i++)
        {
            if (i < media.Count && seen.Add(media[i].Hit.Path)) result.Add(media[i]);
            if (result.Count < limit && i < text.Count && seen.Add(text[i].Hit.Path)) result.Add(text[i]);
        }
        return result;
    }

    /// <summary>Intent-aware lane interleaving: when the user explicitly or softly asks for video/audio/image,
    /// prioritizes the media lane (2:1); otherwise preserves strong media hits without flooding text queries.</summary>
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
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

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
                for (int k = 0; k < 2 && m < orderedMedia.Count && result.Count < limit; k++)
                {
                    if (seen.Add(orderedMedia[m].Hit.Path)) result.Add(orderedMedia[m]);
                    m++;
                }
                if (t < text.Count && result.Count < limit)
                {
                    if (seen.Add(text[t].Hit.Path)) result.Add(text[t]);
                    t++;
                }
            }
            return result;
        }

        // Neutral query: lead with text (2:1), letting genuinely strong media hits compete at the top without flooding.
        int ti = 0, mi = 0;
        if (media[0].Score >= NeutralMediaLeadThreshold && seen.Add(media[0].Hit.Path))
        {
            result.Add(media[0]);
            mi = 1;
        }
        while (result.Count < limit && (ti < text.Count || mi < media.Count))
        {
            for (int k = 0; k < 2 && ti < text.Count && result.Count < limit; k++)
            {
                if (seen.Add(text[ti].Hit.Path)) result.Add(text[ti]);
                ti++;
            }
            if (mi < media.Count && result.Count < limit)
            {
                if (seen.Add(media[mi].Hit.Path)) result.Add(media[mi]);
                mi++;
            }
        }
        return result;
    }

    static bool MatchesIntent(Hit hit, MediaQueryIntent intent) => intent switch
    {
        MediaQueryIntent.Video => MediaFormats.IsVideo(hit.Path) || hit.Media?.Channel is "video_frame" or "transcript_text",
        MediaQueryIntent.Audio => MediaFormats.IsAudio(hit.Path) || hit.Media?.Channel is "audio_native" or "transcript_text",
        MediaQueryIntent.Image => MediaFormats.IsImage(hit.Path) || hit.Media?.Channel is "image_visual",
        _ => false
    };
}
