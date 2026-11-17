using System.Text;
using System.Text.RegularExpressions;
using Scout.Core;

// Localization safety net. golden.tsv pins, for every supported language, the text each
// string key, each translatable label and each command presentation resolves to. It was
// generated once, before the localization rework, with --write-golden: never regenerate
// it to make this suite pass. A difference means users would see different text.
int checks=0;
void Check(bool value,string name){if(!value)throw new Exception(name);checks++;Console.WriteLine("PASS "+name);}
string[] languages={"es-MX","en-US"};
string root=FindRoot();
string goldenPath=Path.Combine(root,"tests","Scout.Localization.Checks","golden.tsv");

if(args.Length>0&&args[0]=="--write-golden")
{
    var labels=new SortedSet<string>(StringComparer.Ordinal);
    foreach(var key in Current.Keys())labels.Add(Current.Text(key,"es-MX"));
    if(args.Length>1)foreach(var line in File.ReadAllLines(args[1],Encoding.UTF8))if(line.Length>0)labels.Add(Golden.Unescape(line));
    File.WriteAllText(goldenPath,Golden.Render(languages,labels),new UTF8Encoding(false));
    Console.WriteLine("Wrote "+goldenPath);return;
}

var golden=Golden.Parse(File.ReadAllLines(goldenPath,Encoding.UTF8));
Check(golden.Keys.Count>0&&golden.Labels.Count>0&&golden.Commands.Count>0&&golden.Preferences.Count>0,"golden snapshot is present and covers keys, labels, commands and preference identifiers");

// 1. Every key keeps its text in every language.
var keys=Current.Keys().ToHashSet(StringComparer.Ordinal);
var missingKeys=golden.Keys.Select(row=>row.Key).Distinct().Where(key=>!keys.Contains(key)).ToList();
Check(missingKeys.Count==0,"every golden key still exists: "+string.Join(", ",missingKeys.Take(10)));
var changedKeys=golden.Keys.Where(row=>Current.Text(row.Key,row.Language)!=row.Text).Select(row=>row.Key+" ["+row.Language+"]").ToList();
Check(changedKeys.Count==0,$"all {golden.Keys.Count} golden key texts are byte-identical: "+string.Join(", ",changedKeys.Take(10)));

// 2. Every label that used to be translated by its Spanish text keeps resolving to the same text.
var changedLabels=golden.Labels.Where(row=>!Current.LabelResolves(row.Label,row.Language,row.Text)).Select(row=>Golden.Escape(row.Label)+" ["+row.Language+"]").ToList();
Check(changedLabels.Count==0,$"all {golden.Labels.Count} golden label resolutions are byte-identical: "+string.Join(", ",changedLabels.Take(10)));

// 3. Command presentation (titles, categories, details and search aliases) is unchanged.
var commands=CommandCatalog.All.ToDictionary(command=>command.Id,StringComparer.Ordinal);
var changedCommands=new List<string>();
foreach(var row in golden.Commands)
{
    // Windows Settings pages filtered by a newer OS build than the golden machine (Windows 11 26300) may be absent.
    if(!commands.TryGetValue(row.Id,out var command)){if(!row.Id.StartsWith("win:",StringComparison.Ordinal))changedCommands.Add(row.Id+" missing");continue;}
    if(Current.CommandField(command,row.Field,row.Language)!=row.Text)changedCommands.Add(row.Id+"."+row.Field+" ["+row.Language+"]");
}
Check(changedCommands.Count==0,$"all {golden.Commands.Count} golden command presentations are byte-identical: "+string.Join(", ",changedCommands.Take(10)));
var goldenCommandIds=golden.Commands.Select(row=>row.Id).ToHashSet(StringComparer.Ordinal);
Check(commands.Keys.All(goldenCommandIds.Contains),"every command identifier is pinned by the golden snapshot");

// 4. Persisted preference command identifiers are unchanged.
var preferences=ScoutPreferenceCatalog.All;
Check(golden.Preferences.Count==preferences.Count&&golden.Preferences.All(row=>preferences[row.Index].Id==row.Id),"preference command identifiers (stored in favorites and usage history) are unchanged");

