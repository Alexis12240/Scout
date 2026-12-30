using System.Globalization;
using Scout.Core;

int checks=0;
void Check(bool value,string name){if(!value)throw new Exception(name);checks++;Console.WriteLine("PASS "+name);}
void Value(string expression,double expected)
{
    var result=QuickCalculator.Evaluate(expression);
    Check(result.Status==QuickCalculationStatus.Success&&result.Value is {} value&&Math.Abs(value-expected)<=Math.Max(1e-12,Math.Abs(expected)*1e-13),expression+" produces the expected mathematical result");
}
foreach(var (expression,expected) in new(string,double)[]{("2+2",4),("2+3*4",14),("(2+3)*4",20),("(1250*1.16)/3",1450.0/3),("2^3^2",512),("-2^2",-4),("(-2)^2",4),("2^-3",0.125),("--2+1",3),("5×3−2÷2",14),("1,5+2.5",4),("=1e3+2E-2",1000.02),("20%",0.2),("200*(1+10%)",220),("200+10%",220),("=sqrt(144)",12),("abs(-4)+floor(1.9)+ceil(1.1)",7),("round(2,3456;2)",2.35),("round(-2.5)",-3),("ln(e)",1),("log(1000)",3),("pi*2",Math.PI*2),("π*2",Math.PI*2),("=.5+0,5",1),("0.1+0.2",0.3),("=123",123)})Value(expression,expected);
foreach(string query in new[]{"device manager","invoice-2026.pdf","C:/work/2+2.txt","C:\\Windows\\System32","2026-10-27","27/10/2026","27-10-2026","16-11-2026","1-2-2026","2026/10/27","123456","budget 2+2","https://example.com/2+2","sqrt manual","2026報告","", "calc.exe", "pi", "e"})
    Check(QuickCalculator.Evaluate(query).Status==QuickCalculationStatus.NotExpression,"ordinary search remains a search: "+query);
var slowRegex=new System.Text.RegularExpressions.Regex(@"^(\d+)+$",System.Text.RegularExpressions.RegexOptions.None,TimeSpan.FromMilliseconds(1));
string timeoutInput=new string('1',32)+"+1";
bool threwTimeout=false;
try{slowRegex.IsMatch(timeoutInput);}catch(System.Text.RegularExpressions.RegexMatchTimeoutException){threwTimeout=true;}
Check(threwTimeout&&QuickCalculator.Evaluate(timeoutInput,slowRegex).Status==QuickCalculationStatus.NotExpression,"regex match timeout falls back to NotExpression");
foreach(string input in new[]{"2+","(2+3","sqrt(","=","2^","=1e-"})
    Check(QuickCalculator.Evaluate(input).Status==QuickCalculationStatus.Incomplete,"unfinished typing remains incomplete: "+input);
foreach(var (input,error) in new[]{("2/0",QuickCalculationError.DivisionByZero),("sqrt(-1)",QuickCalculationError.Domain),("log(0)",QuickCalculationError.Domain),("(-2)^0.5",QuickCalculationError.Domain),("1e309+1",QuickCalculationError.NumberOutOfRange),("=1,23,4+1",QuickCalculationError.Syntax),("=1.2.3+1",QuickCalculationError.Syntax),("=1.234,56,7",QuickCalculationError.Syntax),("=1 000+2",QuickCalculationError.Syntax),("=sqrt(1;2)",QuickCalculationError.Syntax),("=round(1;1.5)",QuickCalculationError.Domain),("=round(1;20)",QuickCalculationError.Domain),("=System.IO.File.Delete('x')",QuickCalculationError.Syntax),("=pow(2;3)",QuickCalculationError.Syntax),("2^10001",QuickCalculationError.LimitExceeded)})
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
    ("200 + 15%", 230), ("200-15%", 170), ("200 + 10% - 10%", 198), ("2*100+10%", 220), ("50% + 10%", 0.6), ("100 + -10%", 90), ("200*10%", 20), ("200/10%", 2000), ("1,500 + 16%", 1740), ("100+(10%)", 100.1), ("(200+10%)*2", 440), ("20%", 0.2),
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
// Money as it is written in Mexico, and the same number typed or said.
foreach (var (written, expected) in new (string, double)[]
{
    ("1,500*2", 3000), ("12,000 / 3", 4000), ("1,500,000/12", 125000), ("1,234.50*2", 2469), ("1.234,50*2", 2469), ("=1.234,56", 1234.56), ("1.234.567+1", 1234568),
    ("1.500*2", 3), ("0,125*8", 1), ("1,5*2", 3), ("12,50+1", 13.5), ("1500,5+1", 1501.5), ("=1,500e2", 150000), ("round(2,345;2)", 2345), ("5*3=", 15), ("5*3 =", 15),
    ("1,500 kg a lb", 1500000 / 453.59237), ("10 kilómetros a millas", 10000 / 1609.344), ("5 kilos a libras", 5000 / 453.59237), ("2 litros a ml", 2000), ("1 galón a litros", 3.785411784), ("2 semanas a días", 14)
})
    Value(written, expected);
