using System.Collections.Immutable;
using Melange.Core;
using Melange.Schematic.Connectivity;
using Melange.Schematic.Hierarchy;

namespace Melange.Netlist;

/// <summary>A SPICE node and the schematic net it came from.</summary>
/// <param name="Node">The node's path in the netlist: its name, after the names of the blocks it is in (<c>X1:out</c>).</param>
/// <param name="Net">The net's stable key.</param>
/// <param name="DisplayName">The name the user sees: the same path with the user's own names.</param>
/// <param name="Path">The blocks the net is in.</param>
public sealed record NodeInfo(string Node, NetKey Net, string DisplayName, BlockPath Path);

/// <summary>A SPICE element and the component it came from.</summary>
/// <param name="Element">The element's path in the netlist: its name, after the names of the blocks it is in (<c>X1:R1</c>).</param>
/// <param name="Component">The component.</param>
/// <param name="DisplayName">The name the user sees: the same path with the user's own designators.</param>
/// <param name="Path">The blocks the component is in.</param>
public sealed record ElementInfo(string Element, ObjectId Component, string DisplayName, BlockPath Path);

/// <summary>
/// Maps a netlist back to the schematic (docs/architecture/04-netlisting.md, "Source map"):
/// lines to the objects that produced them, element names to components, nodes to nets. Used
/// to put simulator errors on the right part and to name result vectors after the user's nets.
/// Inside blocks, names are paths with a <see cref="PathSeparator"/>, and a sheet used twice has its
/// elements and nodes once per use. How a simulator writes such a path is the dialect's business.
/// </summary>
public sealed class SourceMap
{
    /// <summary>Separates the block names and the last name of a path; it cannot occur in a netlist name.</summary>
    public const char PathSeparator = ':';

    private readonly ImmutableDictionary<(BlockPath Path, NetKey Net), NodeInfo> _byNet;
    private readonly ImmutableDictionary<(BlockPath Path, ObjectId Component), ElementInfo> _byComponent;

    private SourceMap(
        ImmutableDictionary<string, ElementInfo> elements,
        ImmutableDictionary<string, NodeInfo> nodes,
        ImmutableDictionary<(BlockPath Path, NetKey Net), NodeInfo> byNet,
        ImmutableDictionary<(BlockPath Path, ObjectId Component), ElementInfo> byComponent,
        ImmutableArray<Origin?> lines)
    {
        Elements = elements;
        Nodes = nodes;
        _byNet = byNet;
        _byComponent = byComponent;
        Lines = lines;
    }

    public static SourceMap Empty { get; } = new Builder().Build();

    /// <summary>SPICE element path (case-insensitive) to component.</summary>
    public ImmutableDictionary<string, ElementInfo> Elements { get; }

    /// <summary>SPICE node path (case-insensitive) to net.</summary>
    public ImmutableDictionary<string, NodeInfo> Nodes { get; }

    /// <summary>For each netlist line (index 0 is line 1), what produced it, if anything.</summary>
    public ImmutableArray<Origin?> Lines { get; }

    public ObjectId? ComponentOf(string element) => ElementOf(element)?.Component;

    public ElementInfo? ElementOf(string element) => Elements.GetValueOrDefault(element);

    public NodeInfo? NodeOf(string node) => Nodes.GetValueOrDefault(node);

    /// <summary>The element of a component seen through the blocks of <paramref name="path"/>.</summary>
    public ElementInfo? ElementOf(BlockPath path, ObjectId component) => _byComponent.GetValueOrDefault((path, component));

    /// <summary>
    /// The node of a net seen through the blocks of <paramref name="path"/>. For a net at a port that is the node
    /// outside the block, because the simulator has no other one.
    /// </summary>
    public NodeInfo? NodeOf(BlockPath path, NetKey net) =>
        _byNet.GetValueOrDefault((path, net)) ?? _byNet.GetValueOrDefault((BlockPath.Root, net));

