#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Scout.Core;

// Product chrome only. File contents, paths, Windows-provided names and engine
// diagnostics are never passed through an automatic translation mechanism.
public static class ScoutLocalization
{
    public static string NormalizeLanguage(string? value)=>value is "en" or "en-US"?"en-US":"es-MX";
    /// <summary>Operating-system UI language normalized to Scout's supported locales.</summary>
    public static string SystemLanguage()=>NormalizeLanguage(CultureInfo.CurrentUICulture.Name);
    /// <summary>The interface language, for code that has no access to the WPF UiText (set by UiText.Configure).</summary>
    public static string CurrentLanguage {get;set;}="es-MX";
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
}
