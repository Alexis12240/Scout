using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using Scout.Core;

namespace Scout;

internal static class UiText
{
    internal static event Action? Changed;
    internal static string Language {get;private set;}="es-MX";
    internal static void Configure(string? language)
    {
        Language=ScoutLocalization.NormalizeLanguage(language);
        if(Application.Current is not {} app)return;
        foreach(var entry in UiStrings.All){app.Resources["Ui."+entry.Key]=ScoutLocalization.Text(entry,Language);app.Resources["Ui.Label."+ScoutLocalization.Text(entry,"es-MX")]=TranslateLabel(ScoutLocalization.Text(entry,"es-MX"));}
        app.Resources["Ui.LabelConverter"]=new UiLabelConverter();
        Changed?.Invoke();
    }
    internal static string Get(UiString text,params object?[] arguments)=>ScoutLocalization.Get(text,Language,arguments);
    /// <summary>Binds <paramref name="property"/> to the live resource of <paramref name="text"/>, so it follows language changes.</summary>
    internal static void Bind(FrameworkElement target,DependencyProperty property,UiString text)
    {
        string key="Ui."+text.Key;Application.Current.Resources[key]=Get(text);target.SetResourceReference(property,key);
    }
    internal static string Get(string key,params object[] arguments)=>ScoutLocalization.Get(key,Language,arguments);
    internal static string TranslateLabel(string label)=>ScoutLocalization.TranslateLabel(label,Language);
    internal static string Format(FormattableString text)=>string.Format(CultureInfo.GetCultureInfo(Language),TranslateLabel(text.Format),text.GetArguments());
    internal static void BindLabel(FrameworkElement target,DependencyProperty property,string label)
    {
        string key="Ui.Label."+label;Application.Current.Resources[key]=TranslateLabel(label);target.SetResourceReference(property,key);
    }
}

public sealed class UiLabelConverter:IValueConverter
{
    public object Convert(object value,Type targetType,object parameter,CultureInfo culture)=>value is string label?UiText.TranslateLabel(label):value;
    public object ConvertBack(object value,Type targetType,object parameter,CultureInfo culture)=>Binding.DoNothing;
}
