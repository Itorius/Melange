using System.Collections.Immutable;
using Melange.Analysis;
using Melange.Core;
using Melange.Library;
using Melange.Schematic.Hierarchy;

namespace Melange.Netlist;

/// <summary>What produced a netlist statement: an object on a sheet.</summary>
public readonly record struct Origin(ObjectId Object, ObjectId Sheet);

/// <summary>
/// A circuit element in the IR. It keeps its definition, nodes and values rather than text,
/// so each dialect writer renders it with that dialect's template.
/// </summary>
/// <param name="Name">The SPICE element name, already made legal and unique (<c>R1</c>).</param>
/// <param name="Designator">The designator the user gave the component.</param>
/// <param name="Definition">The component definition.</param>
/// <param name="Nodes">SPICE node names in the definition's pin order.</param>
/// <param name="Properties">Parameter values as entered on the instance.</param>
/// <param name="Origin">The component instance.</param>
public sealed record NetlistElement(
    string Name,
    string Designator,
    ComponentDefinition Definition,
    ImmutableArray<string> Nodes,
    IReadOnlyDictionary<string, string> Properties,
    Origin Origin)
{
    /// <summary>For a block, the sheet it stands for.</summary>
    public ObjectId? BlockSheet { get; init; }

    /// <summary>In tolerance runs, how much the value may be off, as a fraction; null for an exact part.</summary>
    public double? Tolerance { get; init; }
}

/// <summary>Mutual inductance between inductors of the same level.</summary>
/// <param name="Name">The SPICE name, already made unique (<c>K1</c>).</param>
/// <param name="Inductors">The SPICE names of the inductors, every two of which are coupled.</param>
/// <param name="Coefficient">The coefficient as simulators read it.</param>
/// <param name="Origin">The coupling.</param>
public sealed record NetlistCoupling(string Name, ImmutableArray<string> Inductors, string Coefficient, Origin Origin)
{
    /// <summary>One line for all of them, as LTspice takes it.</summary>
    public string ToSpice() => $"{Name} {string.Join(' ', Inductors)} {Coefficient}";

    /// <summary>A line for every two of them, for a simulator that couples only two at a time.</summary>
    public IEnumerable<string> ToSpicePairs()
    {
        if (Inductors.Length == 2)
        {
            yield return ToSpice();
            yield break;
        }

        for (var i = 0; i < Inductors.Length; i++)
        {
            for (var j = i + 1; j < Inductors.Length; j++)
            {
                yield return $"{Name}_{i + 1}_{j + 1} {Inductors[i]} {Inductors[j]} {Coefficient}";
            }
        }
    }
}

/// <summary>Text copied into the netlist as written: a directive placed on a sheet, a sheet's parameter or a model of the project.</summary>
/// <param name="Text">One or more lines.</param>
/// <param name="Origin">The directive, or the id that stands for the parameter or model.</param>
public sealed record RawDirective(string Text, Origin Origin);

/// <summary>
/// A sheet used as a block. Every block of the sheet is an <c>X</c> element that refers to it, however often it is used.
/// </summary>
/// <param name="Name">The <c>.subckt</c> name, already made legal and unique.</param>
/// <param name="Sheet">The sheet.</param>
/// <param name="Ports">The node inside the block each pin connects to, in the order of the block's pins. A sheet without ports has one
/// unused node, because a subcircuit needs one.</param>
/// <param name="Parameters">The parameters each block can set, with the sheet's own values.</param>
public sealed record NetlistSubcircuit(string Name, ObjectId Sheet, ImmutableArray<string> Ports, ImmutableArray<BlockParameter> Parameters)
{
    public ImmutableArray<NetlistElement> Elements { get; init; } = [];

    public ImmutableArray<NetlistCoupling> Couplings { get; init; } = [];

    /// <summary>The sheet's directives that apply inside the block only, such as <c>.model</c>.</summary>
    public ImmutableArray<RawDirective> RawDirectives { get; init; } = [];
}

/// <summary>
/// The simulator-neutral netlist (docs/architecture/04-netlisting.md, "Netlist IR"). Dialect
/// writers print it. Models, includes, sweeps and measurements join it with the
/// features that need them.
/// </summary>
public sealed record NetlistDocument(string Title, SimulationProfile Profile)
{
    public ImmutableArray<NetlistElement> Elements { get; init; } = [];

    public ImmutableArray<NetlistCoupling> Couplings { get; init; } = [];

    /// <summary>The sheets used as blocks, each once, in the order they are first used.</summary>
    public ImmutableArray<NetlistSubcircuit> Subcircuits { get; init; } = [];

    /// <summary>Nodes with the same meaning at the top level and inside every block, besides node 0.</summary>
    public ImmutableArray<string> GlobalNodes { get; init; } = [];

    public ImmutableArray<RawDirective> RawDirectives { get; init; } = [];

    /// <summary>The values of the parts in each tolerance run; null when the profile has none.</summary>
    public ToleranceRuns? Tolerance { get; init; }

    /// <summary>Element names and node names mapped back to the schematic; writers add line numbers.</summary>
    public SourceMap SourceMap { get; init; } = SourceMap.Empty;
}
