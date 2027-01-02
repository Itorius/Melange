using System.Numerics;
using Melange.Core;
using Melange.Core.Diagnostics;
using Melange.Core.Units;
using Melange.Results.Digital;

namespace Melange.Results.Expressions;

/// <summary>Codes of the problems an expression can have.</summary>
public static class ExpressionCodes
{
    public const string Empty = "expression.empty";
    public const string Syntax = "expression.syntax";
    public const string UnknownVector = "expression.unknown-vector";
    public const string UnknownName = "expression.unknown-name";
    public const string Arguments = "expression.arguments";
    public const string NeedsReal = "expression.needs-real";
}

/// <summary>Stops the parser at the first problem; never leaves <see cref="TraceExpression.TryParse"/>.</summary>
#pragma warning disable CA1064, CA1032 // Internal control flow with one constructor.
internal sealed class ExpressionException(Diagnostic problem) : Exception(problem.Message)
#pragma warning restore CA1064, CA1032
{
    public Diagnostic Problem { get; } = problem;
}

/// <summary>
/// Recursive descent over <c>+ -</c>, <c>* /</c>, unary signs and <c>^</c> (or <c>**</c>, right associative), with
/// functions, numbers in engineering notation, constants and vector names.
/// </summary>
internal sealed class ExpressionParser(string text, Plot plot, Func<string, ResultVector?> find)
{
    private const int MaxDepth = 100;

    /// <summary>Inside <c>hex()</c> and its like: which net of a bus is read now, and how many it has once one was seen.</summary>
    private (int Place, int? Width)? _bus;

    private static readonly Dictionary<string, Function> FunctionTable = new(StringComparer.OrdinalIgnoreCase)
    {
        // LTspice's log() is the natural logarithm.
        ["ln"] = new(Math.Log, Complex.Log, Plain),
        ["log"] = new(Math.Log, Complex.Log, Plain),
        ["log10"] = new(Math.Log10, Complex.Log10, Plain),
        ["exp"] = new(Math.Exp, Complex.Exp, Plain),
        ["sqrt"] = new(Math.Sqrt, Complex.Sqrt, u => u.Root()),
        ["sin"] = new(Math.Sin, Complex.Sin, Plain),
        ["cos"] = new(Math.Cos, Complex.Cos, Plain),
        ["tan"] = new(Math.Tan, Complex.Tan, Plain),
        ["asin"] = new(Math.Asin, Complex.Asin, Plain),
        ["acos"] = new(Math.Acos, Complex.Acos, Plain),
        ["atan"] = new(Math.Atan, Complex.Atan, Plain),
        ["sinh"] = new(Math.Sinh, Complex.Sinh, Plain),
        ["cosh"] = new(Math.Cosh, Complex.Cosh, Plain),
        ["tanh"] = new(Math.Tanh, Complex.Tanh, Plain),
        ["sgn"] = new(v => double.IsNaN(v) ? v : Math.Sign(v), null, Plain),
        ["floor"] = new(Math.Floor, null, Same),
        ["ceil"] = new(Math.Ceiling, null, Same),
        ["round"] = new(v => Math.Round(v, MidpointRounding.AwayFromZero), null, Same),
        ["conj"] = new(v => v, Complex.Conjugate, Same),
        ["abs"] = new(Math.Abs, z => z.Magnitude, Same, ToReal: true),
        ["mag"] = new(Math.Abs, z => z.Magnitude, Same, ToReal: true),
        ["re"] = new(v => v, z => z.Real, Same, ToReal: true),
        ["im"] = new(_ => 0, z => z.Imaginary, Same, ToReal: true),
        ["ph"] = new(v => Degrees(v), z => Degrees(z), _ => ExpressionUnit.Degree, ToReal: true),
        ["db"] = new(v => 20 * Math.Log10(Math.Abs(v)), z => 20 * Math.Log10(z.Magnitude), _ => ExpressionUnit.Decibel, ToReal: true),
    };

    private static readonly Dictionary<string, (Func<double, double, double> Real, bool KeepsUnit)> TwoArguments = new(StringComparer.OrdinalIgnoreCase)
    {
        ["min"] = (Math.Min, true),
        ["max"] = (Math.Max, true),
        ["atan2"] = (Math.Atan2, false),
    };

