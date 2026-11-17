using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using Scout.Core;

namespace Scout;

/// <summary>WPF access to <see cref="UiStrings"/> in the current UI language. See docs/DESARROLLO_LOCAL.md.</summary>
internal static class UiText
{
    internal static event Action? Changed;
    internal static string Language {get;private set;}="es-MX";
    /// <summary>Selects the language and refreshes every <c>Ui.&lt;key&gt;</c> resource, so XAML
    /// <c>{DynamicResource Ui.&lt;key&gt;}</c> and <see cref="Bind"/> follow it live.</summary>
    internal static void Configure(string? language)
    {
        Language=ScoutLocalization.NormalizeLanguage(language);
        if(Application.Current is not {} app)return;
        foreach(var entry in UiStrings.All)app.Resources["Ui."+entry.Key]=ScoutLocalization.Text(entry,Language);
        app.Resources["Ui.ResultGroupConverter"]=new ResultGroupConverter();
        Changed?.Invoke();
    }
    /// <summary>Text in the current language; with arguments, a composite format for its culture.</summary>
    internal static string Get(UiString text,params object?[] arguments)=>ScoutLocalization.Get(text,Language,arguments);
    /// <summary>Binds <paramref name="property"/> to the live resource of <paramref name="text"/>, so it follows language changes.</summary>
    internal static void Bind(FrameworkElement target,DependencyProperty property,UiString text)
    {
        string key="Ui."+text.Key;Application.Current.Resources[key]=Get(text);target.SetResourceReference(property,key);
    }
    /// <summary>Display text of a stored value: its label in the current language, or the value itself when it has none.</summary>
    internal static string Display(string value,Func<string,UiString?> label)=>label(value) is {} text?Get(text):value;
    /// <summary>Spanish text regardless of the UI language. Only for surfaces that were never localized and must not
    /// change visibly (listed in the localization report); do not use it for new text.</summary>
    internal static string Untranslated(UiString text)=>ScoutLocalization.Text(text,"es-MX");
}

/// <summary>Status text kept until it is shown: a UI string, shown in the language current at that moment, or
/// text already composed by its producer. <see cref="ToString"/> and <see cref="Untranslated"/> return the
/// producer's text (Spanish for a UI string) for the surfaces that always showed it unlocalized.</summary>
internal readonly record struct StatusText(UiString? Text,string Composed)
{
    public static implicit operator StatusText(UiString text)=>new(text,ScoutLocalization.Text(text,"es-MX"));
    public static implicit operator StatusText(string composed)=>new(null,composed);
    internal string Show()=>Text is null?Composed:UiText.Get(Text);
    internal string Untranslated=>Composed;
    public override string ToString()=>Composed;
}

/// <summary>Result group header: <see cref="ResultGroups.Display"/> in the current language.</summary>
public sealed class ResultGroupConverter:IValueConverter
{
    public object Convert(object value,Type targetType,object parameter,CultureInfo culture)=>value is string group?ResultGroups.Display(group,UiText.Language):value;
    public object ConvertBack(object value,Type targetType,object parameter,CultureInfo culture)=>Binding.DoNothing;
}
