using System.Collections.Immutable;
using Melange.Core.Geometry;
using static Melange.Formats.LTspice.LTspiceLine;

namespace Melange.Formats.LTspice.Symbols;

/// <summary>
/// Reads LTspice symbol files (<c>.asy</c>). The format is line based: <c>Version</c>,
/// <c>SymbolType</c>, shapes (<c>LINE</c>, <c>RECTANGLE</c>, <c>CIRCLE</c>, <c>ARC</c>),
/// <c>TEXT</c>, <c>WINDOW</c>, <c>SYMATTR</c>, and <c>PIN</c> followed by its <c>PINATTR</c>s.
/// Coordinates are integers on LTspice's grid, whose 16-unit step equals Melange's snap step, so
/// they are kept as they are. Lines that cannot be read are collected in
/// <see cref="AsySymbol.Skipped"/>; reading never throws for a bad file.
/// </summary>
public static class AsyReader
{
    public static AsySymbol Read(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        return Read(LTspiceText.Decode(bytes));
    }

    public static AsySymbol Read(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var symbolType = "CELL";
        var shapes = ImmutableArray.CreateBuilder<AsyShape>();
        var texts = ImmutableArray.CreateBuilder<AsyText>();
        var windows = ImmutableArray.CreateBuilder<AsyWindow>();
        var attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var pins = new List<(GridPoint Position, AsyAlignment Alignment, int Offset, Dictionary<string, string> Attributes)>();
        var skipped = ImmutableArray.CreateBuilder<AsySkipped>();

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
                case "VERSION":
                    break;
                case "SYMBOLTYPE":
                    symbolType = words.Length > 1 ? words[1].ToUpperInvariant() : symbolType;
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
                case "LINE" or "RECTANGLE" or "CIRCLE" or "ARC":
                    Skip("malformed shape");
                    break;
                case "TEXT" when words.Length >= 5 && Int(words[1]) is { } x && Int(words[2]) is { } y && Int(words[4]) is { } size:
                    texts.Add(new AsyText(new GridPoint(x, y), new AsyAlignment(words[3]), size, Rest(line, 5)));
                    break;
                case "WINDOW" when words.Length >= 6 && Int(words[1]) is { } n && Int(words[2]) is { } x && Int(words[3]) is { } y && Int(words[5]) is { } size:
                    windows.Add(new AsyWindow(n, new GridPoint(x, y), new AsyAlignment(words[4]), size));
                    break;
                case "SYMATTR" when words.Length >= 2:
                    attributes[words[1]] = Rest(line, 2);
                    break;
                case "PIN" when words.Length >= 5 && Int(words[1]) is { } x && Int(words[2]) is { } y && Int(words[4]) is { } offset:
                    pins.Add((new GridPoint(x, y), new AsyAlignment(words[3]), offset, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)));
                    break;
                case "PINATTR" when words.Length >= 2 && pins.Count > 0:
                    pins[^1].Attributes[words[1]] = Rest(line, 2);
                    break;
                default:
                    Skip("not understood");
                    break;
            }
        }

        return new AsySymbol(
            symbolType,
            shapes.ToImmutable(),
            texts.ToImmutable(),
            windows.ToImmutable(),
            attributes,
            [.. pins.Select(p => new AsyPin(p.Position, p.Alignment, p.Offset, p.Attributes))],
            skipped.ToImmutable());
    }
}
