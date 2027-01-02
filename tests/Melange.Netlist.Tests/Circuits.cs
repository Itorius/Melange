using Melange.Analysis;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.Core.Units;
using Melange.Schematic;
using Melange.Schematic.Editing;

namespace Melange.Netlist.Tests;

/// <summary>Builds small schematics with melange-basic parts. Two-pin parts run 64 units down from their origin.</summary>
internal sealed class Circuit(string name = "Main")
{
    private readonly List<SheetObject> _objects = [];

    public Sheet Sheet { get; } = new(ObjectId.NewId(), name);

    public ComponentInstance Part(string kind, string designator, int x, int y, params (string, string)[] properties)
    {
        var part = new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse($"melange-basic:{kind}"), designator, new GridPoint(x, y))
        {
            Properties = PropertyBag.Create(properties),
        };
        _objects.Add(part);
        return part;
    }

    public Wire Wire(int x1, int y1, int x2, int y2)
    {
        var wire = new Wire(ObjectId.NewId(), new GridPoint(x1, y1), new GridPoint(x2, y2));
        _objects.Add(wire);
        return wire;
    }

    public NetLabel Label(string name, int x, int y)
    {
        var label = new NetLabel(ObjectId.NewId(), new GridPoint(x, y), name);
        _objects.Add(label);
        return label;
    }

    public NetLabel Global(string name, int x, int y)
    {
        var label = new NetLabel(ObjectId.NewId(), new GridPoint(x, y), name, LabelScope.Global);
        _objects.Add(label);
        return label;
    }

    public Port Port(string name, int x, int y, PortDirection direction = PortDirection.Input)
    {
        var port = new Port(ObjectId.NewId(), new GridPoint(x, y), name, direction);
        _objects.Add(port);
        return port;
    }

    /// <summary>A block of <paramref name="sheet"/>. Its first input is at (x, y) and its first output 160 units to the right.</summary>
    public ComponentInstance Block(Sheet sheet, string designator, int x, int y, params (string, string)[] properties)
    {
        var block = new ComponentInstance(ObjectId.NewId(), ComponentRef.ForSheet(sheet.Id), designator, new GridPoint(x, y))
        {
            Properties = PropertyBag.Create(properties),
        };
        _objects.Add(block);
        return block;
    }

    public void Add(SheetObject item) => _objects.Add(item);

    public Directive Directive(string text)
    {
        var directive = new Directive(ObjectId.NewId(), new GridPoint(0, 500), text);
        _objects.Add(directive);
        return directive;
    }

    /// <summary>The document, built through the edit layer (which rejects duplicate designators).</summary>
    public SchematicDocument Document() =>
        _objects.Count == 0
            ? new AddSheet(Sheet).Apply(SchematicDocument.Empty)
            : new AddObjects(Sheet.Id, [.. _objects]).Apply(new AddSheet(Sheet).Apply(SchematicDocument.Empty));

    /// <summary>The document built directly, as a hand-edited file could be.</summary>
    public SchematicDocument RawDocument() => SchematicDocument.Empty.AddSheet(Sheet.With(_objects));

    /// <summary>A document of several sheets.</summary>
    public static SchematicDocument Document(params Circuit[] circuits) =>
        circuits.Aggregate(SchematicDocument.Empty, (document, c) => document.AddSheet(c.Sheet.With(c._objects)));

    public static SimulationProfile Tran { get; } = new("Transient", new Tran(new Time(5e-3)));

    /// <summary>
    /// RC low-pass: V1 (in to 0), R1 (in to out), C1 (out to 0). V1 runs from (0,0) to (0,64),
    /// R1 from (100,0) to (100,64), C1 from (200,64) to (200,128); wires join V1+ to R1 and R1 to C1.
    /// </summary>
    public static (Circuit Circuit, ComponentInstance V1, ComponentInstance R1, ComponentInstance C1) RcLowPass()
    {
        var c = new Circuit();
        var v1 = c.Part("voltage", "V1", 0, 0, ("value", "PULSE(0 1 0 1n 1n 5m 10m)"), ("ac", "1"));
        var r1 = c.Part("resistor", "R1", 100, 0, ("value", "1k"));
        var c1 = c.Part("capacitor", "C1", 200, 64, ("value", "1u"));
        c.Part("ground", "G1", 0, 64);
        c.Part("ground", "G2", 200, 128);
        c.Wire(0, 0, 100, 0);    // V1+ to R1 pin 1
        c.Wire(100, 64, 200, 64); // R1 pin 2 to C1 pin 1
        c.Label("in", 0, 0);
        c.Label("out", 200, 64);
        return (c, v1, r1, c1);
    }
}