// 5. Completeness: every language has every key, no empty text, matching format placeholders.
foreach(var language in languages)Check(Current.Keys().All(key=>Current.Text(key,language).Length>0),"every key has non-empty text in "+language);
var placeholderMismatches=Current.Keys().Where(key=>!Placeholders(Current.Text(key,languages[0])).SequenceEqual(Placeholders(Current.Text(key,languages[1])))).ToList();
Check(placeholderMismatches.Count==0,"format placeholders match across languages: "+string.Join(", ",placeholderMismatches.Take(10)));
var invalidFormats=Current.Keys().SelectMany(key=>languages.Select(language=>(key,language))).Where(pair=>!FormatIsValid(Current.Text(pair.key,pair.language))).Select(pair=>pair.key+" ["+pair.language+"]").ToList();
Check(invalidFormats.Count==0,"every text with placeholders is a valid composite format: "+string.Join(", ",invalidFormats.Take(10)));

// 6. XAML resource references resolve to existing strings.
foreach(var xaml in Directory.GetFiles(Path.Combine(root,"src","Scout.App"),"*.xaml",SearchOption.AllDirectories))
{
    string text=File.ReadAllText(xaml);
    var unresolved=Regex.Matches(text,@"\{DynamicResource Ui\.([^}]+)\}").Select(m=>m.Groups[1].Value).Where(name=>!Current.ResourceExists(name)).ToList();
    Check(unresolved.Count==0,"XAML string resources resolve in "+Path.GetFileName(xaml)+": "+string.Join(", ",unresolved));
}

// 7. One mechanism: the label lookup and its entry points are gone from the product sources.
var legacyEntryPoints=new Regex(@"TranslateLabel|BindLabel|UiText\.Format\(|Ui\.Label\.|UiLabelConverter|Ui\.LabelConverter|UiText\.Get\(""|ScoutLocalization\.Get\(""");
foreach(var project in new[]{"Scout.App","Scout.Core","Scout.Setup","Scout.Setup.Core"})
{
    var offenders=Directory.GetFiles(Path.Combine(root,"src",project),"*.*",SearchOption.AllDirectories)
        .Where(path=>(path.EndsWith(".cs",StringComparison.Ordinal)||path.EndsWith(".xaml",StringComparison.Ordinal))&&!path.Contains(Path.DirectorySeparatorChar+"obj"+Path.DirectorySeparatorChar)&&!path.Contains(Path.DirectorySeparatorChar+"bin"+Path.DirectorySeparatorChar))
        .Where(path=>legacyEntryPoints.IsMatch(File.ReadAllText(path))).Select(Path.GetFileName).ToList();
    Check(offenders.Count==0,"no label lookup or string-key entry point remains in "+project+": "+string.Join(", ",offenders));
}
Check(UiStrings.All.Select(entry=>entry.Key).Distinct(StringComparer.Ordinal).Count()==UiStrings.All.Count,"every UI string key is unique");

