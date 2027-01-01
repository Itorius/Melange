using System.Globalization;
using Melange.Core.Units;

namespace Melange.Netlist;

/// <summary>A number, calculated here, or an expression for the simulator to calculate.</summary>
internal sealed record Term(double? Number, string Expression)
{
    public Term(double number)
        : this(number, number.ToString("G15", CultureInfo.InvariantCulture))
    {
    }

    public bool IsZero => Number == 0;

    /// <summary>For the netlist: a number, or the expression in braces.</summary>
    public string Spice => Number is null ? $"{{{Expression}}}" : Expression;

    /// <summary>Reads a value in SPICE notation.</summary>
    public static Term Parse(string value) =>
        EngineeringNotation.TryParseNumber(value, ScaleRules.Spice, out var number, out _) ? new Term(number, value)
        : new Term(null, value.StartsWith('{') && value.EndsWith('}') ? value[1..^1] : value);

    public static Term operator +(Term a, Term b) => Of(a, b, '+', (x, y) => x + y);

    public static Term operator -(Term a, Term b) => Of(a, b, '-', (x, y) => x - y);

    public static Term operator *(Term a, Term b) => a.IsZero || b.IsZero ? new Term(0) : a.Number == 1 ? b : b.Number == 1 ? a : Of(a, b, '*', (x, y) => x * y);

    public static Term operator /(Term a, Term b) => a.IsZero || b.Number == 1 ? a : Of(a, b, '/', (x, y) => x / y);

    public static Term operator +(Term a, double b) => a + new Term(b);

    public static Term operator -(Term a, double b) => a - new Term(b);

    public static Term operator *(Term a, double b) => a * new Term(b);

    public Term Size => Number is { } number ? new Term(Math.Abs(number)) : new Term(null, $"abs({Expression})");

    public Term Power(int exponent) => exponent == 0 ? new Term(1) : exponent == 1 ? this
        : Number is { } number ? new Term(Math.Pow(number, exponent))
        : new Term(null, string.Create(CultureInfo.InvariantCulture, $"({Expression})**{exponent}"));

    /// <summary>The root of the size, without the sign.</summary>
    public Term Root(int degree) => Number is { } number ? new Term(Math.Pow(Math.Abs(number), 1.0 / degree))
        : new Term(null, degree == 1 ? $"abs({Expression})" : string.Create(CultureInfo.InvariantCulture, $"abs({Expression})**(1/{degree})"));

    /// <summary>The larger of the two.</summary>
    public static Term Max(Term a, Term b) =>
        a.Number is { } x && b.Number is { } y ? (x >= y ? a : b) : new Term(null, $"max({a.Expression},{b.Expression})");

    private static Term Of(Term a, Term b, char sign, Func<double, double, double> calculate) =>
        a.Number is { } x && b.Number is { } y ? new Term(calculate(x, y)) : new Term(null, $"({a.Expression}){sign}({b.Expression})");
}
