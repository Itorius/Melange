using System.Collections.Immutable;
using Melange.Core;
using Melange.Schematic.Connectivity;

namespace Melange.Netlist;

/// <summary>A SPICE node and the schematic net it came from.</summary>
/// <param name="Node">The node name in the netlist.</param>
/// <param name="Net">The net's stable key.</param>
/// <param name="DisplayName">The name the user sees (the net's own name before it was made legal).</param>
public sealed record NodeInfo(string Node, NetKey Net, string DisplayName);

/// <summary>
/// Maps a netlist back to the schematic (docs/architecture/04-netlisting.md, "Source map"):
/// lines to the objects that produced them, element names to components, nodes to nets. Used
/// to put simulator errors on the right part and to name result vectors after the user's nets.
/// </summary>
public sealed class SourceMap
{
    private SourceMap(
        ImmutableDictionary<string, ObjectId> elements,
        ImmutableDictionary<string, NodeInfo> nodes,
        ImmutableArray<Origin?> lines)
    {
        Elements = elements;
        Nodes = nodes;
        Lines = lines;
    }

    public static SourceMap Empty { get; } = new(
        ImmutableDictionary.Create<string, ObjectId>(StringComparer.OrdinalIgnoreCase),
        ImmutableDictionary.Create<string, NodeInfo>(StringComparer.OrdinalIgnoreCase),
        []);

    /// <summary>SPICE element name (case-insensitive) to component.</summary>
    public ImmutableDictionary<string, ObjectId> Elements { get; }

    /// <summary>SPICE node name (case-insensitive) to net.</summary>
    public ImmutableDictionary<string, NodeInfo> Nodes { get; }

    /// <summary>For each netlist line (index 0 is line 1), what produced it, if anything.</summary>
    public ImmutableArray<Origin?> Lines { get; }

    public ObjectId? ComponentOf(string elementName) => Elements.TryGetValue(elementName, out var id) ? id : null;

    public NodeInfo? NodeOf(string node) => Nodes.GetValueOrDefault(node);

    /// <summary>What produced 1-based <paramref name="line"/>, if anything.</summary>
    public Origin? OriginOfLine(int line) => line >= 1 && line <= Lines.Length ? Lines[line - 1] : null;

    public SourceMap WithElement(string name, ObjectId component) => new(Elements.SetItem(name, component), Nodes, Lines);

    public SourceMap WithNode(NodeInfo node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return new(Elements, Nodes.SetItem(node.Node, node), Lines);
    }

    public SourceMap WithLines(IEnumerable<Origin?> lines) => new(Elements, Nodes, [.. lines]);
}
