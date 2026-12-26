using System.Globalization;
using System.Text;
namespace Scout.Core;
public static partial class Ranking
{
    const int EmptyQueryScore = 100;
    const int ExactMatchScore = 2000;
    const int PrefixMatchScore = 1400;
    const int WordPrefixMatchScore = 1100;
    const int SubstringMatchScore = 800;
    const int AllTokenPrefixMatchScore = 500;
    const int FuzzyPrefixMatchScore = 300;
    const int AuxiliaryPenaltyScore = 650;
    const int MinSubstringOrFuzzyLength = 4;
    const int MaxFuzzyGaps = 3;
    const int MaxUseBoostCount = 20;
    const int UseBoostMultiplier = 8;
    const int MaxTitleLengthPenalty = 100;
    const int StackTokenCapacity = 16;

    public static string Normalize(string text)
    {
        if (System.Text.Ascii.IsValid(text))
        {
            foreach (char c in text)
            {
                if ((uint)(c - 'A') <= ('Z' - 'A'))
                {
                    return text.ToLowerInvariant();
                }
            }
            return text;
        }

        var output = new StringBuilder(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                output.Append(char.ToLowerInvariant(c));
            }
        }
        return output.ToString().Normalize(NormalizationForm.FormC);
    }

    public static int Score(string title, string query, int uses = 0, string aliases = "")
        => ScoreCore(title, query, uses, aliases, applyAuxiliaryPenalty: true);

    /// <summary>Scores a title/alias pair without per-call regex or token-string allocations.</summary>
    internal static int ScoreCore(string title, string query, int uses, string aliases, bool applyAuxiliaryPenalty)
    {
        var name = Normalize(title);
        var q = Normalize(query.Trim());
        int score;
        if (q.Length == 0)
        {
            score = EmptyQueryScore;
        }
        else if (string.Equals(name, q, StringComparison.Ordinal))
        {
            score = ExactMatchScore;
        }
        else if (name.StartsWith(q, StringComparison.Ordinal))
        {
            score = PrefixMatchScore;
        }
        else
        {
            bool singleContinuousWord = IsAllLettersOrDigits(q);
            var normalizedAliases = aliases.Length == 0 ? string.Empty : Normalize(aliases);
            if (singleContinuousWord && (HasWordWithPrefix(name, q) || (normalizedAliases.Length > 0 && HasWordWithPrefix(normalizedAliases, q))))
            {
                score = WordPrefixMatchScore;
            }
            else
            {
                Span<(int Start, int Length)> stackTokens = stackalloc (int, int)[StackTokenCapacity];
                List<(int Start, int Length)>? heapTokens = null;
                int tokenCount = CollectTokens(q, stackTokens, ref heapTokens);
                // Short input is a word prefix, never an arbitrary interior syllable:
                // "que" must not offer Bloquear equipo or VisualizeQueue.
                if (tokenCount == 1 && q.Length >= MinSubstringOrFuzzyLength && name.Contains(q, StringComparison.Ordinal))
                {
                    score = SubstringMatchScore;
                }
                else if (tokenCount > 0 && AllTokensMatchWordPrefix(q, stackTokens, heapTokens, tokenCount, name, normalizedAliases))
                {
                    score = AllTokenPrefixMatchScore;
                }
                else if (q.Length >= MinSubstringOrFuzzyLength && tokenCount == 1 && (HasFuzzyPrefix(name, q) || (normalizedAliases.Length > 0 && HasFuzzyPrefix(normalizedAliases, q))))
                {
                    score = FuzzyPrefixMatchScore;
                }
                else
                {
                    return int.MinValue;
                }
            }
        }

        if (applyAuxiliaryPenalty)
        {
            score -= AuxiliaryPenalty(name);
        }
        return score + Math.Min(uses, MaxUseBoostCount) * UseBoostMultiplier - Math.Min(title.Length, MaxTitleLengthPenalty);
    }

    static bool IsAllLettersOrDigits(ReadOnlySpan<char> text)
    {
        foreach (char c in text)
        {
            if (!char.IsLetterOrDigit(c))
            {
                return false;
            }
        }
        return true;
    }

    static bool HasWordWithPrefix(ReadOnlySpan<char> text, ReadOnlySpan<char> prefix)
    {
        int i = 0;
        while (i < text.Length)
        {
            while (i < text.Length && !char.IsLetterOrDigit(text[i]))
            {
                i++;
            }
            if (i >= text.Length)
            {
                break;
            }

            int start = i;
            while (i < text.Length && char.IsLetterOrDigit(text[i]))
            {
                i++;
            }

            if (text.Slice(start, i - start).StartsWith(prefix, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    static int CollectTokens(ReadOnlySpan<char> text, Span<(int Start, int Length)> stackTokens, ref List<(int Start, int Length)>? heapTokens)
    {
        int count = 0;
        int i = 0;
        while (i < text.Length)
        {
            while (i < text.Length && !char.IsLetterOrDigit(text[i]))
            {
                i++;
            }
            if (i >= text.Length)
            {
                break;
            }

            int start = i;
            while (i < text.Length && char.IsLetterOrDigit(text[i]))
            {
                i++;
            }

            var token = (start, i - start);
            if (heapTokens is null && count < stackTokens.Length)
            {
                stackTokens[count] = token;
            }
            else
            {
                if (heapTokens is null)
                {
                    heapTokens = new List<(int Start, int Length)>(count + 8);
                    for (int k = 0; k < count; k++)
                    {
                        heapTokens.Add(stackTokens[k]);
                    }
                }
                heapTokens.Add(token);
            }
            count++;
        }
        return count;
    }

    static bool AllTokensMatchWordPrefix(
        ReadOnlySpan<char> q,
        Span<(int Start, int Length)> stackTokens,
        List<(int Start, int Length)>? heapTokens,
        int tokenCount,
        ReadOnlySpan<char> name,
        ReadOnlySpan<char> normalizedAliases)
    {
        for (int i = 0; i < tokenCount; i++)
        {
            var (start, length) = heapTokens is null ? stackTokens[i] : heapTokens[i];
            var token = q.Slice(start, length);
            if (!HasWordWithPrefix(name, token) && (normalizedAliases.Length == 0 || !HasWordWithPrefix(normalizedAliases, token)))
            {
                return false;
            }
        }
        return true;
    }

    static bool HasFuzzyPrefix(ReadOnlySpan<char> text, ReadOnlySpan<char> query)
    {
        int i = 0;
        while (i < text.Length)
        {
            while (i < text.Length && !char.IsLetterOrDigit(text[i]))
            {
                i++;
            }
            if (i >= text.Length)
            {
                break;
            }

            int start = i;
            while (i < text.Length && char.IsLetterOrDigit(text[i]))
            {
                i++;
            }

            if (FuzzyPrefix(text.Slice(start, i - start), query))
            {
                return true;
            }
        }
        return false;
    }

    public const int MinTypoTermLength = 5;

    /// <summary>Allocation-free Damerau-Levenshtein distance &lt;= 1 (1 substitution, insertion, deletion,
    /// or adjacent transposition) on normalized word tokens of length &gt;= 5.</summary>
    public static bool IsWithinOneTypo(ReadOnlySpan<char> word, ReadOnlySpan<char> query)
    {
        if (query.Length < MinTypoTermLength || word.Length < MinTypoTermLength - 1)
        {
            return false;
        }

        int diff = word.Length - query.Length;
        if (diff is < -1 or > 1)
        {
            return false;
        }

        int i = 0;
        int j = 0;
        while (i < word.Length && j < query.Length && word[i] == query[j])
        {
            i++;
            j++;
        }

        if (i == word.Length && j == query.Length)
        {
            return true;
        }

        if (diff == 0)
        {
            // Adjacent transposition: ab vs ba
            if (i + 1 < word.Length && word[i] == query[j + 1] && word[i + 1] == query[j])
            {
                return word.Slice(i + 2).SequenceEqual(query.Slice(j + 2));
            }
            // Single substitution
            return word.Slice(i + 1).SequenceEqual(query.Slice(j + 1));
        }

        if (diff == 1)
        {
            // One extra character in word (deletion in query)
            return word.Slice(i + 1).SequenceEqual(query.Slice(j));
        }

        // diff == -1: one extra character in query (insertion in query)
        return word.Slice(i).SequenceEqual(query.Slice(j + 1));
    }

    /// <summary>Returns true if every query token matches a word in <paramref name="normalizedText"/>
    /// by prefix or by Damerau-Levenshtein distance &lt;= 1 (for tokens &gt;= 5 chars).</summary>
    public static bool MatchesAllTokensWithTypoTolerance(ReadOnlySpan<char> normalizedText, IReadOnlyList<string> normalizedQueryTokens)
    {
        if (normalizedQueryTokens.Count == 0)
        {
            return false;
        }

        for (int t = 0; t < normalizedQueryTokens.Count; t++)
        {
            var token = normalizedQueryTokens[t].AsSpan();
            if (token.Length == 0) continue;

            bool matched = false;
            int i = 0;
            while (i < normalizedText.Length)
            {
                while (i < normalizedText.Length && !char.IsLetterOrDigit(normalizedText[i])) i++;
                if (i >= normalizedText.Length) break;
                int start = i;
                while (i < normalizedText.Length && char.IsLetterOrDigit(normalizedText[i])) i++;
                var word = normalizedText.Slice(start, i - start);
                if (word.StartsWith(token, StringComparison.Ordinal) || IsWithinOneTypo(word, token))
                {
                    matched = true;
                    break;
                }
            }

            if (!matched)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Raycast/Spotlight-style allocation-free acronym &amp; camelCase-initials matcher for filenames
    /// (e.g. "cms" -&gt; "computeMotorSpeed.cs", "pa" -&gt; "Presupuesto_Anual.xlsx").</summary>
    public static bool MatchesInitialism(ReadOnlySpan<char> rawFileName, ReadOnlySpan<char> normalizedQuery)
    {
        if (normalizedQuery.Length is < 2 or > 8)
        {
            return false;
        }
        for (int q = 0; q < normalizedQuery.Length; q++)
        {
            if (!char.IsLetter(normalizedQuery[q]))
            {
                return false;
            }
        }

        int dot = rawFileName.LastIndexOf('.');
        var stem = dot > 0 ? rawFileName.Slice(0, dot) : rawFileName;
        if (stem.Length < normalizedQuery.Length)
        {
            return false;
        }

        Span<char> initials = stackalloc char[16];
        int count = 0;
        bool prevSep = true;
        for (int i = 0; i < stem.Length && count < initials.Length; i++)
        {
            char c = stem[i];
            if (!char.IsLetterOrDigit(c))
            {
                prevSep = true;
                continue;
            }

            bool isCamelStart = !prevSep && i > 0 && char.IsUpper(c) && char.IsLower(stem[i - 1]);
            if ((prevSep || isCamelStart) && char.IsLetter(c))
            {
                initials[count++] = char.ToLowerInvariant(c);
            }
            prevSep = false;
        }

        if (count < normalizedQuery.Length)
        {
            return false;
        }

        return initials.Slice(0, count).StartsWith(normalizedQuery, StringComparison.Ordinal);
    }

    static readonly string[] AuxiliaryNames = ["activate ", "deactivate ", "uninstall", "desinstalar", "activation", "documentation", "release notes"];

    internal static int AuxiliaryPenalty(string normalizedTitle)
    {
        for (int i = 0; i < AuxiliaryNames.Length; i++)
        {
            if (normalizedTitle.Contains(AuxiliaryNames[i], StringComparison.Ordinal))
            {
                return AuxiliaryPenaltyScore;
            }
        }
        return 0;
    }

    static bool FuzzyPrefix(ReadOnlySpan<char> word, ReadOnlySpan<char> query)
    {
        if (word.Length < query.Length)
        {
            return false;
        }

        if (word[0] != query[0])
        {
            if (query.Length < MinSubstringOrFuzzyLength)
            {
                return false;
            }
            // Support 1st-char transposition (e.g. "ontepad" -> "notepad") or 1st-char substitution ("motepad" -> "notepad").
            if (word[0] == query[1] && word[1] == query[0] && word[2..query.Length].SequenceEqual(query[2..]))
            {
                return true;
            }
            return word[1..query.Length].SequenceEqual(query[1..]);
        }

        int at = 1;
        int gaps = 0;
        bool subsequence = true;
        for (int i = 1; i < query.Length; i++)
        {
            int relative = word[at..].IndexOf(query[i]);
            if (relative < 0)
            {
                subsequence = false;
                break;
            }

            gaps += relative;
            if (gaps > MaxFuzzyGaps)
            {
                subsequence = false;
                break;
            }

            at += relative + 1;
        }
        if (subsequence)
        {
            return true;
        }

        if (query.Length >= MinSubstringOrFuzzyLength)
        {
            // Support a single adjacent transposition inside a prefix (e.g. "chorme" -> "chrome").
            for (int k = 1; k + 1 < query.Length; k++)
            {
                if (word[k] != query[k])
                {
                    return word[k] == query[k + 1]
                        && word[k + 1] == query[k]
                        && word[(k + 2)..query.Length].SequenceEqual(query[(k + 2)..]);
                }
            }
        }
        return false;
    }
}
/// <summary>A launcher command. <see cref="Title"/> and <see cref="Detail"/> are the Spanish catalog texts (also
/// the search title); <see cref="TitleText"/> and <see cref="DetailText"/> are their UI strings when the command has them.</summary>
public sealed record CommandSpec(string Id,string Title,string Category,string Glyph,string Detail,string Aliases="",bool Confirm=false)
{
    public CommandSpec(string Id,UiString Title,string Category,string Glyph,UiString Detail,string Aliases="",bool Confirm=false)
        :this(Id,Title.Spanish,Category,Glyph,Detail.Spanish,Aliases,Confirm){TitleText=Title;DetailText=Detail;}
    public UiString? TitleText {get;init;}
    public UiString? DetailText {get;init;}
}
public static class CommandCatalog
{
    public static IReadOnlyList<CommandSpec> All { get; }=Build();
    static List<CommandSpec> Build()
    {
        var list=new List<CommandSpec> {
            new("lock",UiStrings.CommandLockTitle,CommandCategories.Session,"\uE72E",UiStrings.CommandLockDetail,"lock workstation"),
            new("restart",UiStrings.CommandRestartTitle,CommandCategories.Power,"\uE777",UiStrings.CommandRestartDetail,"restart reboot",true),
            new("shutdown",UiStrings.CommandShutdownTitle,CommandCategories.Power,"\uE7E8",UiStrings.CommandShutdownDetail,"shutdown power off",true),
            new("sleep",UiStrings.CommandSleepTitle,CommandCategories.Power,"\uE708",UiStrings.CommandSleepDetail,"sleep suspend",true),
            new("hibernate",UiStrings.CommandHibernateTitle,CommandCategories.Power,"\uE708",UiStrings.CommandHibernateDetail,"hibernate",true),
            new("signout",UiStrings.CommandSignoutTitle,CommandCategories.Session,"\uE748",UiStrings.CommandSignoutDetail,"sign out log out",true),
            new("desktop",UiStrings.CommandDesktopTitle,CommandCategories.Windows,"\uE8A7",UiStrings.CommandDesktopDetail,"show desktop"),
            new("close-active",UiStrings.CommandCloseActiveTitle,CommandCategories.Windows,"\uE8BB",UiStrings.CommandCloseActiveDetail,"quit active app close application",true),
            new("close-all",UiStrings.CommandCloseAllTitle,CommandCategories.Windows,"\uE8BB",UiStrings.CommandCloseAllDetail,"quit all apps",true),
            new("close-others",UiStrings.CommandCloseOthersTitle,CommandCategories.Windows,"\uE8BB",UiStrings.CommandCloseOthersDetail,"quit all apps except frontmost",true),
            new("window-maximize",UiStrings.CommandWindowMaximizeTitle,CommandCategories.Windows,"\uE922",UiStrings.CommandWindowMaximizeDetail,"maximize zoom ventana maxima"),
            new("window-minimize",UiStrings.CommandWindowMinimizeTitle,CommandCategories.Windows,"\uE921",UiStrings.CommandWindowMinimizeDetail,"minimize hide ventana minimiza"),
            new("window-restore",UiStrings.CommandWindowRestoreTitle,CommandCategories.Windows,"\uE923",UiStrings.CommandWindowRestoreDetail,"restore unmaximize unminimize ventana restaurar"),
            new("window-snap-left",UiStrings.CommandWindowSnapLeftTitle,CommandCategories.Windows,"\uE8A9",UiStrings.CommandWindowSnapLeftDetail,"snap left half split screen mitad izquierda acoplar"),
            new("window-snap-right",UiStrings.CommandWindowSnapRightTitle,CommandCategories.Windows,"\uE8AA",UiStrings.CommandWindowSnapRightDetail,"snap right half split screen mitad derecha acoplar"),
            new("mute",UiStrings.CommandMuteTitle,CommandCategories.Audio,"\uE74F",UiStrings.CommandMuteDetail,"mute unmute sound"),
            new("volume-up",UiStrings.CommandVolumeUpTitle,CommandCategories.Audio,"\uE767",UiStrings.CommandVolumeUpDetail,"volume up sound"),
            new("volume-down",UiStrings.CommandVolumeDownTitle,CommandCategories.Audio,"\uE767",UiStrings.CommandVolumeDownDetail,"volume down sound"),
            new("play-pause",UiStrings.CommandPlayPauseTitle,CommandCategories.Media,"\uE768",UiStrings.CommandPlayPauseDetail,"toggle play pause media"),
            new("media-next",UiStrings.CommandMediaNextTitle,CommandCategories.Media,"\uE893",UiStrings.CommandMediaNextDetail,"next track"),
            new("media-prev",UiStrings.CommandMediaPrevTitle,CommandCategories.Media,"\uE892",UiStrings.CommandMediaPrevDetail,"previous track"),
            new("clipboard-clear",UiStrings.CommandClipboardClearTitle,CommandCategories.Utilities,"\uE77F",UiStrings.CommandClipboardClearDetail,"clear clipboard",true),
            new("recycle-empty",UiStrings.CommandRecycleEmptyTitle,CommandCategories.Utilities,"\uE74D",UiStrings.CommandRecycleEmptyDetail,"empty recycle bin"),
            new("settings",UiStrings.CommandSettingsTitle,CommandCategories.Settings,"\uE713",UiStrings.CommandSettingsDetail,"settings"),
            new("settings-sound",UiStrings.CommandSettingsSoundTitle,CommandCategories.Settings,"\uE767",UiStrings.CommandSettingsSoundDetail,"sound settings"),
            new("settings-display",UiStrings.CommandSettingsDisplayTitle,CommandCategories.Settings,"\uE7F4",UiStrings.CommandSettingsDisplayDetail,"display settings"),
            new("settings-wifi",UiStrings.CommandSettingsWifiTitle,CommandCategories.Settings,"\uE701",UiStrings.CommandSettingsWifiDetail,"wifi network"),
            new("settings-bluetooth",UiStrings.CommandSettingsBluetoothTitle,CommandCategories.Settings,"\uE702",UiStrings.CommandSettingsBluetoothDetail,"bluetooth"),
            new("settings-power",UiStrings.CommandSettingsPowerTitle,CommandCategories.Settings,"\uE7E8",UiStrings.CommandSettingsPowerDetail,"battery power settings"),
            new("settings-apps",UiStrings.CommandSettingsAppsTitle,CommandCategories.Settings,"\uE71D",UiStrings.CommandSettingsAppsDetail,"installed apps uninstall"),
            new("taskmgr",UiStrings.CommandTaskmgrTitle,CommandCategories.Tools,"\uE9D9",UiStrings.CommandTaskmgrDetail,"task manager"),
            new("explorer",UiStrings.CommandExplorerTitle,CommandCategories.Tools,"\uE8B7",UiStrings.CommandExplorerDetail,"file explorer"),
            new("terminal",UiStrings.CommandTerminalTitle,CommandCategories.Tools,"\uE756",UiStrings.CommandTerminalDetail,"terminal powershell"),
            new("screenshot",UiStrings.CommandScreenshotTitle,CommandCategories.Tools,"\uE8A7",UiStrings.CommandScreenshotDetail,"screenshot snip captura de pantalla capturar pantalla herramienta recortes"),
            new("downloads",UiStrings.CommandDownloadsTitle,CommandCategories.Folders,"\uE896",UiStrings.CommandDownloadsDetail,"downloads"),
            new("documents",UiStrings.CommandDocumentsTitle,CommandCategories.Folders,"\uE8A5",UiStrings.CommandDocumentsDetail,"documents"),
            new("desktop-folder",UiStrings.CommandDesktopFolderTitle,CommandCategories.Folders,"\uE8B7",UiStrings.CommandDesktopFolderDetail,"desktop folder"),
            new("scout-folders",UiStrings.CommandScoutFoldersTitle,CommandCategories.Scout,"\uE8B7",UiStrings.CommandScoutFoldersDetail,"projects index folders carpetas proyectos scout"),
            new("scout-index",UiStrings.CommandScoutIndexTitle,CommandCategories.Scout,"\uE72C",UiStrings.CommandScoutIndexDetail,"refresh index actualizar indice scout"),
            new("scout-pause",UiStrings.CommandScoutPauseTitle,CommandCategories.Scout,"\uE769",UiStrings.CommandScoutPauseDetail,"pause indexing pausar indice indexacion scout"),
            new("scout-exit",UiStrings.CommandScoutExitTitle,CommandCategories.Scout,"\uE8BB",UiStrings.CommandScoutExitDetail,"quit scout exit",true)
        };
        foreach(var percent in new[]{0,25,50,75,100})
            list.Add(new($"volume-{percent}",ScoutLocalization.Get(UiStrings.CommandVolumeAt,"es-MX",percent),CommandCategories.Audio,"\uE767",UiStrings.CommandVolumeDetail.Spanish,$"set volume {percent}"){DetailText=UiStrings.CommandVolumeDetail});
        foreach(var percent in new[]{25,50,75,100})
            list.Add(new($"brightness-{percent}",ScoutLocalization.Get(UiStrings.CommandBrightnessAt,"es-MX",percent),CommandCategories.Screen,"\uE706",UiStrings.CommandBrightnessDetail.Spanish,$"brightness {percent}"){DetailText=UiStrings.CommandBrightnessDetail});
        list.AddRange(QuickToggles.Commands);
        list.AddRange(WindowsSystemCommands.Commands);
        list.AddRange(SettingsCatalog.Commands);
        list.AddRange(ScoutActions.All);
        list.AddRange(ScoutPreferenceCatalog.All.Select(entry=>entry.Command));
        return list.Select(c=>c with{Aliases=c.Aliases+" "+ActionLanguageCatalog.Aliases(c.Id)+" "+CommandLocalization.Title(c,"en-US")}).ToList();
    }
}
