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
        if(calculation.Expression.Contains('%'))detail+=UiText.Get(UiStrings.PercentDividesBy100);
        detail+=calculation.Status==QuickCalculationStatus.Success?UiText.Get(UiStrings.EnterCopy):UiText.Get(UiStrings.CheckExpression);
        var item=new ResultItem(new(title,"scout-calculator:"+(calculation.Status==QuickCalculationStatus.Success?calculation.InvariantText:calculation.ErrorCode.ToString()),ResultGroups.Calculator,detail,HitKinds.Calculator),ResultGroups.Calculator);
        item.SetFeedback(detail);quickCalculations.Add(item,calculation);return item;
    }
    bool TryExecuteQuickCalculation(ResultItem item)
    {
        if(item.Hit.Kind!=HitKinds.Calculator)return false;
        if(!quickCalculations.TryGetValue(item,out var calculation))
        {Notify(UiText.Get(UiStrings.TypeOperationAgainCalculate));return true;}
        if(calculation.Status!=QuickCalculationStatus.Success){Notify(CalculationError(calculation.ErrorCode));return true;}
        try{Clipboard.SetText(calculation.InvariantText);Notify(UiText.Get(UiStrings.ResultCopied));}
        catch(ExternalException){Notify(UiText.Get(UiStrings.ClipboardBusyTryAgain));}
        return true;
    }
    static string CalculationError(QuickCalculationError error)=>error switch
    {
        QuickCalculationError.DivisionByZero=>UiText.Get(UiStrings.CannotDivideZero),
        QuickCalculationError.Domain=>UiText.Get(UiStrings.OperationHasNoValid),
        QuickCalculationError.NumberOutOfRange=>UiText.Get(UiStrings.ResultOutsideSupportedRange),
        QuickCalculationError.LimitExceeded=>UiText.Get(UiStrings.ExpressionExceedsCalculationLimit),
        _=>UiText.Get(UiStrings.InvalidMathematicalExpression)
    };
}
