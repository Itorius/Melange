using System.Collections.Immutable;
using Melange.Core;
using Melange.Core.Units;

namespace Melange.Netlist;

/// <summary>
/// Puts tolerance runs into a netlist: a parameter per part has its deviation in the present run, and the part's value is
/// multiplied by it. A part in a block gets its deviation through a parameter of the subcircuit, so that each use of the
/// block has its own. How the parameters get their values in each run is up to the dialect.
/// </summary>
public sealed class ToleranceParameters
{
    private const string Prefix = "melange_tol_";

    private readonly ToleranceRuns? _runs;
    private readonly Dictionary<ObjectId, NetlistSubcircuit> _subcircuits;

    /// <summary>The parameter with the deviation of each part of a scope, by its path from there (<c>X2:R1</c>).</summary>
    private readonly Dictionary<ObjectId, Dictionary<string, string>> _names = [];

    /// <summary>The key of the top level among the sheets of <see cref="_names"/>.</summary>
    private static readonly ObjectId Top = ObjectId.Empty;

    public ToleranceParameters(NetlistDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        _runs = document.Tolerance;
        _subcircuits = document.Subcircuits.ToDictionary(s => s.Sheet);
        Name(Top, _runs is null ? [] : document.Elements);
        foreach (var subcircuit in document.Subcircuits)
        {
            Name(subcircuit.Sheet, _runs is null ? [] : subcircuit.Elements);
        }
    }

    /// <summary>The parameters of the top level and their value in each run; none without tolerance runs.</summary>
    public IEnumerable<(string Name, ImmutableArray<double> Deviations)> Values =>
        _runs is null ? [] : _runs.Parts.Select(p => (_names[Top][p.Element], p.Deviations));

    /// <summary>The parameters a subcircuit takes for the parts inside it; they do nothing unless a block sets them.</summary>
    public IEnumerable<string> ParametersOf(NetlistSubcircuit subcircuit)
    {
        ArgumentNullException.ThrowIfNull(subcircuit);
        return _names[subcircuit.Sheet].Values.Select(n => n + "=0");
    }

    /// <summary>The element with its value moved by its deviation.</summary>
    /// <param name="element">The element.</param>
    /// <param name="sheet">The block's sheet it is on; null for the top level.</param>
    public NetlistElement Apply(NetlistElement element, ObjectId? sheet)
    {
        ArgumentNullException.ThrowIfNull(element);
        if (_runs is null || element.Tolerance is null || !_names[sheet ?? Top].TryGetValue(element.Name, out var name) || PartValue(element) is not { } value)
        {
            return element;
        }

        var properties = new Dictionary<string, string>(element.Properties, StringComparer.OrdinalIgnoreCase) { ["value"] = $"{{({value})*(1+{name})}}" };
        return element with { Properties = properties };
    }

    /// <summary>What a block's line adds to pass on the deviations of the parts inside; empty for other elements.</summary>
    /// <param name="element">The element.</param>
    /// <param name="sheet">The block's sheet it is on; null for the top level.</param>
    public string PassedBy(NetlistElement element, ObjectId? sheet)
    {
        ArgumentNullException.ThrowIfNull(element);
        return element.BlockSheet is not { } inside || !_names.TryGetValue(inside, out var inner) ? ""
            : string.Concat(inner.Select(p => $" {p.Value}={{{_names[sheet ?? Top][element.Name + SourceMap.PathSeparator + p.Key]}}}"));
    }

    private static string? PartValue(NetlistElement element)
    {
        var text = element.Properties.TryGetValue("value", out var given) && !string.IsNullOrWhiteSpace(given) ? given : element.Definition.FindParameter("value")?.Default;
        return !EngineeringNotation.TryParse(text, out var value, out _) ? null : value.Expression is { } expression ? expression[1..^1] : value.ToSpiceString();
    }

    private void Name(ObjectId scope, ImmutableArray<NetlistElement> elements)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        _names[scope] = Paths(elements).ToDictionary(p => p, p => SpiceNames.MakeUnique(Prefix + SpiceNames.Sanitize(p), used), StringComparer.OrdinalIgnoreCase);
    }

    private IEnumerable<string> Paths(ImmutableArray<NetlistElement> elements) => elements.SelectMany(e =>
        e.BlockSheet is { } sheet && _subcircuits.TryGetValue(sheet, out var inside) ? Paths(inside.Elements).Select(p => e.Name + SourceMap.PathSeparator + p)
        : e.Tolerance is not null ? [e.Name]
        : []);
}
