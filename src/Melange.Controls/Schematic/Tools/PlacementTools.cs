using System.Globalization;
using Avalonia.Input;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.Library.Basic;
using Melange.Schematic;
using Melange.Schematic.Connectivity;
using Melange.Schematic.Editing;

namespace Melange.Controls.Schematic.Tools;

/// <summary>
/// A tool that puts one object at the clicked grid point and stays active for the next one. A ghost of the object
/// follows the pointer. Tools that need text ask for it after the click; cancelling the question places nothing.
/// </summary>
public abstract class PlacementTool : SchematicTool
{
    private GridPoint _pointer;
    private bool _busy;

    /// <summary>How the next object is turned: R or Space turns it, X and Y mirror it (components and labels).</summary>
    public Orientation Turn { get; private set; } = Orientation.R0;

    public override bool KeyDown(Key key, KeyModifiers modifiers)
    {
        Orientation? change = (key, modifiers) switch
        {
            (Key.R or Key.Space, KeyModifiers.None) => Orientation.R270,
            (Key.R, KeyModifiers.Shift) => Orientation.R90,
            (Key.X, KeyModifiers.None) => Orientation.M0,
            (Key.Y, KeyModifiers.None) => Orientation.M180,
            _ => null,
        };
        if (change is not { } turn || !Turns)
        {
            return false;
        }

        Turn = Turn.Then(turn);
        RefreshGhost();
        return true;
    }

    /// <summary>Draws the ghost again where it is, after what it shows changed.</summary>
    private protected void RefreshGhost()
    {
        if (Host.Sheet is { } sheet)
        {
            Host.Preview = sheet.With(Ghost(sheet, _pointer));
        }
    }

    /// <summary>True when the placed object has an orientation (a component or a label).</summary>
    protected virtual bool Turns => false;

    public override void PointerMoved(ToolPointer pointer)
    {
        if (_busy || Host.Sheet is not { } sheet)
        {
            return;
        }

        _pointer = AnchorFor(sheet, pointer);
        Host.Target = TargetFor(sheet, _pointer);
        Host.Preview = sheet.With(Ghost(sheet, _pointer));
    }

    public override async void PointerPressed(ToolPointer pointer)
    {
        if (_busy || Host.Sheet is not { } sheet)
        {
            return;
        }

        var at = AnchorFor(sheet, pointer);
        _busy = true;
        try
        {
            Host.Preview = null;
            var item = await CreateAsync(sheet, at);
            if (item is not null && IsActive && ReferenceEquals(Host.Sheet, sheet))
            {
                Host.Execute(new AddObjects(sheet.Id, [item]));
            }
        }
        catch (EditException)
        {
            // The owner reports a rejected edit; the tool just carries on.
        }
        finally
        {
            _busy = false;
        }
    }

    public override bool Cancel()
    {
        Host.Preview = null;
        Host.Target = null;
        return false;
    }

    /// <summary>Where the object goes for this pointer; the snapped point unless the tool snaps to something.</summary>
    protected virtual GridPoint AnchorFor(Sheet sheet, ToolPointer pointer) => pointer.Snapped;

    /// <summary>A point to ring as the connection the object will make, or null.</summary>
    protected virtual GridPoint? TargetFor(Sheet sheet, GridPoint anchor) => null;

    /// <summary>The object drawn under the pointer before the click.</summary>
    protected abstract SheetObject Ghost(Sheet sheet, GridPoint at);

    /// <summary>The object to add at <paramref name="at"/>, or null to add nothing.</summary>
    protected abstract Task<SheetObject?> CreateAsync(Sheet sheet, GridPoint at);

    /// <summary>The point nearest the pointer on the wire under it, or null when there is none.</summary>
    private protected GridPoint? OnWireUnder(Sheet sheet, ToolPointer pointer)
    {
        foreach (var id in Host.Index?.HitTest(pointer.Position, pointer.Tolerance) ?? [])
        {
            if (sheet.Find(id) is Wire wire && OnWire(wire.Segment, pointer.Snapped) is { } on)
            {
                return on;
            }
        }

        return null;
    }

