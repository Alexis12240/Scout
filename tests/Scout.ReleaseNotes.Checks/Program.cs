using System.Text.Json;
using Scout.Core;

int passed = 0;
int failed = 0;

void Check(string name, bool condition, string? detail = null)
{
    if (condition)
    {
        passed++;
        Console.WriteLine($"[PASS] {name}");
    }
    else
    {
        failed++;
        Console.Error.WriteLine($"[FAIL] {name}{(detail is null ? "" : $": {detail}")}");
    }
}

// 1. BuiltInForVersion("0.14.0", "es-MX")
{
    ReleaseNotesDocument es = ReleaseNotesCatalog.BuiltInForVersion("0.14.0", "es-MX");
    Check("BuiltIn 0.14.0 ES version", es.Version == "0.14.0", es.Version);
    Check("BuiltIn 0.14.0 ES title & summary", !string.IsNullOrWhiteSpace(es.Title) && !string.IsNullOrWhiteSpace(es.Summary));
    Check("BuiltIn 0.14.0 ES has New/Improved/Fixed",
        es.Entries.Any(e => e.Category == ReleaseNoteCategory.New)
        && es.Entries.Any(e => e.Category == ReleaseNoteCategory.Improved)
        && es.Entries.Any(e => e.Category == ReleaseNoteCategory.Fixed));

    string joinedEs = string.Join(" ", es.Entries.Select(e => e.Text));
    Check("BuiltIn 0.14.0 ES covers key features",
        joinedEs.Contains("Liquid Glass", StringComparison.OrdinalIgnoreCase)
        && joinedEs.Contains("dictation-worker", StringComparison.OrdinalIgnoreCase)
        && joinedEs.Contains("Hey Scout", StringComparison.OrdinalIgnoreCase)
        && joinedEs.Contains("fast-dpdfnet", StringComparison.OrdinalIgnoreCase)
        && joinedEs.Contains("SMTC", StringComparison.OrdinalIgnoreCase)
        && joinedEs.Contains(".sq8.cache", StringComparison.OrdinalIgnoreCase)
        && joinedEs.Contains("WSearch", StringComparison.OrdinalIgnoreCase)
        && joinedEs.Contains("Ctrl+C", StringComparison.OrdinalIgnoreCase)
        && joinedEs.Contains("ActionPanel", StringComparison.OrdinalIgnoreCase));
}

// 2. BuiltInForVersion("0.14.0", "en-US") and v-prefix normalization
{
    ReleaseNotesDocument en = ReleaseNotesCatalog.BuiltInForVersion("v0.14.0", "en-US");
    Check("BuiltIn v0.14.0 EN normalizes version", en.Version == "0.14.0", en.Version);
    Check("BuiltIn 0.14.0 EN title in English", en.Title.Contains("What's New", StringComparison.Ordinal));
    Check("BuiltIn 0.14.0 EN has New/Improved/Fixed",
        en.Entries.Any(e => e.Category == ReleaseNoteCategory.New)
        && en.Entries.Any(e => e.Category == ReleaseNoteCategory.Improved)
        && en.Entries.Any(e => e.Category == ReleaseNoteCategory.Fixed));

    string joinedEn = string.Join(" ", en.Entries.Select(e => e.Text));
    Check("BuiltIn 0.14.0 EN covers key features",
        joinedEn.Contains("Liquid Glass", StringComparison.OrdinalIgnoreCase)
        && joinedEn.Contains("dictation-worker", StringComparison.OrdinalIgnoreCase)
        && joinedEn.Contains("Hey Scout", StringComparison.OrdinalIgnoreCase)
        && joinedEn.Contains("fast-dpdfnet", StringComparison.OrdinalIgnoreCase)
        && joinedEn.Contains("SMTC", StringComparison.OrdinalIgnoreCase)
        && joinedEn.Contains(".sq8.cache", StringComparison.OrdinalIgnoreCase)
        && joinedEn.Contains("WSearch", StringComparison.OrdinalIgnoreCase)
        && joinedEn.Contains("Ctrl+C", StringComparison.OrdinalIgnoreCase)
        && joinedEn.Contains("ActionPanel", StringComparison.OrdinalIgnoreCase));
}

