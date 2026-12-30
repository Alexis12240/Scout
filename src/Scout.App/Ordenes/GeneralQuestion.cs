using System.Text.RegularExpressions;
using Scout.Core;
namespace Scout;

/// <summary>«¿Qué significa machine learning?» is answered on the internet. A question about what the user has, «¿qué dice mi contrato?», stays among their files.</summary>
internal static class GeneralQuestion
{
    const RegexOptions Plain=RegexOptions.CultureInvariant;
    static readonly Regex Asks=new(@"^(?:que (?:es|son|significan?|quiere decir|quieren decir|era|eran|fue|fueron|paso (?:en|con)|causa|hace (?:un|una))|(?:cual|cuales) (?:es|son|fue|era)|quien(?:es)? (?:es|son|fue|fueron|era|invento|descubrio|escribio|pinto|gano|creo|dirigio|canta|compuso)|cuando (?:es|fue|nacio|murio|empezo|termino|se (?:invento|descubrio|celebra|fundo)|sale|juega)|donde (?:queda|se encuentra|nacio|murio)|por que(?! no (?:abre|sirve|funciona|puedo))|como (?:se (?:hace|hacen|dice|escribe|llama|prepara|calcula|usa|juega|pronuncia)|funcionan?|hacer|hago|puedo|es que)|cuant[oa]s? (?:mide|pesa|cuesta|vale|dura|vive|gana|tarda|habitantes|personas|paises|planetas|calorias)|(?:significado|definicion) de|define|explicame (?:que|como|por que)|dime (?:que (?:es|son|significa)|quien (?:es|fue))|what (?:is|are|was|were|does|causes)|what's|whats|who (?:is|was|are|were|invented|discovered|wrote|won)|when (?:is|was|did)|where (?:is|are)(?! (?:my|the file))|why (?:is|are|do|does|did)|how (?:does|do|to|can|much does|tall|old|far|many)|(?:meaning|definition) of|define|explain (?:what|how|why)) \S",Plain),
        // Theirs, of this computer or of Scout, or what is sounding now.
        Theirs=new(@"\b(?:mi|mis|mio|mia|mios|mias|tengo|tenemos|tenia|guarde|puse|deje|escribi|descargue|nuestr[oa]s?|tu|tus|scout|my|mine|our|i|we|eso|esto|esta|este|estas|estos|esa|ese|this|that|it|archivos?|carpetas?|documentos?|pdfs?|fotos?|capturas?|contrato|factura|apuntes|files?|folders?|documents?|photos?|compu|computadora|equipo|pantalla|bateria|hoy|manana|cancion|song|today|tomorrow|hora|time|dia)\b|\d+ ?(?:[-+*/x×÷%=]|por|mas|entre|menos) ?\d",Plain),
        Named=new(@"\.\w{2,4}$",Plain);

    /// <summary>What to look for on the internet, or null when it is not such a question.</summary>
    internal static string? Of(string text)
    {
        string asked=VoiceIntentPolicy.ExtractCommandAfterWakePhrase(text).Trim(' ','¿','?','¡','!','.',',');
        string plain=Regex.Replace(Ranking.Normalize(asked),@"[\s,;:¿?¡!«»""]+"," ").Trim();
        plain=Regex.Replace(plain,@"^(?:(?:oye|hey|scout|por favor|sabes|me puedes decir|puedes decirme|quiero saber|do you know|tell me) )+","");
        return Asks.IsMatch(plain)&&!Theirs.IsMatch(plain)&&!Named.IsMatch(plain)?asked:null;
    }
}
