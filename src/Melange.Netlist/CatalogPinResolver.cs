using Melange.Library;
using Melange.Schematic;
using Melange.Schematic.Connectivity;

namespace Melange.Netlist;

/// <summary>Gives connectivity the pins of components from a <see cref="IComponentCatalog"/>.</summary>
public sealed class CatalogPinResolver(IComponentCatalog catalog) : IPinResolver
{
    public ResolvedPins? Resolve(ComponentInstance component)
    {
        ArgumentNullException.ThrowIfNull(component);
        var found = catalog.Find(component.Definition.ToString());
        return (found?.For(component.Properties) ?? found) is { } definition
            ? new ResolvedPins([.. definition.Pins.Select(p => new ResolvedPin(p.Name, p.Position, p.Bus))], definition.Kind == ComponentKind.Ground, definition.Kind == ComponentKind.Jumper)
            : null;
    }
}
