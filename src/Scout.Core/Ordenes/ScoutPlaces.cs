namespace Scout.Core;

/// <summary>
/// What belongs to Scout, by the name a person gives it: «almacenamiento», «muéstrame los modelos», «ajustes de voz».
/// Every name is looked up in one table instead of being compared with all of them, so knowing more names costs nothing while typing.
/// Only when the whole text says it: with another word it is a search, and with «de Windows» it is the page of Windows.
/// </summary>
public static class ScoutPlaces
{
    /// <param name="Command">The command that opens it.</param>
    /// <param name="Firm">It was asked to be opened, or said to be of Scout. A name alone may also be a file.</param>
    public sealed record Place(string Command, bool Firm);

    public const string Storage = "scout-storage", Models = "scout-models", Widgets = "scout-widgets", Preferences = "scout-preferences", Voice = "scout-voice",
        Search = "scout-search-settings", WidgetSettings = "scout-widget-settings", WindowsStorage = "win:storage", WindowsSettings = "settings", WindowsUpdate = "win:update";

    /// <summary>What has to be said with a name before it is the one of Scout.</summary>
    enum Needs { Nothing, Verb, Settings }

    /// <summary>Longer than any of these can be said.</summary>
    const int LongestText = 90, LongestSaid = 12;

    static readonly Dictionary<string, (string Command, Needs Needs)> Names = Table(
        (Storage, Needs.Nothing, "almacenamiento|storage|espacio de almacenamiento|espacio en disco|espacio en el disco|espacio del disco|uso del disco|uso de disco|almacenamiento del disco|almacenamiento del equipo|almacenamiento del sistema"
            + "|almacenamiento de la computadora|almacenamiento de la compu|almacenamiento de la laptop|almacenamiento de mi computadora|almacenamiento de mi compu|almacenamiento de mi laptop|almacenamiento de la pc|almacenamiento de mi pc"
            + "|que ocupa espacio|que ocupa mas espacio|que ocupa mi disco|que ocupa el disco|que llena mi disco|que llena el disco|en que se va el espacio|disk space|disk usage"),
        (Models, Needs.Nothing, "modelos|models|lista de modelos|modelos de voz|modelos de dictado|modelos de transcripcion|modelos de ia|modelos de inteligencia artificial|modelos de busqueda|modelos de lenguaje|modelos descargados|modelos instalados|modelos locales"
            + "|modelos disponibles|modelos para descargar|modelos que tengo|modelos que tienes|modelos que usas|voice models|ai models"),
        (Widgets, Needs.Nothing, "widgets|widget|panel de widgets|panel de los widgets"),
        (Preferences, Needs.Nothing, "ajustes|preferencias|preferences"),
        (Preferences, Needs.Verb, "opciones"),
        (Voice, Needs.Nothing, "voz|dictado|voz y dictado|dictado por voz|perfil de voz|voice|dictation"),
        (Voice, Needs.Settings, "hey scout|habla|escucha"),
        ("scout-appearance", Needs.Nothing, "apariencia|aspecto|appearance"),
        ("scout-appearance", Needs.Settings, "cristal|tema|letra|interfaz"),
        ("scout-identity", Needs.Nothing, "mascota|identidad"),
        ("scout-updates", Needs.Nothing, "actualizaciones|updates"),
        ("scout-status", Needs.Nothing, "diagnostico|estado y diagnostico"),
        ("scout-status", Needs.Verb, "estado|status"),
        ("scout-favorites", Needs.Nothing, "favoritos|favorites"),
        ("scout-folders", Needs.Nothing, "carpetas indexadas|carpetas de proyectos|carpetas que revisas|carpetas que indexas"),
        ("scout-folders", Needs.Settings, "carpetas|indice"),
        (Search, Needs.Settings, "busqueda|busquedas|buscador|buscar|search"),
        ("scout-semantic-settings", Needs.Nothing, "semantica|busqueda semantica|busqueda por significado"),
        ("scout-semantic-settings", Needs.Settings, "significado|motor"),
        ("scout-ntfs", Needs.Nothing, "lectura rapida|lectura rapida del disco|lectura del disco"),
        ("scout-pref-atajo-alternativo", Needs.Settings, "atajos|atajos de teclado|shortcuts"));

    static Dictionary<string, (string, Needs)> Table(params (string Command, Needs Needs, string Names)[] rows)
    {
        var table = new Dictionary<string, (string, Needs)>(StringComparer.Ordinal);
        foreach (var (command, needs, names) in rows)
        {
            foreach (string name in names.Split('|')) table.Add(name, (command, needs));
        }
        return table;
    }

    static readonly string[][] Manners = Phrases("por favor|porfa|porfavor|please|oye|hey|ok|scout|puedes|podrias|quiero que|quisiera que|necesito que|que me|me|can you|could you"),
        Open = Phrases("abre|abreme|abrir|abrirme|abras|abra|abres|muestre|muestras|ensene|muestra|muestrame|mostrar|mostrarme|muestres|ensena|ensename|ensenes|ver|quiero ver|quiero abrir|quisiera ver|necesito ver|dejame ver|ve|ir|vamos|llevame|entra|entrar|lleva|vete"
            + "|cambia|cambiar|configura|configurar|administra|administrar|gestiona|gestionar|revisa|revisar|donde cambio|donde veo|donde se ven|donde se cambian|cuales son|open|show|show me|go|go to|take me to|change|manage"),
        Seek = Phrases("busca|buscame|buscar|encuentra|encuentrame|donde esta|donde estan|donde quedo|donde quedaron|find|where is|where are"),
        Download = Phrases("descarga|descargar|descargame|baja|bajar|instala|instalar|download|install");
    static readonly HashSet<string> Small = new(["a", "al", "en", "de", "del", "el", "la", "los", "las", "lo", "mi", "mis", "the", "to", "my"], StringComparer.Ordinal),
        Yours = new(["tu", "tus", "su", "sus", "your"], StringComparer.Ordinal),
        Settings = new(["ajustes", "ajuste", "opciones", "configuracion", "preferencias", "settings"], StringComparer.Ordinal),
        Part = new(["seccion", "apartado", "pagina", "pantalla", "parte", "menu", "pestana", "ventana", "panel"], StringComparer.Ordinal);

