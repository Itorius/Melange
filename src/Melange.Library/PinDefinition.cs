using Melange.Core;
using Melange.Core.Geometry;

namespace Melange.Library;

/// <summary>A pin of a component's symbol: its name and position relative to the symbol origin (at R0).</summary>
public sealed record PinDefinition(string Name, GridPoint Position)
{
    /// <summary>What an optional pin with nothing on it has for a node. Each dialect writes what its simulator takes instead.</summary>
    public const string UnusedNode = "melange_unused";

    /// <summary>For a pin that is a bus, which of its nets this is: such a pin is in the definition once for each net, at one place.</summary>
    public BusBit? Bus { get; init; }

    /// <summary>Whether the pin needs no wire, such as the clear input of a flip-flop.</summary>
    public bool IsOptional { get; init; }

    /// <summary>Whether the part drives the net here, for a part whose pins have a direction.</summary>
    public bool IsOutput { get; init; }
}