foreach (var (said, expected) in new (string, double)[]
{
    ("¿Cuánto es 240 por 12?", 2880), ("240 por 12", 2880), ("cuánto es 240 x 12", 2880), ("cuánto es doscientos cuarenta por doce", 2880),
    ("el 15 por ciento de 320", 48), ("¿cuánto es el 15% de 320?", 48), ("quince por ciento de trescientos veinte", 48), ("cuánto es el quince por ciento de mil doscientos", 180),
    ("cuánto es dos por ciento veinte", 240), ("cuánto es 200 más 15 por ciento", 230), ("cuánto es 200 menos 10%", 180), ("200 más 10 por ciento", 220), ("cuánto es doscientos más diez por ciento", 220), ("cuánto es 200 más 10 por ciento menos 5 por ciento", 209), ("cuánto es 50 más 50 más 10 por ciento", 110), ("cuánto es mil quinientos más dieciséis por ciento", 1740),
    ("120 entre 4", 30), ("120 dividido entre 4", 30), ("cuánto es ciento veinte entre cuatro", 30), ("cuánto es 7 más 8 menos 3", 12), ("cuánto es 2 más 3 por 4", 14),
    ("cuánto es 1,250 por 3", 3750), ("cuánto es 1,5 por 2", 3), ("cuánto es 20 mil entre 8", 2500), ("cuánto es treinta y cinco mil cuatrocientos doce más uno", 35413), ("cuánto es tres punto cinco por dos", 7), ("cuánto es dos punto cinco por dos", 5),
    ("cuánto es la mitad de 90", 45), ("cuánto es el doble de cuarenta y cinco", 90), ("cuánto es la raíz cuadrada de 144", 12), ("cuánto es 12 al cuadrado", 144),
    ("¿uánto es doscientos cuarenta por doce?", 2880), ("Cuánto estos cientos cuarenta por doce", 2880), ("¿Cuántos doscientos más quince por ciento", 230), ("¿Cuándo es la mitad de noventa?", 45), ("¿ánto es ciento veinte entre cuatro?", 30),
    ("what is 240 times 12", 2880), ("how much is 15 percent of 320", 48),
    ("30 grados celsius a fahrenheit", 86), ("convierte 5 pies a metros", 1.524), ("cuánto son cinco pies en metros", 1.524)
})
    Value(said, expected);
foreach (string search in new[] { "uno más uno", "dos por dos", "1920 x 1080", "1920x1080", "acta 3 por 4", "240 por", "cuánto es", "cuánto es la renta", "15 por ciento de descuento", "cien por ciento", "cien por ciento real",
    "por 12", "mil maneras", "tres", "entre 5 y 10", "cuánto es 240 por persona", "calcula 5", "cuánto es 5", "convierte pdf a word", "pasa 3 archivos a word", "2 de 7", "el doble", "mas 5", "half life 2", "cuántos días", "cuándo es la reunión", "cuánto de 2 personas", "estos cientos", "la mitad de todo" })
    Check(QuickCalculator.Evaluate(search).Status == QuickCalculationStatus.NotExpression, "a search with numbers stays a search: " + search);
Check(QuickCalculator.Evaluate("cuánto es 5 entre 0").ErrorCode == QuickCalculationError.DivisionByZero, "said, a division by zero is explained too");
Console.WriteLine($"{checks} calculator checks passed; arithmetic only, no script engine or external process.");
