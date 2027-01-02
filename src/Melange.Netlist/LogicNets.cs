using System.Collections.Immutable;
using Melange.Core;
using Melange.Library;

namespace Melange.Netlist;

/// <summary>
/// Which nets are digital, for a simulator that has them apart from voltages (ngspice). A net is digital when it has pins of logic parts
/// only; where something else is on it too, it is a voltage and each logic pin gets a converter. A net that goes through the port of a
/// block is digital only when it is so in every use of the block, since the block is written once. Ground and global nets never are.
/// The digital net <c>clk</c> is called <c>melange_d_clk</c> in the netlist, and <c>D(clk)</c> in results.
/// </summary>
public sealed class LogicNets
{
    private const string DigitalPrefix = Parasitics.Added + "d_";

    private readonly NetlistDocument _document;
    private readonly HashSet<string> _global;
    private readonly Dictionary<Node, Node> _parents = [];
    private readonly Dictionary<Node, Group> _digital = [];
    private readonly HashSet<Node> _withLogic = [];
    private readonly Dictionary<Node, List<NetlistElement>> _drivers = [];
    private readonly Dictionary<Node, List<NetlistElement>> _inputs = [];
    private readonly Dictionary<ObjectId, ObjectId?> _scopes = [];

    public LogicNets(NetlistDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        _document = document;
        _global = new HashSet<string>(document.GlobalNodes.Append("0"), StringComparer.OrdinalIgnoreCase);
        if (!Scopes().SelectMany(s => s.Elements).Any(e => LogicElements.IsLogic(e.Definition)))
        {
            return;
        }

        var analog = new HashSet<Node>();
        var logic = new HashSet<Node>();
        foreach (var (sheet, elements) in Scopes())
        {
            foreach (var element in elements)
            {
                _scopes[element.Origin.Object] = sheet;
                for (var pin = 0; pin < element.Nodes.Length; pin++)
                {
                    if (element.Nodes[pin] == PinDefinition.UnusedNode)
                    {
                        continue;
                    }

                    var node = new Node(sheet, element.Nodes[pin]);
                    if (_global.Contains(node.Name))
                    {
                        analog.Add(node);
                    }

                    if (element.BlockSheet is { } inside)
                    {
                        if (PortsOf(inside) is var ports && pin < ports.Length)
                        {
                            Join(node, new Node(inside, ports[pin]));
                        }
                    }
                    else if (LogicElements.IsDigital(element.Definition, pin))
                    {
                        logic.Add(node);
                        var parts = element.Definition.Pins[pin].IsOutput ? _drivers : _inputs;
                        (parts.TryGetValue(node, out var others) ? others : parts[node] = []).Add(element);
                    }
                    else
                    {
                        analog.Add(node);
                    }
                }
            }
        }

        var groups = _parents.Keys.Concat(logic).Concat(analog).Distinct().GroupBy(Root).ToList();
        _withLogic.UnionWith(groups.Where(g => g.Any(logic.Contains)).SelectMany(g => g));
        foreach (var nodes in groups.Where(g => g.Any(logic.Contains) && !g.Any(analog.Contains)))
        {
            var drivers = nodes.Where(_drivers.ContainsKey).SelectMany(n => _drivers[n]).ToList();
            var group = new Group([.. nodes], [.. drivers]);

            // A level that does not reach the threshold of an input has to be a voltage, or that input would switch here. One that
            // is an expression is only known to ngspice, and the results have to say which voltage the signal stands for.
            if (group.HighLevel is not null && !drivers.Any(d => nodes.SelectMany(n => _inputs.GetValueOrDefault(n) ?? []).Any(i => !LogicElements.Reaches(d, i))))
            {
                foreach (var node in nodes)
                {
                    _digital[node] = group;
                }
            }
        }
    }

    /// <summary>Outputs of two parts on one net, each pair once.</summary>
    public IEnumerable<(NetlistElement First, NetlistElement Second)> JoinedOutputs =>
        _drivers.Values.Where(d => d.Count > 1).Select(d => (d[0], d[1]));

    /// <summary>Whether a pin of a part or block is on a digital net.</summary>
    public bool IsDigital(NetlistElement element, int pin)
    {
        ArgumentNullException.ThrowIfNull(element);
        return _scopes.TryGetValue(element.Origin.Object, out var sheet) && IsDigital(sheet, element.Nodes[pin]);
    }

    /// <summary>The node that a pin of a part or block is written with: that of the digital net where it is on one.</summary>
    public string NameOf(NetlistElement element, int pin)
    {
        ArgumentNullException.ThrowIfNull(element);
        return IsDigital(element, pin) ? DigitalPrefix + element.Nodes[pin] : element.Nodes[pin];
    }

    /// <summary>The nodes of a block's <c>.subckt</c> line.</summary>
    public IEnumerable<string> PortNames(NetlistSubcircuit subcircuit)
    {
        ArgumentNullException.ThrowIfNull(subcircuit);
        return subcircuit.Ports.Select(p => IsDigital(subcircuit.Sheet, p) ? DigitalPrefix + p : p);
    }