    /// <summary>The point on a horizontal or vertical wire nearest <paramref name="snapped"/>, or null for a slanted wire.</summary>
    private static GridPoint? OnWire(GridSegment wire, GridPoint snapped)
    {
        if (wire.IsHorizontal)
        {
            return new GridPoint(Math.Clamp(snapped.X, Math.Min(wire.A.X, wire.B.X), Math.Max(wire.A.X, wire.B.X)), wire.A.Y);
        }

        if (wire.IsVertical)
        {
            return new GridPoint(wire.A.X, Math.Clamp(snapped.Y, Math.Min(wire.A.Y, wire.B.Y), Math.Max(wire.A.Y, wire.B.Y)));
        }

        return null;
    }

    /// <summary>A new id for each ghost: the newest object is drawn on top, also over what was placed a moment ago.</summary>
    private protected static ObjectId GhostId => ObjectId.NewId();
}

/// <summary>Places ground symbols (P). Each gets the next free GND designator.</summary>
public sealed class GroundTool : PlacementTool
{
    public static readonly ComponentRef Ground = new(BasicLibrary.SourceId, "ground");

    public GroundTool()
    {
        Hint = "Click to place a ground. Esc to stop.";
    }

    public override string Name => "Ground";

    protected override GridPoint? TargetFor(Sheet sheet, GridPoint anchor) =>
        Connections.At(Host, anchor) == ConnectionKind.None ? null : anchor;

    protected override bool Turns => true;

    protected override SheetObject Ghost(Sheet sheet, GridPoint at) => new ComponentInstance(GhostId, Ground, "GND", at) { Orientation = Turn };

    protected override Task<SheetObject?> CreateAsync(Sheet sheet, GridPoint at) =>
        Task.FromResult<SheetObject?>(new ComponentInstance(ObjectId.NewId(), Ground, Designators.Next("GND", sheet.Components.Select(c => c.Designator)), at) { Orientation = Turn });
}

/// <summary>
/// Places net labels (L). The label snaps onto the wire under the pointer; its name is asked for, starting from
/// the last name with its number counted up (OUT1, OUT2, …).
/// </summary>
public sealed class NetLabelTool : PlacementTool
{
    private string _next = "N1";

    public NetLabelTool()
    {
        Hint = "Click on a wire to name its net. R rotates, Esc to stop.";
    }

    public override string Name => "Net label";

    protected override GridPoint AnchorFor(Sheet sheet, ToolPointer pointer) => OnWireUnder(sheet, pointer) ?? pointer.Snapped;

    protected override GridPoint? TargetFor(Sheet sheet, GridPoint anchor) =>
        Connections.At(Host, anchor) is ConnectionKind.WireEnd or ConnectionKind.WireInterior or ConnectionKind.Pin ? anchor : null;

    protected override SheetObject Ghost(Sheet sheet, GridPoint at) => new NetLabel(GhostId, at, _next).Turn(Turn);

    protected override bool Turns => true;

    protected override async Task<SheetObject?> CreateAsync(Sheet sheet, GridPoint at)
    {
        var name = (await Host.RequestTextAsync(new TextRequest("Net label", _next)))?.Trim();
        if (string.IsNullOrEmpty(name) || name.Any(char.IsWhiteSpace))
        {
            return null;
        }

        _next = Designators.Increment(name);
        return new NetLabel(ObjectId.NewId(), at, name).Turn(Turn);
    }
}

/// <summary>
/// Places bus taps (U), which take single nets off a bus. The tap snaps onto the wire under the pointer and takes the first
/// net of the bus that has none yet, so clicking along a bus taps one net after the other. R turns it.
/// </summary>
public sealed class BusTapTool : PlacementTool
{
    private (Sheet Sheet, SheetBuses Buses)? _buses;

