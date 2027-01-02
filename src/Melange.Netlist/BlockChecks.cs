using Melange.Core.Diagnostics;
using Melange.Core.Geometry;
using Melange.Schematic;
using Melange.Schematic.Hierarchy;

namespace Melange.Netlist;

/// <summary>
/// The checks of hierarchical blocks: a sheet that is missing, a sheet that contains itself, values for parameters the
/// sheet does not have, and wires that end where a block no longer has a pin.
/// </summary>
public static class BlockChecks
{
    public const string MissingSheet = "block.missing-sheet";
    public const string Recursive = "block.recursive";
    public const string PinMismatch = "block.pin-mismatch";
    public const string UnknownParameter = "block.unknown-parameter";

    public static IEnumerable<Diagnostic> Run(BlockCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var document = catalog.Document;
        var hierarchy = SheetHierarchy.Of(document);
        foreach (var block in hierarchy.Missing)
        {
            yield return Diagnostic.Error(MissingSheet, $"{block.Designator}: its sheet is not in the project.").For(block.Id);
        }

        foreach (var block in hierarchy.Recursive)
        {
            yield return Diagnostic.Error(Recursive, $"{block.Designator}: sheet {NameOf(document, block)} contains itself.").For(block.Id);
        }

        if (!hierarchy.HasBlocks)
        {
            yield break;
        }

        foreach (var sheet in document.Sheets)
        {
            var blocks = sheet.Components.Where(c => c.Definition.SheetId is { } id && document.FindSheet(id) is not null).ToList();
            if (blocks.Count == 0)
            {
                continue;
            }

            var loose = LooseWireEnds(sheet, catalog);
            foreach (var block in blocks)
            {
                var definition = catalog.Find(block.Definition.ToString())!;
                foreach (var (name, _) in block.Properties.Where(p => definition.FindParameter(p.Key) is null))
                {
                    yield return Diagnostic.Warning(UnknownParameter,
                        $"{block.Designator}: sheet {NameOf(document, block)} has no parameter {name}; add it to the parameters of that sheet, with a number for its value.").For(block.Id);
                }

                var around = catalog.FindSymbol(block.Definition.ToString())!.BoundsAt(block.Position, block.Orientation).Inflate(BlockPins.Pitch);
                var ends = loose.Where(e => around.Contains(e.Point)).Select(e => e.Wire).Distinct().ToList();
                if (ends.Count > 0)
                {
                    yield return Diagnostic.Warning(PinMismatch,
                        $"A wire ends at {block.Designator} where it has no pin; the ports of sheet {NameOf(document, block)} may have changed.")
                        .For([block.Id, .. ends.Select(w => w.Id)]);
                }
            }
        }
    }

    /// <summary>Wire ends that touch nothing: no pin, label, port or other wire.</summary>
    private static List<(Wire Wire, GridPoint Point)> LooseWireEnds(Sheet sheet, BlockCatalog catalog)
    {
        var wires = sheet.Wires.ToList();
        var taken = sheet.Labels.Select(l => l.Anchor).Concat(sheet.Ports.Select(p => p.Anchor)).Concat(sheet.Taps.SelectMany(t => new[] { t.BusEnd, t.NetEnd })).ToHashSet();
        foreach (var component in sheet.Components)
        {
            taken.UnionWith(catalog.Find(component.Definition.ToString())?.Pins.Select(p => component.Position + component.Orientation.Apply(p.Position)) ?? []);
        }

        return
        [
            .. wires.SelectMany(w => new[] { (Wire: w, Point: w.A), (Wire: w, Point: w.B) })
                .Where(e => !taken.Contains(e.Point) && !wires.Exists(w => w.Id != e.Wire.Id && w.Segment.Contains(e.Point))),
        ];
    }

    private static string NameOf(SchematicDocument document, ComponentInstance block) => document.FindSheet(block.Definition.SheetId!.Value)!.Name;
}
