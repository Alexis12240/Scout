namespace Scout.Core;

public sealed record LauncherActivity(bool SemanticBusy,bool SemanticPaused,bool Indexing,bool Paused,bool Querying,bool ModelLoaded,string SemanticMode);

/// <summary>Origin of a discovered launcher application candidate.</summary>
public enum AppCandidateSource
{
    Shortcut,
    Registered,
    PowerShell,
    Shell
}

/// <summary>Application discovery candidate prior to health filtering and deduplication.</summary>
public sealed record AppCatalogCandidate(
    Hit Hit,
    AppCandidateSource Source,
    string? TargetPath = null,
    bool HasDarwinId = false,
    bool HasAppUserModelId = false,
    bool HasIdListOnly = false);

/// <summary>Origin category of a Spotlight-style best-match recommendation.</summary>
public enum BestMatchSource
{
    Favorite,
    Application,
    Command,
    Document
}

/// <summary>Strongest unambiguous launcher match across favorites, applications, commands, and documents.</summary>
public sealed record LauncherBestMatch(Hit Hit, BestMatchSource Source, int RankScore);

/// <summary>Launcher eligibility and ordering over captured metadata; execution,
/// icons, shell integration and control publication stay in platform adapters.</summary>
public static class LauncherSelection
{
    static readonly HashSet<string> AuxiliaryRegisteredStems = new(StringComparer.OrdinalIgnoreCase)
    {
        "uninstall",
        "uninst",
        "uninstaller",
        "setup",
        "install",
        "installer",
        "updater",
        "autoupdate",
        "autoupdater",
        "crashreporter",
        "crashhandler",
        "maintenancetool",
        "vcredist",
        "dxsetup",
        "msiexec",
        "squirrel"
    };

    static readonly string[] AuxiliaryRegisteredTitlePrefixes =
    {
        "uninstall ",
        "desinstalar ",
        "uninstaller ",
        "desinstalador "
    };

    static readonly HashSet<string> AuxiliaryRegisteredExactTitles = new(StringComparer.Ordinal)
    {
        "uninstall",
        "uninstaller",
        "desinstalar",
        "desinstalador",
        "setup",
        "installer",
        "install",
        "updater"
    };

    static readonly HashSet<string> PermanentlyFilteredCommands = new(StringComparer.Ordinal)
    {
        "settings-sound",
        "settings-display",
        "settings-wifi",
        "settings-bluetooth",
        "settings-power",
        "settings-apps"
    };

    static readonly CommandSpec[] ActiveCommands =
        CommandCatalog.All.Where(c => !PermanentlyFilteredCommands.Contains(c.Id)).ToArray();

    /// <summary>The commands that a search can find.</summary>
    public static IReadOnlyList<CommandSpec> SearchableCommands => ActiveCommands;

    static readonly IReadOnlyList<CommandSpec> DefaultHomeCommands = Array.AsReadOnly(
        new[] { "scout-status", "scout-favorites", "scout-preferences", "desktop", "play-pause" }
            .Select(id => CommandCatalog.All.Single(c => c.Id == id))
            .ToArray());

