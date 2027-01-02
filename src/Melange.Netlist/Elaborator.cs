using System.Collections.Immutable;
using Melange.Analysis;
using Melange.Core;
using Melange.Core.Diagnostics;
using Melange.Library;
using Melange.Schematic;
using Melange.Schematic.Connectivity;
using Melange.Schematic.Hierarchy;

namespace Melange.Netlist;

/// <summary>The IR and everything found on the way. Do not simulate when <see cref="HasErrors"/>.</summary>
public sealed record ElaborationResult(NetlistDocument Document, IReadOnlyList<Diagnostic> Diagnostics)
{
    public bool HasErrors => Diagnostics.Any(d => d.IsError);
}

/// <summary>
/// Turns a schematic snapshot and a simulation profile into the netlist IR
/// (docs/architecture/04-netlisting.md, "Pipeline"): checks basic electrical rules, resolves each
/// component to its definition, assigns legal unique node and element names, turns each sheet used as a
/// block into one subcircuit, and records everything in the source map. A pure function of its inputs
/// (the catalog included: nothing is cached).
/// </summary>
public sealed class Elaborator(IComponentCatalog catalog)
{
    /// <summary>Statements about the whole simulation. On a sheet used as a block they go to the top level.</summary>
    private static readonly HashSet<string> WholeCircuitCards = new(StringComparer.OrdinalIgnoreCase)
    {
        ".op", ".dc", ".ac", ".tran", ".noise", ".tf", ".sp", ".fra", ".step", ".temp", ".four", ".net", ".end", ".backanno",
        ".option", ".options", ".opt", ".save", ".probe", ".meas", ".measure", ".global", ".wave", ".savebias",
        ".plot", ".print", ".width", ".text",
    };

    /// <summary>Whether a directive is about the whole simulation, and so has the names of the top level on every sheet.</summary>
    public static bool IsWholeCircuit(string directive)
    {
        ArgumentNullException.ThrowIfNull(directive);
        return WholeCircuitCards.Contains(directive.TrimStart().Split([' ', '\t', '\r', '\n'], 2)[0]);
    }

    /// <param name="schematic">The schematic.</param>
    /// <param name="profile">The simulation profile.</param>
    /// <param name="title">The netlist's title.</param>
    /// <param name="dialect">Decides which net names can stay as they are; null keeps only those every simulator takes.</param>
    public ElaborationResult Elaborate(SchematicDocument schematic, SimulationProfile profile, string title, INetlistDialect? dialect = null)
    {
        ArgumentNullException.ThrowIfNull(schematic);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(title);
        return new Run(BlockCatalog.For(catalog, schematic), profile.Tolerance, dialect is null ? SpiceNames.IsPlain : dialect.IsNodeName).Elaborate(profile, title);
    }

    /// <summary>What a <c>.subckt</c> line lists for a pin, and the net the pin's port is on.</summary>
    private sealed record BlockPort(string Name, string Node, Net Net);

    /// <summary>The netlist of one scope: the top level, or one sheet used as a block.</summary>
    private sealed record Scope(ImmutableArray<NetlistElement> Elements, ImmutableArray<NetlistCoupling> Couplings, ImmutableArray<RawDirective> Directives);

    private sealed class Run(BlockCatalog catalog, ToleranceSettings? tolerance, Func<string, bool> isNodeName)
    {
        private readonly DiagnosticCollector _diagnostics = new();
        private readonly SchematicDocument _schematic = catalog.Document;
        private readonly SheetHierarchy _hierarchy = SheetHierarchy.Of(catalog.Document);
        private readonly ConnectivityResult _connectivity = new NetExtractor(new CatalogPinResolver(catalog)).Extract(catalog.Document);
        private readonly List<RawDirective> _wholeCircuit = [];
        private readonly HashSet<ObjectId> _broken = [];
        private Dictionary<NetKey, string> _nodeNames = [];
        private bool _hasGround;

