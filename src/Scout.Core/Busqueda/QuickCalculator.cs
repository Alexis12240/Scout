using System.Globalization;
using System.Text.RegularExpressions;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Scout.Calculator.Checks")]

namespace Scout.Core;

public enum QuickCalculationStatus { NotExpression, Success, Incomplete, Invalid }

public enum QuickCalculationError { None, Syntax, DivisionByZero, Domain, NumberOutOfRange, LimitExceeded }

public sealed record QuickCalculation(
    QuickCalculationStatus Status,
    string Expression,
    double? Value = null,
    QuickCalculationError ErrorCode = QuickCalculationError.None)
{
    public bool IsExpression => Status != QuickCalculationStatus.NotExpression;

    public string InvariantText => Value is { } number ? FormatNumber(number, CultureInfo.InvariantCulture) : "";

    public string Format(CultureInfo? culture = null) =>
        Value is { } number ? FormatNumber(number, culture ?? CultureInfo.CurrentCulture) : "";

    static string FormatNumber(double number, CultureInfo culture) =>
        (number == 0 ? 0 : number).ToString("G15", culture);
}

/// <summary>Bounded arithmetic and closed-table unit conversions, never a script evaluator.
/// Comma and dot are decimal marks, except where they can only group thousands («1,250», «1.234,50»,
/// see <see cref="SpokenSum.Plain"/>); functions separate arguments
/// with ';'. Percent is postfix division by 100 (200*(1+10%)=220); added to or taken from a number it is
/// that part of the number, as said aloud (200+10%=220, 200-15%=170), and
/// "% de/% of" multiplies that fraction by the following term (15% de 200=30). Powers
/// associate right, bind above unary minus, and every operation must produce a finite double.</summary>
public static partial class QuickCalculator
{
    public const int MaximumCharacters = 512;
    public const int MaximumDepth = 32;
    public const int MaximumOperations = 256;

