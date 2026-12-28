using System.Globalization;
using System.Text;

namespace Melange.Formats.LTspice.Symbols;

/// <summary>Writes LTspice symbols (<c>.asy</c>), the other way round from <see cref="AsyReader"/>.</summary>
public static class AsyWriter
{
    public static string Write(AsySymbol symbol)
    {
        ArgumentNullException.ThrowIfNull(symbol);
        var text = new StringBuilder("Version 4\n");
        Line($"SymbolType {symbol.SymbolType}");
        foreach (var shape in symbol.Shapes)
        {
            Line($"{LTspiceLine.Shape(shape)}");
        }

        foreach (var item in symbol.Texts)
        {
            Line($"TEXT {item.Position.X} {item.Position.Y} {item.Alignment} {item.Size} {LTspiceLine.OneLine(item.Text)}");
        }

        foreach (var window in symbol.Windows)
        {
            Line($"WINDOW {window.Number} {window.Position.X} {window.Position.Y} {window.Alignment} {window.Size}");
        }

        foreach (var (name, value) in symbol.Attributes)
        {
            Line($"SYMATTR {name} {LTspiceLine.OneLine(value)}");
        }

        foreach (var pin in symbol.Pins)
        {
            Line($"PIN {pin.Position.X} {pin.Position.Y} {pin.Alignment} {pin.Offset}");
            foreach (var (name, value) in pin.Attributes)
            {
                Line($"PINATTR {name} {LTspiceLine.OneLine(value)}");
            }
        }

        return text.ToString();

        void Line(FormattableString line) => text.Append(line.ToString(CultureInfo.InvariantCulture)).Append('\n');
    }
}
