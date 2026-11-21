using System.Globalization;
using Scout.Core;

int checks=0;
void Check(bool value,string name){if(!value)throw new Exception(name);checks++;Console.WriteLine("PASS "+name);}
void Value(string expression,double expected)
{
    var result=QuickCalculator.Evaluate(expression);
    Check(result.Status==QuickCalculationStatus.Success&&result.Value is {} value&&Math.Abs(value-expected)<=Math.Max(1e-12,Math.Abs(expected)*1e-13),expression+" produces the expected mathematical result");
}
foreach(var (expression,expected) in new(string,double)[]{("2+2",4),("2+3*4",14),("(2+3)*4",20),("(1250*1.16)/3",1450.0/3),("2^3^2",512),("-2^2",-4),("(-2)^2",4),("2^-3",0.125),("--2+1",3),("5×3−2÷2",14),("1,5+2.5",4),("=1e3+2E-2",1000.02),("20%",0.2),("200*(1+10%)",220),("200+10%",200.1),("=sqrt(144)",12),("abs(-4)+floor(1.9)+ceil(1.1)",7),("round(2,345;2)",2.35),("round(-2.5)",-3),("ln(e)",1),("log(1000)",3),("pi*2",Math.PI*2),("π*2",Math.PI*2),("=.5+0,5",1),("0.1+0.2",0.3),("=123",123)})Value(expression,expected);
foreach(string query in new[]{"device manager","invoice-2026.pdf","C:/work/2+2.txt","C:\\Windows\\System32","2026-10-27","27/10/2026","27-10-2026","16-11-2026","1-2-2026","2026/10/27","123456","budget 2+2","https://example.com/2+2","sqrt manual","2026報告","", "calc.exe", "pi", "e"})
    Check(QuickCalculator.Evaluate(query).Status==QuickCalculationStatus.NotExpression,"ordinary search remains a search: "+query);
var slowRegex=new System.Text.RegularExpressions.Regex(@"^(\d+)+$",System.Text.RegularExpressions.RegexOptions.None,TimeSpan.FromMilliseconds(1));
string timeoutInput=new string('1',32)+"+1";
bool threwTimeout=false;
try{slowRegex.IsMatch(timeoutInput);}catch(System.Text.RegularExpressions.RegexMatchTimeoutException){threwTimeout=true;}
Check(threwTimeout&&QuickCalculator.Evaluate(timeoutInput,slowRegex).Status==QuickCalculationStatus.NotExpression,"regex match timeout falls back to NotExpression");
foreach(string input in new[]{"2+","(2+3","sqrt(","=","2^","=1e-"})
    Check(QuickCalculator.Evaluate(input).Status==QuickCalculationStatus.Incomplete,"unfinished typing remains incomplete: "+input);
