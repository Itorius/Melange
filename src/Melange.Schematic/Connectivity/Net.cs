using System.Collections.Immutable;
using Melange.Core;

namespace Melange.Schematic.Connectivity;

/// <summary>A pin of a component instance.</summary>
public readonly record struct PinRef(ObjectId Component, string Pin)
{
    public override string ToString() => $"{Component}.{Pin}";
}

/// <summary>Where a net's name comes from, from highest priority to lowest.</summary>
public enum NetNameSource
{
    /// <summary>A ground symbol or a label named <c>0</c> or <c>GND</c>: SPICE node 0.</summary>
    Ground,

    /// <summary>A sheet-local net label.</summary>
    Label,

    /// <summary>A hierarchical port.</summary>
    Port,

    /// <summary>A global net label.</summary>
    GlobalLabel,

    /// <summary>Generated (<c>N001</c>, ...).</summary>
    Auto,
}

/// <summary>
/// A set of connected points: the pins on it, and the wires, labels and ports that make it up.
/// <see cref="Name"/> is the SPICE node name.
/// </summary>
public sealed record Net(string Name, NetNameSource NameSource, ImmutableArray<PinRef> Pins, ImmutableArray<ObjectId> Objects)
{
    public bool IsGround => NameSource == NetNameSource.Ground;

    /// <summary>The lowest id among the net's objects and pins' components; auto names follow this order.</summary>
    internal ObjectId Anchor { get; init; }

    public override string ToString() => Name;
}