// 8. Identifiers that travel as text keep their historical (Spanish) values, so stored data keeps its meaning.
Check(HitKinds.File=="Archivo"&&HitKinds.Folder=="Carpeta"&&HitKinds.App=="App"&&HitKinds.Command=="Sistema"&&HitKinds.Web=="Web"&&HitKinds.Semantic=="Semántica"&&HitKinds.Calculator=="Calculadora","hit kinds keep the values stored in favorites and usage history");
Check(SemanticModes.Economy=="Economico"&&SemanticModes.Balanced=="Equilibrado"&&SemanticModes.Maximum=="Máximo rendimiento"&&SemanticScopes.All=="Todo"&&SemanticScopes.Documents=="Documentos","semantic mode and scope keep their settings.json values");
Check(NativeDevices.AutoIntegrated=="Auto con integrada"&&NativeDevices.Integrated=="Integrada"&&ThemeModes.System=="Sistema"&&ThemeModes.Light=="Claro"&&ThemeModes.Dark=="Oscuro"&&MonitorModes.Primary=="Principal"&&MonitorModes.Previous=="Anterior"&&MonitorModes.Cursor=="Cursor"&&UpdateModes.Notify=="Notify"&&UpdateModes.Manual=="Manual","device, theme, monitor and update preferences keep their settings.json values");
Check(CommandCategories.Power=="Energía"&&CommandCategories.Scout=="Scout"&&CommandCategories.WindowsSettingsPrefix=="Windows · "&&CommandCategories.System=="Sistema","command categories keep the values stored as favorite projects");
Check(SearchModes.All=="Todo"&&SearchModes.Files=="Archivos"&&SearchModes.Semantic=="Semántica"&&ResultGroups.Frequent=="Frecuentes"&&ResultGroups.Commands=="Comandos"&&IndexPhases.UpdatingContent=="Actualizando contenido","search modes (XAML tags), result groups (group order) and index phases keep their values");
var modeTags=Regex.Matches(File.ReadAllText(Path.Combine(root,"src","Scout.App","MainWindow.xaml")),@"<ComboBoxItem Tag=""([^""]+)""").Select(m=>m.Groups[1].Value).ToArray();
Check(modeTags.SequenceEqual([SearchModes.All,SearchModes.Favorites,SearchModes.Apps,SearchModes.Files,SearchModes.System,SearchModes.Web,SearchModes.Semantic]),"the launcher's mode tags in MainWindow.xaml are exactly the SearchModes values");
var defaults=new ScoutSettings();
Check(defaults.SemanticMode=="Economico"&&defaults.SemanticScope=="Todo"&&defaults.SemanticNativeDevice=="Auto"&&defaults.MonitorMode=="Cursor"&&defaults.ThemeMode=="Sistema"&&defaults.UpdateCheckMode=="Notify","new settings keep the historical default values");
string legacyDirectory=Path.Combine(Path.GetTempPath(),"scout-localization-checks-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(legacyDirectory);
try
{
    // A settings.json written by earlier versions, with every Spanish identifier Scout stores.
    const string legacyJson="""
    {"SemanticMode":"Máximo rendimiento","SemanticScope":"Documentos","SemanticDevice":"CUDA","SemanticNativeDevice":"Auto con integrada","SemanticBackend":"LlamaCpp",
     "MonitorMode":"Anterior","ThemeMode":"Oscuro","UpdateCheckMode":"Manual","UILanguage":"en-US","IdentityVersion":1,
     "Favorites":[{"Id":"a","Title":"Informe","Target":"C:\\datos\\informe.pdf","Kind":"Archivo"},{"Id":"b","Title":"Proyectos","Target":"C:\\datos","Kind":"Carpeta"},
                  {"Id":"c","Title":"Tema · Scout","Target":"cmd:scout-pref-tema","Kind":"Sistema","Project":"Scout"},{"Id":"d","Title":"Apagar equipo","Target":"cmd:shutdown","Kind":"Sistema","Project":"Energía"},
                  {"Id":"e","Title":"Pantalla","Target":"cmd:win:display","Kind":"Sistema","Project":"Windows · Sistema"}],
     "UsageHistory":[{"Title":"Notas","Target":"C:\\datos\\notas","Kind":"Carpeta","Project":"","Uses":3,"LastUsed":"2026-01-01T00:00:00Z"}]}
    """;
    File.WriteAllText(Path.Combine(legacyDirectory,"settings.json"),legacyJson);
    var stored=ScoutSettings.Load(legacyDirectory);
    Check(stored.SemanticMode==SemanticModes.Maximum&&stored.SemanticScope==SemanticScopes.Documents&&stored.SemanticNativeDevice==NativeDevices.AutoIntegrated&&stored.MonitorMode==MonitorModes.Previous&&stored.ThemeMode==ThemeModes.Dark&&stored.UpdateCheckMode==UpdateModes.Manual,"legacy preference values load as the same identifiers");
    Check(SemanticModes.Label(stored.SemanticMode)==UiStrings.SettingsPerformance&&SemanticScopes.Label(stored.SemanticScope)==UiStrings.SettingsDocuments&&NativeDevices.Label(stored.SemanticNativeDevice)==UiStrings.SettingsIntegratedAuto&&ThemeModes.Label(stored.ThemeMode)==UiStrings.SettingsDark&&MonitorModes.Label(stored.MonitorMode)==UiStrings.SettingsPreviousMonitor,"legacy preference values keep their display text");
    Check(stored.Favorites.Select(favorite=>favorite.Kind).SequenceEqual([HitKinds.File,HitKinds.Folder,HitKinds.Command,HitKinds.Command,HitKinds.Command])&&stored.UsageHistory.Single().Kind==HitKinds.Folder,"legacy favorite and usage kinds load as the same identifiers");
    Check(ScoutPreferenceCatalog.Find("scout-pref-tema")?.Title==UiStrings.SettingsTheme&&CommandCatalog.All.Any(command=>"cmd:"+command.Id=="cmd:shutdown"),"stored preference and command favorites still resolve to their commands");
    Check(CommandCategories.Display(stored.Favorites[3].Project,"en-US")=="Power"&&CommandCategories.Display(stored.Favorites[4].Project,"en-US")=="Windows · System"&&ResultGroups.Display(stored.Favorites[2].Project,"en-US")=="Scout","stored command categories keep their display text");
    stored.Save(legacyDirectory);
    var reloaded=System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(legacyDirectory,"settings.json"))).RootElement;
    var original=System.Text.Json.JsonDocument.Parse(legacyJson).RootElement;
    bool SameValue(string name)=>reloaded.GetProperty(name).GetString()==original.GetProperty(name).GetString();
    Check(new[]{"SemanticMode","SemanticScope","SemanticDevice","SemanticNativeDevice","MonitorMode","ThemeMode","UpdateCheckMode"}.All(SameValue),"saving legacy settings writes back the same preference values (no migration)");
    Check(reloaded.GetProperty("Favorites").EnumerateArray().Select(f=>f.GetProperty("Kind").GetString()+"|"+f.GetProperty("Project").GetString()).SequenceEqual(["Archivo|","Carpeta|","Sistema|Scout","Sistema|Energía","Sistema|Windows · Sistema"]),"saving legacy settings writes back the same favorite kinds and projects");
}
finally{try{Directory.Delete(legacyDirectory,true);}catch(IOException){}}

