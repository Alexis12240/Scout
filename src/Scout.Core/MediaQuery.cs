using System.Text.RegularExpressions;
namespace Scout.Core;

// Explicit media descriptions select evidence channels, never a path/name blacklist.
// Technical questions retain the ordinary mixed-document search.
public static class MediaQuery
{
 public static bool WantsAudio(string query)
 {
  var text=Ranking.Normalize(query);
  if(Queries.IsQuestion(query)||Regex.IsMatch(text,@"\b(documento|codigo|code|manual|tutorial|programar|configurar|como|how)\b"))return false;
  return Regex.IsMatch(text,@"\b(audio|voz|voces|hablando|hablar|cantando|cantar|sonido|sonidos|grabacion|musica|voice|speech|speaking|singing|sound|recording|music)\b");
 }
 // Native and text cosine distributions differ. Preserve the head of each
 // retrieval lane by rank, then let lexical/name RRF run over the combined list.
 public static List<SemanticHit> Interleave(IReadOnlyList<SemanticHit> text,IReadOnlyList<SemanticHit> media,int limit=100)
 {
  var result=new List<SemanticHit>();var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  for(int i=0;result.Count<limit&&(i<text.Count||i<media.Count);i++)
  {
   if(i<media.Count&&seen.Add(media[i].Hit.Path))result.Add(media[i]);
   if(result.Count<limit&&i<text.Count&&seen.Add(text[i].Hit.Path))result.Add(text[i]);
  }
  return result;
 }
}
