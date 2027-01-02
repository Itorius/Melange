using System.Collections.Immutable;
using System.Text;
using Melange.Core.Geometry;
using Melange.Formats.LTspice.Symbols;
using static Melange.Formats.LTspice.LTspiceLine;

namespace Melange.Formats.LTspice.Schematics;

/// <summary>
/// Reads LTspice schematics (<c>.asc</c>). The format is line based: <c>Version</c>, <c>SHEET</c>, <c>WIRE</c>,
/// <c>BUSTAP</c>, <c>FLAG</c> with an optional <c>IOPIN</c>, <c>SYMBOL</c> followed by its <c>WINDOW</c>s and <c>SYMATTR</c>s,
/// <c>TEXT</c>, <c>DATAFLAG</c> and shapes. Coordinates are integers on LTspice's grid, as in symbols. Lines that
/// cannot be read are collected in <see cref="AscSchematic.Skipped"/>; reading never throws for a bad file.
/// </summary>
public static class AscReader
{
    public static AscSchematic Read(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        return Read(LTspiceText.Decode(bytes));
    }

    public static AscSchematic Read(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var wires = ImmutableArray.CreateBuilder<AscWire>();
        var taps = ImmutableArray.CreateBuilder<AscBusTap>();
        var flags = ImmutableArray.CreateBuilder<AscFlag>();
        var symbols = new List<(int Line, string Name, GridPoint Position, string Orientation, Dictionary<string, string> Attributes, List<AsyWindow> Windows)>();
        var texts = ImmutableArray.CreateBuilder<AscText>();
        var shapes = ImmutableArray.CreateBuilder<AsyShape>();
        var dataFlags = ImmutableArray.CreateBuilder<AscDataFlag>();
        var skipped = ImmutableArray.CreateBuilder<AsySkipped>();

        // WINDOW and SYMATTR belong to the SYMBOL above them; after one that could not be read they have no owner.
        var hasSymbol = false;

        var lines = text.Split('\n');
        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index].TrimEnd('\r');
            var number = index + 1;
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            void Skip(string reason) => skipped.Add(new AsySkipped(number, line.Trim(), reason));

            switch (words[0].ToUpperInvariant())
            {
                case "VERSION" or "SHEET":
                    break;
                case "WIRE" when words.Length >= 5 && Point(words, 1) is { } a && Point(words, 3) is { } b:
                    wires.Add(new AscWire(a, b));
                    break;
                case "BUSTAP" when words.Length >= 5 && Point(words, 1) is { } a && Point(words, 3) is { } b:
                    taps.Add(new AscBusTap(a, b));
                    break;
                case "FLAG" when words.Length >= 4 && Point(words, 1) is { } at:
                    flags.Add(new AscFlag(at, Rest(line, 3).Trim()));
                    break;
                case "IOPIN" when words.Length >= 4 && Point(words, 1) is { } at:
                    var flag = LastFlagAt(flags, at);
                    if (flag < 0)
                    {
                        Skip("no FLAG at this point");
                        break;
                    }

                    flags[flag] = flags[flag] with { PortType = words[3] };
                    break;
                case "SYMBOL":
                    // The name may contain spaces, so the position and orientation are counted from the end.
                    hasSymbol = words.Length >= 5 && Point(words, words.Length - 3) is not null;
                    if (!hasSymbol)
                    {
                        Skip("malformed symbol");
                        break;
                    }

                    symbols.Add((number, string.Join(' ', words[1..^3]).Replace(@"\\", @"\", StringComparison.Ordinal), Point(words, words.Length - 3)!.Value, words[^1].ToUpperInvariant(),
                        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase), []));
                    break;
                case "WINDOW" when hasSymbol && words.Length >= 6 && Int(words[1]) is { } n && Point(words, 2) is { } at && Int(words[5]) is { } size:
                    symbols[^1].Windows.Add(new AsyWindow(n, at, new AsyAlignment(words[4]), size));
                    break;
                case "SYMATTR" when hasSymbol && words.Length >= 2:
                    symbols[^1].Attributes[words[1]] = Rest(line, 2);
                    break;
                case "WINDOW" or "SYMATTR" when !hasSymbol:
                    Skip("no symbol to belong to");
                    break;
                case "TEXT" when words.Length >= 5 && Point(words, 1) is { } at && Int(words[4]) is { } size:
                    var content = Rest(line, 5);
                    texts.Add(new AscText(number, at, new AsyAlignment(words[3]), size, content.StartsWith('!'),
                        Unescape(content is ['!' or ';', ..] ? content[1..] : content)));
                    break;
                case "DATAFLAG" when words.Length >= 3 && Point(words, 1) is { } at:
                    dataFlags.Add(new AscDataFlag(number, at, Rest(line, 3).Trim().Trim('"')));
                    break;
                case "LINE" when Shape(AsyShapeKind.Line, words, 2) is { } shape:
                    shapes.Add(shape);
                    break;
                case "RECTANGLE" when Shape(AsyShapeKind.Rectangle, words, 2) is { } shape:
                    shapes.Add(shape);
                    break;
                case "CIRCLE" when Shape(AsyShapeKind.Circle, words, 2) is { } shape:
                    shapes.Add(shape);
                    break;
                case "ARC" when Shape(AsyShapeKind.Arc, words, 4) is { } shape:
                    shapes.Add(shape);
                    break;
                case "WIRE" or "BUSTAP" or "FLAG" or "IOPIN" or "WINDOW" or "SYMATTR" or "TEXT" or "DATAFLAG" or "LINE" or "RECTANGLE" or "CIRCLE" or "ARC":
                    Skip("malformed line");
                    break;
                default:
                    Skip("not understood");
                    break;
            }
        }

        return new AscSchematic(
            wires.ToImmutable(),
            flags.ToImmutable(),
            [.. symbols.Select(s => new AscSymbol(s.Line, s.Name, s.Position, s.Orientation, s.Attributes, [.. s.Windows]))],
            texts.ToImmutable(),
            shapes.ToImmutable(),
            dataFlags.ToImmutable(),
            skipped.ToImmutable())
        {
            BusTaps = taps.ToImmutable(),
        };
    }

    private static int LastFlagAt(ImmutableArray<AscFlag>.Builder flags, GridPoint at)
    {
        for (var i = flags.Count - 1; i >= 0; i--)
        {
            if (flags[i].Position == at)
            {
                return i;
            }
        }

        return -1;
    }

    private static GridPoint? Point(string[] words, int at) =>
        Int(words[at]) is { } x && Int(words[at + 1]) is { } y ? new GridPoint(x, y) : null;

    /// <summary>LTspice writes a line break in a text as <c>\n</c> and a backslash as <c>\\</c>.</summary>
    private static string Unescape(string text)
    {
        var result = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\\' && i + 1 < text.Length && text[i + 1] is 'n' or '\\')
            {
                result.Append(text[++i] == 'n' ? '\n' : '\\');
            }
            else
            {
                result.Append(text[i]);
            }
        }

        return result.ToString();
    }
}