    /// <summary>Several digital signals as a number, the most significant one first.</summary>
    private static readonly Dictionary<string, BusFormat> Buses = new(StringComparer.OrdinalIgnoreCase)
    {
        [LogicFunctions.Hexadecimal] = BusFormat.Hexadecimal,
        [LogicFunctions.Decimal] = BusFormat.Decimal,
        [LogicFunctions.Binary] = BusFormat.Binary,
    };

    private readonly List<ResultVector> _references = [];
    private int _at;
    private int _depth;

    public static IReadOnlyCollection<string> FunctionNames { get; } = [.. FunctionTable.Keys.Concat(TwoArguments.Keys).Concat(Buses.Keys).Append(LogicFunctions.Logic).Append("d").Append("integ").Order(StringComparer.Ordinal)];

    public IReadOnlyList<ResultVector> References => _references;

    public ExpressionNode Parse()
    {
        SkipSpaces();
        if (_at == text.Length)
        {
            throw Problem(ExpressionCodes.Empty, "Enter an expression, such as V(out)/V(in).", 0, 0);
        }

        var node = ParseSum();
        return _at == text.Length ? node : throw Unexpected();
    }

    private static ExpressionUnit Plain(ExpressionUnit unit) => unit == ExpressionUnit.Number ? unit : ExpressionUnit.None;

    private static ExpressionUnit Same(ExpressionUnit unit) => unit;

    private static double Degrees(Complex value) => value.Phase * (180 / Math.PI);

    private ExpressionNode ParseSum()
    {
        if (++_depth > MaxDepth)
        {
            throw Problem(ExpressionCodes.Syntax, "The expression is nested too deeply.", _at, 1);
        }

        var left = ParseProduct();
        while (Peek() is '+' or '-')
        {
            var plus = text[_at] == '+';
            Advance(1);
            left = plus ? Add(left, ParseProduct()) : Subtract(left, ParseProduct());
        }

        _depth--;
        return left;
    }

    private static BinaryNode Add(ExpressionNode a, ExpressionNode b) => new(a, b, ExpressionUnit.Sum(a.Unit, b.Unit), (x, y) => x + y, (x, y) => x + y);

    private static BinaryNode Subtract(ExpressionNode a, ExpressionNode b) => new(a, b, ExpressionUnit.Sum(a.Unit, b.Unit), (x, y) => x - y, (x, y) => x - y);

    private ExpressionNode ParseProduct()
    {
        var left = ParseSigned();
        while (Peek() is '/' or '*')
        {
            var times = text[_at] == '*';
            Advance(1);
            var right = ParseSigned();
            left = times
                ? new BinaryNode(left, right, ExpressionUnit.Product(left.Unit, right.Unit), (x, y) => x * y, (x, y) => x * y)
                : new BinaryNode(left, right, ExpressionUnit.Quotient(left.Unit, right.Unit), (x, y) => x / y, (x, y) => x / y);
        }

        return left;
    }

    /// <summary>Signs bind weaker than powers: <c>-2^2</c> is -4.</summary>
    private ExpressionNode ParseSigned()
    {
        var negative = false;
        while (Peek() is '+' or '-')
        {
            negative ^= text[_at] == '-';
            Advance(1);
        }

        var value = ParsePower();
        return negative ? new UnaryNode(value, value.IsComplex, value.Unit, v => -v, z => -z) : value;
    }

    private ExpressionNode ParsePower()
    {
        var value = ParsePrimary();
        var length = Peek() == '^' ? 1 : Peek() == '*' && _at + 1 < text.Length && text[_at + 1] == '*' ? 2 : 0;
        if (length == 0)
        {
            return value;
        }

        if (++_depth > MaxDepth)
        {
            throw Problem(ExpressionCodes.Syntax, "The expression is nested too deeply.", _at, 1);
        }

        Advance(length);
        var exponent = ParseSigned();
        _depth--;
        return new BinaryNode(value, exponent, value.Unit.Power(exponent.Constant), Math.Pow, Complex.Pow);
    }

