using System.Globalization;
using System.Text;
using Melange.Formats.LTspice.Symbols;
using Melange.Library;
using Melange.Library.Sources;
using Melange.Library.Symbols;

namespace Melange.Simulators.LTspice.Library;

/// <summary>
/// Stands in for LTspice's library when LTspice is not installed, so a project that uses its basic parts
/// (<c>ltspice:res</c>, <c>ltspice:voltage</c>, ...) still connects and netlists. It knows only the pins and
/// prefix of LTspice's stock primitives, the same definitions <see cref="LTspiceSymbolMapper"/> makes from the
/// real <c>.asy</c> files, and has no symbols: the editor draws those parts as placeholders and reports them.
/// It lists no parts, since a part without a symbol is not one to place.
/// </summary>
public sealed class LTspicePrimitives : ILibrarySource
{
    // Name, Prefix and Value attributes, then each pin as (name, x, y) in SPICE order, as in LTspice's lib/sym/*.asy.
    private static readonly (string Name, string Prefix, string? Value, (string Pin, int X, int Y)[] Pins)[] Parts =
    [
        ("res", "R", null, [("A", 16, 16), ("B", 16, 96)]),
        ("cap", "C", null, [("A", 16, 0), ("B", 16, 64)]),
        ("ind", "L", null, [("A", 16, 16), ("B", 16, 96)]),
        ("voltage", "V", null, [("+", 0, 16), ("-", 0, 96)]),
        ("current", "I", null, [("+", 0, 0), ("-", 0, 80)]),
        ("diode", "D", "D", [("+", 16, 0), ("-", 16, 64)]),
        ("npn", "QN", "NPN", [("C", 64, 0), ("B", 0, 48), ("E", 64, 96)]),
        ("pnp", "QP", "PNP", [("C", 64, 0), ("B", 0, 48), ("E", 64, 96)]),
        ("nmos", "MN", "NMOS", [("D", 48, 0), ("G", 0, 80), ("S", 48, 96)]),
        ("pmos", "MP", "PMOS", [("D", 48, 0), ("G", 0, 80), ("S", 48, 96)]),
    ];

    public string Id => LTspiceSymbolMapper.SourceId;

    public string DisplayName => "LTspice (not installed)";

    public IReadOnlyList<PartInfo>? ImmediateParts => [];

    /// <summary>The parts this source can define.</summary>
    public static IReadOnlyList<string> Names { get; } = [.. Parts.Select(p => p.Name)];

    public async IAsyncEnumerable<IReadOnlyList<PartInfo>> ScanAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.CompletedTask.ConfigureAwait(false);
        yield break;
    }

    public ComponentDefinition? LoadDefinition(string name)
    {
        var index = Array.FindIndex(Parts, p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        return index < 0 ? null : LTspiceSymbolMapper.MapDefinition(AsyReader.Read(Asy(Parts[index])), Parts[index].Name, []);
    }

    public SymbolDefinition? LoadSymbol(string name) => null;

    /// <summary>A minimal <c>.asy</c> with only the attributes the mapper reads for a definition.</summary>
    private static string Asy((string Name, string Prefix, string? Value, (string Pin, int X, int Y)[] Pins) part)
    {
        var text = new StringBuilder("Version 4\nSymbolType CELL\n");
        text.Append(CultureInfo.InvariantCulture, $"SYMATTR Prefix {part.Prefix}\n");
        if (part.Value is not null)
        {
            text.Append(CultureInfo.InvariantCulture, $"SYMATTR Value {part.Value}\n");
        }

        for (var i = 0; i < part.Pins.Length; i++)
        {
            var (pin, x, y) = part.Pins[i];
            text.Append(CultureInfo.InvariantCulture, $"PIN {x} {y} NONE 0\nPINATTR PinName {pin}\nPINATTR SpiceOrder {i + 1}\n");
        }

        return text.ToString();
    }
}