    public BusTapTool()
    {
        Hint = "Click on a bus, a wire with a label such as D[7:0], to take a net off it. R turns the tap, Esc to stop.";
    }

    public override string Name => "Bus tap";

    protected override bool Turns => true;

    protected override GridPoint AnchorFor(Sheet sheet, ToolPointer pointer) => OnWireUnder(sheet, pointer) ?? pointer.Snapped;

    protected override GridPoint? TargetFor(Sheet sheet, GridPoint anchor) => BusAt(sheet, anchor) is null ? null : anchor;

    protected override SheetObject Ghost(Sheet sheet, GridPoint at) => Tap(GhostId, sheet, at);

    protected override Task<SheetObject?> CreateAsync(Sheet sheet, GridPoint at) => Task.FromResult<SheetObject?>(Tap(ObjectId.NewId(), sheet, at));

    private BusTap Tap(ObjectId id, Sheet sheet, GridPoint at) =>
        new(id, at, at + Turn.Apply(new GridPoint(SchematicCanvas.SnapStep, SchematicCanvas.SnapStep)), NextOn(sheet, at).ToString(CultureInfo.InvariantCulture));

    private BusName? BusAt(Sheet sheet, GridPoint at)
    {
        if (_buses is not { } known || !ReferenceEquals(known.Sheet, sheet))
        {
            _buses = known = (sheet, SheetBuses.Compute(sheet, Host.Pins));
        }

        return sheet.Wires.Where(w => w.Segment.Contains(at)).Select(w => known.Buses.NameOf(w.Id)).FirstOrDefault(n => n is not null);
    }

    /// <summary>The first net of the bus without a tap on this sheet; the first of all when every one has.</summary>
    private int NextOn(Sheet sheet, GridPoint at)
    {
        if (BusAt(sheet, at) is not { } bus)
        {
            return 0;
        }

        var taken = new HashSet<int>();
        foreach (var tap in sheet.Taps.Where(t => BusAt(sheet, t.BusEnd) is { } other && string.Equals(other.Base, bus.Base, StringComparison.OrdinalIgnoreCase)))
        {
            if (BusName.TryParseRange(tap.Nets, out var first, out var last))
            {
                taken.UnionWith(new BusName("", first, last).Numbers);
            }
        }

        return bus.Numbers.Where(n => !taken.Contains(n)).Append(bus.First).First();
    }
}

/// <summary>
/// Places ports (H), the pins a sheet has when it is used as a block. R changes the direction of the next one; the
/// name is asked for, starting from the last name with its number counted up.
/// </summary>
public sealed class PortTool : PlacementTool
{
    private string _next = "IN";

    public PortTool()
    {
        Direction = PortDirection.Input;
    }

    /// <summary>The direction of the next port.</summary>
    public PortDirection Direction
    {
        get;
        private set
        {
            field = value;
            var what = value switch { PortDirection.Input => "an input", PortDirection.Output => "an output", _ => "a bidirectional" };
            Hint = $"Click to place {what} port, a pin of this sheet's block. R changes the direction, Esc stops.";
        }
    }

    public override string Name => "Port";

    public override bool KeyDown(Key key, KeyModifiers modifiers)
    {
        if (key is not (Key.R or Key.Space) || modifiers != KeyModifiers.None)
        {
            return false;
        }

        Direction = Direction switch
        {
            PortDirection.Input => PortDirection.Output,
            PortDirection.Output => PortDirection.Bidirectional,
            _ => PortDirection.Input,
        };
        _next = _next switch { "IN" when Direction == PortDirection.Output => "OUT", "OUT" when Direction == PortDirection.Input => "IN", _ => _next };
        RefreshGhost();
        return true;
    }

    protected override GridPoint? TargetFor(Sheet sheet, GridPoint anchor) =>
        Connections.At(Host, anchor) is ConnectionKind.WireEnd or ConnectionKind.WireInterior or ConnectionKind.Pin ? anchor : null;

