using System.Collections.Immutable;
using System.Globalization;
using Melange.Core;
using Melange.Library.CodeBlocks;

namespace Melange.Netlist;

/// <summary>A code block of a netlist, which a run has to build and have at hand.</summary>
/// <param name="Block">Its source.</param>
/// <param name="Part">The part.</param>
/// <param name="Designator">What the part is called on the sheet.</param>
/// <param name="FileName">What the netlist calls the built library, in the folder of the run.</param>
/// <param name="Values">The value of each parameter as a plain number: null for the one in the source, and <see cref="InNetlist"/> for one that is an expression.</param>
public sealed record CodeBlockUse(CodeBlock Block, ObjectId Part, string Designator, string FileName, ImmutableArray<string?> Values)
{
    /// <summary>Stands for a value that the netlist gives, as only the simulator knows it.</summary>
    public const string InNetlist = "*";
}

/// <summary>
/// The code blocks of a netlist for ngspice, which runs them with its model <c>d_cosim</c> (docs/architecture/04-netlisting.md, "Code blocks").
/// Each has a library of its own, so that two blocks share nothing, and a number: ngspice calls the blocks in the order of these, and no two may
/// have the same. Inside a subcircuit the number depends on which use of it this is, so that is a parameter of the subcircuit.
/// </summary>
public sealed class CodeBlockUses
{
    /// <summary>Starts the names of the models and libraries of code blocks.</summary>
    public const string ModelPrefix = Parasitics.Added + "code_";

    private const string BaseParameter = Parasitics.Added + "code";

    private readonly Dictionary<ObjectId, int> _places = [];
    private readonly Dictionary<ObjectId, int> _counts = [];
    private readonly Dictionary<ObjectId, CodeBlockUse> _uses = [];
    private readonly HashSet<ObjectId> _inside = [];

    public CodeBlockUses(NetlistDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!document.Elements.Concat(document.Subcircuits.SelectMany(s => s.Elements)).Any(e => e.Definition.Code is not null))
        {
            return;
        }

        var sheets = document.Subcircuits.ToDictionary(s => s.Sheet);
        Place(document.Elements);
        _inside.UnionWith(document.Subcircuits.SelectMany(s => s.Elements).Select(e => e.Origin.Object));

        int Place(ImmutableArray<NetlistElement> elements)
        {
            var count = 0;
            foreach (var element in elements)
            {
                _places[element.Origin.Object] = count;
                if (element.BlockSheet is { } sheet && sheets.TryGetValue(sheet, out var subcircuit))
                {
                    if (!_counts.TryGetValue(sheet, out var inside))
                    {
                        _counts[sheet] = inside = Place(subcircuit.Elements);
                    }

                    count += inside;
                }
                else if (element.Definition.Code is { } block)
                {
                    count++;
                    _uses[element.Origin.Object] = new(block, element.Origin.Object, element.Designator,
                        $"{ModelPrefix}{(_uses.Count + 1).ToString(CultureInfo.InvariantCulture)}.so", [.. block.RunParameters.Select(p => ValueOf(element, p.Name, out _))]);
                }
            }

            return count;
        }
    }

    public IReadOnlyCollection<CodeBlockUse> All => _uses.Values;

    /// <summary>Whether a netlist has a block with a value that only ngspice knows, which not every version can pass on.</summary>
    public static bool HasArguments(string netlist)
    {
        ArgumentNullException.ThrowIfNull(netlist);
        return netlist.Contains(ArgumentsParameter, StringComparison.Ordinal) && netlist.Contains(".model " + ModelPrefix, StringComparison.OrdinalIgnoreCase);
    }

    private const string ArgumentsParameter = " sim_args=[";

    /// <summary>The model of a block. Its library has an ending that ngspice 42 does not add by itself, and is the same on every system.</summary>
    internal string ModelOf(NetlistElement element, string delay)
    {
        var block = element.Definition.Code!;
        var arguments = block.RunParameters.Select(p => ValueOf(element, p.Name, out var expression) == CodeBlockUse.InNetlist ? expression : null).OfType<string>().ToList();
        return $"d_cosim(simulation=\"./{_uses[element.Origin.Object].FileName}\" delay={delay} irreversible={NumberOf(element, 1)}"
            + (arguments.Count == 0 ? "" : $"{ArgumentsParameter}{string.Join(' ', arguments.Select(a => $"\"{a}\""))}]") + ")";
    }

    /// <summary>The parameter a subcircuit needs, with its default; null for one without code blocks.</summary>
    public string? ParameterOf(NetlistSubcircuit subcircuit)
    {
        ArgumentNullException.ThrowIfNull(subcircuit);
        return _counts.GetValueOrDefault(subcircuit.Sheet) > 0 ? $"{BaseParameter}=0" : null;
    }

    /// <summary>What goes at the end of the line that uses a subcircuit with code blocks; empty for other parts.</summary>
    public string PassedBy(NetlistElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return element.BlockSheet is { } sheet && _counts.GetValueOrDefault(sheet) > 0 ? $" {BaseParameter}={NumberOf(element, 0)}" : "";
    }

    private string NumberOf(NetlistElement element, int first)
    {
        var place = (_places[element.Origin.Object] + first).ToString(CultureInfo.InvariantCulture);
        return _inside.Contains(element.Origin.Object) ? $"{{{BaseParameter}+{place}}}" : place;
    }

    private static string? ValueOf(NetlistElement element, string parameter, out string? expression)
    {
        expression = null;
        if (element.Definition.ValueOf(parameter, element.Properties) is not { Length: > 0 } value)
        {
            return null;
        }

        var term = Term.Parse(element.Definition.SpiceText(parameter, value));
        if (term.Number is { } number)
        {
            return number.ToString("R", CultureInfo.InvariantCulture);
        }

        expression = term.Spice;
        return CodeBlockUse.InNetlist;
    }
}
