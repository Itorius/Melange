using System.Collections.Immutable;
using Melange.Analysis;
using Melange.Core.Diagnostics;
using Melange.Library;
using Melange.Schematic;
using Melange.Schematic.Connectivity;

namespace Melange.Netlist;

/// <summary>The IR and everything found on the way. Do not simulate when <see cref="HasErrors"/>.</summary>
public sealed record ElaborationResult(NetlistDocument Document, IReadOnlyList<Diagnostic> Diagnostics)
{
    public bool HasErrors => Diagnostics.Any(d => d.IsError);
}

/// <summary>
/// Turns a schematic snapshot and a simulation profile into the netlist IR
/// (docs/architecture/04-netlisting.md, "Pipeline"): checks basic electrical rules, resolves each
/// component to its definition, assigns legal unique node and element names, and records them in
/// the source map. A pure function of its inputs.
/// </summary>
public sealed class Elaborator(IComponentCatalog catalog)
{
    private readonly NetExtractor _nets = new(new CatalogPinResolver(catalog));

    public ElaborationResult Elaborate(SchematicDocument schematic, SimulationProfile profile, string title)
    {
        ArgumentNullException.ThrowIfNull(schematic);
        ArgumentNullException.ThrowIfNull(profile);

        var diagnostics = new DiagnosticCollector();
        diagnostics.AddRange(profile.Validate());

        var connectivity = _nets.Extract(schematic);
        diagnostics.AddRange(connectivity.Diagnostics.Where(d => d.Code != NetExtractor.UnknownComponentCode));

        var sourceMap = SourceMap.Empty;
        var nodeNames = AssignNodeNames(connectivity, diagnostics, ref sourceMap);

        var elements = ImmutableArray.CreateBuilder<NetlistElement>();
        var elementNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var components = schematic.Sheets
            .SelectMany(sheet => sheet.Components.Select(c => (Sheet: sheet, Component: c)))
            .OrderBy(x => x.Component.Designator, NaturalComparer.Instance)
            .ThenBy(x => x.Component.Id)
            .ToList();

        foreach (var group in components.GroupBy(x => x.Component.Designator, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
        {
            diagnostics.Add(Diagnostic.Error(NetlistCodes.DuplicateDesignator, $"The designator {group.Key} is used {group.Count()} times.")
                .For([.. group.Select(x => x.Component.Id)]));
        }

        var hasGround = false;
        foreach (var (sheet, component) in components)
        {
            var definition = catalog.Find(component.Definition.ToString());
            if (definition is null)
            {
                diagnostics.Add(Diagnostic.Error(NetlistCodes.UnknownComponent,
                    $"{component.Designator}: component '{component.Definition}' is not in any library.").For(component.Id));
                continue;
            }

            var nodes = ImmutableArray.CreateBuilder<string>(definition.Pins.Length);
            for (var pin = 0; pin < definition.Pins.Length; pin++)
            {
                var net = connectivity.NetOf(component.Id, pin);
                nodes.Add(net is null ? "?" : nodeNames[net.Key]);
                if (net is null)
                {
                    continue;
                }

                hasGround |= net.IsGround && definition.Kind == ComponentKind.Element;
                if (definition.Kind == ComponentKind.Element && net.Pins.Length == 1 && net.Objects.IsEmpty)
                {
                    diagnostics.Add(Diagnostic.Warning(NetlistCodes.UnconnectedPin,
                        $"Pin {definition.Pins[pin].Name} of {component.Designator} is not connected.").For(component.Id));
                }
            }

            if (definition.Kind == ComponentKind.Ground)
            {
                continue;
            }

            var name = SpiceNames.MakeUnique(
                definition.SpicePrefix + SpiceNames.Sanitize(definition.ElementName(component.Designator)[definition.SpicePrefix.Length..]),
                elementNames);

            // Check the values now, so problems surface before any dialect is chosen.
            var check = definition.Render(component.Id, name, nodes, component.Properties);
            diagnostics.AddRange(check.Diagnostics);

            elements.Add(new NetlistElement(name, definition, nodes.ToImmutable(), component.Properties, new Origin(component.Id, sheet.Id)));
            sourceMap = sourceMap.WithElement(name, component.Id);
        }

        if (elements.Count == 0)
        {
            diagnostics.Add(Diagnostic.Error(NetlistCodes.EmptyCircuit, "The schematic has no components to simulate."));
        }
        else if (!hasGround)
        {
            diagnostics.Add(Diagnostic.Error(NetlistCodes.NoGround, "The circuit has no ground (node 0). Add a ground symbol or a label named 0 or GND."));
        }

        var raw = schematic.Sheets
            .SelectMany(sheet => sheet.Directives.Select(d => new RawDirective(d.Text, new Origin(d.Id, sheet.Id))))
            .ToImmutableArray();

        var document = new NetlistDocument(title, profile)
        {
            Elements = elements.ToImmutable(),
            RawDirectives = raw,
            SourceMap = sourceMap,
        };
        return new ElaborationResult(document, diagnostics.ToList());
    }

    private static Dictionary<NetKey, string> AssignNodeNames(ConnectivityResult connectivity, DiagnosticCollector diagnostics, ref SourceMap sourceMap)
    {
        var names = new Dictionary<NetKey, string>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "0" };
        foreach (var net in connectivity.Nets)
        {
            string node;
            if (net.IsGround)
            {
                node = "0";
            }
            else
            {
                node = SpiceNames.MakeUnique(SpiceNames.Sanitize(net.Name), used);
                if (!string.Equals(node, net.Name, StringComparison.Ordinal) && net.NameSource != NetNameSource.Auto)
                {
                    diagnostics.Add(Diagnostic.Info(NetlistCodes.RenamedNode, $"Net {net.Name} is called {node} in the netlist.")
                        .For([.. net.Objects]));
                }
            }

            names[net.Key] = node;
            sourceMap = sourceMap.WithNode(new NodeInfo(node, net.Key, net.Name));
        }

        return names;
    }
}