    /// <summary>What produced 1-based <paramref name="line"/>, if anything.</summary>
    public Origin? OriginOfLine(int line) => line >= 1 && line <= Lines.Length ? Lines[line - 1] : null;

    public SourceMap WithLines(IEnumerable<Origin?> lines) => new(Elements, Nodes, _byNet, _byComponent, [.. lines]);

    /// <summary>
    /// The map with other names for the user to see, by the ones they saw: the nets and parts were renamed after the run. A
    /// name another one has already is left alone, because these results still have both.
    /// </summary>
    public SourceMap WithNames(IReadOnlyDictionary<string, string> nets, IReadOnlyDictionary<string, string> parts)
    {
        ArgumentNullException.ThrowIfNull(nets);
        ArgumentNullException.ThrowIfNull(parts);
        var taken = Nodes.Values.Select(n => n.DisplayName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var renamed = Nodes.Values
            .Where(n => nets.TryGetValue(n.DisplayName, out var name) && !taken.Contains(name))
            .ToDictionary(n => n, n => n with { DisplayName = nets[n.DisplayName] });
        var takenParts = Elements.Values.Select(e => e.DisplayName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var renamedParts = Elements.Values
            .Where(e => parts.TryGetValue(e.DisplayName, out var name) && !takenParts.Contains(name))
            .ToDictionary(e => e, e => e with { DisplayName = parts[e.DisplayName] });
        return renamed.Count + renamedParts.Count == 0 ? this : new SourceMap(
            Elements.SetItems(Elements.Where(e => renamedParts.ContainsKey(e.Value)).Select(e => KeyValuePair.Create(e.Key, renamedParts[e.Value]))),
            Nodes.SetItems(Nodes.Where(n => renamed.ContainsKey(n.Value)).Select(n => KeyValuePair.Create(n.Key, renamed[n.Value]))),
            _byNet.SetItems(_byNet.Where(n => renamed.ContainsKey(n.Value)).Select(n => KeyValuePair.Create(n.Key, renamed[n.Value]))),
            _byComponent.SetItems(_byComponent.Where(e => renamedParts.ContainsKey(e.Value)).Select(e => KeyValuePair.Create(e.Key, renamedParts[e.Value]))),
            Lines);
    }

    /// <summary>Collects the elements and nodes of a netlist.</summary>
    internal sealed class Builder
    {
        private readonly ImmutableDictionary<string, ElementInfo>.Builder _elements = ImmutableDictionary.CreateBuilder<string, ElementInfo>(StringComparer.OrdinalIgnoreCase);
        private readonly ImmutableDictionary<string, NodeInfo>.Builder _nodes = ImmutableDictionary.CreateBuilder<string, NodeInfo>(StringComparer.OrdinalIgnoreCase);
        private readonly ImmutableDictionary<(BlockPath, NetKey), NodeInfo>.Builder _byNet = ImmutableDictionary.CreateBuilder<(BlockPath, NetKey), NodeInfo>();
        private readonly ImmutableDictionary<(BlockPath, ObjectId), ElementInfo>.Builder _byComponent = ImmutableDictionary.CreateBuilder<(BlockPath, ObjectId), ElementInfo>();

        public void Add(ElementInfo element)
        {
            _elements[element.Element] = element;
            _byComponent[(element.Path, element.Component)] = element;
        }

        public void Add(NodeInfo node)
        {
            _nodes[node.Node] = node;
            _byNet[(node.Path, node.Net)] = node;
        }

        /// <summary>Makes a net inside a block another name of <paramref name="outside"/>, the node its port connects to.</summary>
        public void Alias(BlockPath path, NetKey net, NodeInfo outside) => _byNet[(path, net)] = outside;

        public NodeInfo? NodeOf(BlockPath path, NetKey net) =>
            _byNet.TryGetValue((path, net), out var node) || _byNet.TryGetValue((BlockPath.Root, net), out node) ? node : null;

        public SourceMap Build() => new(_elements.ToImmutable(), _nodes.ToImmutable(), _byNet.ToImmutable(), _byComponent.ToImmutable(), []);
    }
}
