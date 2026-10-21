using System.Text.Json;
using System.Text.RegularExpressions;

namespace Scout.Core;

/// <summary>Stable action IDs and editable language data, independent of Windows' UI language.</summary>
public static class ActionLanguageCatalog
{
    static readonly Dictionary<string,Dictionary<string,string>> entries=Load();
    static Dictionary<string,Dictionary<string,string>> Load()
    {
        using var stream=typeof(ActionLanguageCatalog).Assembly.GetManifestResourceStream("Scout.Core.ActionLanguages.json")!;
        return JsonSerializer.Deserialize<Dictionary<string,Dictionary<string,string>>>(stream)!;
    }
    public static string Aliases(string id)=>entries.TryGetValue(id,out var languages)?string.Join(' ',languages.Values):"";
    static readonly HashSet<string> invocation=new(("configuracion configuraciones ajustes ajuste configurar configuration configurations settings setting setup preferences preferencias opciones options " +
        "abrir abre abrirme mostrar muestra ver cambiar de del la el las los a al en para por favor " +
        "open show change configure the of for please " +
        "parametres reglage reglages configuration ouvrir afficher du des le les " +
        "einstellungen einstellung offnen anzeigen von der die das " +
        "configuracao configuracoes definicoes abrir mostrar da do dos das " +
        "impostazioni impostazione aprire mostra delle della di").Split(' ',StringSplitOptions.RemoveEmptyEntries));
    public static string Subject(string query)
    {
        var words=Regex.Matches(Ranking.Normalize(query),@"[\p{L}\p{N}]+").Select(m=>m.Value).ToArray();
        if(words.Any(w=>w is "no" or "not" or "ne" or "nicht" or "nao" or "non"))return query;
        return string.Join(' ',words.Where(w=>!invocation.Contains(w)));
    }
    public static int Score(CommandSpec command,string query,int uses)
    {
        int literal=Ranking.Score(command.Title,query,uses,command.Aliases);
        if(!command.Id.StartsWith("win:",StringComparison.Ordinal))return literal;
        var subject=Subject(query);
        if(subject.Length==0)return literal;
        int intent=Ranking.Score(command.Title,subject,uses,command.Aliases);
        return Math.Max(literal,intent);
    }
}