    static readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        "pi", "e", "sqrt", "abs", "round", "floor", "ceil", "ln", "log"
    };

    static readonly Regex Date = CreateDateRegex();

    [GeneratedRegex(@"^\s*(?:\d{4}[-/]\d{1,2}[-/]\d{1,2}|\d{1,2}[-/]\d{1,2}[-/]\d{4})\s*$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 25)]
    private static partial Regex CreateDateRegex();

    [GeneratedRegex(@"^(?<num>[+-]?\d+(?:[.,]\d+)*)\s*(?<from>°?\p{L}+(?:/\p{L}+)?)\s+(?:to|in|into|a|en)\s+(?<to>°?\p{L}+(?:/\p{L}+)?)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex UnitConversionRegex();

    enum UnitDimension
    {
        Length,
        Mass,
        Volume,
        Time,
        Data,
        Speed,
        Temperature
    }

    readonly record struct UnitSpec(UnitDimension Dimension, double Factor, double Offset = 0);

    static readonly Dictionary<string, UnitSpec> Units = new(StringComparer.OrdinalIgnoreCase)
    {
        // Length (base: meter)
        ["mm"] = new(UnitDimension.Length, 0.001),
        ["cm"] = new(UnitDimension.Length, 0.01),
        ["m"] = new(UnitDimension.Length, 1.0),
        ["metro"] = new(UnitDimension.Length, 1.0),
        ["metros"] = new(UnitDimension.Length, 1.0),
        ["meter"] = new(UnitDimension.Length, 1.0),
        ["meters"] = new(UnitDimension.Length, 1.0),
        ["km"] = new(UnitDimension.Length, 1000.0),
        ["kilometro"] = new(UnitDimension.Length, 1000.0),
        ["kilometros"] = new(UnitDimension.Length, 1000.0),
        ["kilometer"] = new(UnitDimension.Length, 1000.0),
        ["kilometers"] = new(UnitDimension.Length, 1000.0),
        ["centimetro"] = new(UnitDimension.Length, 0.01),
        ["centimetros"] = new(UnitDimension.Length, 0.01),
        ["centimeter"] = new(UnitDimension.Length, 0.01),
        ["centimeters"] = new(UnitDimension.Length, 0.01),
        ["milimetro"] = new(UnitDimension.Length, 0.001),
        ["milimetros"] = new(UnitDimension.Length, 0.001),
        ["in"] = new(UnitDimension.Length, 0.0254),
        ["inch"] = new(UnitDimension.Length, 0.0254),
        ["inches"] = new(UnitDimension.Length, 0.0254),
        ["pulgada"] = new(UnitDimension.Length, 0.0254),
        ["pulgadas"] = new(UnitDimension.Length, 0.0254),
        ["ft"] = new(UnitDimension.Length, 0.3048),
        ["foot"] = new(UnitDimension.Length, 0.3048),
        ["feet"] = new(UnitDimension.Length, 0.3048),
        ["pie"] = new(UnitDimension.Length, 0.3048),
        ["pies"] = new(UnitDimension.Length, 0.3048),
        ["yd"] = new(UnitDimension.Length, 0.9144),
        ["yard"] = new(UnitDimension.Length, 0.9144),
        ["yards"] = new(UnitDimension.Length, 0.9144),
        ["yarda"] = new(UnitDimension.Length, 0.9144),
        ["yardas"] = new(UnitDimension.Length, 0.9144),
        ["mi"] = new(UnitDimension.Length, 1609.344),
        ["mile"] = new(UnitDimension.Length, 1609.344),
        ["miles"] = new(UnitDimension.Length, 1609.344),
        ["milla"] = new(UnitDimension.Length, 1609.344),
        ["millas"] = new(UnitDimension.Length, 1609.344),

        // Mass (base: gram)
        ["mg"] = new(UnitDimension.Mass, 0.001),
        ["g"] = new(UnitDimension.Mass, 1.0),
        ["gram"] = new(UnitDimension.Mass, 1.0),
        ["grams"] = new(UnitDimension.Mass, 1.0),
        ["gramo"] = new(UnitDimension.Mass, 1.0),
        ["gramos"] = new(UnitDimension.Mass, 1.0),
        ["kg"] = new(UnitDimension.Mass, 1000.0),
        ["kilo"] = new(UnitDimension.Mass, 1000.0),
        ["kilos"] = new(UnitDimension.Mass, 1000.0),
        ["kilogramo"] = new(UnitDimension.Mass, 1000.0),
        ["kilogramos"] = new(UnitDimension.Mass, 1000.0),
        ["kilogram"] = new(UnitDimension.Mass, 1000.0),
        ["kilograms"] = new(UnitDimension.Mass, 1000.0),
        ["t"] = new(UnitDimension.Mass, 1_000_000.0),
        ["tonne"] = new(UnitDimension.Mass, 1_000_000.0),
        ["tonnes"] = new(UnitDimension.Mass, 1_000_000.0),
        ["tonelada"] = new(UnitDimension.Mass, 1_000_000.0),
        ["toneladas"] = new(UnitDimension.Mass, 1_000_000.0),
        ["oz"] = new(UnitDimension.Mass, 28.349523125),
        ["ounce"] = new(UnitDimension.Mass, 28.349523125),
        ["ounces"] = new(UnitDimension.Mass, 28.349523125),
        ["onza"] = new(UnitDimension.Mass, 28.349523125),
        ["onzas"] = new(UnitDimension.Mass, 28.349523125),
        ["lb"] = new(UnitDimension.Mass, 453.59237),
        ["lbs"] = new(UnitDimension.Mass, 453.59237),
        ["pound"] = new(UnitDimension.Mass, 453.59237),
        ["pounds"] = new(UnitDimension.Mass, 453.59237),
        ["libra"] = new(UnitDimension.Mass, 453.59237),
        ["libras"] = new(UnitDimension.Mass, 453.59237),

        // Volume (base: liter; the gallon is the American one)
        ["l"] = new(UnitDimension.Volume, 1.0),
        ["litro"] = new(UnitDimension.Volume, 1.0),
        ["litros"] = new(UnitDimension.Volume, 1.0),
        ["liter"] = new(UnitDimension.Volume, 1.0),
        ["liters"] = new(UnitDimension.Volume, 1.0),
        ["ml"] = new(UnitDimension.Volume, 0.001),
        ["mililitro"] = new(UnitDimension.Volume, 0.001),
        ["mililitros"] = new(UnitDimension.Volume, 0.001),
        ["gal"] = new(UnitDimension.Volume, 3.785411784),
        ["galon"] = new(UnitDimension.Volume, 3.785411784),
        ["galones"] = new(UnitDimension.Volume, 3.785411784),
        ["gallon"] = new(UnitDimension.Volume, 3.785411784),
        ["gallons"] = new(UnitDimension.Volume, 3.785411784),

        // Time (base: second)
        ["ms"] = new(UnitDimension.Time, 0.001),
        ["s"] = new(UnitDimension.Time, 1.0),
        ["sec"] = new(UnitDimension.Time, 1.0),
        ["secs"] = new(UnitDimension.Time, 1.0),
        ["second"] = new(UnitDimension.Time, 1.0),
        ["seconds"] = new(UnitDimension.Time, 1.0),
        ["seg"] = new(UnitDimension.Time, 1.0),
        ["segundo"] = new(UnitDimension.Time, 1.0),
        ["segundos"] = new(UnitDimension.Time, 1.0),
        ["min"] = new(UnitDimension.Time, 60.0),
        ["mins"] = new(UnitDimension.Time, 60.0),
        ["minute"] = new(UnitDimension.Time, 60.0),
        ["minutes"] = new(UnitDimension.Time, 60.0),
        ["minuto"] = new(UnitDimension.Time, 60.0),
        ["minutos"] = new(UnitDimension.Time, 60.0),
        ["h"] = new(UnitDimension.Time, 3600.0),
        ["hr"] = new(UnitDimension.Time, 3600.0),
        ["hrs"] = new(UnitDimension.Time, 3600.0),
        ["hour"] = new(UnitDimension.Time, 3600.0),
        ["hours"] = new(UnitDimension.Time, 3600.0),
        ["hora"] = new(UnitDimension.Time, 3600.0),
        ["horas"] = new(UnitDimension.Time, 3600.0),
        ["d"] = new(UnitDimension.Time, 86400.0),
        ["day"] = new(UnitDimension.Time, 86400.0),
        ["days"] = new(UnitDimension.Time, 86400.0),
        ["dia"] = new(UnitDimension.Time, 86400.0),
        ["dias"] = new(UnitDimension.Time, 86400.0),
        ["semana"] = new(UnitDimension.Time, 604800.0),
        ["semanas"] = new(UnitDimension.Time, 604800.0),
        ["week"] = new(UnitDimension.Time, 604800.0),
        ["weeks"] = new(UnitDimension.Time, 604800.0),

        // Data (base: byte; SI decimal vs IEC binary kept explicit)
        ["bit"] = new(UnitDimension.Data, 0.125),
        ["bits"] = new(UnitDimension.Data, 0.125),
        ["b"] = new(UnitDimension.Data, 1.0),
        ["byte"] = new(UnitDimension.Data, 1.0),
        ["bytes"] = new(UnitDimension.Data, 1.0),
        ["kb"] = new(UnitDimension.Data, 1000.0),
        ["mb"] = new(UnitDimension.Data, 1_000_000.0),
        ["gb"] = new(UnitDimension.Data, 1_000_000_000.0),
        ["tb"] = new(UnitDimension.Data, 1_000_000_000_000.0),
        ["kib"] = new(UnitDimension.Data, 1024.0),
        ["mib"] = new(UnitDimension.Data, 1_048_576.0),
        ["gib"] = new(UnitDimension.Data, 1_073_741_824.0),
        ["tib"] = new(UnitDimension.Data, 1_099_511_627_776.0),

        // Speed (base: meters per second)
        ["m/s"] = new(UnitDimension.Speed, 1.0),
        ["mps"] = new(UnitDimension.Speed, 1.0),
        ["km/h"] = new(UnitDimension.Speed, 1.0 / 3.6),
        ["kmh"] = new(UnitDimension.Speed, 1.0 / 3.6),
        ["kph"] = new(UnitDimension.Speed, 1.0 / 3.6),
        ["mph"] = new(UnitDimension.Speed, 0.44704),

        // Temperature (affine via Kelvin: K = value * Factor + Offset)
        ["k"] = new(UnitDimension.Temperature, 1.0, 0.0),
        ["kelvin"] = new(UnitDimension.Temperature, 1.0, 0.0),
        ["c"] = new(UnitDimension.Temperature, 1.0, 273.15),
        ["celsius"] = new(UnitDimension.Temperature, 1.0, 273.15),
        ["f"] = new(UnitDimension.Temperature, 5.0 / 9.0, 273.15 - (32.0 * 5.0 / 9.0)),
        ["fahrenheit"] = new(UnitDimension.Temperature, 5.0 / 9.0, 273.15 - (32.0 * 5.0 / 9.0))
    };

    public static QuickCalculation Evaluate(string? query) => Evaluate(query, Date);

    internal static QuickCalculation Evaluate(string? query, Regex datePattern)
    {
        string input = query?.Trim() ?? "";
        bool explicitRequest = input.StartsWith('=');
        string expression = explicitRequest ? input[1..].Trim() : input;
        // The equals sign that a pocket calculator asks for at the end.
        if (expression.Length > 1 && expression.EndsWith('=')) expression = expression[..^1].TrimEnd();
        if (expression.Length > MaximumCharacters)
        {
            return new(QuickCalculationStatus.Invalid, expression[..MaximumCharacters], ErrorCode: QuickCalculationError.LimitExceeded);
        }
        if (expression.Length == 0)
        {
            return explicitRequest
                ? new(QuickCalculationStatus.Incomplete, expression)
                : new(QuickCalculationStatus.NotExpression, expression);
        }

        if (TryUnitConversion(expression, explicitRequest, out var conversion))
        {
            return conversion;
        }

        if (!explicitRequest && !LooksLikeExpression(expression, datePattern))
        {
            if (SpokenSum.Conversion(expression) is { } said && TryUnitConversion(said, false, out conversion))
            {
                return conversion;
            }
            if (SpokenSum.Expression(expression) is not { } sum)
            {
                return new(QuickCalculationStatus.NotExpression, expression);
            }
            expression = sum;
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

    static bool TryUnitConversion(string expression, bool explicitRequest, out QuickCalculation calculation)
    {
        calculation = default!;
        var match = UnitConversionRegex().Match(expression);
        if (!match.Success)
        {
            return false;
        }

        string fromKey = NormalizeUnitKey(match.Groups["from"].Value, out bool fromDegree);
        string toKey = NormalizeUnitKey(match.Groups["to"].Value, out bool toDegree);
        if (!Units.TryGetValue(fromKey, out var from) || !Units.TryGetValue(toKey, out var to))
        {
            return false;
        }
        if ((fromDegree && from.Dimension != UnitDimension.Temperature)
            || (toDegree && to.Dimension != UnitDimension.Temperature))
        {
            return false;
        }

        if (from.Dimension != to.Dimension)
        {
            if (explicitRequest)
            {
                calculation = new(QuickCalculationStatus.Invalid, expression, ErrorCode: QuickCalculationError.Domain);
                return true;
            }
            return false;
        }

        string? normalizedNumber = SpokenSum.Plain(match.Groups["num"].Value);
        if (normalizedNumber is null)
        {
            calculation = new(QuickCalculationStatus.Invalid, expression, ErrorCode: QuickCalculationError.Syntax);
            return true;
        }
        if (!double.TryParse(normalizedNumber, NumberStyles.Float, CultureInfo.InvariantCulture, out double amount) || !double.IsFinite(amount))
        {
            calculation = new(QuickCalculationStatus.Invalid, expression, ErrorCode: QuickCalculationError.NumberOutOfRange);
            return true;
        }

        double result;
        if (from.Dimension == UnitDimension.Temperature)
        {
            double kelvin = amount * from.Factor + from.Offset;
            if (!double.IsFinite(kelvin) || kelvin < -1e-9)
            {
                calculation = new(QuickCalculationStatus.Invalid, expression, ErrorCode: QuickCalculationError.Domain);
                return true;
            }
            if (kelvin < 0)
            {
                kelvin = 0;
            }
            result = (kelvin - to.Offset) / to.Factor;
        }
        else
        {
            result = (amount * from.Factor) / to.Factor;
        }

        if (!double.IsFinite(result))
        {
            calculation = new(QuickCalculationStatus.Invalid, expression, ErrorCode: QuickCalculationError.NumberOutOfRange);
            return true;
        }

        calculation = new(QuickCalculationStatus.Success, expression, result);
        return true;
    }

    static string NormalizeUnitKey(string raw, out bool hadDegree)
    {
        hadDegree = raw.Length > 0 && raw[0] == '°';
        string unit = hadDegree ? raw[1..] : raw;
        return Ranking.Normalize(unit);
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

        bool operation = false;
        bool function = false;
        bool constant = false;
        bool number = false;

        for (int i = 0; i < input.Length; i++)
        {
            char c = input[i];
            if (char.IsAsciiDigit(c))
            {
                number = true;
                continue;
            }
            if (char.IsWhiteSpace(c) || c is '.' or ',' or '(' or ')' or ';')
            {
                continue;
            }
            if (c is '+' or '-' or '*' or '/' or '^' or '%' or '×' or '÷' or '−')
            {
                operation = true;
                continue;
            }
            if (c == 'π')
            {
                constant = true;
                continue;
            }
            if (!char.IsAsciiLetter(c))
            {
                return false;
            }

            int start = i;
            while (i + 1 < input.Length && char.IsAsciiLetter(input[i + 1]))
            {
                i++;
            }
            string name = input[start..(i + 1)];

            if (name.Equals("de", StringComparison.OrdinalIgnoreCase) || name.Equals("of", StringComparison.OrdinalIgnoreCase))
            {
                if (!HasPreviousNonWhitespace(input, start, '%'))
                {
                    return false;
                }
                int after = i + 1;
                while (after < input.Length && char.IsWhiteSpace(input[after]))
                {
                    after++;
                }
                if (after < input.Length && !CanStartTerm(input[after]))
                {
                    return false;
                }
                continue;
            }

            if (!Names.Contains(name))
            {
                return false;
            }
            if (name.Equals("e", StringComparison.OrdinalIgnoreCase) && start > 0 && char.IsAsciiDigit(input[start - 1]))
            {
                continue; // scientific exponent
            }
            if (name.Equals("pi", StringComparison.OrdinalIgnoreCase) || name.Equals("e", StringComparison.OrdinalIgnoreCase))
            {
                constant = true;
            }
            else
            {
                int next = i + 1;
                while (next < input.Length && char.IsWhiteSpace(input[next]))
                {
                    next++;
                }
                if (next >= input.Length || input[next] != '(')
                {
                    return false;
                }
                function = true;
            }
        }

        return function || operation && (number || constant) || input == "π";
    }

    static bool HasPreviousNonWhitespace(string input, int beforeIndex, char expected)
    {
        int cursor = beforeIndex - 1;
        while (cursor >= 0 && char.IsWhiteSpace(input[cursor]))
        {
            cursor--;
        }
        return cursor >= 0 && input[cursor] == expected;
    }

    static bool CanStartTerm(char c) =>
        char.IsAsciiDigit(c) || c is '.' or ',' or '(' or '+' or '-' or '−' or 'π' || char.IsAsciiLetter(c);

    sealed class ParseFailure(QuickCalculationError error, bool incomplete = false) : Exception
    {
        public QuickCalculationError Error { get; } = error;
        public bool Incomplete { get; } = incomplete;
    }

    sealed class Parser(string input)
    {
        int position;
        int depth;
        int operations;

        void Space()
        {
            while (position < input.Length && char.IsWhiteSpace(input[position]))
            {
                position++;
            }
        }

        bool Take(char value)
        {
            Space();
            if (position < input.Length && input[position] == value)
            {
                position++;
                return true;
            }
            return false;
        }

        bool TakePercentMultiplierKeyword()
        {
            Space();
            if (position + 2 > input.Length)
            {
                return false;
            }

            var span = input.AsSpan(position, 2);
            if (!span.Equals("de", StringComparison.OrdinalIgnoreCase) && !span.Equals("of", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            int after = position + 2;
            if (after < input.Length && (char.IsAsciiLetterOrDigit(input[after]) || input[after] is '.' or ','))
            {
                return false;
            }

            position = after;
            return true;
        }

        bool End
        {
            get
            {
                Space();
                return position == input.Length;
            }
        }

        ParseFailure Syntax() => new(QuickCalculationError.Syntax, End);

        void Enter()
        {
            if (++depth > MaximumDepth)
            {
                throw new ParseFailure(QuickCalculationError.LimitExceeded);
            }
        }

        double Checked(double value)
        {
            if (++operations > MaximumOperations)
            {
                throw new ParseFailure(QuickCalculationError.LimitExceeded);
            }
            if (!double.IsFinite(value))
            {
                throw new ParseFailure(QuickCalculationError.NumberOutOfRange);
            }
            return value;
        }

        public double Parse()
        {
            double result = Expression();
            if (!End)
            {
                throw Syntax();
            }
            return result;
        }

        double Expression()
        {
            Enter();
            try
            {
                double value = Term(out bool percents);
                while (true)
                {
                    if (Take('+'))
                    {
                        value = Checked(value + Share(value, ref percents));
                    }
                    else if (Take('-') || Take('−'))
                    {
                        value = Checked(value - Share(value, ref percents));
                    }
                    else
                    {
                        return value;
                    }
                }
            }
            finally
            {
                depth--;
            }
        }

        /// <summary>The next term; a lone percentage is that part of what comes before. «50% + 10%» has nothing before to
        /// take a part of, and stays 60%.</summary>
        double Share(double whole, ref bool percents)
        {
            double value = Term(out bool percent);
            if (percent && !percents)
            {
                return Checked(whole * value);
            }
            percents &= percent;
            return value;
        }

        double Term(out bool percent)
        {
            double value = Unary(out bool hadPercent);
            percent = hadPercent;
            while (true)
            {
                if (hadPercent && TakePercentMultiplierKeyword())
                {
                    value = Checked(value * Unary(out hadPercent));
                }
                else if (Take('*') || Take('×'))
                {
                    value = Checked(value * Unary(out hadPercent));
                }
                else if (Take('/') || Take('÷'))
                {
                    double divisor = Unary(out hadPercent);
                    if (divisor == 0)
                    {
                        throw new ParseFailure(QuickCalculationError.DivisionByZero);
                    }
                    value = Checked(value / divisor);
                }
                else
                {
                    return value;
                }
                percent = false;
            }
        }

        double Unary(out bool hadPercent)
        {
            Enter();
            try
            {
                if (Take('+'))
                {
                    return Unary(out hadPercent);
                }
                if (Take('-') || Take('−'))
                {
                    double inner = Unary(out hadPercent);
                    return Checked(-inner);
                }
                return Power(out hadPercent);
            }
            finally
            {
                depth--;
            }
        }

        double Power(out bool hadPercent)
        {
            double value = Primary();
            hadPercent = false;
            while (Take('%'))
            {
                hadPercent = true;
                value = Checked(value / 100);
            }
            if (Take('^'))
            {
                double exponent = Unary(out _);
                if (Math.Abs(exponent) > 10000)
                {
                    throw new ParseFailure(QuickCalculationError.LimitExceeded);
                }
                double result = Math.Pow(value, exponent);
                if (double.IsNaN(result))
                {
                    throw new ParseFailure(QuickCalculationError.Domain);
                }
                hadPercent = false;
                return Checked(result);
            }
            return value;
        }

        double Primary()
        {
            Space();
            if (End)
            {
                throw Syntax();
            }
            if (Take('('))
            {
                double value = Expression();
                if (!Take(')'))
                {
                    throw Syntax();
                }
                return value;
            }
            if (Take('π'))
            {
                return Math.PI;
            }
            if (char.IsAsciiLetter(input[position]))
            {
                return Function();
            }
            return Number();
        }

        double Number()
        {
            Space();
            int start = position;
            bool digits = false;
            while (position < input.Length)
            {
                char c = input[position];
                if (char.IsAsciiDigit(c))
                {
                    digits = true;
                    position++;
                }
                else if (c is '.' or ',')
                {
                    position++;
                }
                else
                {
                    break;
                }
            }
            if (!digits)
            {
                throw Syntax();
            }
            string written = SpokenSum.Plain(input[start..position]) ?? throw new ParseFailure(QuickCalculationError.Syntax);
            int mantissa = position;
            if (position < input.Length && input[position] is 'e' or 'E')
            {
                position++;
                if (position < input.Length && input[position] is '+' or '-')
                {
                    position++;
                }
                int exponentStart = position;
                while (position < input.Length && char.IsAsciiDigit(input[position]))
                {
                    position++;
                }
                if (exponentStart == position)
                {
                    throw Syntax();
                }
            }
            string token = written + input[mantissa..position];
            if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) || !double.IsFinite(value))
            {
                throw new ParseFailure(QuickCalculationError.NumberOutOfRange);
            }
            return value;
        }

        double Function()
        {
            int start = position;
            while (position < input.Length && char.IsAsciiLetter(input[position]))
            {
                position++;
            }
            string name = input[start..position].ToLowerInvariant();
            if (name == "pi")
            {
                return Math.PI;
            }
            if (name == "e")
            {
                return Math.E;
            }
            if (!Names.Contains(name) || !Take('('))
            {
                throw Syntax();
            }

            double argument = Expression();
            double? second = null;
            if (Take(';'))
            {
                second = Expression();
            }
            if (!Take(')'))
            {
                throw Syntax();
            }
            if (name != "round" && second is not null)
            {
                throw new ParseFailure(QuickCalculationError.Syntax);
            }

            double value;
            switch (name)
            {
                case "sqrt":
                    if (argument < 0)
                    {
                        throw new ParseFailure(QuickCalculationError.Domain);
                    }
                    value = Math.Sqrt(argument);
                    break;
                case "abs":
                    value = Math.Abs(argument);
                    break;
                case "floor":
                    value = Math.Floor(argument);
                    break;
                case "ceil":
                    value = Math.Ceiling(argument);
                    break;
                case "ln":
                    if (argument <= 0)
                    {
                        throw new ParseFailure(QuickCalculationError.Domain);
                    }
                    value = Math.Log(argument);
                    break;
                case "log":
                    if (argument <= 0)
                    {
                        throw new ParseFailure(QuickCalculationError.Domain);
                    }
                    value = Math.Log10(argument);
                    break;
                case "round":
                    double precision = second ?? 0;
                    if (precision != Math.Truncate(precision) || precision < 0 || precision > 15)
                    {
                        throw new ParseFailure(QuickCalculationError.Domain);
                    }
                    value = Math.Round(argument, (int)precision, MidpointRounding.AwayFromZero);
                    break;
                default:
                    throw new ParseFailure(QuickCalculationError.Syntax);
            }
            return Checked(value);
        }
    }
}
