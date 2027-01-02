using Melange.Core;
using Melange.Core.Geometry;

namespace Melange.Schematic;

/// <summary>An object placed on a sheet. Every object has a stable <see cref="ObjectId"/>.</summary>
public abstract record SheetObject(ObjectId Id)
{
    /// <summary>The object moved by <paramref name="delta"/>.</summary>
    public abstract SheetObject Translate(GridPoint delta);

    /// <summary>A short description for undo labels, such as <c>R1</c> or <c>wire</c>.</summary>
    public abstract string Describe();
}

/// <summary>A placed component: a reference to its definition plus its own position and values.</summary>
public sealed record ComponentInstance(
    ObjectId Id,
    ComponentRef Definition,
    string Designator,
    GridPoint Position,
    Orientation Orientation,
    PropertyBag Properties) : SheetObject(Id)
{
    public ComponentInstance(ObjectId id, ComponentRef definition, string designator, GridPoint position)
        : this(id, definition, designator, position, Orientation.R0, PropertyBag.Empty)
    {
    }

    public override SheetObject Translate(GridPoint delta) => this with { Position = Position + delta };

    public override string Describe() => Designator;
}

/// <summary>A straight wire between two grid points.</summary>
public sealed record Wire(ObjectId Id, GridPoint A, GridPoint B) : SheetObject(Id)
{
    public GridSegment Segment => new(A, B);

    public override SheetObject Translate(GridPoint delta) => this with { A = A + delta, B = B + delta };

    public override string Describe() => "wire";
}

public enum LabelScope
{
    /// <summary>Joins wires with the same name on this sheet only.</summary>
    Local,

    /// <summary>Joins wires with the same name on every sheet.</summary>
    Global,
}

/// <summary>
/// Which point of a label's name sits on its anchor, seen with the name upright. The order is that of a 3 by 3 grid
/// from the bottom left; the files name them, so the numbers can change.
/// </summary>
public enum LabelOrigin
{
    BottomLeft,
    BottomCenter,
    BottomRight,
    MiddleLeft,
    Center,
    MiddleRight,
    TopLeft,
    TopCenter,
    TopRight,
}

/// <summary>A net name attached at a point; labels with the same name are connected.</summary>
public sealed record NetLabel(ObjectId Id, GridPoint Anchor, string Name, LabelScope Scope = LabelScope.Local) : SheetObject(Id)
{
    /// <summary>The point of the name that sits on the anchor.</summary>
    public LabelOrigin Origin { get; init; }

    /// <summary>Whether the name reads from bottom to top instead of from left to right.</summary>
    public bool Vertical { get; init; }

    /// <summary>
    /// Which way the name lies from its anchor along its own axes: X is 1 when it runs on after the anchor, 0 when it is
    /// centred on it and -1 when it ends there; Y is -1 above the anchor, 0 across it and 1 below.
    /// </summary>
    public GridPoint Side => new(1 - ((int)Origin % 3), ((int)Origin / 3) - 1);

    /// <summary>
    /// The label turned about its anchor. The name goes to the side it is turned to but always reads left to right or
    /// bottom to top, so four quarter turns take it around the anchor and back.
    /// </summary>
    public NetLabel Turn(Orientation change)
    {
        var side = change.Apply(Vertical ? Orientation.R270.Apply(Side) : Side);
        var vertical = Vertical != (change.QuarterTurns % 2 == 1);
        if (vertical)
        {
            side = Orientation.R90.Apply(side);
        }

        return this with { Vertical = vertical, Origin = (LabelOrigin)((3 * (side.Y + 1)) + 1 - side.X) };
    }

    public override SheetObject Translate(GridPoint delta) => this with { Anchor = Anchor + delta };

    public override string Describe() => $"label {Name}";
}

public enum PortDirection
{
    Input,
    Output,
    Bidirectional,
}

/// <summary>A connection point of a sheet used as a hierarchical block; it becomes a pin of the block.</summary>
public sealed record Port(ObjectId Id, GridPoint Anchor, string Name, PortDirection Direction = PortDirection.Bidirectional) : SheetObject(Id)
{
    /// <summary>
    /// Where the pin sits on the block's symbol, relative to its origin. It is stored so that adding, removing or renaming
    /// another port never moves this pin off the wires connected to it. Null picks a free place
    /// (see <see cref="Hierarchy.BlockPins"/>).
    /// </summary>
    public GridPoint? Pin { get; init; }

    public override SheetObject Translate(GridPoint delta) => this with { Anchor = Anchor + delta };

    public override string Describe() => $"port {Name}";
}

/// <summary>
/// Takes nets off a bus: a short slanted line from a point on the bus to where the wire of the nets starts. A wire that
/// touches a bus without one would be a part of the bus.
/// </summary>
/// <param name="Id">The tap's id.</param>
/// <param name="BusEnd">The point on the bus.</param>
/// <param name="NetEnd">The point the wire starts at.</param>
/// <param name="Nets">
/// The numbers of the nets, <c>3</c> or <c>7:4</c>. Null for a tap that only draws the connection, as those of LTspice: then
/// the wire's own label says which net it is.
/// </param>
public sealed record BusTap(ObjectId Id, GridPoint BusEnd, GridPoint NetEnd, string? Nets) : SheetObject(Id)
{
    public GridSegment Segment => new(BusEnd, NetEnd);

    public override SheetObject Translate(GridPoint delta) => this with { BusEnd = BusEnd + delta, NetEnd = NetEnd + delta };

    public override string Describe() => Nets is null ? "bus tap" : $"bus tap {Nets}";
}

/// <summary>A comment on the sheet; it does not affect the netlist.</summary>
public sealed record TextItem(ObjectId Id, GridPoint Anchor, string Text) : SheetObject(Id)
{
    public override SheetObject Translate(GridPoint delta) => this with { Anchor = Anchor + delta };

    public override string Describe() => "text";
}

/// <summary>A raw SPICE directive placed on the sheet, copied into the netlist as written.</summary>
public sealed record Directive(ObjectId Id, GridPoint Anchor, string Text) : SheetObject(Id)
{
    public override SheetObject Translate(GridPoint delta) => this with { Anchor = Anchor + delta };

    public override string Describe() => "directive";
}