    /// <summary>What ngspice needs for the digital nets of the top level or of a block: a low level where nothing drives one.</summary>
    public IEnumerable<string> NgspiceLines(ObjectId? sheet)
    {
        foreach (var node in _digital.Keys.Where(n => n.Sheet == sheet && !IsPort(n) && !IsDriven(n)).OrderBy(n => n.Name, StringComparer.OrdinalIgnoreCase))
        {
            var pull = $"{LogicElements.Added}p_{node.Name}";
            yield return $"A{pull} {DigitalPrefix}{node.Name} {pull}\n.model {pull} d_pulldown(load=0)";
        }
    }

    /// <summary>
    /// Every digital net with its path through the blocks (<c>X1:clk</c>) and the voltage of its high level. A net at the port of a
    /// block has its name outside.
    /// </summary>
    public IReadOnlyList<(string Path, double HighLevel)> Nets => _nets ??= [.. NetsIn(null, "")];

    private IReadOnlyList<(string Path, double HighLevel)>? _nets;

    /// <summary>
    /// The paths of every net with a pin of a logic part, also of those that are voltages because something else is on them too.
    /// Named as in <see cref="Nets"/>.
    /// </summary>
    public IEnumerable<string> PathsWithLogic => WithLogicIn(null, "");

    /// <summary>The node of a digital net by its path: <c>X1:melange_d_clk</c>.</summary>
    public static string NodeOf(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return path.Insert(path.LastIndexOf(SourceMap.PathSeparator) + 1, DigitalPrefix);
    }

    private IEnumerable<(string Path, double HighLevel)> NetsIn(ObjectId? sheet, string prefix) =>
        _digital.Count == 0 ? [] : _digital.Where(d => d.Key.Sheet == sheet && !IsPort(d.Key)).OrderBy(d => d.Key.Name, StringComparer.OrdinalIgnoreCase)
            .Select(d => (prefix + d.Key.Name, d.Value.HighLevel!.Value))
            .Concat(Scopes().First(s => s.Sheet == sheet).Elements.Where(e => e.BlockSheet is not null)
                .SelectMany(e => NetsIn(e.BlockSheet, prefix + e.Name + SourceMap.PathSeparator)));

    private IEnumerable<string> WithLogicIn(ObjectId? sheet, string prefix)
    {
        var elements = Scopes().First(s => s.Sheet == sheet).Elements;
        return elements.SelectMany(e => e.Nodes).Distinct(StringComparer.OrdinalIgnoreCase).Select(n => new Node(sheet, n)).Where(n => !IsPort(n) && _withLogic.Contains(n)).Select(n => prefix + n.Name)
            .Concat(elements.Where(e => e.BlockSheet is not null).SelectMany(e => WithLogicIn(e.BlockSheet, prefix + e.Name + SourceMap.PathSeparator)));
    }

    private IEnumerable<(ObjectId? Sheet, ImmutableArray<NetlistElement> Elements)> Scopes() =>
        _document.Subcircuits.Select(s => ((ObjectId?)s.Sheet, s.Elements)).Prepend((null, _document.Elements));

    private ImmutableArray<string> PortsOf(ObjectId sheet) => _document.Subcircuits.FirstOrDefault(s => s.Sheet == sheet)?.Ports ?? [];

    private bool IsDigital(ObjectId? sheet, string node) => _digital.ContainsKey(new Node(sheet, node));

    private bool IsPort(Node node) => node.Sheet is { } sheet && PortsOf(sheet).Contains(node.Name, StringComparer.OrdinalIgnoreCase);

    private bool IsDriven(Node node) =>
        _drivers.ContainsKey(node) ||
        Scopes().First(s => s.Sheet == node.Sheet).Elements.Where(e => e.BlockSheet is not null).Any(e =>
            PortsOf(e.BlockSheet!.Value).Where((_, i) => i < e.Nodes.Length && new Node(node.Sheet, e.Nodes[i]) == node).Any(p => IsDriven(new Node(e.BlockSheet, p))));

    private Node Root(Node node)
    {
        while (_parents.TryGetValue(node, out var parent) && parent != node)
        {
            node = parent;
        }

        return node;
    }

    private void Join(Node a, Node b)
    {
        _parents.TryAdd(a, a);
        _parents.TryAdd(b, b);
        _parents[Root(a)] = Root(b);
    }

    /// <summary>A node of the top level (no sheet) or of a block. Case does not matter in the names of nodes.</summary>
    private readonly record struct Node(ObjectId? Sheet, string Name)
    {
        public bool Equals(Node other) => Sheet == other.Sheet && string.Equals(Name, other.Name, StringComparison.OrdinalIgnoreCase);

        public override int GetHashCode() => HashCode.Combine(Sheet, StringComparer.OrdinalIgnoreCase.GetHashCode(Name));
    }

    /// <summary>The nodes that are one net, through the ports of blocks, and the outputs on it.</summary>
    private sealed record Group(ImmutableArray<Node> Nodes, ImmutableArray<NetlistElement> Drivers)
    {
        /// <summary>The supply of a part that drives the net, where that is a number. A net nothing drives is always low.</summary>
        public double? HighLevel { get; } = Drivers.IsEmpty ? 1 : Drivers.Select(LogicElements.HighLevelOf).FirstOrDefault(v => v is not null);
    }
}