    public static IReadOnlyList<Favorite> Favorites(IEnumerable<Favorite> favorites,string query)
        =>favorites.Where(f=>query.Length==0||(!string.IsNullOrWhiteSpace(f.Alias)&&FavoriteRules.Alias(f.Alias).StartsWith(FavoriteRules.Alias(query)))||Ranking.Score(f.Title,query)>int.MinValue)
            .OrderByDescending(f=>query.Length>0&&FavoriteRules.Alias(f.Alias)==FavoriteRules.Alias(query)).ToArray();
    public static IReadOnlyList<UsageItem> Suggestions(IEnumerable<UsageItem> suggestions,string query)
        =>suggestions.Where(u=>query.Length==0||Ranking.Score(u.Title,query)>int.MinValue).ToArray();
    public static IReadOnlyList<Hit> Applications(IEnumerable<Hit> applications,string query,string mode,IReadOnlyDictionary<string,int> uses,IReadOnlyCollection<string> recent,AssistantIntent? resolvedIntent=null)
    {
        if(mode is not (SearchModes.All or SearchModes.Apps))return [];
        var assistantIntent = resolvedIntent ?? AssistantIntentResolver.Resolve(query);
        string effectiveQuery = assistantIntent is { Kind: AssistantIntentKind.AppLaunch, AppQuery: { Length: > 0 } appQuery }
            ? appQuery
            : query;
        string normalizedQuery = Ranking.Normalize(effectiveQuery);
        string launchQuery = ApplicationSearch.NormalizeQuery(effectiveQuery);
        bool emptyQuery = effectiveQuery.Length == 0;
        bool hasUses = uses.Count > 0;
        bool hasPowerShell = emptyQuery || normalizedQuery.Contains("powershell", StringComparison.Ordinal);
        bool isPwsh = normalizedQuery == "pwsh";
        int Score(Hit h)
        {
            if (h.Title == "PowerShell 7" && isPwsh)
            {
                return 1500;
            }
            var score = ApplicationSearch.ScorePrepared(h.Title, launchQuery, hasUses ? uses.GetValueOrDefault(h.Path) : 0);
            if (score == int.MinValue)
            {
                return score;
            }
            if (h.Title == "PowerShell 7" && hasPowerShell)
            {
                score += 180;
            }
            if (emptyQuery && recent.Contains(h.Path))
            {
                score += 250;
            }
            return score;
        }
        return applications.Select(h=>(Hit:h,Score:Score(h))).Where(x=>x.Score!=int.MinValue)
            .OrderByDescending(x=>x.Score).ThenBy(x=>x.Hit.Title).Take(mode==SearchModes.Apps?60:emptyQuery?7:10).Select(x=>x.Hit).ToArray();
    }
    public static IReadOnlyList<CommandSpec> Commands(string query,string mode,bool settingsQuery,LauncherActivity activity,IReadOnlyDictionary<string,int> uses,AssistantIntent? resolvedIntent=null)
    {
        if (mode is not (SearchModes.All or SearchModes.System))
        {
            return [];
        }
        if (mode == SearchModes.All && query.Length == 0)
        {
            return DefaultHomeCommands;
        }

        bool isSettingsIntent = WindowsSystemCommands.IsSettingsIntent(query);
        string? exactTool = isSettingsIntent ? null : WindowsSystemCommands.SuggestedIntent(query);
        string? scoutIntent = ScoutActions.Intent(query);
        var assistantIntent = settingsQuery ? null : (resolvedIntent ?? AssistantIntentResolver.Resolve(query));
        string? assistantCommandId = assistantIntent is { Kind: AssistantIntentKind.Command or AssistantIntentKind.QuickToggle }
            ? assistantIntent.CommandId
            : null;
        // Half written it is offered first, and its twin of Windows below.
        string? own = assistantCommandId ?? ScoutPlaces.Find(query)?.Command ?? ScoutPlaces.Begun(query), twin = ScoutPlaces.Twin(own);
        var (subject, openSubject) = ActionLanguageCatalog.PrepareSubjects(query);
        bool hasUses = uses.Count > 0;
        var scored = new List<(CommandSpec Command, int Score)>();

        foreach (var command in ActiveCommands)
        {
            if (!ScoutActions.Available(command.Id, activity.SemanticBusy, activity.SemanticPaused, activity.Indexing, activity.Paused, activity.Querying, activity.ModelLoaded))
            {
                continue;
            }
            if (settingsQuery && !command.Id.StartsWith("win:", StringComparison.Ordinal) && command.Id != "settings" && command.Category != CommandCategories.Scout)
            {
                continue;
            }

            int commandUses = hasUses ? uses.GetValueOrDefault("cmd:" + command.Id) : 0;
            int score = command.Id == exactTool
                ? 2500
                : command.Id == assistantCommandId
                    ? 2600 + Math.Min(commandUses, 20) * 8
                : command.Id == own || command.Id == twin
                    ? 2400
                    : ScoutActions.Score(command, query, commandUses, scoutIntent, subject, openSubject);
            if (score == int.MinValue)
            {
                continue;
            }
            if (command.Id == scoutIntent
                && command.Id is "scout-appearance" or "scout-preferences" or "scout-semantic-settings" or "scout-identity"
                && Ranking.Score(command.Title, query, commandUses, command.Aliases) < 1300)
            {
                score = 1600 + Math.Min(commandUses, 20) * 8;
            }

            // A direct switch does what the Settings page only leads to, as in the Windows panel.
            if (QuickToggles.ReportsInRow(command.Id) || command.Id == QuickToggles.Cast)
            {
                score += 1000;
            }

            var normalizedMode = string.IsNullOrWhiteSpace(activity.SemanticMode) ? null : SemanticModes.Normalize(activity.SemanticMode);
            var resolved = ScoutActions.Mode(command.Id) == normalizedMode
                ? command with { Detail = "Seleccionado · " + command.Detail }
                : command;
            scored.Add((resolved, score));
        }

        var ordered = scored
            .OrderByDescending(x => x.Command.Id == assistantCommandId)
            .ThenByDescending(x => x.Command.Id == exactTool)
            .ThenByDescending(x => x.Command.Id == own)
            .ThenByDescending(x => x.Command.Id == twin)
            .ThenByDescending(x => isSettingsIntent && x.Command.Id.StartsWith("win:", StringComparison.Ordinal))
            .ThenByDescending(x => x.Score)
            .ThenBy(x => x.Command.Title)
            .Select(x => x.Command);
        return mode == SearchModes.All ? ordered.Take(12).ToArray() : ordered.ToArray();
    }

