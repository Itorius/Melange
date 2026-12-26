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
    /// <summary>The net a wire, label or port belongs to, or null.</summary>
    public Net? NetOf(ObjectId id) => Connectivity.Nets.FirstOrDefault(n => n.Objects.Contains(id));
}

/// <summary>
/// The schematic checks run on every change (the Problems pane): unconnected pins, no ground, duplicate
/// designators, missing required values, unknown parts, missing symbols and blocks (<see cref="BlockChecks"/>). Each problem names the objects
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
    public static CheckResult Run(SchematicDocument document, IComponentCatalog catalog, Func<string, bool>? hasSymbol = null)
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
        var components = document.Sheets.SelectMany(s => s.Components).ToList();

        // Unconnected pins: alone on their net, and not named by a label (a label is a deliberate test point).
        foreach (var net in connectivity.Nets)
        {
            if (net.Pins.Length == 1 && net.NameSource == NetNameSource.Auto)
            {
                var pin = net.Pins[0];
                if (components.Find(c => c.Id == pin.Component) is { } component &&
                    catalog.Find(component.Definition.ToString()) is { Kind: not ComponentKind.Ground } definition &&
                    pin.Index < definition.Pins.Length)
                {
                    diagnostics.Add(Diagnostic.Warning(UnconnectedPin, $"{component.Designator} pin {definition.Pins[pin.Index].Name} is not connected.").For(component.Id));
                }
            }
        }

        var elements = components.Where(c => catalog.Find(c.Definition.ToString()) is { Kind: not ComponentKind.Ground }).ToList();
        if (elements.Count > 0 && !connectivity.Nets.Any(n => n.IsGround && n.Pins.Length > 0))
        {
            diagnostics.Add(Diagnostic.Error(NoGround, "The circuit has no ground. Place a ground symbol (P) or name a net 0."));
        }

        // Each sheet used as a block has its own designators; the top-level sheets share theirs.
        var scopes = document.Sheets.Where(s => hierarchy.IsBlock(s.Id)).Select(s => s.Components)
            .Prepend(hierarchy.TopSheets.SelectMany(s => s.Components));
        foreach (var group in scopes.SelectMany(s => s.GroupBy(c => c.Designator, StringComparer.OrdinalIgnoreCase)).Where(g => g.Count() > 1))
        {
            diagnostics.Add(Diagnostic.Error(DuplicateDesignator, $"{group.Count()} parts are named {group.Key}.").For([.. group.Select(c => c.Id)]));
        }

        foreach (var component in components)
        {
            var reference = component.Definition.ToString();
            if (catalog.Find(reference) is { } definition)
            {
                foreach (var parameter in definition.Parameters.Where(p => p.Required && p.Default is null))
                {
                    if (!component.Properties.TryGetValue(parameter.Name, out var value) || string.IsNullOrWhiteSpace(value))
                    {
                        diagnostics.Add(Diagnostic.Error(MissingValue, $"{component.Designator} needs a {parameter.Name}.").For(component.Id));
                    }
                }
            }

            if (hasSymbol is not null && component.Definition.SheetId is null && !hasSymbol(reference))
            {
                diagnostics.Add(Diagnostic.Warning(MissingSymbol, $"{component.Designator}: no symbol for {reference}; it is drawn as a box.").For(component.Id));
            }
        }

        return new CheckResult(diagnostics, connectivity);
    }
}
