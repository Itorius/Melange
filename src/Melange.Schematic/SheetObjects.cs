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

/// <summary>A net name attached at a point; labels with the same name are connected.</summary>
public sealed record NetLabel(ObjectId Id, GridPoint Anchor, string Name, LabelScope Scope = LabelScope.Local) : SheetObject(Id)
{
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
