using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using Scout.Core;

namespace Scout;

internal static class UiText
{
    internal static string Language {get;private set;}="es-MX";
    internal static void Configure(string? language)
    {
        Language=ScoutLocalization.NormalizeLanguage(language);
        if(Application.Current is not {} app)return;
        var spanish=ScoutLocalization.Strings("es-MX");
        foreach(var entry in ScoutLocalization.Strings(Language)){app.Resources["Ui."+entry.Key]=entry.Value;app.Resources["Ui.Label."+spanish[entry.Key]]=entry.Value;}
        app.Resources["Ui.LabelConverter"]=new UiLabelConverter();
    }
    internal static string Get(string key,params object[] arguments)=>ScoutLocalization.Get(key,Language,arguments);
    internal static string TranslateLabel(string label)=>ScoutLocalization.TranslateLabel(label,Language);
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
