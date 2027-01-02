using Melange.Core;
using Melange.Core.Geometry;

namespace Melange.Schematic.Connectivity;

/// <summary>A pin of a placed component, relative to the component's origin before its orientation is applied.</summary>
/// <param name="Name">The pin's name.</param>
/// <param name="Offset">Where it is.</param>
/// <param name="Bus">For a pin that is a bus, which of its nets this is: such a pin is in the list once for each, all at the same place.</param>
public readonly record struct ResolvedPin(string Name, GridPoint Offset, BusBit? Bus = null);

/// <summary>The pins of a component and whether it is a ground symbol (its pins are node 0) or a jumper (its two pins are one net).</summary>
public sealed record ResolvedPins(IReadOnlyList<ResolvedPin> Pins, bool IsGround = false, bool IsJumper = false);

/// <summary>
/// Looks up the pins of a component's definition. The schematic model does not know about
/// libraries; the netlister and editor provide this from their component definitions.
/// </summary>
public interface IPinResolver
{
    /// <summary>The pins, or null when the definition cannot be found.</summary>
    ResolvedPins? Resolve(ComponentInstance component);
}
