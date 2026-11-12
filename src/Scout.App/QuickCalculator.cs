using System;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using Scout.Core;
namespace Scout;

public partial class MainWindow
{
    // Binding belongs to the result object, not a launchable path or query string.
    // Old rows can be collected; no calculator history is written to preferences.
    readonly ConditionalWeakTable<ResultItem,QuickCalculation> quickCalculations=new();
    ResultItem? CreateQuickCalculationItem(QuickCalculation calculation)
    {
        if(calculation.Status is QuickCalculationStatus.NotExpression or QuickCalculationStatus.Incomplete)return null;
        string title=calculation.Status==QuickCalculationStatus.Success?calculation.Format(CultureInfo.CurrentCulture):CalculationError(calculation.ErrorCode);
        string detail=System.Text.RegularExpressions.Regex.Replace(calculation.Expression,@"\s+"," ").Trim();
        if(calculation.Expression.Contains('%'))detail+=UiText.TranslateLabel(" · % = dividir entre 100");
        detail+=calculation.Status==QuickCalculationStatus.Success?UiText.TranslateLabel(" · Enter para copiar"):UiText.TranslateLabel(" · Revisa la expresión");
        var item=new ResultItem(new(title,"scout-calculator:"+(calculation.Status==QuickCalculationStatus.Success?calculation.InvariantText:calculation.ErrorCode.ToString()),"Calculadora",detail,"Calculadora"),"Calculadora");
        item.SetFeedback(detail);quickCalculations.Add(item,calculation);return item;
    }
    bool TryExecuteQuickCalculation(ResultItem item)
    {
        if(item.Hit.Kind!="Calculadora")return false;
        if(!quickCalculations.TryGetValue(item,out var calculation))
        {Notify(UiText.TranslateLabel("Vuelve a escribir la operación para calcularla."));return true;}
        if(calculation.Status!=QuickCalculationStatus.Success){Notify(CalculationError(calculation.ErrorCode));return true;}
        try{Clipboard.SetText(calculation.InvariantText);Notify(UiText.TranslateLabel("Resultado copiado."));}
        catch(ExternalException){Notify(UiText.TranslateLabel("El portapapeles está ocupado. Inténtalo de nuevo."));}
        return true;
    }
    static string CalculationError(QuickCalculationError error)=>error switch
    {
        QuickCalculationError.DivisionByZero=>UiText.TranslateLabel("No se puede dividir entre cero"),
        QuickCalculationError.Domain=>UiText.TranslateLabel("La operación no tiene resultado real válido"),
        QuickCalculationError.NumberOutOfRange=>UiText.TranslateLabel("El resultado está fuera del rango admitido"),
        QuickCalculationError.LimitExceeded=>UiText.TranslateLabel("La expresión supera el límite de cálculo"),
        _=>UiText.TranslateLabel("Expresión matemática no válida")
    };
}
