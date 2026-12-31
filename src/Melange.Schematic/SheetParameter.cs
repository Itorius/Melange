using System.Text.RegularExpressions;
using Melange.Core;
using Melange.Core.Units;

namespace Melange.Schematic;

/// <summary>
/// A named value of a sheet that part values and other parameters can use, as in <c>{Rload*2}</c>. It becomes a
/// <c>.param</c> in the netlist.
/// </summary>
/// <param name="Name">The name; names ignore case.</param>
/// <param name="Value">A number in Melange's notation, where <c>1M</c> is mega as in part values, or an expression.</param>
public sealed partial record SheetParameter(string Name, string Value)
{
    /// <summary>What it is for, in the user's words; null for nothing.</summary>
    public string? Comment { get; init; }

    /// <summary>The number, or null when the value is an expression.</summary>
    public double? Number => EngineeringNotation.TryParseNumber(Value, out var number, out _) ? number : null;

    /// <summary>What a problem with this parameter of <paramref name="sheet"/> refers to. Another name is another parameter.</summary>
    public ObjectId IdOn(ObjectId sheet) => ObjectId.FromName($"parameter:{sheet}:{Name.ToUpperInvariant()}");

    /// <summary>The <c>.param</c> line.</summary>
    public string ToSpice() => $".param {Name}={SpiceValue}";

    /// <summary>The value as simulators read it; what every one of them reads the same way stays as it is written.</summary>
    internal string SpiceValue =>
        Number is not { } number ||
        (PlainNumber().IsMatch(Value) && EngineeringNotation.TryParseNumber(Value, ScaleRules.Spice, out var read, out _) && read.Equals(number))
            ? Value.Trim()
            : EngineeringNotation.FormatSpice(number);

    /// <summary>A parameter of a SPICE text, where <c>1M</c> is a thousandth. Other numbers and expressions stay as they are written.</summary>
    public static SheetParameter FromSpice(string name, string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        value = value.Trim();
        var isNumber = EngineeringNotation.TryParseNumber(value, ScaleRules.Spice, out var number, out _);
        return new(name, isNumber && !(EngineeringNotation.TryParseNumber(value, out var read, out _) && read.Equals(number)) ? EngineeringNotation.FormatSpice(number) : value);
    }

    /// <summary>Why this cannot be a parameter, as a sentence; null when it can.</summary>
    public string? Problem =>
        !NamePattern().IsMatch(Name) ? $"'{Name}' cannot be the name of a parameter; use letters, digits and _, starting with a letter." :
        string.IsNullOrWhiteSpace(Value) ? $"{Name} needs a value." :
        Value.Any(char.IsControl) || Value.Contains(';', StringComparison.Ordinal) ? $"The value of {Name} must be one line without a semicolon." :
        !IsBalanced(Value) ? $"The braces or parentheses in the value of {Name} do not match." :
        null;

    private static bool IsBalanced(string text)
    {
        var open = new Stack<char>();
        foreach (var c in text)
        {
            if (c is '(' or '{')
            {
                open.Push(c == '(' ? ')' : '}');
            }
            else if (c is ')' or '}' && (!open.TryPop(out var expected) || expected != c))
            {
                return false;
            }
        }

        return open.Count == 0;
    }

    [GeneratedRegex(@"^([+-]?(\d+\.?\d*|\.\d+)(e[+-]?\d+)?(t|g|meg|k|m|u|n|p|f)?)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PlainNumber();

    [GeneratedRegex(@"^[A-Za-z_]\w*\z", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();
}
