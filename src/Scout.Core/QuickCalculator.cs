using System.Globalization;
using System.Text.RegularExpressions;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Scout.Calculator.Checks")]

namespace Scout.Core;

public enum QuickCalculationStatus { NotExpression, Success, Incomplete, Invalid }
public enum QuickCalculationError { None, Syntax, DivisionByZero, Domain, NumberOutOfRange, LimitExceeded }
public sealed record QuickCalculation(QuickCalculationStatus Status,string Expression,double? Value=null,QuickCalculationError ErrorCode=QuickCalculationError.None)
{
    public bool IsExpression=>Status!=QuickCalculationStatus.NotExpression;
    public string InvariantText=>Value is {} number?FormatNumber(number,CultureInfo.InvariantCulture):"";
    public string Format(CultureInfo? culture=null)=>Value is {} number?FormatNumber(number,culture??CultureInfo.CurrentCulture):"";
    static string FormatNumber(double number,CultureInfo culture)=>(number==0?0:number).ToString("G15",culture);
}

/// <summary>Bounded arithmetic, never a script evaluator. Comma and dot are decimal
/// marks (no thousands separators); functions separate arguments with ';'. Percent
/// is postfix division by 100: 200*(1+10%)=220, while 200+10%=200.1. Powers associate
/// right, bind above unary minus, and every operation must produce a finite double.</summary>
public static class QuickCalculator
{
    public const int MaximumCharacters=512,MaximumDepth=32,MaximumOperations=256;
    static readonly HashSet<string> Names=new(StringComparer.OrdinalIgnoreCase){"pi","e","sqrt","abs","round","floor","ceil","ln","log"};
    static readonly Regex Date = new(
        @"^\s*(?:\d{4}[-/]\d{1,2}[-/]\d{1,2}|\d{1,2}[-/]\d{1,2}[-/]\d{4})\s*$",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking,
        TimeSpan.FromMilliseconds(25));

    public static QuickCalculation Evaluate(string? query) => Evaluate(query, Date);

    internal static QuickCalculation Evaluate(string? query, Regex datePattern)
    {
        string input = query?.Trim() ?? "";
        bool explicitRequest = input.StartsWith('=');
        string expression = explicitRequest ? input[1..].Trim() : input;
        if (!explicitRequest && !LooksLikeExpression(expression, datePattern))
        {
            return new(QuickCalculationStatus.NotExpression, expression);
        }
        if (expression.Length > MaximumCharacters)
        {
            return new(QuickCalculationStatus.Invalid, expression[..MaximumCharacters], ErrorCode: QuickCalculationError.LimitExceeded);
        }
        if (expression.Length == 0)
        {
            return new(QuickCalculationStatus.Incomplete, expression);
        }

        try
        {
            return new(QuickCalculationStatus.Success, expression, new Parser(expression).Parse());
        }
        catch (ParseFailure failure)
        {
            return new(failure.Incomplete ? QuickCalculationStatus.Incomplete : QuickCalculationStatus.Invalid, expression, ErrorCode: failure.Error);
        }
    }