        public ElaborationResult Elaborate(SimulationProfile profile, string title)
        {
            _diagnostics.AddRange(profile.Validate());
            _diagnostics.AddRange(_connectivity.Diagnostics.Where(d => d.Code != NetExtractor.UnknownComponentCode));
            _diagnostics.AddRange(BlockChecks.Run(catalog));
            _diagnostics.AddRange(CouplingChecks.Run(_schematic, catalog));
            _broken.UnionWith(_hierarchy.Missing.Concat(_hierarchy.Recursive).Select(c => c.Id));
            _nodeNames = AssignNodeNames();

            var top = Elaborate(_hierarchy.TopSheets, isBlock: false);

            // Each sheet used as a block, in the order it is first met.
            var subcircuits = new Dictionary<ObjectId, NetlistSubcircuit>();
            var order = new List<NetlistSubcircuit>();
            var ports = new Dictionary<ObjectId, ImmutableArray<BlockPort>>();
            var open = new Queue<ObjectId>(BlocksOf(top.Elements));
            while (open.TryDequeue(out var id))
            {
                if (subcircuits.ContainsKey(id))
                {
                    continue;
                }

                var sheet = _schematic.GetSheet(id);
                ports[id] = PortsOf(sheet);
                var scope = Elaborate([sheet], isBlock: true);
                var subcircuit = new NetlistSubcircuit(catalog.SubcircuitName(id), id, ports[id].IsEmpty ? ["port_none"] : [.. ports[id].Select(p => p.Node)], BlockParameters.Of(sheet))
                {
                    Elements = scope.Elements,
                    Couplings = scope.Couplings,
                    RawDirectives = scope.Directives,
                };
                subcircuits.Add(id, subcircuit);
                order.Add(subcircuit);
                foreach (var next in BlocksOf(scope.Elements))
                {
                    open.Enqueue(next);
                }
            }

            foreach (var element in top.Elements.Concat(order.SelectMany(s => s.Elements)))
            {
                if (element.BlockSheet is { } sheet)
                {
                    CheckPorts(element, ports[sheet]);
                }
            }

            if (top.Elements.IsEmpty)
            {
                if (_broken.Count == 0)
                {
                    _diagnostics.Add(Diagnostic.Error(NetlistCodes.EmptyCircuit, "The schematic has no components to simulate."));
                }
            }
            else if (!_hasGround)
            {
                _diagnostics.Add(Diagnostic.Error(NetlistCodes.NoGround, "The circuit has no ground (node 0). Add a ground symbol or a label named 0 or GND."));
            }

            var document = new NetlistDocument(title, profile)
            {
                Elements = top.Elements,
                Couplings = top.Couplings,
                Subcircuits = [.. order],
                GlobalNodes = order.Count == 0 ? [] : [.. _connectivity.Nets.Where(n => n.IsGlobal).Select(n => _nodeNames[n.Key]).Order(StringComparer.OrdinalIgnoreCase)],
                RawDirectives = [.. _schematic.Models.Select(m => new RawDirective(m.Text, new Origin(m.Id, default))), .. top.Directives, .. _wholeCircuit],
                SourceMap = Map(top.Elements, subcircuits, ports),
            };
            if (tolerance is not null && !document.Elements.IsEmpty)
            {
                document = document with { Tolerance = ToleranceRuns.Of(tolerance, document, _diagnostics) };
            }

            return new ElaborationResult(document, _diagnostics.ToList());
        }

        private static IEnumerable<ObjectId> BlocksOf(IEnumerable<NetlistElement> elements) =>
            elements.Where(e => e.BlockSheet is not null).Select(e => e.BlockSheet!.Value);

