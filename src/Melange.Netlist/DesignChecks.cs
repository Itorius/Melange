using Melange.Analysis;
using Melange.Core;
using Melange.Core.Diagnostics;
using Melange.Library;
using Melange.Schematic;
using Melange.Schematic.Connectivity;
using Melange.Schematic.Hierarchy;

namespace Melange.Netlist;

/// <summary>What the live checks found, with the connectivity they were based on.</summary>
public sealed record CheckResult(IReadOnlyList<Diagnostic> Diagnostics, ConnectivityResult Connectivity)
{
    /// <summary>The net a wire, label, port or tap belongs to; null for a bus (<see cref="ConnectivityResult.BusOf"/>) and for anything else.</summary>
    public Net? NetOf(ObjectId id) => Connectivity.NetAt(id) is { } net && net.Objects.Contains(id) ? net : null;
}

/// <summary>
/// The schematic checks run on every change (the Problems pane): unconnected pins, no ground, duplicate
/// designators, missing required values, unknown parts, missing symbols, blocks (<see cref="BlockChecks"/>), couplings, values of
/// function blocks that do not go together, and parts the simulator cannot run. Each problem names the objects
/// it is about, so the pane can select them.
/// </summary>
public static class DesignChecks
{
    public const string UnconnectedPin = "check.unconnected-pin";
    public const string NoGround = "check.no-ground";
    public const string DuplicateDesignator = "check.duplicate-designator";
    public const string MissingValue = "check.missing-value";
    public const string MissingSymbol = "check.missing-symbol";

    /// <param name="document">The schematic.</param>
    /// <param name="catalog">Component definitions.</param>
    /// <param name="hasSymbol">Whether a part has a symbol to draw; null skips the missing-symbol check.</param>
    /// <param name="dialect">What the simulator that runs it takes; null to leave out what is particular to one.</param>
    public static CheckResult Run(SchematicDocument document, IComponentCatalog catalog, Func<string, bool>? hasSymbol = null, INetlistDialect? dialect = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(catalog);
        var blocks = BlockCatalog.For(catalog, document);
        catalog = blocks;
        var hierarchy = SheetHierarchy.Of(document);
        var missing = hierarchy.Missing.Select(c => c.Id).ToHashSet(); // the block checks say it better than "in no library"
        var connectivity = new NetExtractor(new CatalogPinResolver(catalog)).Extract(document);
        var diagnostics = new List<Diagnostic>(connectivity.Diagnostics.Where(d => !d.Objects.Any(missing.Contains)));
        diagnostics.AddRange(BlockChecks.Run(blocks));
        diagnostics.AddRange(CouplingChecks.Run(document, blocks));
        var components = document.Sheets.SelectMany(s => s.Components).ToList();

        // Unconnected pins: alone on their net, and not named by a label (a label is a deliberate test point).
        var misfits = connectivity.Diagnostics.Where(d => d.Code == NetExtractor.BusWidthCode).SelectMany(d => d.Objects).ToHashSet();
        foreach (var net in connectivity.Nets)
        {
            if (net.Pins.Length == 1 && net.NameSource == NetNameSource.Auto)
            {
                var pin = net.Pins[0];
                if (components.Find(c => c.Id == pin.Component) is { } component &&
                    catalog.Find(component.Definition.ToString())?.For(component.Properties) is { Kind: ComponentKind.Element } definition &&
                    pin.Index < definition.Pins.Length &&
                    !((definition.UnconnectedNode is not null || definition.Pins[pin.Index].IsOptional) && net.Objects.IsEmpty))
                {
                    // One line for a bus, and none when something on it does not fit, which is said already.
                    var bus = definition.LooseBus(pin.Index, i => connectivity.NetOf(component.Id, i) is { NameSource: NetNameSource.Auto, Pins.Length: 1 });
                    if (bus is { Place: > 0 } || (bus is not null && misfits.Contains(component.Id)))
                    {
                        continue;
                    }

                    diagnostics.Add(Diagnostic.Warning(UnconnectedPin, $"{component.Designator} pin {bus?.Name.ToString() ?? definition.Pins[pin.Index].Name} is not connected.").For(component.Id));
                }
            }
        }

        var elements = components.Where(c => catalog.Find(c.Definition.ToString()) is { Kind: ComponentKind.Element }).ToList();
        if (elements.Count > 0 && !connectivity.Nets.Any(n => n.IsGround && n.Pins.Length > 0))
        {
            diagnostics.Add(Diagnostic.Error(NoGround, "The circuit has no ground. Place a ground symbol (P) or name a net 0."));
        }

        foreach (var group in hierarchy.DesignatorScopes.SelectMany(s => s.GroupBy(c => c.Designator, StringComparer.OrdinalIgnoreCase)).Where(g => g.Count() > 1))
        {
            var sheets = document.Sheets.Where(s => group.Any(c => s.Objects.ContainsKey(c.Id))).Select(s => s.Name).ToList();
            diagnostics.Add(Diagnostic.Error(DuplicateDesignator, sheets.Count == 1
                ? $"{group.Count()} parts are named {group.Key}."
                : $"{group.Count()} parts are named {group.Key}, on the sheets {string.Join(" and ", sheets)}, which are simulated together. Rename one, or place its sheet as a block.")
                .For([.. group.Select(c => c.Id)]));
        }

        foreach (var component in components)
        {
            var reference = component.Definition.ToString();
            if (catalog.Find(reference)?.For(component.Properties) is { } definition)
            {
                foreach (var parameter in definition.Parameters.Where(p => p.Required && p.Default is null))
                {
                    if (!component.Properties.TryGetValue(parameter.Name, out var value) || string.IsNullOrWhiteSpace(value))
                    {
                        diagnostics.Add(Diagnostic.Error(MissingValue, $"{component.Designator} needs a {parameter.Name}.").For(component.Id));
                    }
                }

                diagnostics.AddRange(FunctionBlocks.Problems(definition, component.Designator, component.Properties, component.Id));
                diagnostics.AddRange(LogicElements.Problems(definition, component.Designator, component.Properties, component.Id));
            }

            if (hasSymbol is not null && component.Definition.SheetId is null && !hasSymbol(reference))
            {
                diagnostics.Add(Diagnostic.Warning(MissingSymbol, $"{component.Designator}: no symbol for {reference}; it is drawn as a box.").For(component.Id));
            }
        }

        if (dialect is { ChecksParts: true })
        {
            diagnostics.AddRange(dialect.CheckParts(new Elaborator(catalog).Elaborate(document, new SimulationProfile("check", new OperatingPoint()), "check", dialect).Document));
        }

        return new CheckResult(diagnostics, connectivity);
    }
}