foreach(var (input,error) in new[]{("2/0",QuickCalculationError.DivisionByZero),("sqrt(-1)",QuickCalculationError.Domain),("log(0)",QuickCalculationError.Domain),("(-2)^0.5",QuickCalculationError.Domain),("1e309+1",QuickCalculationError.NumberOutOfRange),("=1.234,56",QuickCalculationError.Syntax),("=1 000+2",QuickCalculationError.Syntax),("=sqrt(1;2)",QuickCalculationError.Syntax),("=round(1;1.5)",QuickCalculationError.Domain),("=round(1;20)",QuickCalculationError.Domain),("=System.IO.File.Delete('x')",QuickCalculationError.Syntax),("=pow(2;3)",QuickCalculationError.Syntax),("2^10001",QuickCalculationError.LimitExceeded)})
{
    var result=QuickCalculator.Evaluate(input);Check(result.Status==QuickCalculationStatus.Invalid&&result.ErrorCode==error,"invalid arithmetic stays a typed error: "+input);
}
Check(QuickCalculator.Evaluate("=1"+new string('%',257)).ErrorCode==QuickCalculationError.LimitExceeded,"operation budget stops a long postfix chain without recursion");
Check(QuickCalculator.Evaluate("="+new string('(',100)+"1"+new string(')',100)).ErrorCode==QuickCalculationError.LimitExceeded,"nested adversarial expressions stop at a bounded depth");
Check(QuickCalculator.Evaluate("="+string.Concat(Enumerable.Repeat("1+",257))+"1").ErrorCode==QuickCalculationError.LimitExceeded,"long expressions stop before unbounded token work");
Check(QuickCalculator.Evaluate("="+string.Concat(Enumerable.Repeat("1%",150))).Status==QuickCalculationStatus.Invalid,"invalid concatenation does not become implicit multiplication");
var localized=QuickCalculator.Evaluate("1.5+1");
Check(localized.Format(CultureInfo.GetCultureInfo("es-MX"))=="2.5"&&localized.Format(CultureInfo.GetCultureInfo("es-ES"))=="2,5"&&localized.InvariantText=="2.5","display follows culture while clipboard identity stays invariant");
Check(QuickCalculator.Evaluate("0.1+0.2").InvariantText=="0.3"&&QuickCalculator.Evaluate("=-0").InvariantText=="0","readable formatting avoids floating point noise and negative zero");
foreach (var (expression, expected) in new (string, double)[]
{
    ("200 + 15%", 200.15),
    ("15% de 200", 30),
    ("15% of 200", 30),
    ("200 + 15% de 200", 230),
    ("(10+5)% of 200", 30),
    ("12,5% de 80", 10),
    ("100 km to miles", 100000.0 / 1609.344),
    ("10 kg a lb", 10000.0 / 453.59237),
    ("25 c to f", 77),
    ("77 f a c", 25),
    ("0 c to k", 273.15),
    ("2,5 horas a minutos", 150),
    ("1024 mib to gib", 1),
    ("2 gb in mb", 2000),
    ("90 km/h to m/s", 25),
    ("5 días a horas", 120),
    ("1 día a horas", 24),
    ("2 DÍAS en minutos", 2880),
    ("10 °C to F", 50),
    ("10°C a °F", 50),
    ("50 °F a °C", 10),
    ("0 °C to K", 273.15),
    ("273,15 K a °C", 0)
})
{
    Value(expression, expected);
}
foreach (string nonExpr in new[] { "15% de descuento", "50% of budget", "10 km to kg", "10 km", "10 km report", "10 °m to cm" })
{
    Check(QuickCalculator.Evaluate(nonExpr).Status == QuickCalculationStatus.NotExpression, "ordinary text with units or percent phrase stays NotExpression: " + nonExpr);
}
Check(QuickCalculator.Evaluate("=15% of").Status == QuickCalculationStatus.Incomplete, "unfinished explicit percent-of remains incomplete");
Check(QuickCalculator.Evaluate("-300 c to k").Status == QuickCalculationStatus.Invalid && QuickCalculator.Evaluate("-300 c to k").ErrorCode == QuickCalculationError.Domain, "sub-absolute-zero conversion fails with Domain error");
Check(QuickCalculator.Evaluate("-300 °C to K").Status == QuickCalculationStatus.Invalid && QuickCalculator.Evaluate("-300 °C to K").ErrorCode == QuickCalculationError.Domain, "sub-absolute-zero degree conversion fails with Domain error");
Check(QuickCalculator.Evaluate("=10 km to kg").Status == QuickCalculationStatus.Invalid && QuickCalculator.Evaluate("=10 km to kg").ErrorCode == QuickCalculationError.Domain, "explicit incompatible unit conversion fails with Domain error");
Check(QuickCalculator.Evaluate("=10 °C to kg").Status == QuickCalculationStatus.Invalid && QuickCalculator.Evaluate("=10 °C to kg").ErrorCode == QuickCalculationError.Domain, "explicit incompatible degree conversion fails with Domain error");
Console.WriteLine($"{checks} calculator checks passed; arithmetic only, no script engine or external process.");
