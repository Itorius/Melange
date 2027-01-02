using System.Text.RegularExpressions;
using Melange.Core;
using Melange.Netlist;

namespace Melange.Simulators.Ngspice;

/// <summary>What ngspice has to save for a signal.</summary>
/// <param name="Vectors">The vectors, in ngspice's names.</param>
/// <param name="Ammeters">The ammeters behind them.</param>
/// <param name="Digital">The digital nets, by their paths: ngspice does not save them with the vectors, see <see cref="NgspiceCommands"/>.</param>
internal sealed record NgspiceSignal(IReadOnlyList<string> Vectors, IReadOnlyList<(ObjectId Part, string Kind)> Ammeters, IReadOnlyList<string> Digital)
{
    public NgspiceSignal(IReadOnlyList<string> vectors, IReadOnlyList<(ObjectId Part, string Kind)> ammeters)
        : this(vectors, ammeters, [])
    {
    }
}

/// <summary>
/// The signals of a circuit in ngspice's names. ngspice knows the current through sources and inductors only, so Melange puts a
/// source of 0 V, an ammeter, in front of the pins of other parts, and of an inductor with something in parallel to it. It is called <c>Vmelange_i_R1</c>; for a transistor there is one
/// per pin, such as <c>Vmelange_ic_Q1</c>, and for a block too, such as <c>Vmelange_ix_X1__out</c>. <see cref="Melange.Results.Ngspice.NgspiceRawReader"/> gives their currents the names LTspice uses.
/// </summary>
internal sealed partial class NgspiceSignals
{
    private readonly NetlistDocument _document;
    private readonly LogicNets _logic;
    private readonly Dictionary<ObjectId, NetlistElement> _elements;
    private readonly HashSet<string> _digital;

    public NgspiceSignals(NetlistDocument document, LogicNets logic)
    {
        _logic = logic;
        _document = document;
        _digital = new HashSet<string>(logic.Nets.Select(n => n.Path), StringComparer.OrdinalIgnoreCase);
        _elements = document.Elements.Concat(document.Subcircuits.SelectMany(s => s.Elements)).DistinctBy(e => e.Origin.Object).ToDictionary(e => e.Origin.Object);
    }

    /// <summary>The currents to measure at a part's nodes in the order its line has them; empty when ngspice knows them or has no way to.</summary>
    private static IReadOnlyList<string> AmmetersOf(string prefix) => prefix.ToUpperInvariant() switch
    {
        "R" or "C" or "D" or "B" or "I" or "F" or "G" or "S" or "W" => ["i"],
        "Q" => ["ic", "ib", "ie"],
        "M" => ["id", "ig", "is", "ib"],
        "J" or "Z" => ["id", "ig", "is"],
        _ => [],
    };

    /// <summary>
    /// The currents to measure at the nodes of a part, null where there is none. Those of a block are called by the pin: <c>ix__out</c>.
    /// There is no current into a digital net.
    /// </summary>
    public IEnumerable<string?> AmmetersOf(NetlistElement element) =>
        element.Definition.SpicePrefix.Equals("L", StringComparison.OrdinalIgnoreCase) && Parasitics.Of(element).HasParallel ? ["i"]
        : !IsBlock(element) ? AmmetersOf(element.Definition.SpicePrefix)
        : element.Definition.Pins.Length != element.Nodes.Length ? []
        : element.Definition.Pins.Select((p, i) => !_logic.IsDigital(element, i) && PinName().IsMatch(p.Name) && !element.Definition.Pins.Take(i).Any(o => o.Name.Equals(p.Name, StringComparison.OrdinalIgnoreCase)) ? BlockKind + p.Name : null);

    private const string BlockKind = "ix__";

    // Also a part with a Verilog-A model, whose pins are what its module calls them.
    private static bool IsBlock(NetlistElement element) => element.Definition.SpicePrefix.ToUpperInvariant() is "X" or "N";

    private static bool KnowsItsCurrent(string prefix) => prefix.ToUpperInvariant() is "V" or "L" or "E" or "H";

    public static string AmmeterName(string kind, string element) => "V" + Named(kind, element);

    /// <summary>The node between an ammeter and its part. In the brackets of a pin that is a net of a bus, a node would end up in the lists of digital devices.</summary>
    public static string AmmeterNode(string kind, string element) => Named(kind, element).Replace("[", "_", StringComparison.Ordinal).Replace("]", "_b", StringComparison.Ordinal);

    private static string Named(string kind, string element) => kind.StartsWith(BlockKind, StringComparison.Ordinal) ? $"melange_ix_{element}__{kind[BlockKind.Length..]}" : $"melange_{kind}_{element}";