    /// <summary>Returns the single strongest unambiguous match across launcher sources, or null for empty/ambiguous queries.</summary>
    public static LauncherBestMatch? BestMatch(
        string query,
        IEnumerable<Favorite> favorites,
        IEnumerable<Hit> applications,
        IEnumerable<CommandSpec> commands,
        IEnumerable<Hit> documents,
        IReadOnlyDictionary<string, int>? uses = null,
        AssistantIntent? resolvedIntent = null)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return null;
        }
        string trimmed = query.Trim();
        if (trimmed.Length == 0)
        {
            return null;
        }

        string normalizedQuery = Ranking.Normalize(trimmed);
        string normalizedAlias = FavoriteRules.Alias(trimmed);
        bool isSettingsIntent = WindowsSystemCommands.IsSettingsIntent(trimmed);
        string? exactWindowsCommand = isSettingsIntent ? null : WindowsSystemCommands.SuggestedIntent(trimmed);
        string? exactScoutCommand = ScoutActions.Intent(trimmed);
        var assistantIntent = resolvedIntent ?? AssistantIntentResolver.Resolve(trimmed);
        string? assistantCommandId = assistantIntent is { Kind: AssistantIntentKind.Command or AssistantIntentKind.QuickToggle }
            ? assistantIntent.CommandId
            : null;
        LauncherBestMatch? best = null;

        void Consider(Hit hit, BestMatchSource source, int rankScore)
        {
            if (best is null || rankScore > best.RankScore)
            {
                best = new LauncherBestMatch(hit, source, rankScore);
            }
        }

        if (favorites is not null)
        {
            foreach (var favorite in favorites)
            {
                if (string.IsNullOrWhiteSpace(favorite.Title) || string.IsNullOrWhiteSpace(favorite.Target))
                {
                    continue;
                }
                bool exactAlias = !string.IsNullOrWhiteSpace(favorite.Alias)
                    && FavoriteRules.Alias(favorite.Alias) == normalizedAlias;
                bool exactTitle = Ranking.Normalize(favorite.Title) == normalizedQuery;
                if (!exactAlias && !exactTitle)
                {
                    continue;
                }
                int rankScore = exactAlias ? 4000 : 3500;
                Consider(
                    new Hit(favorite.Title, favorite.Target, favorite.Project, favorite.Alias, favorite.Kind),
                    BestMatchSource.Favorite,
                    rankScore);
            }
        }

        if (commands is not null)
        {
            var (subject, openSubject) = ActionLanguageCatalog.PrepareSubjects(trimmed);
            foreach (var command in commands)
            {
                int rankScore;
                if (string.Equals(command.Id, assistantCommandId, StringComparison.Ordinal))
                {
                    rankScore = 3150;
                }
                else if (string.Equals(command.Id, exactWindowsCommand, StringComparison.Ordinal))
                {
                    rankScore = 3100;
                }
                else if (string.Equals(command.Id, exactScoutCommand, StringComparison.Ordinal))
                {
                    rankScore = 3000;
                }
                else
                {
                    int commandUses = uses is not null ? uses.GetValueOrDefault("cmd:" + command.Id) : 0;
                    int cmdScore = ScoutActions.Score(command, trimmed, commandUses, exactScoutCommand, subject, openSubject);
                    if (cmdScore >= 1400)
                    {
                        rankScore = 2500 + Math.Min(cmdScore - 1400, 299);
                    }
                    else if (cmdScore >= 1000 && HasExactEnglishOrAlias(command, normalizedQuery, subject, openSubject))
                    {
                        rankScore = 2400 + Math.Min(cmdScore - 1000, 99);
                    }
                    else if (IsWindowsSystemCommand(command) && normalizedQuery.Length >= 2)
                    {
                        if (normalizedQuery.Length >= 4 && cmdScore >= 1300)
                        {
                            rankScore = 2350 + Math.Clamp((cmdScore - 1300) / 2, 0, 49);
                        }
                        else if (normalizedQuery.Length >= 4 && cmdScore >= 1000 && HasStrongEnglishOrAliasPrefix(command, normalizedQuery, subject, openSubject))
                        {
                            rankScore = 2300 + Math.Clamp((cmdScore - 1000) / 2, 0, 49);
                        }
                        else if (cmdScore >= 1300 && Ranking.Normalize(command.Title).StartsWith(normalizedQuery, StringComparison.Ordinal))
                        {
                            rankScore = (normalizedQuery.Length >= 3 ? 2150 : 1950) + Math.Clamp((cmdScore - 1300) / 2, 0, 49);
                        }
                        else
                        {
                            continue;
                        }
                    }
                    else
                    {
                        continue;
                    }
                }
                Consider(
                    new Hit(command.Title, "cmd:" + command.Id, command.Category, command.Detail, HitKinds.Command),
                    BestMatchSource.Command,
                    rankScore);
            }
        }

        if (applications is not null)
        {
            bool explicitAppLaunch = assistantIntent is { Kind: AssistantIntentKind.AppLaunch, AppQuery: { Length: > 0 } };
            string appSearchText = explicitAppLaunch ? assistantIntent!.AppQuery! : trimmed;
            string appNormalizedQuery = explicitAppLaunch ? Ranking.Normalize(appSearchText) : normalizedQuery;
            string launchQuery = ApplicationSearch.NormalizeQuery(appSearchText);
            foreach (var app in applications)
            {
                if (string.IsNullOrWhiteSpace(app.Title) || string.IsNullOrWhiteSpace(app.Path))
                {
                    continue;
                }
                bool exactApp = Ranking.Normalize(app.Title) == appNormalizedQuery;
                int appUses = uses is not null ? uses.GetValueOrDefault(app.Path) : 0;
                int appScore = ApplicationSearch.ScorePrepared(app.Title, launchQuery, appUses);
                int rankScore;
                if (exactApp)
                {
                    rankScore = explicitAppLaunch ? 2900 : 2800;
                }
                else if (appScore >= 1400)
                {
                    rankScore = (explicitAppLaunch ? 2500 : 2400) + Math.Min(appScore - 1400, 399);
                }
                else if (launchQuery.Length >= 5 && appScore >= 1300)
                {
                    rankScore = 2050 + Math.Clamp((appScore - 1300) / 2, 0, 49);
                }
                else if (launchQuery.Length >= 5 && appScore >= 1000 && HasStrongAppWordPrefix(app.Title, launchQuery))
                {
                    rankScore = 2000 + Math.Clamp((appScore - 1000) / 2, 0, 49);
                }
                else
                {
                    continue;
                }
                Consider(app, BestMatchSource.Application, rankScore);
            }
        }

        if (documents is not null)
        {
            bool queryMentionsExt = DocumentNameRanking.QueryMentionsExtension(trimmed);
            bool askedFor = FileUse.AskedFor(trimmed);
            foreach (var document in documents)
            {
                if (string.IsNullOrWhiteSpace(document.Title) || string.IsNullOrWhiteSpace(document.Path))
                {
                    continue;
                }
                bool obscureUnrequested = !queryMentionsExt && DocumentNameRanking.IsObscureExtension(document.Title);
                bool goesLast = document.Kind == HitKinds.File && FileUse.GoesLast(document.Title, document.Path, document.Project.Split(" · ")[0], trimmed, askedFor);
                if ((obscureUnrequested || goesLast) && normalizedQuery.Length < 4)
                {
                    continue;
                }
                bool exactTitle = Ranking.Normalize(document.Title) == normalizedQuery;
                bool exactDocument = exactTitle || DocumentNameRanking.Exact(document.Title, normalizedQuery);
                int docScore = DocumentNameRanking.Score(document.Title, normalizedQuery);
                if (!exactDocument && docScore < 1400)
                {
                    continue;
                }
                int rankScore = exactTitle
                    ? 2200 + Math.Clamp(docScore - 1900, 0, 99)
                    : exactDocument
                        ? 2100 + Math.Clamp(docScore - 1900, 0, 99)
                        : 1400 + Math.Min(docScore - 1400, 599);
                if (obscureUnrequested || goesLast)
                {
                    rankScore -= 500;
                }
                Consider(document, BestMatchSource.Document, rankScore);
            }
        }

        return best;
    }

    static bool HasExactEnglishOrAlias(CommandSpec command, string normalizedQuery, string subject, string openSubject)
    {
        string englishTitle = Ranking.Normalize(CommandLocalization.Title(command, "en-US"));
        if (englishTitle.Length > 0 && MatchesCandidate(englishTitle, normalizedQuery, subject, openSubject))
        {
            return true;
        }
        if (string.IsNullOrWhiteSpace(command.Aliases))
        {
            return false;
        }
        string aliases = Ranking.Normalize(command.Aliases);
        foreach (var token in aliases.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (token.Length >= 3 && MatchesCandidate(token, normalizedQuery, subject, openSubject))
            {
                return true;
            }
        }
        return false;

        static bool MatchesCandidate(string candidate, string q, string subj, string openSubj) =>
            string.Equals(candidate, q, StringComparison.Ordinal)
            || (subj.Length > 0 && string.Equals(candidate, subj, StringComparison.Ordinal))
            || (openSubj.Length > 0 && string.Equals(candidate, openSubj, StringComparison.Ordinal));
    }

    static bool IsWindowsSystemCommand(CommandSpec command) =>
        !command.Id.StartsWith("volume-", StringComparison.Ordinal)
        && !command.Id.StartsWith("brightness-", StringComparison.Ordinal)
        && (command.Category is CommandCategories.Power
                or CommandCategories.Session
                or CommandCategories.Windows
                or CommandCategories.Tools
                or CommandCategories.Utilities
                or CommandCategories.Audio
                or CommandCategories.Media
                or CommandCategories.Screen
            || QuickToggles.ReportsInRow(command.Id)
            || command.Id == QuickToggles.Cast);

    static bool HasStrongEnglishOrAliasPrefix(CommandSpec command, string normalizedQuery, string subject, string openSubject)
    {
        if (HasExactEnglishOrAlias(command, normalizedQuery, subject, openSubject))
        {
            return true;
        }
        string englishTitle = Ranking.Normalize(CommandLocalization.Title(command, "en-US"));
        if (englishTitle.Length > 0 && MatchesPrefixCandidate(englishTitle, normalizedQuery, subject, openSubject))
        {
            return true;
        }
        if (string.IsNullOrWhiteSpace(command.Aliases))
        {
            return false;
        }
        string aliases = Ranking.Normalize(command.Aliases);
        foreach (var token in aliases.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (token.Length >= 4 && MatchesPrefixCandidate(token, normalizedQuery, subject, openSubject))
            {
                return true;
            }
        }
        return false;

        static bool MatchesPrefixCandidate(string candidate, string q, string subj, string openSubj) =>
            IsStrongWordPrefix(candidate, q)
            || (subj.Length >= 4 && IsStrongWordPrefix(candidate, subj))
            || (openSubj.Length >= 4 && IsStrongWordPrefix(candidate, openSubj));
    }

    static bool HasStrongAppWordPrefix(string appTitle, string launchQuery)
    {
        string normalizedTitle = Ranking.Normalize(appTitle);
        foreach (var word in normalizedTitle.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (IsStrongWordPrefix(word, launchQuery))
            {
                return true;
            }
        }
        return false;
    }

    static bool IsStrongWordPrefix(string word, string prefix) =>
        prefix.Length >= 4 && word.StartsWith(prefix, StringComparison.Ordinal) && prefix.Length * 2 >= word.Length;

    /// <summary>Returns true when the user query expresses an explicit or clear Windows/Scout system command intent.</summary>
    public static bool HasSystemCommandIntent(string query, CommandSpec? command = null, AssistantIntent? resolvedIntent = null)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return false;
        }
        string trimmed = query.Trim();
        if (!WindowsSystemCommands.IsSettingsIntent(trimmed) && WindowsSystemCommands.SuggestedIntent(trimmed) is not null)
        {
            return true;
        }
        if (ScoutActions.Intent(trimmed) is not null)
        {
            return true;
        }
        if ((resolvedIntent ?? AssistantIntentResolver.Resolve(trimmed)) is { Kind: AssistantIntentKind.Command or AssistantIntentKind.QuickToggle })
        {
            return true;
        }
        if (command is null || !IsWindowsSystemCommand(command))
        {
            return false;
        }
        string normalizedQuery = Ranking.Normalize(trimmed);
        if (normalizedQuery.Length < 4)
        {
            return false;
        }
        var (subject, openSubject) = ActionLanguageCatalog.PrepareSubjects(trimmed);
        int cmdScore = ScoutActions.Score(command, trimmed, 0, null, subject, openSubject);
        return cmdScore >= 1300
            || (cmdScore >= 1000 && HasStrongEnglishOrAliasPrefix(command, normalizedQuery, subject, openSubject));
    }

    /// <summary>Normalizes a local or extended-length Windows executable path for consistent matching.</summary>
    public static string? NormalizeExecutablePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }
        string trimmed = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return null;
        }
        if (trimmed.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = @"\\" + trimmed[8..];
        }
        else if (trimmed.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            trimmed = trimmed[4..];
        }
        if (Path.IsPathFullyQualified(trimmed) && !IsUncPath(trimmed))
        {
            try
            {
                return Path.GetFullPath(trimmed);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return trimmed;
            }
        }
        return trimmed;
    }

    /// <summary>Returns true only when a path resides on a ready, fixed local volume so offline removable or network drives never block or trigger false deletions.</summary>
    public static bool IsReadyFixedLocalDrive(string fullPath)
    {
        try
        {
            string? root = Path.GetPathRoot(fullPath);
            if (string.IsNullOrWhiteSpace(root))
            {
                return false;
            }
            var drive = new DriveInfo(root);
            if (!OperatingSystem.IsWindows())
            {
                return drive.DriveType is not (DriveType.Network or DriveType.Removable or DriveType.CDRom);
            }
            return drive.DriveType is DriveType.Fixed or DriveType.Ram && drive.IsReady;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Detects whether an explicit local filesystem target is missing on a ready fixed drive while preserving shell, URI, network, offline, MSI, and Store/AppUserModelId entries.</summary>
    public static bool IsLocalPathBroken(
        string? target,
        bool hasDarwinId = false,
        bool hasAppUserModelId = false,
        Func<string, bool>? pathExists = null,
        Func<string, bool>? isReadyFixedDrive = null)
    {
        // Store/UWP links with AppUserModelId may carry WindowsApps paths blocked by
        // ACLs or version updates while remaining launchable through their AUMID.
        if (hasDarwinId || hasAppUserModelId)
        {
            return false;
        }
        if (string.IsNullOrWhiteSpace(target))
        {
            return false;
        }
        string cleaned = target.Trim().Trim('"');
        if (cleaned.Length == 0)
        {
            return false;
        }
        if (cleaned.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        if (IsNonFileUri(cleaned))
        {
            return false;
        }
        string expanded = Environment.ExpandEnvironmentVariables(cleaned);
        if (HasUnexpandedEnvironmentVariable(expanded))
        {
            return false;
        }
        string normalized = NormalizeExecutablePath(expanded) ?? expanded;
        if (IsUncPath(normalized) || !Path.IsPathFullyQualified(normalized))
        {
            return false;
        }
        bool readyFixed = (isReadyFixedDrive ?? IsReadyFixedLocalDrive)(normalized);
        if (!readyFixed)
        {
            return false;
        }
        bool exists = (pathExists ?? DefaultPathExists)(normalized);
        return !exists;
    }

    /// <summary>Distinguishes AppsFolder AppUserModelIds and KnownFolder paths from broken explicit Win32 disk paths.</summary>
    public static bool IsShellAppsFolderSpecialPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }
        string trimmed = path.Trim();
        if (trimmed.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        if (trimmed.StartsWith('{') && trimmed.Contains('}'))
        {
            return true;
        }
        if (IsUncPath(trimmed))
        {
            return false;
        }
        return !Path.IsPathFullyQualified(trimmed);
    }

    /// <summary>Parses a registry App Paths value (supporting quotes, trailing arguments, %VAR%, and App Paths Path directories) and verifies executable existence on disk.</summary>
    public static bool TryParseRegisteredAppTarget(
        string? rawValue,
        string? searchPaths,
        out string resolvedPath,
        Func<string, bool>? fileExists = null,
        Func<string, bool>? isReadyFixedDrive = null)
    {
        resolvedPath = "";
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            return false;
        }
        string expanded = Environment.ExpandEnvironmentVariables(rawValue.Trim());
        if (string.IsNullOrWhiteSpace(expanded) || HasUnexpandedEnvironmentVariable(expanded))
        {
            return false;
        }
        Func<string, bool> exists = fileExists ?? File.Exists;
        Func<string, bool> readyFixed = isReadyFixedDrive ?? IsReadyFixedLocalDrive;
        if (expanded.StartsWith('"'))
        {
            int closing = expanded.IndexOf('"', 1);
            string quoted = (closing > 1 ? expanded[1..closing] : expanded.Trim('"')).Trim();
            return TryAcceptExecutableCandidate(quoted, searchPaths, exists, readyFixed, out resolvedPath);
        }
        if (TryAcceptExecutableCandidate(expanded, searchPaths, exists, readyFixed, out resolvedPath))
        {
            return true;
        }
        int offset = 0;
        while (offset < expanded.Length)
        {
            int hit = expanded.IndexOf(".exe", offset, StringComparison.OrdinalIgnoreCase);
            if (hit < 0)
            {
                break;
            }
            int end = hit + 4;
            if (end == expanded.Length || char.IsWhiteSpace(expanded[end]))
            {
                string prefix = expanded[..end].Trim();
                if (TryAcceptExecutableCandidate(prefix, searchPaths, exists, readyFixed, out resolvedPath))
                {
                    return true;
                }
            }
            offset = end;
        }
        return false;
    }

    /// <summary>Identifies auxiliary uninstallers, installers, and crash handlers registered in App Paths so they do not clutter launcher results.</summary>
    public static bool IsAuxiliaryRegisteredApp(string? subKeyName, string? targetPath, string? title)
    {
        if (IsAuxiliaryExecutableName(targetPath) || IsAuxiliaryExecutableName(subKeyName))
        {
            return true;
        }
        if (string.IsNullOrWhiteSpace(title))
        {
            return false;
        }
        string normalized = Ranking.Normalize(title.Trim());
        if (AuxiliaryRegisteredExactTitles.Contains(normalized))
        {
            return true;
        }
        foreach (string prefix in AuxiliaryRegisteredTitlePrefixes)
        {
            if (normalized.StartsWith(prefix, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Filters out broken local entries and resolves title collisions so healthy App Paths or AppsFolder apps beat orphaned shortcuts.</summary>
    public static IReadOnlyList<Hit> SelectHealthyCatalog(
        IEnumerable<AppCatalogCandidate> candidates,
        Func<string, bool>? pathExists = null,
        Func<string, bool>? isReadyFixedDrive = null)
    {
        var healthy = new List<AppCatalogCandidate>();
        foreach (var candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate.Hit.Title) || string.IsNullOrWhiteSpace(candidate.Hit.Path))
            {
                continue;
            }
            if (IsCandidateBroken(candidate, pathExists, isReadyFixedDrive))
            {
                continue;
            }
            healthy.Add(candidate);
        }
        return healthy
            .OrderBy(c => SourcePriority(c.Source))
            .ThenBy(c => c.Hit.Path.Length)
            .ThenBy(c => c.Hit.Path, StringComparer.OrdinalIgnoreCase)
            .Select(c => c.Hit)
            .DistinctBy(h => h.Title, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>Computes a deterministic metadata signature combining the entry, resolved target, icon file, and icon index.</summary>
    public static string ComputeAppSignature(
        string path,
        string? target,
        string? icon,
        int iconIndex,
        Func<string, string>? fileStamp = null)
    {
        Func<string, string> stamp = fileStamp ?? DefaultFileStamp;
        string pathStamp = stamp(path);
        if (target is null && icon is null)
        {
            return pathStamp + "|";
        }
        string targetValue = target ?? "";
        string iconValue = icon ?? "";
        return string.Concat(
            pathStamp,
            "|",
            targetValue,
            "@",
            stamp(targetValue),
            "|",
            iconValue,
            "#",
            iconIndex.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "@",
            stamp(iconValue));
    }

    static bool IsCandidateBroken(
        AppCatalogCandidate candidate,
        Func<string, bool>? pathExists,
        Func<string, bool>? isReadyFixedDrive)
    {
        if (candidate.Source == AppCandidateSource.Shortcut)
        {
            if (IsLocalPathBroken(candidate.Hit.Path, pathExists: pathExists, isReadyFixedDrive: isReadyFixedDrive))
            {
                return true;
            }
            return IsLocalPathBroken(
                candidate.TargetPath,
                candidate.HasDarwinId,
                candidate.HasAppUserModelId,
                pathExists,
                isReadyFixedDrive);
        }
        if (candidate.Source == AppCandidateSource.Shell && candidate.Hit.Path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        return IsLocalPathBroken(
            candidate.TargetPath ?? candidate.Hit.Path,
            candidate.HasDarwinId,
            candidate.HasAppUserModelId,
            pathExists,
            isReadyFixedDrive);
    }

    static int SourcePriority(AppCandidateSource source)
    {
        return source switch
        {
            AppCandidateSource.Shortcut => 0,
            AppCandidateSource.PowerShell => 1,
            AppCandidateSource.Registered => 2,
            AppCandidateSource.Shell => 3,
            _ => 4
        };
    }

    static bool TryAcceptExecutableCandidate(
        string candidate,
        string? searchPaths,
        Func<string, bool> fileExists,
        Func<string, bool> isReadyFixedDrive,
        out string resolvedPath)
    {
        resolvedPath = "";
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return false;
        }
        string normalized = NormalizeExecutablePath(candidate) ?? candidate.Trim();
        if (!Path.GetExtension(normalized).Equals(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        if (Path.IsPathFullyQualified(normalized))
        {
            if (IsUncPath(normalized) || !isReadyFixedDrive(normalized) || !fileExists(normalized))
            {
                return false;
            }
            resolvedPath = normalized;
            return true;
        }
        if (normalized.IndexOfAny([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]) >= 0)
        {
            return false;
        }
        if (string.IsNullOrWhiteSpace(searchPaths))
        {
            return false;
        }
        foreach (string rawDir in searchPaths.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            string expandedDir = Environment.ExpandEnvironmentVariables(rawDir.Trim().Trim('"'));
            if (string.IsNullOrWhiteSpace(expandedDir) || HasUnexpandedEnvironmentVariable(expandedDir) || !Path.IsPathFullyQualified(expandedDir) || IsUncPath(expandedDir))
            {
                continue;
            }
            string combined = NormalizeExecutablePath(Path.Combine(expandedDir, normalized)) ?? "";
            if (!string.IsNullOrEmpty(combined) && isReadyFixedDrive(combined) && fileExists(combined))
            {
                resolvedPath = combined;
                return true;
            }
        }
        return false;
    }

    static bool IsAuxiliaryExecutableName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }
        string stem;
        try
        {
            stem = Path.GetFileNameWithoutExtension(value.Trim());
        }
        catch (ArgumentException)
        {
            return false;
        }
        if (string.IsNullOrWhiteSpace(stem))
        {
            return false;
        }
        if (AuxiliaryRegisteredStems.Contains(stem))
        {
            return true;
        }
        if (stem.StartsWith("unins", StringComparison.OrdinalIgnoreCase) && stem.Length > 5 && stem[5..].All(char.IsAsciiDigit))
        {
            return true;
        }
        return stem.EndsWith("-uninstall", StringComparison.OrdinalIgnoreCase)
            || stem.EndsWith("_uninstall", StringComparison.OrdinalIgnoreCase)
            || stem.EndsWith("-uninstaller", StringComparison.OrdinalIgnoreCase)
            || stem.EndsWith("_uninstaller", StringComparison.OrdinalIgnoreCase);
    }

    static string DefaultFileStamp(string file)
    {
        if (string.IsNullOrWhiteSpace(file))
        {
            return "empty";
        }
        if (file.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
        {
            return "shell";
        }
        if (IsNonFileUri(file))
        {
            return "uri";
        }
        string expanded = Environment.ExpandEnvironmentVariables(file.Trim().Trim('"'));
        if (HasUnexpandedEnvironmentVariable(expanded))
        {
            return "unexpanded";
        }
        string normalized = NormalizeExecutablePath(expanded) ?? expanded;
        if (IsUncPath(normalized) || (Path.IsPathFullyQualified(normalized) && !IsReadyFixedLocalDrive(normalized)))
        {
            return "remote";
        }
        try
        {
            var info = new FileInfo(normalized);
            return info.Exists ? string.Concat(info.Length.ToString(System.Globalization.CultureInfo.InvariantCulture), ":", info.LastWriteTimeUtc.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture)) : "missing";
        }
        catch (ArgumentException)
        {
            return "unavailable";
        }
        catch (IOException)
        {
            return "unavailable";
        }
        catch (UnauthorizedAccessException)
        {
            return "denied";
        }
    }

    static bool DefaultPathExists(string path) => File.Exists(path) || Directory.Exists(path);

    static bool IsUncPath(string path) => path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal);

    static bool IsNonFileUri(string value)
    {
        if (value.Length >= 2 && char.IsAsciiLetter(value[0]) && value[1] == ':')
        {
            return false;
        }
        return Uri.TryCreate(value, UriKind.Absolute, out var uri) && !uri.IsFile;
    }

    static bool HasUnexpandedEnvironmentVariable(string value)
    {
        int first = value.IndexOf('%');
        if (first < 0)
        {
            return false;
        }
        int second = value.IndexOf('%', first + 1);
        return second > first + 1;
    }
}
