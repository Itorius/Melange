using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Melange.Core;

/// <summary>
/// The name of a bus, such as <c>D[7:0]</c>: its nets are <c>D[7]</c> to <c>D[0]</c>, in this order. Buses that are joined
/// are joined net by net in this order, whatever the numbers, as in LTspice.
/// </summary>
/// <param name="Base">The name before the brackets.</param>
/// <param name="First">The number of the first net.</param>
/// <param name="Last">The number of the last net; lower or higher than the first.</param>
public readonly partial record struct BusName(string Base, int First, int Last)
{
    /// <summary>The most nets a bus can have.</summary>
    public const int MaxWidth = 256;

    /// <summary>How many nets the bus has.</summary>
    public int Width => Math.Abs(Last - First) + 1;

    /// <summary>The numbers of the nets, in order.</summary>
    public IEnumerable<int> Numbers
    {
        get
        {
            var (first, step) = (First, Last < First ? -1 : 1);
            return Enumerable.Range(0, Width).Select(i => first + (i * step));
        }
    }

    /// <summary>The names of the nets, in order.</summary>
    public IEnumerable<string> Nets
    {
        get
        {
            var name = Base;
            return Numbers.Select(n => NetOf(name, n));
        }
    }

    /// <summary>The name of one net of a bus.</summary>
    public static string NetOf(string name, int number) => $"{name}[{number.ToString(CultureInfo.InvariantCulture)}]";

    /// <summary>Where the net with a number is in the order, or null when the bus does not have it.</summary>
    public int? PlaceOf(int number) => number < Math.Min(First, Last) || number > Math.Max(First, Last) ? null : Math.Abs(number - First);

    public override string ToString() => $"{Base}[{RangeText(First, Last)}]";

    /// <summary>Reads <c>D[7:0]</c>. False for any other name, and for a bus with more than <see cref="MaxWidth"/> nets.</summary>
    public static bool TryParse(string? text, out BusName bus)
    {
        bus = default;
        return Match(text) is { } found && (bus = found).Width <= MaxWidth;
    }

    /// <summary>Whether a name is written as a bus but has more nets than one can have.</summary>
    public static bool IsTooWide(string? text) => text is not null && Name().IsMatch(text) && !TryParse(text, out _);

    /// <summary>Reads the name of one net of a bus, <c>D[3]</c>.</summary>
    public static bool TryParseNet(string? text, [NotNullWhen(true)] out string? name, out int number)
    {
        (name, number) = (null, 0);
        if (text is null || NetName().Match(text) is not { Success: true } match || !TryNumber(match.Groups["number"].Value, out number))
        {
            return false;
        }

        name = match.Groups["base"].Value;
        return true;
    }

    /// <summary>Reads the nets a tap takes off a bus: one, <c>3</c>, or several, <c>7:4</c>.</summary>
    public static bool TryParseRange(string? text, out int first, out int last)
    {
        (first, last) = (0, 0);
        var parts = (text ?? "").Split(':');
        if (parts.Length > 2 || !TryNumber(parts[0].Trim(), out first) || !TryNumber(parts[^1].Trim(), out last))
        {
            return false;
        }

        return Math.Abs(last - first) < MaxWidth;
    }

    /// <summary>The bus that has exactly these nets in this order, which is how <c>D[3]</c>, <c>D[2]</c> are written as <c>D[3:2]</c>; null when there is none.</summary>
    public static BusName? Of(IReadOnlyList<string> nets)
    {
        ArgumentNullException.ThrowIfNull(nets);
        return nets.Count > 0 && TryParseNet(nets[0], out var name, out var first) && TryParseNet(nets[^1], out _, out var last)
            && new BusName(name, first, last) is var bus && bus.Width == nets.Count && bus.Nets.SequenceEqual(nets, StringComparer.OrdinalIgnoreCase) ? bus : null;
    }

    /// <summary>A range as it is written in the brackets.</summary>
    public static string RangeText(int first, int last) => string.Create(CultureInfo.InvariantCulture, $"{first}:{last}");

    private static BusName? Match(string? text) =>
        text is not null && Name().Match(text) is { Success: true } match && TryNumber(match.Groups["first"].Value, out var first) && TryNumber(match.Groups["last"].Value, out var last)
            ? new BusName(match.Groups["base"].Value, first, last)
            : null;

    private static bool TryNumber(string text, out int number) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out number) && number <= 99999;

    [GeneratedRegex(@"^(?<base>[^\s\[\]]+)\[(?<first>[0-9]+):(?<last>[0-9]+)\]\z", RegexOptions.CultureInvariant)]
    private static partial Regex Name();

    [GeneratedRegex(@"^(?<base>[^\s\[\]]+)\[(?<number>[0-9]+)\]\z", RegexOptions.CultureInvariant)]
    private static partial Regex NetName();
}

/// <summary>One net of a pin that is a bus.</summary>
/// <param name="Name">The name of the whole pin.</param>
/// <param name="Place">Which of its nets, counted from 0 in the order of the name.</param>
public readonly record struct BusBit(BusName Name, int Place);
