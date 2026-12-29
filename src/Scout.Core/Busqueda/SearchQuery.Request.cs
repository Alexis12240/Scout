namespace Scout.Core;

// «Busca cocodrilo en mis fotos» asks for «cocodrilo» among the photos: what is looked for, and where, said as a sentence.
public sealed partial record SearchQuery
{
    /// <summary>The kind of thing the sentence asks to look among, one of <see cref="SearchModes"/>; null when it does not say.
    /// It is not a filter: whoever shows the results chooses that kind, and the user can still choose another.</summary>
    public string? AskedMode { get; init; }

    /// <summary>Only folders, or only what is inside the folders with that name.</summary>
    const string FoldersOnly = "folders", Within = "within", Newest = "newest";

    public bool NewestFirst => Filters.Any(f => f.Kind == Newest);

    bool OnlyFolders => Filters.Any(f => f.Kind == FoldersOnly);

    static bool IsWithin(string path, string folder)
    {
        string[] names = folder.Split('|');
        foreach (string segment in (Path.GetDirectoryName(path) ?? "").Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
        {
            // «La carpeta Escuela» is also «Escuela 2026», but not «Preescuela».
            string name = " " + Ranking.Normalize(segment) + " ";
            if (segment.Length > 0 && names.Any(one => name.Contains(" " + one + " ", StringComparison.Ordinal))) return true;
        }
        return false;
    }

    // --- How it begins

    static readonly string[][] Manners =
    [
        ["oye"], ["hey"], ["ok"], ["scout"], ["por", "favor"], ["porfa"], ["please"], ["a", "ver"], ["ayudame", "a"], ["me", "ayudas", "a"], ["me", "puedes"], ["me", "podrias"], ["puedes"], ["podrias"],
        ["quiero", "que", "me"], ["quiero", "que"], ["necesito", "que", "me"], ["necesito", "que"], ["quisiera"], ["can", "you"], ["could", "you"], ["help", "me"]
    ];
    /// <summary>These only search.</summary>
    static readonly string[][] Searches =
    [
        ["busca", "me"], ["busca"], ["buscame"], ["buscar"], ["buscarme"], ["buscas"], ["busques"], ["busque"], ["busco"], ["estoy", "buscando"], ["ando", "buscando"], ["encuentra"], ["encuentrame"], ["encontrar"], ["encontrarme"],
        ["encuentres"], ["localiza"], ["localizame"], ["localizar"], ["quiero", "buscar"], ["quiero", "encontrar"], ["necesito", "buscar"], ["necesito", "encontrar"], ["donde", "esta"], ["donde", "estan"], ["donde", "tengo"],
        ["donde", "guarde"], ["donde", "puse"], ["donde", "deje"], ["donde", "quedo"], ["donde", "quedaron"], ["find", "me"], ["find"], ["search", "for"], ["search"], ["look", "for"], ["looking", "for"], ["where", "is"], ["where", "are"]
    ];
    /// <summary>These ask for something else too, so what follows has to be a kind of thing.</summary>
    static readonly string[][] Shows =
    [
        ["muestra", "me"], ["muestra"], ["muestrame"], ["mostrar"], ["mostrarme"], ["muestres"], ["ensena"], ["ensename"], ["ensenar"], ["ensenarme"], ["ensenes"], ["dame"], ["saca"], ["sacame"], ["trae"], ["traeme"], ["filtra"],
        ["quiero", "ver"], ["necesito", "ver"], ["ver"], ["quiero"], ["necesito"], ["tengo"], ["tienes"], ["hay"], ["abre"], ["abreme"], ["abrir"], ["show", "me"], ["show"], ["get", "me"], ["do", "i", "have"], ["i", "need"], ["i", "want"], ["open"]
    ];
    static readonly string[][] Goodbyes = [["por", "favor"], ["porfa"], ["porfavor"], ["please"], ["gracias"]];

    static int Starts(IReadOnlyList<QueryToken> tokens, int at, string[][] ways)
    {
        foreach (string[] way in ways) if (Begins(tokens, at, way)) return way.Length;
        return 0;
    }

    static bool Begins(IReadOnlyList<QueryToken> tokens, int at, string[] way)
    {
        for (int i = 0; i < way.Length; i++) if (Said(tokens, at + i) != way[i]) return false;
        return true;
    }

    static string Said(IReadOnlyList<QueryToken> tokens, int at) => at >= 0 && at < tokens.Count && !tokens[at].Quoted ? tokens[at].Normalized : "";
    static bool IsMine(string word) => word is "mi" or "mis" or "tu" or "tus" or "nuestras" or "nuestros" or "my" or "our";
    static bool IsArticle(string word) => word is "el" or "la" or "los" or "las" or "un" or "una" or "unos" or "unas" or "the" or "a" or "an";

    // --- Among what

    readonly record struct Kind(string Mode, SearchFilter? Only, string? Prefers, int Words, bool Many);

    static Kind? KindAt(IReadOnlyList<QueryToken> tokens, int at)
    {
        string word = Said(tokens, at);
        if (word.Length == 0) return null;
        int words = 1;
        // «En formato PDF», «archivos de Excel», «capturas de pantalla»
        if (word is "formato" && Said(tokens, at + 1).Length > 0) return KindAt(tokens, at + 1) is { } format ? format with { Words = format.Words + 1 } : null;
        if (word is "captura" or "capturas" && Said(tokens, at + 1) == "de" && Said(tokens, at + 2) == "pantalla") words = 3;
        switch (word)
        {
            case "galeria" or "gallery": return new(SearchModes.Photos, null, null, 1, true);
            case "foto" or "fotos" or "fotografia" or "fotografias" or "imagen" or "imagenes" or "captura" or "capturas" or "pantallazo" or "pantallazos" or "photo" or "photos" or "picture" or "pictures" or "image" or "images" or "screenshot" or "screenshots" or "pic" or "pics":
                return new(SearchModes.Photos, null, null, words, word.EndsWith('s'));
            case "video" or "videos" or "grabaciones" or "recordings" or "clips" or "peliculas": return new(SearchModes.Videos, null, null, 1, word.EndsWith('s'));
            case "audio" or "audios" or "canciones" or "songs" or "musica" or "music": return new(SearchModes.Audio, null, null, 1, word is not "audio");
            case "aplicacion" or "aplicaciones" or "app" or "apps" or "programas" or "application" or "applications" or "programs": return new(SearchModes.Apps, null, null, 1, word.EndsWith('s'));
            case "carpeta" or "carpetas" or "folder" or "folders": return new(SearchModes.Files, new(FoldersOnly, "only"), null, 1, word.EndsWith('s'));
            // It may well have been saved as a PDF.
            case "presentacion" or "presentaciones" or "diapositivas" or "slides" or "presentation" or "presentations": return new(SearchModes.Documents, null, "powerpoint", 1, word.EndsWith('s'));
        }
        if (!TryMatchTypeOrScope(tokens, at, out int consumed, out var filter, out bool whole)) return null;
        if (filter.Kind == "target") return new(SearchModes.Files, null, null, consumed, word.EndsWith('s'));
        string? mode = filter.Value switch
        {
            "document" => SearchModes.Documents,
            "pdf" or "word" or "excel" or "powerpoint" or "markdown" => SearchModes.Documents,
            "image" => SearchModes.Photos, "video" => SearchModes.Videos, "audio" => SearchModes.Audio,
            // «El código de barras» and «el texto de la canción» are not a kind of file by themselves.
            "code" or "text" when whole => SearchModes.Files,
            _ => null
        };
        return mode is null ? null : new(mode, SearchModes.FileType(mode) == filter.Value ? null : filter, null, consumed, whole || word.EndsWith('s') || word is "word" or "excel" or "powerpoint" or "pdf");
    }

    /// <summary>Takes out of <paramref name="tokens"/> everything that only says how or where to look, and leaves what is looked for.</summary>
    static List<QueryToken> TakeRequest(List<QueryToken> tokens, DateOnly todayUtc, List<SearchFilter> filters, List<string> preferredTypes, ref MediaQueryIntent media, out string? mode)
    {
        mode = null;
        if (tokens.Count < 2 || filters.Count > 0) return tokens;
        // «Fotos de ayer» is already a whole filter; it only lacks its place in the selector.
        if (TryConsumeNaturalClause(tokens, 0, todayUtc, out int all, out var whole) && all == tokens.Count)
        {
            string? type = whole.FirstOrDefault(f => f.Kind == "type")?.Value;
            mode = type switch { "image" => SearchModes.Photos, "video" => SearchModes.Videos, "audio" => SearchModes.Audio, "document" or "pdf" or "word" or "excel" or "powerpoint" or "markdown" => SearchModes.Documents, _ => null };
            return tokens;
        }

        int start = 0;
        while (Starts(tokens, start, Manners) is > 0 and var polite) start += polite;
        int verb = Starts(tokens, start, Searches);
        bool searches = verb > 0, asks = searches;
        if (!searches && (verb = Starts(tokens, start, Shows)) > 0) asks = true;
        // «Oye» alone may be how a title begins.
        if (!asks) start = 0;
        var rest = tokens.GetRange(start + verb, tokens.Count - start - verb);
        while (asks && rest.Count > 1 && Goodbyes.FirstOrDefault(way => rest.Count > way.Length && Begins(rest, rest.Count - way.Length, way)) is { } bye) rest.RemoveRange(rest.Count - bye.Length, bye.Length);
        if (rest.Count == 0 || rest.Any(one => one.Normalized is "no" or "sin" or "excepto" or "menos" or "not" or "without" or "except") || Outside(rest)) return tokens;

        string? inside = asks ? TakeFolder(rest, todayUtc) : null;
        var kind = TakeAmong(rest, asks, todayUtc) ?? TakeNoun(rest, asks, searches, asks && !Said(tokens, start).StartsWith("ab", StringComparison.Ordinal) && Said(tokens, start) is not ("open" or "hay" or "tengo" or "tienes"), todayUtc);
        if (kind is null && inside is null)
        {
            if (!searches) return tokens;
            // The usual ways of asking are taken out later, with what they prefer; here, the rest of them.
            var nothing = new List<string>(); var none = MediaQueryIntent.None;
            if (StripConversationalRequestPrefix(tokens, nothing, ref none) > 0) return tokens.Count - start - verb == rest.Count ? tokens : [.. tokens.Take(start + verb), .. rest];
            Undress(rest);
            return rest;
        }

        if (inside is not null) filters.Add(new(Within, inside));
        if (kind is { } found)
        {
            mode = found.Mode;
            if (found.Only is not null) filters.Add(found.Only);
            // Also in the order of the results, for whoever shows them all together.
            if ((found.Prefers ?? SearchModes.FileType(mode)) is { } type) AddPreferredType(preferredTypes, type, ref media);
        }
        TakeDate(rest, todayUtc, filters);
        Undress(rest);
        // «Mis fotos», without saying which: the last ones first.
        if (rest.Count == 0 && mode is not null) filters.Add(new(Newest, "first"));
        return rest;
    }

    /// <summary>Somewhere that is not this computer: it is another order.</summary>
    static bool Outside(List<QueryToken> rest)
    {
        for (int i = 0; i + 1 < rest.Count; i++)
        {
            if (Said(rest, i) is not ("en" or "on" or "in")) continue;
            int at = Said(rest, i + 1) is "la" or "el" or "the" ? i + 2 : i + 1;
            if (Said(rest, at) is "internet" or "google" or "web" or "youtube" or "spotify" or "navegador" or "linea" || Said(rest, at) is "apple" or "you" && Said(rest, at + 1) is "music" or "tube") return true;
        }
        return false;
    }

    /// <summary>«En la carpeta Escuela», «dentro de la carpeta de viajes».</summary>
    static string? TakeFolder(List<QueryToken> rest, DateOnly todayUtc)
    {
        for (int i = 0; i < rest.Count; i++)
        {
            int at = Said(rest, i) is "en" or "in" or "inside" ? i + 1 : HasWords(rest, i, "dentro", "de") || HasWords(rest, i, "adentro", "de") ? i + 2 : -1;
            if (at < 0) continue;
            if (IsMine(Said(rest, at)) || IsArticle(Said(rest, at))) at++;
            bool before = Said(rest, at) is "carpeta" or "folder";
            int name = before ? at + 1 : at;
            if (before)
            {
                if (HasWords(rest, name, "que", "se", "llama")) name += 3;
                else if (Said(rest, name) is "de" or "del" or "llamada" or "of" or "called" or "named") name++;
                if (IsMine(Said(rest, name)) || IsArticle(Said(rest, name))) name++;
            }
            int end = name;
            while (end < rest.Count && !rest[end].Quoted && end - name < 5 && Said(rest, end) is not ("en" or "in" or "que" or "folder") && !TryMatchConnectorAndDate(rest, end, todayUtc, true, out _, out _)) end++;
            // «In the school folder»
            if (!before) { if (Said(rest, end) != "folder" || end == name) continue; }
            if (end == name) continue;
            string folder = string.Join(' ', rest.GetRange(name, end - name).Select(one => one.Normalized));
            if (!before) end++;
            if (SoftFolderAliases.TryGetValue(folder, out var known)) folder = string.Join('|', known);
            rest.RemoveRange(i, end - i);
            return folder;
        }
        return null;
    }

    /// <summary>«… en mis fotos», «… en PDF», «… entre mis documentos», and also «en mis fotos …».</summary>
    static Kind? TakeAmong(List<QueryToken> rest, bool asks, DateOnly todayUtc)
    {
        for (int i = 0; i < rest.Count; i++)
        {
            int at = Said(rest, i) is "en" or "entre" or "in" or "among" or "from" ? i + 1 : HasWords(rest, i, "dentro", "de") ? i + 2 : -1;
            if (at < 0) continue;
            int from = i > 0 && Said(rest, i - 1) is "solo" or "solamente" or "only" or "pero" or "just" ? i - 1 : i;
            if (from > 0 && Said(rest, from - 1) == "pero") from--;
            if (Said(rest, at) is "todas" or "todos" or "all") at++;
            bool mine = IsMine(Said(rest, at)), article = Said(rest, at) is "el" or "la" or "los" or "las" or "the";
            if (mine || article) at++;
            if (KindAt(rest, at) is not { } kind || !asks && !mine) continue;
            // «Quién sale en la foto» is not a place to look.
            if (article && !kind.Many || kind.Only?.Kind == FoldersOnly && !kind.Many) continue;
            int end = at + kind.Words;
            bool last = end == rest.Count || TryMatchConnectorAndDate(rest, end, todayUtc, true, out int date, out _) && end + date == rest.Count;
            if (!last && from > 0) continue;
            if (!last && !(mine || article)) continue;
            rest.RemoveRange(from, end - from);
            return kind;
        }
        return null;
    }

    static readonly string[][] Bridges =
    [
        ["en", "las", "que", "sale"], ["en", "las", "que", "salgo"], ["en", "la", "que", "sale"], ["en", "los", "que", "sale"], ["en", "el", "que", "sale"], ["donde", "se", "ve"], ["donde", "se", "vea"], ["donde", "sale"], ["donde", "salen"], ["donde", "salga"], ["donde", "salgan"],
        ["donde", "aparece"], ["donde", "aparezca"], ["donde", "esta"], ["donde", "este"], ["donde", "hay"], ["donde", "haya"], ["donde", "dice"], ["donde", "diga"], ["donde", "hablo", "de"], ["donde", "habla", "de"], ["que", "se", "llama"], ["que", "se", "llame"], ["que", "se", "llaman"], ["que", "se", "llamen"],
        ["que", "hable", "de"], ["que", "hablen", "de"], ["que", "habla", "de"], ["que", "hablan", "de"], ["que", "hable", "sobre"], ["que", "hablen", "sobre"], ["que", "trate", "de"], ["que", "traten", "de"], ["que", "diga"], ["que", "digan"], ["que", "dice"], ["que", "dicen"], ["que", "tenga"], ["que", "tengan"], ["que", "tiene"], ["que", "tienen"], ["que", "contenga"], ["que", "contengan"], ["que", "sean", "de"], ["que", "sea", "de"], ["que", "tengo", "de"],
        ["acerca", "de"], ["llamado"], ["llamada"], ["llamados"], ["llamadas"], ["titulado"], ["titulada"], ["con", "el", "nombre", "de"], ["con", "el", "nombre"], ["called"], ["named"], ["that", "say"], ["that", "says"], ["with"], ["about"], ["of"], ["where"], ["sobre"], ["donde"], ["con"], ["del"], ["de"]
    ];

    /// <summary>«Fotos de cocodrilos», «los documentos que hablen de la beca», «crocodile photos».</summary>
    static Kind? TakeNoun(List<QueryToken> rest, bool asks, bool searches, bool looks, DateOnly todayUtc)
    {
        int at = 0;
        bool mine = false;
        while (Said(rest, at) is "solo" or "solamente" or "only" or "todas" or "todos" or "all" or "alguna" or "algunas" or "algun" or "algunos" or "some" or "any" or "esa" or "ese" or "esas" or "esos" or "that" or "those" || IsArticle(Said(rest, at)) || IsMine(Said(rest, at))) { mine |= IsMine(Said(rest, at)); at++; }
        // «Abre la aplicación de notas» opens it.
        if (KindAt(rest, at) is { } kind && (kind.Mode != SearchModes.Apps || searches) && (asks || mine && kind.Mode is SearchModes.Photos or SearchModes.Videos))
        {
            int end = at + kind.Words, bridge = Starts(rest, end, Bridges);
            bool dated = end < rest.Count && TryMatchConnectorAndDate(rest, end, todayUtc, true, out _, out _) || OwnVerb(rest, end) > 0;
            if (dated || bridge > 0 && end + bridge < rest.Count) { rest.RemoveRange(0, dated ? end : end + bridge); return kind; }
            // «Puedes abrir mis fotos»; «abre fotos» may be the application with that name.
            if (end == rest.Count && (mine || kind.Many && (searches || looks)) && kind.Only?.Kind != FoldersOnly && kind.Mode != SearchModes.Apps) { rest.Clear(); return kind; }
            // «Busca la carpeta Escuela», «busca el archivo contrato»
            if (end < rest.Count && searches && Said(rest, end) is not ("que" or "para" or "y" or "e" or "a" or "en" or "por")) { rest.RemoveRange(0, end); return kind; }
        }
        // «Find crocodile photos», «busca contrato PDF»
        if (searches && rest.Count > 1 && Said(rest, rest.Count - 1) is "photos" or "pictures" or "images" or "videos" or "fotos" or "pdf" or "pdfs" or "documents" or "docs" or "screenshots" or "folder"
            && Said(rest, rest.Count - 2) is not ("de" or "of" or "y" or "and" or "to" or "a" or "para" or "con") && KindAt(rest, rest.Count - 1) is { } trailing) { rest.RemoveAt(rest.Count - 1); return trailing; }
        return null;
    }

    /// <summary>«Que tomé», «que guardé»: only leads to the date.</summary>
    static int OwnVerb(List<QueryToken> rest, int at)
    {
        if (HasWords(rest, at, "i", "took") || HasWords(rest, at, "i", "saved")) return 2;
        if (Said(rest, at) != "que") return 0;
        int verb = Said(rest, at + 1) is "me" ? at + 2 : at + 1;
        return Said(rest, verb) is "tome" or "saque" or "hice" or "guarde" or "baje" or "descargue" or "edite" or "grabe" or "cree" or "modifique" or "mandaron" or "pasaron" ? verb - at + 1 : 0;
    }

    static void TakeDate(List<QueryToken> rest, DateOnly todayUtc, List<SearchFilter> filters)
    {
        for (int i = 0; i < rest.Count; i++)
        {
            int own = OwnVerb(rest, i);
            if (i + own < rest.Count && TryMatchConnectorAndDate(rest, i + own, todayUtc, true, out int words, out var dates) && (i == 0 || i + own + words == rest.Count))
            {
                filters.AddRange(dates);
                rest.RemoveRange(i, own + words);
                return;
            }
        }
    }

    /// <summary>«Un cocodrilo», «de mi perro»: what is looked for begins after.</summary>
    static void Undress(List<QueryToken> rest)
    {
        while (rest.Count > 1 && (IsArticle(Said(rest, 0)) || IsMine(Said(rest, 0)) || Said(rest, 0) is "de" or "del" or "of" || HasWords(rest, 0, "algo", "de"))) rest.RemoveAt(0);
    }
}
