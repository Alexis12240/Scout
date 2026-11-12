using System.Text.Json.Nodes;

namespace Scout.Setup.Core;

public static class SetupPreferences
{
    // The installer owns these two explicit choices only. Unknown and future
    // properties survive; malformed preferences are never replaced by defaults.
    public static void SaveSelection(string path,string color,bool startWithWindows,bool ntfsAttempted,string uiLanguage="es-MX")
    {
        if(color is not ("Violet" or "Cyan" or "Coral" or "Amber"))throw new ArgumentException("Color no reconocido.",nameof(color));
        if(uiLanguage is not ("es-MX" or "en-US"))throw new ArgumentException("Idioma no reconocido.",nameof(uiLanguage));
        if(!Path.IsPathFullyQualified(path))throw new ArgumentException("La ruta de preferencias debe ser absoluta.",nameof(path));
        PathPolicy.CheckAncestors(path);
        bool exists=File.Exists(path);
        var settings=exists?JsonNode.Parse(File.ReadAllText(path)) as JsonObject
            ??throw new InvalidDataException("Las preferencias existentes no son un objeto JSON válido.")
            :new JsonObject{["SemanticBackend"]="LlamaCpp",["IdentityVersion"]=1,["BrandShape"]="Scout",["NtfsRuntimeAuthorizationAttempted"]=ntfsAttempted,["UILanguage"]=uiLanguage};
        // Language is selected explicitly on the first install. Repairs preserve
        // the existing app language, including the legacy empty/Spanish default.
        settings["BrandColor"]=color;settings["StartWithWindows"]=startWithWindows;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        DurableFile.WriteJson(path,settings);
    }
}