    static bool LooksLikeExpression(string input, Regex datePattern)
    {
        // Do not parse IDs, paths, dates or a lone number as a calculator query.
        if (input.Length == 0 || input.Length > MaximumCharacters)
        {
            return false;
        }
        try
        {
            if (datePattern.IsMatch(input))
            {
                return false;
            }
        }
        catch (RegexMatchTimeoutException)
        {
            // Conservative fallback: a regex timeout never promotes text into an arithmetic calculation.
            return false;
        }
        bool operation=false,function=false,constant=false,number=false;
        for(int i=0;i<input.Length;i++)
        {
            char c=input[i];
            if(char.IsAsciiDigit(c)){number=true;continue;}
            if(char.IsWhiteSpace(c)||c is '.' or ',' or '(' or ')' or ';')continue;
            if(c is '+' or '-' or '*' or '/' or '^' or '%' or '×' or '÷' or '−'){operation=true;continue;}
            if(c=='π'){constant=true;continue;}
            if(!char.IsAsciiLetter(c))return false;
            int start=i;while(i+1<input.Length&&char.IsAsciiLetter(input[i+1]))i++;
            string name=input[start..(i+1)];if(!Names.Contains(name))return false;
            if(name.Equals("e",StringComparison.OrdinalIgnoreCase)&&start>0&&char.IsAsciiDigit(input[start-1]))continue; // scientific exponent
            if(name.Equals("pi",StringComparison.OrdinalIgnoreCase)||name.Equals("e",StringComparison.OrdinalIgnoreCase))constant=true;
            else
            {
                int next=i+1;while(next<input.Length&&char.IsWhiteSpace(input[next]))next++;
                if(next>=input.Length||input[next]!='(')return false;
                function=true;
            }
        }
        return function||operation&&(number||constant)||input=="π";
    }
    sealed class ParseFailure(QuickCalculationError error,bool incomplete=false):Exception
    {public QuickCalculationError Error{get;}=error;public bool Incomplete{get;}=incomplete;}
    sealed class Parser(string input)
    {
        int position,depth,operations;
        void Space(){while(position<input.Length&&char.IsWhiteSpace(input[position]))position++;}
        bool Take(char value){Space();if(position<input.Length&&input[position]==value){position++;return true;}return false;}
        bool End{get{Space();return position==input.Length;}}
        ParseFailure Syntax()=>new(QuickCalculationError.Syntax,End);
        void Enter(){if(++depth>MaximumDepth)throw new ParseFailure(QuickCalculationError.LimitExceeded);}
        double Checked(double value)
        {if(++operations>MaximumOperations)throw new ParseFailure(QuickCalculationError.LimitExceeded);if(!double.IsFinite(value))throw new ParseFailure(QuickCalculationError.NumberOutOfRange);return value;}
        public double Parse(){double result=Expression();if(!End)throw Syntax();return result;}
        double Expression()
        {
            Enter();try
            {
                double value=Term();while(true){if(Take('+'))value=Checked(value+Term());else if(Take('-')||Take('−'))value=Checked(value-Term());else return value;}
            }
            finally{depth--;}
        }
        double Term()
        {
            double value=Unary();while(true)
            {
                if(Take('*')||Take('×'))value=Checked(value*Unary());
                else if(Take('/')||Take('÷')){double divisor=Unary();if(divisor==0)throw new ParseFailure(QuickCalculationError.DivisionByZero);value=Checked(value/divisor);}
                else return value;
            }
        }
        double Unary()
        {
            Enter();try{if(Take('+'))return Unary();if(Take('-')||Take('−'))return Checked(-Unary());return Power();}finally{depth--;}
        }
        double Power()
        {
            double value=Primary();while(Take('%'))value=Checked(value/100);
            if(Take('^'))
            {
                double exponent=Unary();if(Math.Abs(exponent)>10000)throw new ParseFailure(QuickCalculationError.LimitExceeded);
                double result=Math.Pow(value,exponent);if(double.IsNaN(result))throw new ParseFailure(QuickCalculationError.Domain);return Checked(result);
            }
            return value;
        }
        double Primary()
        {
            Space();if(End)throw Syntax();
            if(Take('(')){double value=Expression();if(!Take(')'))throw Syntax();return value;}
            if(Take('π'))return Math.PI;
            if(char.IsAsciiLetter(input[position]))return Function();
            return Number();
        }
        double Number()
        {
            Space();int start=position;bool digits=false,decimalMark=false;
            while(position<input.Length)
            {
                char c=input[position];
                if(char.IsAsciiDigit(c)){digits=true;position++;}
                else if(c is '.' or ','){if(decimalMark)throw new ParseFailure(QuickCalculationError.Syntax);decimalMark=true;position++;}
                else break;
            }
            if(!digits)throw Syntax();
            if(position<input.Length&&input[position] is 'e' or 'E')
            {
                position++;if(position<input.Length&&input[position] is '+' or '-')position++;
                int exponentStart=position;while(position<input.Length&&char.IsAsciiDigit(input[position]))position++;
                if(exponentStart==position)throw Syntax();
            }
            string token=input[start..position].Replace(',','.');
            if(!double.TryParse(token,NumberStyles.Float,CultureInfo.InvariantCulture,out double value)||!double.IsFinite(value))throw new ParseFailure(QuickCalculationError.NumberOutOfRange);
            return value;
        }
        double Function()
        {
            int start=position;while(position<input.Length&&char.IsAsciiLetter(input[position]))position++;
            string name=input[start..position].ToLowerInvariant();
            if(name=="pi")return Math.PI;if(name=="e")return Math.E;
            if(!Names.Contains(name)||!Take('('))throw Syntax();
            double argument=Expression();double? second=null;if(Take(';'))second=Expression();
            if(!Take(')'))throw Syntax();
            if(name!="round"&&second is not null)throw new ParseFailure(QuickCalculationError.Syntax);
            double value;
            switch(name)
            {
                case "sqrt":if(argument<0)throw new ParseFailure(QuickCalculationError.Domain);value=Math.Sqrt(argument);break;
                case "abs":value=Math.Abs(argument);break;
                case "floor":value=Math.Floor(argument);break;
                case "ceil":value=Math.Ceiling(argument);break;
                case "ln":if(argument<=0)throw new ParseFailure(QuickCalculationError.Domain);value=Math.Log(argument);break;
                case "log":if(argument<=0)throw new ParseFailure(QuickCalculationError.Domain);value=Math.Log10(argument);break;
                case "round":
                    double precision=second??0;
                    if(precision!=Math.Truncate(precision)||precision<0||precision>15)throw new ParseFailure(QuickCalculationError.Domain);
                    value=Math.Round(argument,(int)precision,MidpointRounding.AwayFromZero);break;
                default:throw new ParseFailure(QuickCalculationError.Syntax);
            }
            return Checked(value);
        }
    }
}
