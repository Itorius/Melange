namespace Melange.Schematic;

/// <summary>Picks designators for new components: the prefix and the lowest number not yet used (R1, R2, …).</summary>
public static class Designators
{
    /// <summary>The first <c>prefix</c>N, from 1, not in <paramref name="used"/> (compared ignoring case, as SPICE does).</summary>
    public static string Next(string prefix, IEnumerable<string> used)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        ArgumentNullException.ThrowIfNull(used);
        var taken = new HashSet<string>(used, StringComparer.OrdinalIgnoreCase);
        for (var n = 1; ; n++)
        {
            var candidate = prefix + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!taken.Contains(candidate))
            {
                return candidate;
            }
        }
    }

    /// <summary>The next free designator with <paramref name="prefix"/> on every sheet of <paramref name="document"/>.</summary>
    public static string Next(string prefix, SchematicDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return Next(prefix, document.Sheets.SelectMany(s => s.Components).Select(c => c.Designator));
    }

    /// <summary>The designator without its trailing number (<c>R12</c> to <c>R</c>); <c>X</c> when nothing is left.</summary>
    public static string PrefixOf(string designator)
    {
        var trimmed = (designator ?? string.Empty).Trim().TrimEnd("0123456789".ToCharArray());
        return trimmed.Length == 0 ? "X" : trimmed;
    }

    /// <summary>The name with its trailing number counted up (<c>OUT1</c> to <c>OUT2</c>, <c>D9</c> to <c>D10</c>); a name without one is kept.</summary>
    public static string Increment(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var digits = name.Length;
        while (digits > 0 && char.IsAsciiDigit(name[digits - 1]))
        {
            digits--;
        }

        if (digits == name.Length)
        {
            return name;
        }

        var number = System.Numerics.BigInteger.Parse(name.AsSpan(digits), provider: System.Globalization.CultureInfo.InvariantCulture);
        return name[..digits] + (number + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
}
