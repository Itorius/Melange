using System.Globalization;

namespace Melange.Core.Units;

/// <summary>
/// A parameter value as written by the user: either a number or a brace expression such as
/// <c>{Rload*2}</c>, which is passed through to the simulator without being evaluated.
/// </summary>
public readonly record struct SpiceValue
{
    private SpiceValue(double number, string? expression)
    {
        Number = number;
        Expression = expression;
    }

    /// <summary>The number, or NaN for an expression.</summary>
    public double Number { get; }

    /// <summary>The expression including its braces, or null for a number.</summary>
    public string? Expression { get; }

    public bool IsExpression => Expression is not null;

    public static SpiceValue FromNumber(double number) => new(number, null);

    /// <summary>An expression; <paramref name="expression"/> must include the surrounding braces.</summary>
    public static SpiceValue FromExpression(string expression)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expression);
        if (!expression.StartsWith('{') || !expression.EndsWith('}'))
        {
            throw new ArgumentException("An expression must be enclosed in braces.", nameof(expression));
        }

        return new(double.NaN, expression);
    }

    /// <summary>The value as it goes into a netlist: <c>4.7k</c>, or the expression unchanged.</summary>
    public string ToSpiceString() => Expression ?? EngineeringNotation.FormatSpice(Number);

    public override string ToString() => Expression ?? Number.ToString("R", CultureInfo.InvariantCulture);
}
