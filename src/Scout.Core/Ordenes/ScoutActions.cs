using System.Text.RegularExpressions;

namespace Scout.Core;

public static partial class ScoutActions
{
    [GeneratedRegex(@"[\p{L}\p{N}]+", RegexOptions.CultureInvariant)]
    private static partial Regex WordRegex();

    static readonly HashSet<string> Fillers = new(
        "quiero quisiera necesito ver abrir abre mostrar muestra cambiar cambia cambio modificar modifica editar personalizar personaliza poner pon usar como donde cual que es tengo instalado instalada puedo puede podemos se hace hago acceder entrar llevar llevame ir me la las el los de del al a un una mis mi su sus para por favor scout".Split(' '),
        StringComparer.Ordinal);

    static readonly string[] AppearanceRoots =
        ["aparien", "aspect", "interfaz", "transpar", "cristal", "color", "tema", "tipograf", "fuent", "diseno", "fondo"];

    static readonly string[] PreferenceRoots =
        ["config", "ajust", "opcio", "preferenc"];

    static readonly string[] AboutWords =
        ["acerca", "sobre", "informacion", "info", "version", "credito", "about"];

    static readonly HashSet<string> IdentityWords = new(
        ["identidad", "mascota", "icono", "iconos", "color", "colores", "acento"],
        StringComparer.Ordinal);

    static readonly HashSet<string> SemanticWords = new(
        ["semantica", "semantico", "significado", "busqueda"],
        StringComparer.Ordinal);

    static readonly HashSet<string> AppearanceValues = new(
        ["oscuro", "oscura", "claro", "clara", "letra", "letras", "tamano", "opacidad", "animacion", "animaciones"],
        StringComparer.Ordinal);