        private Scope Elaborate(ImmutableArray<Sheet> sheets, bool isBlock)
        {
            var elements = ImmutableArray.CreateBuilder<NetlistElement>();
            var elementNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var components = sheets
                .SelectMany(sheet => sheet.Components.Select(c => (Sheet: sheet, Component: c)))
                .OrderBy(x => x.Component.Designator, NaturalComparer.Instance)
                .ThenBy(x => x.Component.Id)
                .ToList();

            foreach (var group in components.GroupBy(x => x.Component.Designator, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            {
                _diagnostics.Add(Diagnostic.Error(NetlistCodes.DuplicateDesignator, $"The designator {group.Key} is used {group.Count()} times.")
                    .For([.. group.Select(x => x.Component.Id)]));
            }

            var atPort = isBlock ? sheets.SelectMany(s => s.Ports).Select(p => p.Id).ToHashSet() : [];
            foreach (var (sheet, component) in components.Where(c => !_broken.Contains(c.Component.Id)))
            {
                if (Element(sheet, component, atPort, elementNames) is { } element)
                {
                    elements.Add(element);
                }
            }

            return new Scope(elements.ToImmutable(), Couplings(sheets, elements, elementNames), Directives(sheets, isBlock));
        }

        /// <summary>The couplings whose inductors are all in the netlist. Why another is not has been reported.</summary>
        private static ImmutableArray<NetlistCoupling> Couplings(ImmutableArray<Sheet> sheets, IEnumerable<NetlistElement> elements, HashSet<string> names)
        {
            if (sheets.All(s => s.Couplings.IsEmpty))
            {
                return [];
            }

            var inductors = elements.Where(CouplingChecks.IsInductor).ToDictionary(e => e.Origin.Object, e => e.Name);
            return
            [
                .. sheets.SelectMany(s => s.Couplings.Select(c => (Sheet: s, Coupling: c)))
                    .Where(c => c.Coupling.Inductors.All(inductors.ContainsKey))
                    .OrderBy(c => c.Coupling.Name, NaturalComparer.Instance).ThenBy(c => c.Coupling.Id)
                    .Select(c => new NetlistCoupling(SpiceNames.MakeUnique(c.Coupling.Name, names), [.. c.Coupling.Inductors.Select(id => inductors[id])],
                        c.Coupling.SpiceCoefficient, new Origin(c.Coupling.Id, c.Sheet.Id))),
            ];
        }

        private NetlistElement? Element(Sheet sheet, ComponentInstance component, HashSet<ObjectId> atPort, HashSet<string> elementNames)
        {
            var definition = catalog.Find(component.Definition.ToString());
            if (definition is null)
            {
                _diagnostics.Add(Diagnostic.Error(NetlistCodes.UnknownComponent,
                    component.Definition.IsCode ? $"{component.Designator}: the project has no code block {component.Definition.Name}. Its source has to be in library/code, with a struct that derives from melange::Block."
                        : $"{component.Designator}: component '{component.Definition}' is not in any library.").For(component.Id));
                return null;
            }

            if (definition.For(component.Properties) is not { } own)
            {
                _diagnostics.Add(Diagnostic.Error(LibraryCodes.InvalidParameter,
                    $"{component.Designator}: '{component.Properties[ComponentDefinition.PrefixProperty]}' is not a SPICE prefix it can have.").For(component.Id));
                return null;
            }

            definition = own;
            var nodes = ImmutableArray.CreateBuilder<string>(definition.Pins.Length);
            var unresolved = false;
            for (var pin = 0; pin < definition.Pins.Length; pin++)
            {
                var net = _connectivity.NetOf(component.Id, pin);
                if (net is null)
                {
                    _diagnostics.Add(Diagnostic.Error(NetlistCodes.UnresolvedPin,
                        $"Pin {definition.Pins[pin].Name} of {component.Designator} is on no net.").For(component.Id));
                    unresolved = true;
                    continue;
                }

                var isOptional = definition.Pins[pin].IsOptional;
                if ((isOptional ? PinDefinition.UnusedNode : definition.UnconnectedNode) is { } unused && net.Pins.Length == 1 && net.Objects.IsEmpty)
                {
                    nodes.Add(unused);
                    continue;
                }

                nodes.Add(_nodeNames[net.Key]);
                _hasGround |= net.IsGround && definition.Kind == ComponentKind.Element;

                // A pin alone on its net is floating, whatever wires or labels hang off it. A port of a block leads outside, and
                // the named output of a function block or a logic part is there to be looked at.
                var isResult = (definition.Pins[pin].IsOutput || (FunctionBlocks.IsBlock(definition) && pin == definition.Pins.Length - 1)) && net.NameSource != NetNameSource.Auto;
                if (definition.Kind == ComponentKind.Element && !net.IsGround && net.Pins.Length == 1 && !isResult && !net.Objects.Any(atPort.Contains))
                {
                    var bus = definition.LooseBus(pin, i => _connectivity.NetOf(component.Id, i)?.Pins.Length == 1);
                    if (bus is { Place: > 0 })
                    {
                        continue; // one line for a bus
                    }

                    _diagnostics.Add(Diagnostic.Warning(NetlistCodes.UnconnectedPin,
                        $"Pin {bus?.Name.ToString() ?? definition.Pins[pin].Name} of {component.Designator} is not connected.").For(component.Id));
                }
            }

            if (definition.Kind != ComponentKind.Element || unresolved)
            {
                return null;
            }

            var wanted = definition.ElementName(component.Designator);
            var name = SpiceNames.MakeUnique(definition.SpicePrefix + SpiceNames.Sanitize(wanted[definition.SpicePrefix.Length..]), elementNames);
            if (!string.Equals(name, wanted, StringComparison.Ordinal))
            {
                _diagnostics.Add(Diagnostic.Info(NetlistCodes.RenamedElement, $"{component.Designator} is called {name} in the netlist.").For(component.Id));
            }

            // Check the values now, so problems surface before any dialect is chosen. Whether a
            // parameter is used depends on the dialect, so the writer reports that one.
            var check = definition.Render(component.Id, name, nodes, component.Properties);
            _diagnostics.AddRange(check.Diagnostics.Where(d => d.Code != LibraryCodes.UnusedParameter));
            _diagnostics.AddRange(FunctionBlocks.Problems(definition, component.Designator, component.Properties, component.Id));
            _diagnostics.AddRange(LogicElements.Problems(definition, component.Designator, component.Properties, component.Id));

            return new NetlistElement(name, component.Designator, definition, nodes.ToImmutable(), component.Properties, new Origin(component.Id, sheet.Id))
            {
                BlockSheet = component.Definition.SheetId,
                Tolerance = tolerance is null ? null : PartTolerance.Of(definition, component.Properties, component.Id, component.Designator, tolerance, _diagnostics),
            };
        }

        private ImmutableArray<RawDirective> Directives(ImmutableArray<Sheet> sheets, bool isBlock)
        {
            // Directives are copied as written, so a net name that had to change in the netlist will not match.
            var ids = sheets.Select(s => s.Id).ToHashSet();
            var renamed = _connectivity.Nets
                .Where(n => !n.IsGround && (n.Sheet is not { } sheet || ids.Contains(sheet)) && !string.Equals(_nodeNames[n.Key], n.Name, StringComparison.Ordinal))
                .ToList();

            var local = ImmutableArray.CreateBuilder<RawDirective>();
            foreach (var (sheet, parameter) in sheets.SelectMany(s => s.Parameters.Select(p => (s, p))))
            {
                // In a block, those that are numbers are on the .subckt line.
                if (!isBlock || parameter.Number is null)
                {
                    local.Add(new RawDirective(parameter.ToSpice(), new Origin(parameter.IdOn(sheet.Id), sheet.Id)));
                }
            }

            if (!isBlock)
            {
                foreach (var group in sheets.SelectMany(s => s.Parameters.Select(p => (Sheet: s, Parameter: p))).GroupBy(p => p.Parameter.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
                {
                    _diagnostics.Add(Diagnostic.Warning(NetlistCodes.DuplicateParameter,
                        $"The parameter {group.Key} is defined on {string.Join(" and ", group.Select(p => p.Sheet.Name))}, which simulate together. Keep one of them.").For([.. group.Select(p => p.Parameter.IdOn(p.Sheet.Id))]));
                }
            }

            foreach (var (sheet, directive) in sheets.SelectMany(s => s.Directives.Select(d => (s, d))))
            {
                foreach (var net in renamed.Where(n => directive.Text.Contains(n.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    var node = _nodeNames[net.Key];
                    _diagnostics.Add(Diagnostic.Warning(NetlistCodes.DirectiveUsesRenamedName,
                        $"A directive mentions {net.Name}, which is called {node} in the netlist; use {node} there.").For(directive.Id));
                }

                var origin = new Origin(directive.Id, sheet.Id);
                if (!isBlock)
                {
                    local.Add(new RawDirective(directive.Text, origin));
                }
                else if (IsWholeCircuit(directive.Text))
                {
                    _wholeCircuit.Add(new RawDirective(directive.Text, origin));
                }
                else if (BlockParameters.Split(directive.Text).Remaining is { Length: > 0 } text)
                {
                    local.Add(new RawDirective(text, origin)); // the parameters are on the .subckt line
                }
            }

            return local.ToImmutable();
        }

        /// <summary>
        /// The nodes of the <c>.subckt</c> line. A node can be listed once and cannot be ground or global there, so a port
        /// that is on such a net gets a node of its own, and <see cref="CheckPorts"/> makes sure nothing is lost.
        /// </summary>
        private ImmutableArray<BlockPort> PortsOf(Sheet sheet)
        {
            var ports = ImmutableArray.CreateBuilder<BlockPort>();
            var used = _connectivity.Nets
                .Where(n => n.Sheet is null || n.Sheet == sheet.Id)
                .Select(n => _nodeNames[n.Key])
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var listed = new HashSet<NetKey>();
            foreach (var pin in BlockPins.Of(sheet))
            {
                var port = sheet.Ports.First(p => string.Equals(p.Name, pin.Name, StringComparison.OrdinalIgnoreCase));
                var nets = BusName.TryParse(pin.Name, out var bus) && _connectivity.BusOf(port.Id) is { } inside
                    ? bus.Nets.Zip(inside.Nets)
                    : [(pin.Name, _connectivity.NetsOf(port.Id)[0])];
                foreach (var (name, net) in nets)
                {
                    var node = net.Sheet is not null && listed.Add(net.Key)
                        ? _nodeNames[net.Key]
                        : SpiceNames.MakeUnique("port_" + SpiceNames.Sanitize(name), used);
                    ports.Add(new BlockPort(name, node, net));
                }
            }

            return ports.ToImmutable();
        }

        /// <summary>
        /// Pins joined inside a block (to each other, to ground or to a global net) have to be joined outside too, because a
        /// subcircuit cannot do it.
        /// </summary>
        private void CheckPorts(NetlistElement block, ImmutableArray<BlockPort> ports)
        {
            for (var i = 0; i < ports.Length; i++)
            {
                var net = ports[i].Net;
                var first = ports.TakeWhile(p => p.Net.Key != net.Key).Count();
                var expected = net.Sheet is null ? _nodeNames[net.Key] : block.Nodes[first];
                if (string.Equals(block.Nodes[i], expected, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var other = net.IsGround ? "ground" : net.IsGlobal ? $"the global net {net.Name}" : $"pin {ports[first].Name}";
                _diagnostics.Add(Diagnostic.Error(NetlistCodes.PortsShorted,
                    $"Pin {ports[i].Name} of {block.Designator} is connected to {other} inside the block; connect them on this sheet too.").For(block.Origin.Object));
            }
        }

        private Dictionary<NetKey, string> AssignNodeNames()
        {
            var renamedBuses = new HashSet<(ObjectId?, string)>();
            var names = new Dictionary<NetKey, string>();
            var scopes = new Dictionary<ObjectId, HashSet<string>>();
            var global = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "0" };

            // Global names go first, since they are taken in every scope. Then names that are already
            // legal, so they never lose their name to a sanitized one.
            foreach (var net in _connectivity.Nets.OrderBy(n => n.Sheet is null ? 0 : 1).ThenBy(n => isNodeName(n.Name) ? 0 : 1))
            {
                if (net.IsGround)
                {
                    names[net.Key] = "0";
                    continue;
                }

                var used = global;
                if (net.Sheet is { } sheet)
                {
                    var scope = _hierarchy.IsBlock(sheet) ? sheet : ObjectId.Empty;
                    if (!scopes.TryGetValue(scope, out used))
                    {
                        scopes[scope] = used = new HashSet<string>(global, StringComparer.OrdinalIgnoreCase);
                    }
                }

                var node = SpiceNames.MakeUnique(isNodeName(net.Name) ? net.Name : SpiceNames.Sanitize(net.Name), used);
                if (!string.Equals(node, net.Name, StringComparison.Ordinal) && net.NameSource != NetNameSource.Auto)
                {
                    // One line for a bus.
                    if (!BusName.TryParseNet(net.Name, out var bus, out _))
                    {
                        _diagnostics.Add(Diagnostic.Info(NetlistCodes.RenamedNode, $"Net {net.Name} is called {node} in the netlist.")
                            .For([.. net.Objects]));
                    }
                    else if (renamedBuses.Add((net.Sheet, bus.ToUpperInvariant())))
                    {
                        _diagnostics.Add(Diagnostic.Info(NetlistCodes.RenamedNode, $"Net {net.Name} is called {node} in the netlist, and other nets of a bus {bus} likewise.")
                            .For([.. net.Objects]));
                    }
                }

                names[net.Key] = node;
            }

            return names;
        }

        /// <summary>The names of everything, with the contents of a sheet once for every block that uses it.</summary>
        private SourceMap Map(ImmutableArray<NetlistElement> top, Dictionary<ObjectId, NetlistSubcircuit> subcircuits, Dictionary<ObjectId, ImmutableArray<BlockPort>> ports)
        {
            var map = new SourceMap.Builder();
            foreach (var net in _connectivity.Nets.Where(n => n.Sheet is not { } sheet || !_hierarchy.IsBlock(sheet)))
            {
                map.Add(new NodeInfo(_nodeNames[net.Key], net.Key, net.Name, BlockPath.Root));
            }

            var netsOfSheet = _connectivity.Nets.Where(n => n.Sheet is not null).ToLookup(n => n.Sheet!.Value);
            Add(top, BlockPath.Root, "", "");
            return map.Build();

            void Add(ImmutableArray<NetlistElement> elements, BlockPath path, string prefix, string displayPrefix)
            {
                foreach (var element in elements)
                {
                    map.Add(new ElementInfo(prefix + element.Name, element.Origin.Object, displayPrefix + element.Designator, path));
                    if (element.BlockSheet is not { } sheet)
                    {
                        continue;
                    }

                    var inside = path.Enter(element.Origin.Object);
                    var inner = prefix + element.Name + SourceMap.PathSeparator;
                    var innerDisplay = displayPrefix + element.Designator + SourceMap.PathSeparator;
                    var outside = new HashSet<NetKey>();
                    for (var i = 0; i < ports[sheet].Length; i++)
                    {
                        if (ports[sheet][i].Net is { Sheet: not null } net &&
                            _connectivity.NetOf(element.Origin.Object, i) is { } connected &&
                            map.NodeOf(path, connected.Key) is { } node &&
                            outside.Add(net.Key))
                        {
                            map.Alias(inside, net.Key, node);
                        }
                    }

                    foreach (var net in netsOfSheet[sheet].Where(n => !outside.Contains(n.Key)))
                    {
                        map.Add(new NodeInfo(inner + _nodeNames[net.Key], net.Key, innerDisplay + net.Name, inside));
                    }

                    Add(subcircuits[sheet].Elements, inside, inner, innerDisplay);
                }
            }
        }
    }
}
