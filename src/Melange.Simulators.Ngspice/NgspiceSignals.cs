using System.Text.RegularExpressions;
using Melange.Core;
using Melange.Netlist;

namespace Melange.Simulators.Ngspice;

/// <summary>What ngspice has to save for a signal.</summary>
/// <param name="Vectors">The vectors, in ngspice's names.</param>
/// <param name="Ammeters">The ammeters behind them.</param>
internal sealed record NgspiceSignal(IReadOnlyList<string> Vectors, IReadOnlyList<(ObjectId Part, string Kind)> Ammeters);

/// <summary>
/// The signals of a circuit in ngspice's names. ngspice knows the current through sources and inductors only, so Melange puts a
/// source of 0 V, an ammeter, in front of the pins of other parts. It is called <c>Vmelange_i_R1</c>; for a transistor there is one
/// per pin, such as <c>Vmelange_ic_Q1</c>. <see cref="Melange.Results.Ngspice.NgspiceRawReader"/> gives their currents the names LTspice uses.
/// </summary>
internal sealed partial class NgspiceSignals
{
    private readonly NetlistDocument _document;
    private readonly Dictionary<ObjectId, NetlistElement> _elements;

    public NgspiceSignals(NetlistDocument document)
    {
        _document = document;
        _elements = document.Elements.Concat(document.Subcircuits.SelectMany(s => s.Elements)).DistinctBy(e => e.Origin.Object).ToDictionary(e => e.Origin.Object);
    }

    /// <summary>The currents to measure at a part's nodes in the order its line has them; empty when ngspice knows them or has no way to.</summary>
    public static IReadOnlyList<string> AmmetersOf(string prefix) => prefix.ToUpperInvariant() switch
    {
        "R" or "C" or "D" or "B" or "I" or "F" or "G" or "S" or "W" => ["i"],
        "Q" => ["ic", "ib", "ie"],
        "M" => ["id", "ig", "is", "ib"],
        "J" or "Z" => ["id", "ig", "is"],
        _ => [],
    };

    private static bool KnowsItsCurrent(string prefix) => prefix.ToUpperInvariant() is "V" or "L" or "E" or "H";

    public static string AmmeterName(string kind, string element) => $"Vmelange_{kind}_{element}";

    /// <summary>The node between an ammeter and its part.</summary>
    public static string AmmeterNode(string kind, string element) => $"melange_{kind}_{element}";

    /// <summary>What to save for <c>V(a)</c>, <c>V(a,b)</c>, <c>I(R1)</c>, <c>Ic(Q1)</c> or one of these with a wildcard; null when it names nothing in the circuit.</summary>
    public NgspiceSignal? Find(string signal)
    {
        if (Signal().Match(signal.Trim()) is not { Success: true } match)
        {
            return null;
        }

        var kind = match.Groups[1].Value.ToLowerInvariant();
        var name = match.Groups[2].Value.Trim();
        var isWildcard = name.AsSpan().IndexOfAny('*', '?') >= 0;
        if (kind == "v")
        {
            var nodes = isWildcard
                ? Matching(name, _document.SourceMap.Nodes.Keys)
                : name.Split(',').Select(n => NetlistNames.FindNode(_document, n.Trim())).ToList();
            return nodes.Count == 0 || nodes.Contains(null)
                ? null
                : new NgspiceSignal([.. nodes.Where(n => n != "0").Select(n => $"v({NodePath(n!)})")], []);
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

            if (AmmetersOf(element.Definition.SpicePrefix).Contains(kind))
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

    /// <summary>The paths a name with <c>*</c> or <c>?</c> matches, which stay on their level, as in LTspice.</summary>
    private static List<string?> Matching(string name, IEnumerable<string> paths)
    {
        var pattern = new Regex(
            $@"\A{Regex.Escape(name).Replace(@"\*", "[^:]*", StringComparison.Ordinal).Replace(@"\?", "[^:]", StringComparison.Ordinal)}\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
        return [.. paths.Where(p => pattern.IsMatch(p)).Order(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary><c>X1:X2:out</c> as ngspice writes it: <c>x1.x2.out</c>.</summary>
    private static string NodePath(string path) => path.Replace(SourceMap.PathSeparator, '.').ToLowerInvariant();

    /// <summary><c>X1:X2:R1</c> as ngspice writes it: <c>r.x1.x2.r1</c>.</summary>
    private static string DevicePath(string path)
    {
        var last = path.LastIndexOf(SourceMap.PathSeparator) + 1;
        return NodePath(last == 0 ? path : $"{path[last]}.{path}");
    }

    [GeneratedRegex(@"\A(V|I[a-z]?)\(([^()]+)\)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Signal();
}
