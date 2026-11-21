using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Scout.Core;

/// <summary>Stable action IDs and editable language data, independent of Windows' UI language.</summary>
public static partial class ActionLanguageCatalog
{
    static readonly Dictionary<string, string> joinedAliases = Load();
    static readonly ConditionalWeakTable<CommandSpec, string> preparedAliases = new();

    static Dictionary<string, string> Load()
    {
        using var stream = typeof(ActionLanguageCatalog).Assembly.GetManifestResourceStream("Scout.Core.ActionLanguages.json")!;
        var raw = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(stream)!;
        var result = new Dictionary<string, string>(raw.Count, StringComparer.Ordinal);
        foreach (var (id, languages) in raw)
        {
            result[id] = string.Join(' ', languages.Values);
        }
        return result;
    }

    public static string Aliases(string id) =>
        joinedAliases.TryGetValue(id, out var value) ? value : "";

    static string CombinedAliases(CommandSpec command) => preparedAliases.GetValue(command, static c =>
    {
        var extra = WindowsSystemCommands.SupplementalSearchAliases(c.Id);
        var aliases = extra.Length == 0 ? c.Aliases : c.Aliases + " " + extra;
        return aliases.Length == 0 ? string.Empty : Ranking.Normalize(aliases);
    });

    static readonly HashSet<string> invocation = new(
        ("configuracion configuraciones ajustes ajuste configurar configuration configurations settings setting setup preferences preferencias opciones options " +
        "abrir abre abrirme abreme mostrar muestra muestrame ver cambiar de del la el las los a al en para por favor ejecutar ejecuta lanzar lanza " +
        "open show change configure the of for please launch run " +
        "parametres reglage reglages configuration ouvrir afficher du des le les " +
        "einstellungen einstellung offnen anzeigen von der die das " +
        "configuracao configuracoes definicoes abrir mostrar da do dos das " +
        "impostazioni impostazione aprire mostra delle della di").Split(' ', StringSplitOptions.RemoveEmptyEntries),
        StringComparer.Ordinal);

    [GeneratedRegex(@"[\p{L}\p{N}]+", RegexOptions.CultureInvariant)]
    private static partial Regex WordRegex();

    static readonly HashSet<string> openInvocation = new(
        ("abrir abre abrirme abreme mostrar muestra muestrame ejecutar ejecuta lanzar lanza open show launch run por favor please").Split(' ', StringSplitOptions.RemoveEmptyEntries),
        StringComparer.Ordinal);

    static bool IsNegationWord(string word) =>
        word is "no" or "not" or "ne" or "nicht" or "nao" or "non";

    static List<string> ExtractWords(string query)
    {
        string normalized = Ranking.Normalize(query);
        var words = new List<string>();
        foreach (var match in WordRegex().EnumerateMatches(normalized.AsSpan()))
        {
            words.Add(normalized.Substring(match.Index, match.Length));
        }
        return words;
    }

    public static string Subject(string query)
    {
        var words = ExtractWords(query);
        if (words.Any(IsNegationWord))
        {
            return string.Join(' ', words);
        }

        return string.Join(' ', words.Where(w => !invocation.Contains(w)));
    }

    static string OpenSubject(string query)
    {
        var words = ExtractWords(query);
        if (words.Count == 0 || words.Any(IsNegationWord))
        {
            return "";
        }

        var filtered = new List<string>(words.Count);
        foreach (var word in words)
        {
            if (!openInvocation.Contains(word))
            {
                filtered.Add(word);
            }
        }
        // Only retry when an opening verb was actually stripped and a subject remains.
        if (filtered.Count == words.Count || filtered.Count == 0)
        {
            return "";
        }
        return string.Join(' ', filtered);
    }

    internal static (string Subject, string OpenSubject) PrepareSubjects(string query)
    {
        var words = ExtractWords(query);
        if (words.Count == 0)
        {
            return ("", "");
        }
        for (int i = 0; i < words.Count; i++)
        {
            if (IsNegationWord(words[i]))
            {
                return (string.Join(' ', words), "");
            }
        }

        var subjectWords = new List<string>(words.Count);
        var openWords = new List<string>(words.Count);
        for (int i = 0; i < words.Count; i++)
        {
            string word = words[i];
            if (!invocation.Contains(word))
            {
                subjectWords.Add(word);
            }
            if (!openInvocation.Contains(word))
            {
                openWords.Add(word);
            }
        }
        string subject = subjectWords.Count == 0 ? "" : string.Join(' ', subjectWords);
        string openSubject = openWords.Count == words.Count || openWords.Count == 0 ? "" : string.Join(' ', openWords);
        return (subject, openSubject);
    }

    public static int Score(CommandSpec command, string query, int uses)
    {
        var aliases = CombinedAliases(command);
        int literal = Ranking.Score(command.Title, query, uses, aliases);
        if (command.Id.StartsWith("win:", StringComparison.Ordinal))
        {
            var subject = Subject(query);
            if (subject.Length == 0)
            {
                return literal;
            }

            int intent = Ranking.Score(command.Title, subject, uses, aliases);
            return Math.Max(literal, intent);
        }

        if (literal != int.MinValue)
        {
            return literal;
        }

        // For non-win commands, strip only opening verbs when literal matching fails;
        // never strip configuration/settings terms so "configurar lupa" keeps win:magnifier.
        var openSubject = OpenSubject(query);
        if (openSubject.Length == 0)
        {
            return literal;
        }

        return Ranking.Score(command.Title, openSubject, uses, aliases);
    }

    internal static int Score(CommandSpec command, string query, int uses, string subject, string openSubject)
    {
        var aliases = CombinedAliases(command);
        int literal = Ranking.Score(command.Title, query, uses, aliases);
        if (command.Id.StartsWith("win:", StringComparison.Ordinal))
        {
            if (subject.Length == 0)
            {
                return literal;
            }

            int intent = Ranking.Score(command.Title, subject, uses, aliases);
            return Math.Max(literal, intent);
        }

        if (literal != int.MinValue || openSubject.Length == 0)
        {
            return literal;
        }

        return Ranking.Score(command.Title, openSubject, uses, aliases);
    }
}