    /// <summary>The longest first, so that «quiero ver» is not «quiero».</summary>
    static string[][] Phrases(string all) => all.Split('|').Select(phrase => phrase.Split(' ')).OrderByDescending(words => words.Length).ToArray();

    /// <summary>Letters needed before the beginning of a name says which one it is.</summary>
    const int Beginning = 4;
    static readonly (string Name, string Command)[] Begins = Names.Where(name => name.Value.Needs == Needs.Nothing && !name.Key.Contains(' ') && name.Key.Length > Beginning)
        .Select(name => (name.Key, name.Value.Command)).ToArray();

    /// <summary>What is being written, when it is the beginning of one of the names: «almac», «modelo».</summary>
    public static string? Begun(string? text)
    {
        if (text is null || text.Length > 20) return null;
        string written = Ranking.Normalize(text.Trim());
        if (written.Length < Beginning) return null;
        foreach (var (name, command) in Begins)
        {
            if (name.StartsWith(written, StringComparison.Ordinal)) return command;
        }
        return null;
    }

    /// <summary>The other place with almost the same name, which goes just below: the settings of Windows and the ones of Scout, the two storages.</summary>
    public static string? Twin(string? command) => command switch
    {
        Storage => WindowsStorage,
        WindowsStorage => Storage,
        Preferences => WindowsSettings,
        WindowsSettings => Preferences,
        _ => null
    };

    /// <summary>Null when it is not something of Scout.</summary>
    public static Place? Find(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > LongestText)
        {
            return null;
        }
        var words = Words(Ranking.Normalize(text));
        if (words.Count is 0 or > LongestSaid)
        {
            return null;
        }
        if (words.Remove("windows"))
        {
            // «El almacenamiento de Windows» is asked for by its name.
            if (words.Count > 0 && words[^1] == "de") words.RemoveAt(words.Count - 1);
            return Of(words)?.Command switch
            {
                Storage => new(WindowsStorage, true),
                Preferences => new(WindowsSettings, true),
                "scout-updates" => new(WindowsUpdate, true),
                _ => null
            };
        }
        return Of(words);
    }

    static Place? Of(List<string> words)
    {
        int from = 0, to = words.Count;
        bool called = false, own = false, asked = false, settings = false, download = false;
        while (Leads(words, from, to, Manners) is > 0 and var manner)
        {
            called |= words[from] == "scout";
            from += manner;
        }
        if (to - from > 2 && words[to - 2] == "por" && words[to - 1] == "favor") to -= 2;
        else if (to - from > 1 && words[to - 1] is "porfa" or "please") to--;
        if (to - from > 2 && words[to - 1] == "scout" && words[to - 2] is "de" or "en" or "in" or "of") { own = true; to -= 2; }
        else if (to - from > 1 && words[to - 1] is "tuyo" or "tuyos" or "tuya" or "tuyas") { own = true; to--; }

        if (Leads(words, from, to, Seek) is > 0 and var seek) from += seek;
        else if (Leads(words, from, to, Open) is > 0 and var open) { from += open; asked = true; }
        else if (Leads(words, from, to, Download) is > 0 and var down) { from += down; download = true; }
        else own |= called;

        while (from < to)
        {
            string word = words[from];
            if (Small.Contains(word)) from++;
            else if (Yours.Contains(word)) { own = true; from++; }
            // «Los ajustes de voz», «la sección de modelos»: what is asked for comes after.
            else if (to - from > 2 && words[from + 1] is "de" or "del" && (Settings.Contains(word) || Part.Contains(word)) && !Named(from)) { settings |= Settings.Contains(word); asked |= Part.Contains(word); from += 2; }
            else break;
        }
        if (from >= to)
        {
            return null;
        }
        string name = string.Join(' ', words.GetRange(from, to - from));
        if (own && name is "configuracion" or "settings" or "opciones" or "config") return new(Preferences, true);
        if (!Names.TryGetValue(name, out var place)) return null;
        if (download) return place.Command == Models ? new(Models, true) : null;
        if (settings && place.Command == Widgets) return new(WidgetSettings, true);
        return place.Needs switch
        {
            Needs.Settings when !settings && !own => null,
            Needs.Verb when !asked && !settings && !own => null,
            _ => new(place.Command, asked || settings || own)
        };

        bool Named(int at) => Names.ContainsKey(string.Join(' ', words.GetRange(at, to - at)));
    }

    static int Leads(List<string> words, int from, int to, string[][] phrases)
    {
        foreach (var phrase in phrases)
        {
            if (from + phrase.Length > to) continue;
            int at = 0;
            while (at < phrase.Length && words[from + at] == phrase[at]) at++;
            if (at == phrase.Length) return at;
        }
        return 0;
    }

    static List<string> Words(string normalized)
    {
        var words = new List<string>(8);
        int start = -1;
        for (int at = 0; at <= normalized.Length; at++)
        {
            bool inside = at < normalized.Length && char.IsLetterOrDigit(normalized[at]);
            if (inside && start < 0) start = at;
            else if (!inside && start >= 0) { words.Add(normalized[start..at]); start = -1; }
        }
        return words;
    }
}
