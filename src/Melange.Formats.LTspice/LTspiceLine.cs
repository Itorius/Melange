using System.Collections.Immutable;
using System.Globalization;
using Melange.Core.Geometry;
using Melange.Formats.LTspice.Symbols;

namespace Melange.Formats.LTspice;

/// <summary>The parts of a line that symbol (<c>.asy</c>) and schematic (<c>.asc</c>) files have in common.</summary>
internal static class LTspiceLine
{
    /// <summary><c>KIND Normal|Wide x1 y1 ... [style]</c> with <paramref name="points"/> points.</summary>
    public static AsyShape? Shape(AsyShapeKind kind, string[] words, int points)
    {
        if (words.Length < 2 + (2 * points))
        {
            return null;
        }

        var builder = ImmutableArray.CreateBuilder<GridPoint>(points);
        for (var i = 0; i < points; i++)
        {
            if (Int(words[2 + (2 * i)]) is not { } x || Int(words[3 + (2 * i)]) is not { } y)
            {
                return null;
            }

            builder.Add(new GridPoint(x, y));
        }

        var style = words.Length > 2 + (2 * points) ? Int(words[2 + (2 * points)]) : 0;
        return style is null ? null : new AsyShape(kind, builder.MoveToImmutable(), style.Value, words[1].Equals("Wide", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The line <see cref="Shape(AsyShapeKind, string[], int)"/> reads as <paramref name="shape"/>.</summary>
    public static string Shape(AsyShape shape) => string.Join(' ',
    [
        shape.Kind.ToString().ToUpperInvariant(),
        shape.Wide ? "Wide" : "Normal",
        .. shape.Points.SelectMany(p => new[] { p.X, p.Y }).Select(n => n.ToString(CultureInfo.InvariantCulture)),
        .. shape.Style == 0 ? [] : new[] { shape.Style.ToString(CultureInfo.InvariantCulture) },
    ]);

    /// <summary>A value that has a line of the file for itself: without line breaks.</summary>
    public static string OneLine(string text) => text.ReplaceLineEndings(" ");

    public static int? Int(string word) => int.TryParse(word, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) ? value : null;

    /// <summary>The text after the first <paramref name="count"/> words, with its own spacing kept.</summary>
    public static string Rest(string line, int count)
    {
        var position = 0;
        for (var i = 0; i < count; i++)
        {
            while (position < line.Length && line[position] == ' ')
            {
                position++;
            }

            while (position < line.Length && line[position] != ' ')
            {
                position++;
            }
        }

        // One space separates the keyword words from the value.
        return position < line.Length ? line[(position + 1)..].TrimEnd() : "";
    }
}