// 3. Parse Spanish Markdown headings & mixed bullet markers
{
    string mdEs = """
        # Scout 0.15.0
        Una actualización enfocada en velocidad y claridad.

        ### Novedades
        - Soporte de **refracción óptica** con `LiquidRefraction`.
        * Nuevo flujo guiado con mascota.

        ### Mejoras
        • Búsqueda semántica más rápida.

        ### Correcciones
        - Se corrigió el foco en [ActionPanel](https://example.com).
        """;

    ReleaseNotesDocument doc = ReleaseNotesCatalog.Parse("0.15.0", mdEs, "es-MX");
    Check("Parse ES title", doc.Title == "Scout 0.15.0", doc.Title);
    Check("Parse ES summary", doc.Summary.Contains("velocidad y claridad", StringComparison.Ordinal), doc.Summary);
    Check("Parse ES entry count", doc.Entries.Count == 4, doc.Entries.Count.ToString());
    Check("Parse ES categories",
        doc.Entries[0].Category == ReleaseNoteCategory.New
        && doc.Entries[1].Category == ReleaseNoteCategory.New
        && doc.Entries[2].Category == ReleaseNoteCategory.Improved
        && doc.Entries[3].Category == ReleaseNoteCategory.Fixed);
    Check("Parse ES strips bold/code/link markdown",
        doc.Entries[0].Text == "Soporte de refracción óptica con LiquidRefraction."
        && doc.Entries[3].Text == "Se corrigió el foco en ActionPanel.",
        $"{doc.Entries[0].Text} | {doc.Entries[3].Text}");
}

// 4. Parse English Markdown headings & unknown section -> Other
{
    string mdEn = """
        ## Scout 0.15.0 Release

        ### New
        - Added voice enrollment.
        ### Improved
        * Faster startup.
        ### Fixed
        - Fixed clipboard copy.
        ### Miscellaneous
        - Updated bundled notes.
        """;

    ReleaseNotesDocument doc = ReleaseNotesCatalog.Parse("0.15.0", mdEn, "en-US");
    Check("Parse EN title from H2", doc.Title == "Scout 0.15.0 Release", doc.Title);
    Check("Parse EN 4 categories",
        doc.Entries.Count == 4
        && doc.Entries[0].Category == ReleaseNoteCategory.New
        && doc.Entries[1].Category == ReleaseNoteCategory.Improved
        && doc.Entries[2].Category == ReleaseNoteCategory.Fixed
        && doc.Entries[3].Category == ReleaseNoteCategory.Other);
}

// 5. Parse empty/whitespace rawNotes falls back to built-in 0.14.0
{
    ReleaseNotesDocument fromNull = ReleaseNotesCatalog.Parse("0.14.0", null, "es-MX");
    ReleaseNotesDocument fromBlank = ReleaseNotesCatalog.Parse("0.14.0", "   \r\n  ", "en-US");
    Check("Parse null falls back to built-in 0.14.0 ES", fromNull.Entries.Count >= 6);
    Check("Parse whitespace falls back to built-in 0.14.0 EN", fromBlank.Entries.Count >= 6 && fromBlank.Title.Contains("What's New", StringComparison.Ordinal));
}

// 6. Parse malformed / garbage input never throws and falls back cleanly
{
    ReleaseNotesDocument garbageFor014 = ReleaseNotesCatalog.Parse("0.14.0", "###   \n\njust plain text without bullets", "es-MX");
    Check("Parse no-bullet markdown for 0.14.0 falls back to built-in", garbageFor014.Entries.Count >= 6);

    ReleaseNotesDocument garbageUnknown = ReleaseNotesCatalog.Parse("9.9.9", "### \n***\nplain summary text", "en-US");
    Check("Parse no-bullet markdown for unknown version stays safe",
        garbageUnknown.Version == "9.9.9" && garbageUnknown.Entries.Count == 0 && !string.IsNullOrWhiteSpace(garbageUnknown.Summary));
}

