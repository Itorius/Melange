using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Melange.Core;
using Melange.Core.Units;
using Melange.Netlist;

namespace Melange.Simulators.LTspice;

/// <summary>
/// Writes tolerance runs in LTspice's syntax: the run number is stepped, a table per part gives its deviation in each run, and
/// the part's value is multiplied by it. A part in a block gets its deviation through a parameter of the
/// subcircuit, so that each use of the block has its own.
/// </summary>
internal sealed class LTspiceTolerances
{
    private const string Prefix = "melange_tol_";
    private const int LineWidth = 100;

    private readonly ToleranceRuns? _runs;
    private readonly Dictionary<ObjectId, NetlistSubcircuit> _subcircuits;

    /// <summary>The parameter with the deviation of each part of a scope, by its path from there (<c>X2:R1</c>).</summary>
    private readonly Dictionary<ObjectId, Dictionary<string, string>> _names = [];

    /// <summary>The key of the top level among the sheets of <see cref="_names"/>.</summary>
    private static readonly ObjectId Top = ObjectId.Empty;

    public LTspiceTolerances(NetlistDocument document)
    {
        _runs = document.Tolerance;
        _subcircuits = document.Subcircuits.ToDictionary(s => s.Sheet);
        Name(Top, _runs is null ? [] : document.Elements);
        foreach (var subcircuit in document.Subcircuits)
        {
            Name(subcircuit.Sheet, _runs is null ? [] : subcircuit.Elements);
        }
    }

    /// <summary>The <c>.step</c> line and the tables; none without tolerance runs.</summary>
    public IEnumerable<string> Lines()
    {
        if (_runs is null)
        {
            yield break;
        }

        yield return $".step param {ToleranceRuns.RunParameter} 0 {Text(_runs.Count - 1)} 1";
        foreach (var part in _runs.Parts)
        {
            var line = new StringBuilder($".param {_names[Top][part.Element]}={{table({ToleranceRuns.RunParameter}");
            var start = 0;
            for (var run = 0; run < part.Deviations.Length; run++)
            {
                if (line.Length - start > LineWidth)
                {
                    line.Append('\n');
                    start = line.Length;
                    line.Append("+ ");
                }

                line.Append(',').Append(Text(run)).Append(',').Append(part.Deviations[run].ToString("0.#######", CultureInfo.InvariantCulture));
            }

            yield return line.Append(")}").ToString();
        }
    }

    /// <summary>The parameters a subcircuit takes for the parts inside it; they do nothing unless a block sets them.</summary>
    public IEnumerable<string> ParametersOf(NetlistSubcircuit subcircuit) => _names[subcircuit.Sheet].Values.Select(n => n + "=0");

    /// <summary>The element with its value moved by its deviation.</summary>
    public NetlistElement Apply(NetlistElement element, ObjectId? sheet)
    {
        if (_runs is null || element.Tolerance is null || !_names[sheet ?? Top].TryGetValue(element.Name, out var name) || PartValue(element) is not { } value)
        {
            return element;
        }

        var properties = new Dictionary<string, string>(element.Properties, StringComparer.OrdinalIgnoreCase) { ["value"] = $"{{({value})*(1+{name})}}" };
        return element with { Properties = properties };
    }

    /// <summary>What a block's line adds to pass on the deviations of the parts inside; empty for other elements.</summary>
    public string PassedBy(NetlistElement element, ObjectId? sheet) =>
        element.BlockSheet is not { } inside || !_names.TryGetValue(inside, out var inner) ? ""
            : string.Concat(inner.Select(p => $" {p.Value}={{{_names[sheet ?? Top][element.Name + SourceMap.PathSeparator + p.Key]}}}"));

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

    private static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);
}