Console.WriteLine($"{checks} localization checks passed; {golden.Keys.Count} key texts, {golden.Labels.Count} label resolutions, {golden.Commands.Count} command fields pinned.");

static string[] Placeholders(string text)=>Regex.Matches(text.Replace("{{","").Replace("}}",""),@"\{(\d+)(,-?\d+)?(:[^}]*)?\}").Select(m=>m.Value).Distinct().Order(StringComparer.Ordinal).ToArray();
static bool FormatIsValid(string text)
{
    if(Placeholders(text).Length==0)return true;
    try{_=string.Format(System.Globalization.CultureInfo.InvariantCulture,text,Enumerable.Range(0,10).Select(_=>(object)0).ToArray());return true;}catch(FormatException){return false;}
}
static string FindRoot()
{
    for(var directory=new DirectoryInfo(AppContext.BaseDirectory);directory is not null;directory=directory.Parent)
        if(File.Exists(Path.Combine(directory.FullName,"Scout.slnx")))return directory.FullName;
    throw new DirectoryNotFoundException("Scout.slnx not found above "+AppContext.BaseDirectory);
}

/// <summary>How the product resolves text today. This is the only part that follows the localization API.</summary>
static class Current
{
    static readonly Dictionary<string,UiString> byKey=UiStrings.All.ToDictionary(entry=>entry.Key,StringComparer.Ordinal);
    public static IEnumerable<string> Keys()=>byKey.Keys.Order(StringComparer.Ordinal);
    public static string Text(string key,string language)=>ScoutLocalization.Text(byKey[key],language);
    // Only used by --write-golden, which ran once on the label lookup that no longer exists.
    public static string Label(string label,string language)=>throw new InvalidOperationException("The golden snapshot is never regenerated.");
    // The label lookup is gone: every call site now names its UiString. A golden label keeps its text when
    // Spanish shows the label itself and English shows the text of one string with that Spanish text
    // (the "Windows · " prefix is kept, and a label without any string was shown unchanged).
    public static bool LabelResolves(string label,string language,string expected)
    {
        if(ScoutLocalization.NormalizeLanguage(language)!="en-US")return expected==label;
        const string prefix="Windows · ";
        if(label.StartsWith(prefix,StringComparison.Ordinal))return expected.StartsWith(prefix,StringComparison.Ordinal)&&LabelResolves(label[prefix.Length..],language,expected[prefix.Length..]);
        var matches=UiStrings.All.Where(entry=>ScoutLocalization.Text(entry,"es-MX")==label).ToList();
        return matches.Count==0?expected==label:matches.Any(entry=>ScoutLocalization.Text(entry,"en-US")==expected);
    }
    public static bool ResourceExists(string name)=>name=="ResultGroupConverter"||byKey.ContainsKey(name);
    public static string CommandField(CommandSpec command,string field,string language)=>field switch
    {
        "Title"=>CommandLocalization.Title(command,language),
        "Category"=>CommandLocalization.Category(command,language),
        "Detail"=>CommandLocalization.Detail(command,language),
        "Aliases"=>command.Aliases,
        _=>throw new ArgumentException(field)
    };
}