// 7. ShouldShowWhatsNew transitions
{
    Check("ShouldShowWhatsNew upgrade 0.13.12 -> 0.14.0", ReleaseNotesCatalog.ShouldShowWhatsNew("0.13.12", "0.14.0"));
    Check("ShouldShowWhatsNew upgrade v0.13.9 -> v0.14.0", ReleaseNotesCatalog.ShouldShowWhatsNew("v0.13.9", "v0.14.0"));
    Check("ShouldShowWhatsNew prerelease -> stable", ReleaseNotesCatalog.ShouldShowWhatsNew("0.14.0-rc.1", "0.14.0"));
    Check("ShouldShowWhatsNew same version is false", !ReleaseNotesCatalog.ShouldShowWhatsNew("0.14.0", "0.14.0"));
    Check("ShouldShowWhatsNew same version with v-prefix is false", !ReleaseNotesCatalog.ShouldShowWhatsNew("v0.14.0", "0.14.0"));
    Check("ShouldShowWhatsNew downgrade is false", !ReleaseNotesCatalog.ShouldShowWhatsNew("0.14.0", "0.13.12"));
    Check("ShouldShowWhatsNew empty lastSeen is false (fresh install)", !ReleaseNotesCatalog.ShouldShowWhatsNew("", "0.14.0"));
    Check("ShouldShowWhatsNew null lastSeen is false", !ReleaseNotesCatalog.ShouldShowWhatsNew(null, "0.14.0"));
    Check("ShouldShowWhatsNew empty current is false", !ReleaseNotesCatalog.ShouldShowWhatsNew("0.13.12", ""));
    Check("ShouldShowWhatsNew malformed different strings returns true without throwing", ReleaseNotesCatalog.ShouldShowWhatsNew("dev-alpha", "dev-beta"));
    Check("ShouldShowWhatsNew malformed identical strings returns false", !ReleaseNotesCatalog.ShouldShowWhatsNew("dev-alpha", "dev-alpha"));
    Check("ShouldShowWhatsNew 2-part version upgrade", ReleaseNotesCatalog.ShouldShowWhatsNew("0.13", "0.14"));
    Check("ShouldShowWhatsNew overload existing profile fresh upgrade", ReleaseNotesCatalog.ShouldShowWhatsNew("", "0.14.0", hasExistingProfile: true));
    Check("ShouldShowWhatsNew overload brand new profile", !ReleaseNotesCatalog.ShouldShowWhatsNew("", "0.14.0", hasExistingProfile: false));
}

// 8. ScoutSettings LastSeenVersion & OnboardingCompleted persistence + null-safe load
{
    string tempDir = Path.Combine(Path.GetTempPath(), "scout-relnotes-check-" + Guid.NewGuid().ToString("N"));
    try
    {
        Directory.CreateDirectory(tempDir);
        // Legacy settings.json with explicit null LastSeenVersion and missing OnboardingCompleted
        File.WriteAllText(Path.Combine(tempDir, "settings.json"), """{"LastSeenVersion":null}""");
        ScoutSettings loadedLegacy = ScoutSettings.Load(tempDir);
        Check("ScoutSettings null-safe LastSeenVersion", loadedLegacy.LastSeenVersion == "");
        Check("ScoutSettings default OnboardingCompleted is false", !loadedLegacy.OnboardingCompleted);

        loadedLegacy.LastSeenVersion = "0.14.0";
        loadedLegacy.OnboardingCompleted = true;
        loadedLegacy.Save(tempDir);

        ScoutSettings reloaded = ScoutSettings.Load(tempDir);
        Check("ScoutSettings roundtrip LastSeenVersion & OnboardingCompleted",
            reloaded.LastSeenVersion == "0.14.0" && reloaded.OnboardingCompleted);
    }
    finally
    {
        if (Directory.Exists(tempDir))
            Directory.Delete(tempDir, recursive: true);
    }
}

Console.WriteLine();
Console.WriteLine($"Scout.ReleaseNotes.Checks: {passed} passed, {failed} failed.");
return failed == 0 ? 0 : 1;