    protected override SheetObject Ghost(Sheet sheet, GridPoint at) => new Port(GhostId, at, _next, Direction);

    protected override async Task<SheetObject?> CreateAsync(Sheet sheet, GridPoint at)
    {
        var name = (await Host.RequestTextAsync(new TextRequest("Port", _next)))?.Trim();
        if (string.IsNullOrEmpty(name) || name.Any(char.IsWhiteSpace))
        {
            return null;
        }

        _next = Designators.Increment(name);
        return new Port(ObjectId.NewId(), at, name, Direction);
    }
}

/// <summary>Places comments (T); they do not affect the netlist.</summary>
public sealed class TextTool : PlacementTool
{
    public TextTool()
    {
        Hint = "Click to place a comment. Esc to stop.";
    }

    public override string Name => "Text";

    protected override SheetObject Ghost(Sheet sheet, GridPoint at) => new TextItem(GhostId, at, "Text");

    protected override async Task<SheetObject?> CreateAsync(Sheet sheet, GridPoint at)
    {
        var text = await Host.RequestTextAsync(new TextRequest("Comment", string.Empty, Multiline: true));
        return string.IsNullOrWhiteSpace(text) ? null : new TextItem(ObjectId.NewId(), at, text.TrimEnd());
    }
}

/// <summary>Places SPICE directives (S), copied into the netlist as written.</summary>
public sealed class DirectiveTool : PlacementTool
{
    private string _last = ".tran 1m";

    public DirectiveTool()
    {
        Hint = "Click to place a SPICE directive. Esc to stop.";
    }

    public override string Name => "SPICE directive";

    protected override SheetObject Ghost(Sheet sheet, GridPoint at) => new Directive(GhostId, at, _last);

    protected override async Task<SheetObject?> CreateAsync(Sheet sheet, GridPoint at)
    {
        var text = await Host.RequestTextAsync(new TextRequest("SPICE directive", _last, Multiline: true));
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        _last = text.Trim();
        return new Directive(ObjectId.NewId(), at, _last);
    }
}

/// <summary>
/// Places one kind of part (from the Library pane or the part palette). The part follows the pointer and turns
/// with R, X and Y; each click places one with the next free designator, as one undo step.
/// </summary>
public sealed class PlaceTool : PlacementTool
{
    /// <param name="part">What to place.</param>
    /// <param name="prefix">The designator prefix, such as R; X when empty.</param>
    /// <param name="title">The part's name for the status bar.</param>
    /// <param name="valuesOfNew">Gives the values a part placed on a sheet starts with; none when null.</param>
    public PlaceTool(ComponentRef part, string prefix, string title, Func<Sheet, PropertyBag>? valuesOfNew = null)
    {
        ValuesOfNew = valuesOfNew;
        Part = part;
        Prefix = string.IsNullOrWhiteSpace(prefix) ? "X" : prefix;
        Title = title;
        Hint = $"Click to place {title}. R rotates, X and Y mirror, Esc stops.";
    }

    public ComponentRef Part { get; }

    public Func<Sheet, PropertyBag>? ValuesOfNew { get; }

    public string Prefix { get; }

    public string Title { get; }

    public override string Name => $"Place {Title}";

    protected override bool Turns => true;

    protected override GridPoint? TargetFor(Sheet sheet, GridPoint anchor) => null;

    protected override SheetObject Ghost(Sheet sheet, GridPoint at) => new ComponentInstance(GhostId, Part, Prefix + "?", at) { Orientation = Turn };

    protected override Task<SheetObject?> CreateAsync(Sheet sheet, GridPoint at) =>
        Task.FromResult<SheetObject?>(new ComponentInstance(ObjectId.NewId(), Part, Designators.Next(Prefix, sheet.Components.Select(c => c.Designator)), at) { Orientation = Turn, Properties = ValuesOfNew?.Invoke(sheet) ?? PropertyBag.Empty });
}
