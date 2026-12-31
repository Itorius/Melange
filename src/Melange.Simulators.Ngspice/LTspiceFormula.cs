using System.Globalization;
using Melange.Core.Units;

namespace Melange.Simulators.Ngspice;

/// <summary>A value of a model that goes into a formula: a number, which is worked out here, or an expression, which ngspice works out.</summary>
internal readonly record struct Term(double? Number, string Text)
{
    public static Term Of(double number) => new(number, Written(number));

    /// <summary>A value in SPICE's notation, or an expression already written for ngspice.</summary>
    public static Term Parse(string text) =>
        EngineeringNotation.TryParseNumber(text.Trim(), ScaleRules.Spice, out var number, out _) ? Of(Math.Clamp(number, -1e300, 1e300))
        : double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out number) ? Of(Math.Clamp(number, -1e300, 1e300))
        : new Term(null, $"({text})");

    public bool IsZero => Number == 0;

    public static implicit operator Term(double number) => Of(number);

    public static Term operator +(Term a, Term b) => a.IsZero ? b : b.IsZero ? a : Join(a, b, "+", (x, y) => x + y);

    public static Term operator -(Term a, Term b) => b.IsZero ? a : Join(a, b, "-", (x, y) => x - y);

    public static Term operator *(Term a, Term b) => a.IsZero || b.IsZero ? 0 : a.Number == 1 ? b : b.Number == 1 ? a : Join(a, b, "*", (x, y) => x * y);

    public static Term operator /(Term a, Term b) => a.IsZero ? 0 : b.Number == 1 ? a : Join(a, b, "/", (x, y) => x / y);

    public static Term Call(string function, Func<double, double> calculate, Term a) =>
        a.Number is { } x && double.IsFinite(calculate(x)) ? Of(calculate(x)) : new Term(null, $"{function}({a.Text})");

    public override string ToString() => Text;

    private static Term Join(Term a, Term b, string sign, Func<double, double, double> calculate) =>
        a.Number is { } x && b.Number is { } y && double.IsFinite(calculate(x, y)) ? Of(calculate(x, y)) : new Term(null, $"({a.Text}{sign}{b.Text})");

    private static string Written(double number) => number < 0 ? $"({number.ToString("R", CultureInfo.InvariantCulture)})" : number.ToString("R", CultureInfo.InvariantCulture);
}

/// <summary>The currents of LTspice's idealized parts, as formulas for a <c>B</c> source. They give the values LTspice 26.2.1 does.</summary>
internal static class LTspiceFormula
{
    /// <summary>LTspice's smallest conductance, that of a diode or switch which is off and does not say.</summary>
    public const double Gmin = 1e-12;

    /// <summary>
    /// The current of something that conducts from 0 V on: a conductance <paramref name="g"/>, which sets in smoothly over
    /// <paramref name="epsilon"/> volts, up to a current <paramref name="limit"/>. Null for those that it does not have.
    /// </summary>
    /// <param name="u">The voltage above the threshold.</param>
    /// <param name="g">The conductance.</param>
    /// <param name="epsilon">The range over which it sets in.</param>
    /// <param name="limit">The current it approaches.</param>
    /// <param name="off">The conductance below the threshold, whose current no longer grows from there on when there is a limit.</param>
    public static Term Conducts(Term u, Term g, Term? epsilon, Term? limit, Term? off = null)
    {
        var above = new Term(null, $"max({u},0)");
        // A negative range counts as none.
        if (epsilon is not { IsZero: false } e || e.Number < 0)
        {
            return limit is { } most ? most * Call("tanh", g * above / most) : g * above;
        }

        // A parabola up to epsilon, then a line or tanh that goes on with the same slope.
        var inner = new Term(null, $"min({above},{e})");
        var outer = new Term(null, $"max({u}-{e},0)");
        var end = g * e / 2;
        if (limit is not { } top)
        {
            return (g / (e * 2) * inner * inner) + (g * outer);
        }

        // Where the parabola ends: its slope there is g (1 - (end / top)²). It starts with the slope of the conductance when off.
        var below = off ?? 0;
        var c = end / top;
        var part = (Term.Call("sqrt", Math.Sqrt, (c * c * 4 * ((below / g) + 1)) + 1) - 1) / (c * 2);
        if (part.Number >= 1)
        {
            // The conductance when off alone is more than the limit at the end of the range.
            return new Term(null, $"({u}<{e}?{(below * inner) - (below / (e * 2) * inner * inner)}:{top})");
        }

        var start = Term.Call("ln", Math.Log, ((Term)1 + part) / ((Term)1 - part)) / 2;
        var parabola = (((top * part) - (below * e)) / (e * e) * inner * inner) + (below * inner);
        var rest = top * (Call("tanh", start + (g * outer / top)) - part);
        return parabola + rest;
    }

    private static Term Call(string function, Term a) => new(null, $"{function}({a})");
}
