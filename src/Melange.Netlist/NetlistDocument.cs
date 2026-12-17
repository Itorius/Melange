using System.Collections.Immutable;
using Melange.Analysis;
using Melange.Core;
using Melange.Library;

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
    Origin Origin);

/// <summary>Text copied into the netlist as written (a directive placed on a sheet).</summary>
/// <param name="Text">One or more lines.</param>
/// <param name="Origin">The directive.</param>
public sealed record RawDirective(string Text, Origin Origin);

/// <summary>
/// The simulator-neutral netlist (docs/architecture/04-netlisting.md, "Netlist IR"). Dialect
/// writers print it. Subcircuits, models, includes, sweeps and measurements join it with the
/// features that need them.
/// </summary>
public sealed record NetlistDocument(string Title, SimulationProfile Profile)
{
    public ImmutableArray<NetlistElement> Elements { get; init; } = [];

    public ImmutableArray<RawDirective> RawDirectives { get; init; } = [];

    /// <summary>Element names and node names mapped back to the schematic; writers add line numbers.</summary>
    public SourceMap SourceMap { get; init; } = SourceMap.Empty;
}
