using System.Globalization;

namespace Scout.Core;

// Product chrome only. File contents, paths, Windows-provided names and engine
// diagnostics are never passed through an automatic translation mechanism.
public static class ScoutLocalization
{
    public static string NormalizeLanguage(string? value)=>value is "en" or "en-US"?"en-US":"es-MX";
    public static string DisplayName(string? value)=>NormalizeLanguage(value)=="en-US"?"English (US)":"Español (México)";
    /// <summary>Raw text of <paramref name="text"/> in <paramref name="language"/>, without formatting.</summary>
    public static string Text(UiString text,string? language)=>NormalizeLanguage(language)=="en-US"?text.English:text.Spanish;
    /// <summary>Text in <paramref name="language"/>; with arguments it is a composite format for that culture.</summary>
    public static string Get(UiString text,string? language,params object?[] arguments)
    {
        string value=Text(text,language);
        return arguments.Length==0?value:string.Format(CultureInfo.GetCultureInfo(NormalizeLanguage(language)),value,arguments);
    }
    /// <summary>Every string by key, for XAML resources (<c>Ui.&lt;key&gt;</c>).</summary>
    public static IReadOnlyDictionary<string,string> Strings(string? language)=>UiStrings.All.ToDictionary(entry=>entry.Key,entry=>Text(entry,language),StringComparer.Ordinal);
    public static string Get(string key,string? language,params object[] arguments)
    {
        var entry=UiStrings.All.FirstOrDefault(value=>value.Key==key)??throw new KeyNotFoundException("Missing UI string: "+key);
        return Get(entry,language,arguments);
    }
    public static string TranslateLabel(string label,string? language)
    {
        if(NormalizeLanguage(language)!="en-US")return label;
        if(label.StartsWith("Windows · ",StringComparison.Ordinal))return "Windows · "+TranslateLabel(label[10..],language);
        foreach(var entry in UiStrings.All)if(entry.Spanish==label)return entry.English;
        return label;
    }
}
