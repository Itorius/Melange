using System.Globalization;
using System.Text;

namespace Melange.Formats.LTspice.Schematics;

/// <summary>
/// Writes LTspice schematics (<c>.asc</c>), the other way round from <see cref="AscReader"/>: reading the text gives the
/// same schematic. Lines end in LF, which LTspice reads on every system.
/// </summary>
public static class AscWriter
{
    // The order LTspice writes attributes in; it reads any.
    private static readonly string[] AttributeOrder = ["InstName", "Value", "Value2", "SpiceLine", "SpiceLine2", "SpiceModel", "ModelFile"];

    public static string Write(AscSchematic schematic)
    {
        ArgumentNullException.ThrowIfNull(schematic);
        var text = new StringBuilder("Version 4\nSHEET 1 880 680\n");
        foreach (var wire in schematic.Wires)
        {
            Line($"WIRE {wire.A.X} {wire.A.Y} {wire.B.X} {wire.B.Y}");
        }

        foreach (var tap in schematic.BusTaps)
        {
            Line($"BUSTAP {tap.A.X} {tap.A.Y} {tap.B.X} {tap.B.Y}");
        }

        foreach (var flag in schematic.Flags)
        {
            Line($"FLAG {flag.Position.X} {flag.Position.Y} {flag.Name}");
            if (flag.PortType is { } type)
            {
                Line($"IOPIN {flag.Position.X} {flag.Position.Y} {type}");
            }
        }

        foreach (var flag in schematic.DataFlags)
        {
            Line($"DATAFLAG {flag.Position.X} {flag.Position.Y} \"{flag.Expression}\"");
        }

        foreach (var symbol in schematic.Symbols)
        {
            Line($"SYMBOL {symbol.Name.Replace(@"\", @"\\", StringComparison.Ordinal)} {symbol.Position.X} {symbol.Position.Y} {symbol.Orientation}");
            foreach (var window in symbol.Windows)
            {
                Line($"WINDOW {window.Number} {window.Position.X} {window.Position.Y} {window.Alignment} {window.Size}");
            }

            foreach (var (name, value) in symbol.Attributes.OrderBy(a => Order(a.Key)).ThenBy(a => a.Key, StringComparer.OrdinalIgnoreCase))
            {
                Line($"SYMATTR {name} {LTspiceLine.OneLine(value)}");
            }
        }

        foreach (var item in schematic.Texts)
        {
            Line($"TEXT {item.Position.X} {item.Position.Y} {item.Alignment} {item.Size} {(item.IsDirective ? '!' : ';')}{Escape(item.Text)}");
        }

        foreach (var shape in schematic.Shapes)
        {
            Line($"{LTspiceLine.Shape(shape)}");
        }

        return text.ToString();

        void Line(FormattableString line) => text.Append(line.ToString(CultureInfo.InvariantCulture)).Append('\n');
    }

    private static int Order(string attribute)
    {
        var index = Array.FindIndex(AttributeOrder, a => a.Equals(attribute, StringComparison.OrdinalIgnoreCase));
        return index < 0 ? AttributeOrder.Length : index;
    }

    /// <summary>A line break is written as <c>\n</c> and a backslash as <c>\\</c>.</summary>
    private static string Escape(string text) =>
        text.ReplaceLineEndings("\n").Replace(@"\", @"\\", StringComparison.Ordinal).Replace("\n", @"\n", StringComparison.Ordinal);
}