    /// <summary>What to save for <c>V(a)</c>, <c>V(a,b)</c>, <c>D(clk)</c>, <c>I(R1)</c>, <c>Ic(Q1)</c>, <c>Ix(X1:out)</c> or one of these with a wildcard; null when it names nothing in the circuit.</summary>
    public NgspiceSignal? Find(string signal)
    {
        if (Signal().Match(signal.Trim()) is not { Success: true } match)
        {
            return null;
        }

        var kind = match.Groups[1].Value.ToLowerInvariant();
        var name = match.Groups[2].Value.Trim();
        var isWildcard = name.AsSpan().IndexOfAny('*', '?') >= 0;
        if (kind is "v" or "d")
        {
            var nodes = isWildcard
                ? Matching(name, kind == "d" ? _digital : _document.SourceMap.Nodes.Keys)
                : name.Split(',').Select(n => NetlistNames.FindNode(_document, n.Trim())).ToList();
            return nodes.Count == 0 || nodes.Contains(null) || (kind == "d" && !nodes.TrueForAll(n => _digital.Contains(n!)))
                ? null
                : new NgspiceSignal([.. nodes.Where(n => n != "0" && !_digital.Contains(n!)).Select(n => $"v({NodePath(n!)})")], [], [.. nodes.Where(n => _digital.Contains(n!)).Select(n => n!)]);
        }

        if (kind == "ix")
        {
            return FindPins(name);
        }

        var paths = isWildcard ? Matching(name, _document.SourceMap.Elements.Keys)
            : (NetlistNames.FindElement(_document, name)?.Name ?? NetlistNames.FindInBlock(_document, name)?.Element) is { } path ? [path]
            : [];
        var vectors = new List<string>();
        var ammeters = new List<(ObjectId, string)>();
        foreach (var found in paths.OfType<string>())
        {
            if (_document.SourceMap.ElementOf(found) is not { } info || !_elements.TryGetValue(info.Component, out var element))
            {
                continue;
            }

            if (AmmetersOf(element).Contains(kind))
            {
                var block = found[..(found.LastIndexOf(SourceMap.PathSeparator) + 1)];
                vectors.Add($"i({DevicePath(block + AmmeterName(kind, element.Name))})");
                ammeters.Add((info.Component, kind));
            }
            else if (kind == "i" && KnowsItsCurrent(element.Definition.SpicePrefix))
            {
                vectors.Add($"i({DevicePath(found)})");
            }
        }

        return vectors.Count == 0 ? null : new NgspiceSignal(vectors, ammeters);
    }

    /// <summary>The currents into the pins of blocks that <c>X1:out</c> or <c>X1:*</c> names.</summary>
    private NgspiceSignal? FindPins(string name)
    {
        var pins = _document.SourceMap.Elements.Keys
            .Select(path => (Path: path, Element: _elements.GetValueOrDefault(_document.SourceMap.ElementOf(path)!.Component)))
            .Where(e => e.Element is not null && IsBlock(e.Element))
            .SelectMany(e => AmmetersOf(e.Element!).OfType<string>().Select(kind => (e.Path, Element: e.Element!, Kind: kind)))
            .ToDictionary(p => $"{p.Path}{SourceMap.PathSeparator}{p.Kind[BlockKind.Length..]}", StringComparer.OrdinalIgnoreCase);
        var last = name.LastIndexOf(SourceMap.PathSeparator);
        var block = last < 0 ? null : NetlistNames.FindElement(_document, name[..last])?.Name ?? NetlistNames.FindInBlock(_document, name[..last])?.Element;
        var found = Matching(block is null ? name : block + name[last..], pins.Keys).OfType<string>().Select(k => pins[k]).ToList();
        return found.Count == 0 ? null : new NgspiceSignal(
            [.. found.Select(p => $"i({DevicePath(p.Path[..(p.Path.LastIndexOf(SourceMap.PathSeparator) + 1)] + AmmeterName(p.Kind, p.Element.Name))})")],
            [.. found.Select(p => (p.Element.Origin.Object, p.Kind))]);
    }

    /// <summary>The paths a name with <c>*</c> or <c>?</c> matches, which stay on their level, as in LTspice.</summary>
    private static List<string?> Matching(string name, IEnumerable<string> paths)
    {
        var pattern = new Regex(
            $@"\A{Regex.Escape(name).Replace(@"\*", "[^:]*", StringComparison.Ordinal).Replace(@"\?", "[^:]", StringComparison.Ordinal)}\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
        return [.. paths.Where(p => pattern.IsMatch(p)).Order(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary><c>X1:X2:out</c> as ngspice writes it: <c>x1.x2.out</c>.</summary>
    public static string NodePath(string path) => path.Replace(SourceMap.PathSeparator, '.').ToLowerInvariant();

    /// <summary><c>X1:X2:R1</c> as ngspice writes it: <c>r.x1.x2.r1</c>.</summary>
    private static string DevicePath(string path)
    {
        var last = path.LastIndexOf(SourceMap.PathSeparator) + 1;
        return NodePath(last == 0 ? path : $"{path[last]}.{path}");
    }

    [GeneratedRegex(@"\A(V|D|I[a-z]?)\(([^()]+)\)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Signal();

    /// <summary>What can be part of an element's name in ngspice, and of a signal's. It changes <c>~</c> and <c>|</c> in names.</summary>
    [GeneratedRegex(@"\A[^\s()=,.:;{}*?~!|'""$]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex PinName();
}