static class Golden
{
    public sealed record KeyRow(string Key,string Language,string Text);
    public sealed record LabelRow(string Label,string Language,string Text);
    public sealed record CommandRow(string Id,string Field,string Language,string Text);
    public sealed record PreferenceRow(int Index,string Id);
    public sealed record Snapshot(List<KeyRow> Keys,List<LabelRow> Labels,List<CommandRow> Commands,List<PreferenceRow> Preferences);

    public static string Render(string[] languages,IEnumerable<string> labels)
    {
        var text=new StringBuilder();
        text.Append("# Scout localization golden snapshot (UTF-8, LF; \\\\ \\t \\n \\r escaped). Generated once before the rework; never regenerate.\n");
        foreach(var key in Current.Keys())foreach(var language in languages)text.Append("K\t").Append(Escape(key)).Append('\t').Append(language).Append('\t').Append(Escape(Current.Text(key,language))).Append('\n');
        foreach(var label in labels)foreach(var language in languages)text.Append("L\t").Append(Escape(label)).Append('\t').Append(language).Append('\t').Append(Escape(Current.Label(label,language))).Append('\n');
        foreach(var command in CommandCatalog.All.OrderBy(command=>command.Id,StringComparer.Ordinal))
        {
            foreach(var field in new[]{"Title","Category","Detail"})foreach(var language in languages)
                text.Append("C\t").Append(Escape(command.Id)).Append('\t').Append(field).Append('\t').Append(language).Append('\t').Append(Escape(Current.CommandField(command,field,language))).Append('\n');
            text.Append("C\t").Append(Escape(command.Id)).Append("\tAliases\t*\t").Append(Escape(command.Aliases)).Append('\n');
        }
        for(int index=0;index<ScoutPreferenceCatalog.All.Count;index++)text.Append("P\t").Append(index).Append('\t').Append(Escape(ScoutPreferenceCatalog.All[index].Id)).Append('\n');
        return text.ToString();
    }
    public static Snapshot Parse(string[] lines)
    {
        var snapshot=new Snapshot(new(),new(),new(),new());
        foreach(var line in lines)
        {
            if(line.Length==0||line[0]=='#')continue;
            var cells=line.Split('\t').Select(Unescape).ToArray();
            switch(cells[0])
            {
                case "K":snapshot.Keys.Add(new(cells[1],cells[2],cells[3]));break;
                case "L":snapshot.Labels.Add(new(cells[1],cells[2],cells[3]));break;
                case "C":snapshot.Commands.Add(new(cells[1],cells[2],cells[3],cells[4]));break;
                case "P":snapshot.Preferences.Add(new(int.Parse(cells[1]),cells[2]));break;
                default:throw new FormatException("Unknown golden row: "+line);
            }
        }
        return snapshot;
    }
    public static string Escape(string value)=>value.Replace("\\","\\\\").Replace("\t","\\t").Replace("\n","\\n").Replace("\r","\\r");
    public static string Unescape(string value)
    {
        var text=new StringBuilder(value.Length);
        for(int index=0;index<value.Length;index++)
        {
            if(value[index]!='\\'||index+1==value.Length){text.Append(value[index]);continue;}
            char next=value[++index];text.Append(next switch{'t'=>'\t','n'=>'\n','r'=>'\r',_=>next});
        }
        return text.ToString();
    }
}
