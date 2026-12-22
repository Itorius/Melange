using System.Collections.Immutable;
using Melange.Core;

namespace Melange.Schematic.Connectivity;

/// <summary>
/// A pin of a component instance, by its index in the definition's pin list (SPICE node
/// order). Pin names are not used because symbols may repeat them (several NC pins).
/// </summary>
public readonly record struct PinRef(ObjectId Component, int Index)
{
    public override string ToString() => $"{Component}[{Index}]";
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
/// <remarks>
/// Auto names (<c>N001</c>, ...) are numbered in <see cref="Key"/> order, so they survive
/// additions elsewhere but can shift when an earlier net is removed or named. Anything that must
/// follow a net across edits (a plotted trace, a probe) should hold on to <see cref="Key"/>.
/// </remarks>
public sealed record Net(string Name, NetNameSource NameSource, ImmutableArray<PinRef> Pins, ImmutableArray<ObjectId> Objects)
{
    public bool IsGround => NameSource == NetNameSource.Ground;

    /// <summary>
    /// A stable identity for the net: its oldest wire, label or port, or, for a net of pins
    /// only, its first pin. Unique within one extraction.
    /// </summary>
    public NetKey Key { get; init; }

    /// <summary>The sheet the net is on, or null for ground and for nets with a global label, which all sheets share.</summary>
    public ObjectId? Sheet { get; init; }

    /// <summary>Whether a global label joins the net with other sheets, blocks included.</summary>
    public bool IsGlobal => Sheet is null && !IsGround;

    public override string ToString() => Name;
}

/// <summary>Identifies a net by its oldest object, or by a pin when it has no objects; see <see cref="Net.Key"/>.</summary>
public readonly record struct NetKey(ObjectId Object, int PinIndex = -1) : IComparable<NetKey>
{
    public int CompareTo(NetKey other)
    {
        var byObject = Object.CompareTo(other.Object);
        return byObject != 0 ? byObject : PinIndex.CompareTo(other.PinIndex);
    }
}