    static bool MatchesRoot(string word, string[] roots)
    {
        if (word.Length < 4)
        {
            return false;
        }
        for (int i = 0; i < roots.Length; i++)
        {
            if (word.StartsWith(roots[i], StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    static bool MatchesAboutWord(string word)
    {
        for (int i = 0; i < AboutWords.Length; i++)
        {
            string about = AboutWords[i];
            if (word == about || (word.Length >= 4 && about.StartsWith(word, StringComparison.Ordinal)))
            {
                return true;
            }
        }
        return false;
    }

    // A small, deterministic intent vocabulary. Unknown subjects keep normal
    // matching, so "configurar sonido" is not claimed as Scout preferences.
    public static string? Intent(string query)
    {
        string normalized = Ranking.Normalize(query);
        if(normalized is "cambios" or "cambios de version" or "cambios de la version" or "novedades" or "novedades de la version" or "novedades de scout" or "changelog" or "release notes" or "what s new")return "scout-news";
        // Keep unknown subjects and negation: they must not become a request to
        // configure Scout simply because a familiar word appears in the sentence.
        var meaningful = new List<string>();
        foreach (var match in WordRegex().EnumerateMatches(normalized.AsSpan()))
        {
            string word = normalized.Substring(match.Index, match.Length);
            if (!Fillers.Contains(word))
            {
                meaningful.Add(word);
            }
        }
        if (meaningful.Count == 0)
        {
            return null;
        }

        bool allUpdates = true, anyUpdateCore = false;
        bool allAbout = true;
        bool allIdentity = true, anyIdentity = false;
        bool allSemantic = true, anySemanticCore = false;
        bool allAppearance = true, anyAppearanceCore = false;
        bool allPreferences = true;

        for (int i = 0; i < meaningful.Count; i++)
        {
            string w = meaningful[i];
            bool isPref = MatchesRoot(w, PreferenceRoots);
            bool isAppRoot = MatchesRoot(w, AppearanceRoots);

            if (allUpdates)
            {
                bool updateToken = (w.Length >= 5 && ("actualizaciones".StartsWith(w, StringComparison.Ordinal) || "actualizar".StartsWith(w, StringComparison.Ordinal)))
                    || w is "buscar" or "comprobar" or "updates" or "update" or "check";
                if (!updateToken)
                {
                    allUpdates = false;
                }
                else if (w.StartsWith("actualiz", StringComparison.Ordinal) || w is "updates" or "update")
                {
                    anyUpdateCore = true;
                }
            }

            if (allAbout && !MatchesAboutWord(w))
            {
                allAbout = false;
            }

            if (allIdentity)
            {
                bool idWord = IdentityWords.Contains(w);
                if (!idWord && !isPref)
                {
                    allIdentity = false;
                }
                else if (idWord)
                {
                    anyIdentity = true;
                }
            }

            if (allSemantic)
            {
                bool semWord = SemanticWords.Contains(w);
                if (!semWord && !isPref)
                {
                    allSemantic = false;
                }
                else if (w is "semantica" or "semantico" or "significado")
                {
                    anySemanticCore = true;
                }
            }

            if (allAppearance)
            {
                bool appVal = AppearanceValues.Contains(w);
                if (!isAppRoot && !isPref && !appVal)
                {
                    allAppearance = false;
                }
                else if (isAppRoot || appVal)
                {
                    anyAppearanceCore = true;
                }
            }

            if (allPreferences && !isPref)
            {
                allPreferences = false;
            }
        }

        if (allUpdates && anyUpdateCore) return "scout-updates";
        if (allAbout) return "scout-about";
        if (allIdentity && anyIdentity) return "scout-identity";
        if (allSemantic && anySemanticCore) return "scout-semantic-settings";
        if (allAppearance && anyAppearanceCore) return "scout-appearance";
        if (allPreferences) return "scout-preferences";
        return null;
    }

    public static int Score(CommandSpec command, string query, int uses = 0) =>
        Score(command, query, uses, Intent(query), subject: null, openSubject: null);

    internal static int Score(CommandSpec command, string query, int uses, string? resolvedIntent, string? subject, string? openSubject)
    {
        if (command.Id == resolvedIntent)
        {
            return 3000 + Math.Min(uses, 20) * 8;
        }
        if (command.Id.StartsWith("scout-pref-", StringComparison.Ordinal))
        {
            return ScoutPreferenceCatalog.Score(command, query, uses);
        }
        return subject is not null && openSubject is not null
            ? ActionLanguageCatalog.Score(command, query, uses, subject, openSubject)
            : ActionLanguageCatalog.Score(command, query, uses);
    }
    public static IReadOnlyList<CommandSpec> All {get;} = new CommandSpec[]
    {
        new("scout-news",UiStrings.SettingsWhatsNew,CommandCategories.Scout,"\uE946",UiStrings.SettingsWhatsNewHint,"novedades cambios version historial changelog release notes whats new scout"),
        new("scout-updates",UiStrings.CommandScoutUpdatesTitle,CommandCategories.Scout,"\uE895",UiStrings.CommandScoutUpdatesDetail,"actualizar actualiza actualizaciones comprobar buscar version update updates check scout"),
        new("scout-about",UiStrings.CommandScoutAboutTitle,CommandCategories.Scout,"\uE946",UiStrings.CommandScoutAboutDetail,"acerca sobre informacion info version creditos about scout"),
        new("scout-status",UiStrings.CommandScoutStatusTitle,CommandCategories.Scout,"\uE946",UiStrings.CommandScoutStatusDetail,"estado diagnostico progreso scout"),
        new("scout-preferences",UiStrings.CommandScoutPreferencesTitle,CommandCategories.Scout,"\uE713",UiStrings.CommandScoutPreferencesDetail,"opciones ajustes configuracion scout preferencias atajo teclado inicio automatico arranque monitor barra compacta desplazamiento controles lucide tabler"),
        new("scout-appearance",UiStrings.CommandScoutAppearanceTitle,CommandCategories.Scout,"\uE790",UiStrings.CommandScoutAppearanceDetail,"apariencia transparencia cristal scout tema movimiento animaciones"),
        new("scout-identity",UiStrings.CommandScoutIdentityTitle,CommandCategories.Scout,"\uE790",UiStrings.CommandScoutIdentityDetail,"identidad mascota color colores acento icono scout"),
        new("scout-semantic-settings",UiStrings.CommandScoutSemanticSettingsTitle,CommandCategories.Scout,"\uE713",UiStrings.CommandScoutSemanticSettingsDetail,"configuracion semantica ajustes busqueda significado scout"),
        new("scout-widgets",UiStrings.MenuWidgets,CommandCategories.Scout,"\uE916",UiStrings.CommandScoutWidgetsDetail,"widgets temporizador timer cuenta regresiva"),
        new("scout-favorites",UiStrings.CommandScoutFavoritesTitle,CommandCategories.Scout,"\uE734",UiStrings.CommandScoutFavoritesDetail,"favoritos frecuentes fijados scout"),
        new("scout-ntfs",UiStrings.CommandScoutNtfsTitle,CommandCategories.Scout,"\uE72E",UiStrings.CommandScoutNtfsDetail,"ntfs usn mft nucleo estado preparacion instalar indexacion rapida auxiliar permisos acceso"),
        new("scout-storage",UiStrings.CommandScoutStorageTitle,CommandCategories.Scout,"\uE7F1",UiStrings.CommandScoutStorageDetail,"almacenamiento espacio disco scout"),
        new("scout-models",UiStrings.CommandScoutModelsTitle,CommandCategories.Scout,"\uE945",UiStrings.CommandScoutModelsDetail,"modelos descargar modelos voz dictado transcribir scout"),
        new("scout-voice",UiStrings.CommandScoutVoiceTitle,CommandCategories.Scout,"\uE720",UiStrings.CommandScoutVoiceDetail,"voz dictado hey scout ajustes hablar"),
        new("scout-search-settings",UiStrings.CommandScoutSearchTitle,CommandCategories.Scout,"\uE721",UiStrings.CommandScoutSearchDetail,"ajustes de busqueda scout"),
        new("scout-widget-settings",UiStrings.CommandScoutWidgetSettingsTitle,CommandCategories.Scout,"\uE916",UiStrings.CommandScoutWidgetSettingsDetail,"ajustes de widgets paginas scout"),
        new("scout-center",UiStrings.CommandScoutCenterTitle,CommandCategories.Scout,"\uE8A7",UiStrings.CommandScoutCenterDetail,"centrar centro ventana posicion scout"),
        new("scout-resume",UiStrings.CommandScoutResumeTitle,CommandCategories.Scout,"\uE768",UiStrings.CommandScoutResumeDetail,"reanudar continuar indice indexacion local archivos scout"),
        new("scout-refresh-apps",UiStrings.CommandScoutRefreshAppsTitle,CommandCategories.Scout,"\uE72C",UiStrings.CommandScoutRefreshAppsDetail,"actualizar refrescar lista apps aplicaciones catalogo scout"),
        new("scout-semantic-start",UiStrings.CommandScoutSemanticStartTitle,CommandCategories.Scout,"\uE8D4",UiStrings.CommandScoutSemanticStartDetail,"semantica significado indexar iniciar reanudar scout"),
        new("scout-semantic-pause",UiStrings.CommandScoutSemanticPauseTitle,CommandCategories.Scout,"\uE769",UiStrings.CommandScoutSemanticPauseDetail,"pausar semantica embeddings scout"),
        new("scout-semantic-resume",UiStrings.CommandScoutSemanticResumeTitle,CommandCategories.Scout,"\uE768",UiStrings.CommandScoutSemanticResumeDetail,"reanudar semantica embeddings scout"),
        new("scout-semantic-cancel",UiStrings.CommandScoutSemanticCancelTitle,CommandCategories.Scout,"\uE71A",UiStrings.CommandScoutSemanticCancelDetail,"cancelar detener tarea semantica embeddings scout"),
        new("scout-release-model",UiStrings.CommandScoutReleaseModelTitle,CommandCategories.Scout,"\uE945",UiStrings.CommandScoutReleaseModelDetail,"liberar descargar modelo memoria ram motor scout"),
        new("scout-mode-maximum",UiStrings.CommandScoutModeMaximumTitle,CommandCategories.Scout,"\uE945",UiStrings.CommandScoutModeMaximumDetail,"maximo rendimiento rapido turbo scout"),
        new("scout-mode-balanced",UiStrings.CommandScoutModeBalancedTitle,CommandCategories.Scout,"\uE945",UiStrings.CommandScoutModeBalancedDetail,"automatico equilibrado dinamico normal rendimiento scout"),
        new("scout-mode-economy",UiStrings.CommandScoutModeEconomyTitle,CommandCategories.Scout,"\uE945",UiStrings.CommandScoutModeEconomyDetail,"ligero economico ahorro bajo consumo rendimiento scout")
    };
    public static string? Mode(string id)=>id switch{"scout-mode-maximum"=>SemanticModes.Maximum,"scout-mode-balanced"=>SemanticModes.Balanced,"scout-mode-economy"=>SemanticModes.Economy,_=>null};
    public static bool Available(string id,bool busy,bool paused,bool localBusy=false,bool localPaused=false,bool queryBusy=false,bool hasModel=true)=>id switch
    {
        "scout-semantic-start"=>!busy,
        "scout-semantic-pause"=>busy&&!paused,
        "scout-semantic-resume"=>busy&&paused,
        "scout-semantic-cancel"=>busy,
        "scout-release-model"=>!busy&&!queryBusy&&hasModel,
        "scout-index"=>!localBusy,
        "scout-pause"=>!localPaused,
        "scout-resume"=>localPaused&&!localBusy,
        _=>true
    };
}