    private ExpressionNode ParsePrimary()
    {
        switch (Peek())
        {
            case null:
                throw Problem(ExpressionCodes.Syntax, "The expression ends too early.", text.Length, 0);
            case '(':
                var open = _at;
                Advance(1);
                var inner = ParseSum();
                Close(open);
                return inner;
            case '"':
                return ParseQuoted();
            case var c when char.IsAsciiDigit(c.Value) || c == '.':
                return ParseNumber();
            case var c when IsNameStart(c.Value):
                return ParseName();
            default:
                throw Unexpected();
        }
    }

    private NumberNode ParseNumber()
    {
        var start = _at;
        var end = _at;
        while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] is '.' or '_' ||
            (text[end] is '+' or '-' && text[end - 1] is 'e' or 'E' && end + 1 < text.Length && char.IsAsciiDigit(text[end + 1]) && IsMantissa(start, end - 1))))
        {
            end++;
        }

        if (!EngineeringNotation.TryParseNumber(text[start..end], out var number, out var problem))
        {
            throw Problem(ExpressionCodes.Syntax, problem!.Message, start, end - start);
        }

        Advance(end - start);
        return new NumberNode(number);
    }

    /// <summary>Whether <c>[start, end)</c> is digits and a point, so an <c>e</c> after it starts an exponent.</summary>
    private bool IsMantissa(int start, int end) => text.AsSpan(start, end - start).IndexOfAnyExcept("0123456789.") < 0;

    private VectorNode ParseQuoted()
    {
        var start = _at;
        var end = text.IndexOf('"', start + 1);
        if (end < 0)
        {
            throw Problem(ExpressionCodes.Syntax, "The quoted name does not end.", start, text.Length - start);
        }

        var node = Vector(text[(start + 1)..end], start, end + 1 - start);
        Advance(end + 1 - start);
        return node;
    }

    private ExpressionNode ParseName()
    {
        var start = _at;
        var end = _at;
        while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] is '_' or '.' or '#' or '$'))
        {
            end++;
        }

        var name = text[start..end];
        var open = end;
        while (open < text.Length && char.IsWhiteSpace(text[open]))
        {
            open++;
        }

        if (open < text.Length && text[open] == '(')
        {
            // D(clk) is a digital signal when there is one of that name, and else the derivative.
            if (name.Equals("d", StringComparison.OrdinalIgnoreCase) && CloseOf(open) is { } close && find($"D({NetOf(text[(open + 1)..close].Trim(), start, close + 1 - start)})") is not null)
            {
                return ParseVector("D", start, open);
            }

            if (IsFunction(name) || name.Equals("d", StringComparison.OrdinalIgnoreCase) || name.Equals("integ", StringComparison.OrdinalIgnoreCase))
            {
                return ParseCall(name, start, open);
            }

            return ParseVector(name, start, open);
        }

        Advance(end - start);
        return Constant(name) ?? Scale(name) ?? (find(name) is not null
            ? Vector(name, start, name.Length)
            : IsFunction(name)
                ? throw Problem(ExpressionCodes.Arguments, $"{name} is a function; write {name}(...).", start, name.Length)
                : throw Problem(ExpressionCodes.UnknownName, $"'{name}' is not a vector, a constant or a function.", start, name.Length));
    }

    private static bool IsFunction(string name) =>
        FunctionTable.ContainsKey(name) || TwoArguments.ContainsKey(name) || Buses.ContainsKey(name) || name.Equals(LogicFunctions.Logic, StringComparison.OrdinalIgnoreCase);

    private static NumberNode? Constant(string name) => name.ToUpperInvariant() switch
    {
        "PI" => new NumberNode(Math.PI),
        "E" => new NumberNode(Math.E),
        "I" or "J" => new NumberNode(Complex.ImaginaryOne),
        _ => null,
    };

    /// <summary>The x axis, by its own name or a common one; <c>w</c> is the angular frequency.</summary>
    private ExpressionNode? Scale(string name)
    {
        if (plot.Scale is not { } scale)
        {
            return null;
        }

        var isFrequency = scale.Kind == VectorKind.Frequency;
        if (string.Equals(name, scale.Name, StringComparison.OrdinalIgnoreCase) ||
            (isFrequency && (name.Equals("freq", StringComparison.OrdinalIgnoreCase) || name.Equals("frequency", StringComparison.OrdinalIgnoreCase))))
        {
            return new VectorNode(scale, isScale: true);
        }

        return isFrequency && (name.Equals("w", StringComparison.OrdinalIgnoreCase) || name.Equals("omega", StringComparison.OrdinalIgnoreCase))
            ? new UnaryNode(new VectorNode(scale, isScale: true), false, ExpressionUnit.Unknown, f => 2 * Math.PI * f, null)
            : null;
    }

    /// <summary>An argument of <c>hex()</c> and its like. With the name of a bus in it, <c>D(D[7:0])</c>, it stands for one signal for each net.</summary>
    private void ParseSignals(List<ExpressionNode> signals)
    {
        var (start, outer) = (_at, _bus);
        for (var (place, width) = (0, 1); place < width; place++)
        {
            _at = start;
            _bus = (place, null);
            signals.Add(ParseSum());
            width = _bus?.Width ?? 1;
        }

        _bus = outer;
    }

    /// <summary>A net as written, or the one of a bus whose turn it is.</summary>
    private string NetOf(string name, int start, int length)
    {
        if (_bus is not { } now || !BusName.TryParse(name, out var bus))
        {
            return name;
        }

        if (now.Width is { } other && other != bus.Width)
        {
            throw Problem(ExpressionCodes.Arguments, $"{name} has {bus.Width} nets, and another bus here has {other}.", start, length);
        }

        _bus = now with { Width = bus.Width };
        return bus.Nets.ElementAt(now.Place);
    }

    private ExpressionNode ParseCall(string name, int start, int open)
    {
        Advance(open + 1 - _at);
        var arguments = new List<ExpressionNode>();
        do
        {
            if (arguments.Count > 0)
            {
                Advance(1);
            }

            if (Buses.ContainsKey(name))
            {
                ParseSignals(arguments);
            }
            else
            {
                arguments.Add(ParseSum());
            }
        }
        while (Peek() == ',');

        Close(open);
        var length = _at - start;
        if (Buses.TryGetValue(name, out var format))
        {
            return new BusNode([.. arguments.Select(a => a.Logic is not null ? a : throw Problem(ExpressionCodes.Arguments, $"{name}() takes digital signals. Write logic(V(out), 2.5) to take a voltage as one.", start, length))], format);
        }

        if (name.Equals(LogicFunctions.Logic, StringComparison.OrdinalIgnoreCase))
        {
            return arguments is not [var voltage, { Constant: { } threshold }]
                ? throw Problem(ExpressionCodes.Arguments, $"{name}() takes a voltage and the threshold from which it is high: {name}(V(out), 2.5).", start, length)
                : voltage.IsComplex ? throw NeedsReal(name, start)
                : new ThresholdNode(voltage, threshold);
        }

        var isPair = TwoArguments.TryGetValue(name, out var pair);
        if (arguments.Count != (isPair ? 2 : 1))
        {
            throw Problem(ExpressionCodes.Arguments, $"{name}() takes {(isPair ? "two values" : "one value")}.", start, length);
        }

        if (isPair)
        {
            return arguments.Exists(a => a.IsComplex)
                ? throw NeedsReal(name, start)
                : new BinaryNode(arguments[0], arguments[1], pair.KeepsUnit ? ExpressionUnit.Sum(arguments[0].Unit, arguments[1].Unit) : ExpressionUnit.None, pair.Real, null);
        }

        var argument = arguments[0];
        if (FunctionTable.TryGetValue(name, out var function))
        {
            return argument.IsComplex && function.OfComplex is null
                ? throw NeedsReal(name, start)
                : new UnaryNode(argument, argument.IsComplex && !function.ToReal, function.Unit(argument.Unit), function.OfReal, function.OfComplex);
        }

        if (plot.Scale is not { } scale)
        {
            throw Problem(ExpressionCodes.Arguments, $"{name}() needs a curve; these results are single values.", start, name.Length);
        }

        var steps = new ScaleSteps(scale, plot.Steps);
        return name.Equals("d", StringComparison.OrdinalIgnoreCase) ? new DerivativeNode(argument, steps) : new IntegralNode(argument, steps);
    }

    /// <summary>
    /// <c>V(name)</c>, <c>I(R1)</c>, <c>Ix(X1:OUT)</c>, or <c>V(a,b)</c> for a difference. What is between the
    /// parentheses is a name, taken as written: net names can hold operators (<c>V(Vin+)</c>).
    /// </summary>
    private ExpressionNode ParseVector(string kind, int start, int open)
    {
        var close = CloseOf(open) ?? throw Problem(ExpressionCodes.Syntax, "The '(' is not closed.", open, 1);
        var length = close + 1 - start;
        var inner = NetOf(text[(open + 1)..close].Trim(), start, length);
        var whole = $"{kind}({inner})";
        ExpressionNode node;
        if (kind.Equals("V", StringComparison.OrdinalIgnoreCase) && find(whole) is null && inner.Split(',') is [var a, var b])
        {
            node = Subtract(Voltage(kind, a.Trim(), start, length), Voltage(kind, b.Trim(), start, length));
        }
        else
        {
            node = kind.Equals("V", StringComparison.OrdinalIgnoreCase) ? Voltage(kind, inner, start, length) : Vector(whole, start, length);
        }

        Advance(close + 1 - _at);
        return node;
    }

    /// <summary>The parenthesis that closes another; null when none does.</summary>
    private int? CloseOf(int open)
    {
        var depth = 0;
        for (var at = open; at < text.Length; at++)
        {
            depth += text[at] switch { '(' => 1, ')' => -1, _ => 0 };
            if (depth == 0)
            {
                return at;
            }
        }

        return null;
    }

    /// <summary>The voltage of a node; ground is 0 V and has no vector.</summary>
    private ExpressionNode Voltage(string kind, string node, int start, int length) =>
        find($"{kind}({node})") is null && (node == "0" || node.Equals("GND", StringComparison.OrdinalIgnoreCase))
            ? new NumberNode(0)
            : Vector($"{kind}({node})", start, length);

    private VectorNode Vector(string name, int start, int length)
    {
        if (find(name) is not { } vector)
        {
            throw Problem(ExpressionCodes.UnknownVector, $"These results have no {name}.", start, length);
        }

        if (!_references.Contains(vector))
        {
            _references.Add(vector);
        }

        return new VectorNode(vector, ReferenceEquals(vector, plot.Scale));
    }

    private static bool IsNameStart(char c) => char.IsLetter(c) || c is '_' or '#' or '$';

    /// <summary>The next character, or null at the end; <c>**</c> is a power, not a product.</summary>
    private char? Peek() => _at < text.Length ? text[_at] : null;

    private void Advance(int count)
    {
        _at += count;
        SkipSpaces();
    }

    private void SkipSpaces()
    {
        while (_at < text.Length && char.IsWhiteSpace(text[_at]))
        {
            _at++;
        }
    }

    private void Close(int open)
    {
        if (Peek() is null)
        {
            throw Problem(ExpressionCodes.Syntax, "The '(' is not closed.", open, 1);
        }

        if (Peek() != ')')
        {
            throw Unexpected();
        }

        Advance(1);
    }

    private ExpressionException Unexpected() => Problem(ExpressionCodes.Syntax, $"Unexpected '{text[_at]}' at position {_at + 1}.", _at, 1);

    private static ExpressionException NeedsReal(string name, int start) =>
        Problem(ExpressionCodes.NeedsReal, $"{name}() needs real values; take mag(), re() or im() of AC results first.", start, name.Length);

    private static ExpressionException Problem(string code, string message, int index, int length) =>
        new(Diagnostic.Error(code, message).At(SourceLocation.InLine(index, length)));

    /// <param name="OfReal">Its value for a real argument.</param>
    /// <param name="OfComplex">Its value for a complex argument; null when it has none.</param>
    /// <param name="Unit">Its unit, given the argument's.</param>
    /// <param name="ToReal">Whether it makes a complex argument real.</param>
    private sealed record Function(Func<double, double> OfReal, Func<Complex, Complex>? OfComplex, Func<ExpressionUnit, ExpressionUnit> Unit, bool ToReal = false);
}
