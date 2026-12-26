using Avalonia.Input;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.Schematic;
using Melange.Schematic.Connectivity;
using Melange.Schematic.Editing;
using Melange.Schematic.Spatial;

namespace Melange.Controls.Schematic.Tools;

/// <summary>A pointer event in sheet coordinates.</summary>
/// <param name="Position">Where the pointer is, in base units, not snapped.</param>
/// <param name="Snapped">The nearest grid point.</param>
/// <param name="Modifiers">Shift, Ctrl and Alt.</param>
/// <param name="Tolerance">How far from an object, in base units, still counts as on it (a few pixels at the current zoom).</param>
public readonly record struct ToolPointer(GridPoint Position, GridPoint Snapped, KeyModifiers Modifiers, int Tolerance)
{
    public bool Shift => Modifiers.HasFlag(KeyModifiers.Shift);

    /// <summary>Ctrl, or Cmd on macOS.</summary>
    public bool Control => Modifiers.HasFlag(KeyModifiers.Control) || Modifiers.HasFlag(KeyModifiers.Meta);

    public bool Alt => Modifiers.HasFlag(KeyModifiers.Alt);
}

/// <summary>A selection rectangle being dragged out.</summary>
/// <param name="Rect">The rectangle in sheet units.</param>
/// <param name="Crossing">
/// True when dragged right to left: objects it touches are selected. Left to right selects only what is wholly inside.
/// </param>
public readonly record struct SelectionBox(GridRect Rect, bool Crossing);

/// <summary>A request for a line or block of text, such as a net label name or a SPICE directive.</summary>
/// <param name="Title">What is being asked for, such as "Net label".</param>
/// <param name="Initial">The text to start with, selected.</param>
/// <param name="Multiline">True when Enter starts a new line and Ctrl+Enter accepts.</param>
public sealed record TextRequest(string Title, string Initial, bool Multiline = false);

/// <summary>What a tool can see and change: the canvas implements it.</summary>
public interface ISchematicToolHost
{
    /// <summary>The sheet as the document has it (not the preview).</summary>
    Sheet? Sheet { get; }

    /// <summary>Hit testing over <see cref="Sheet"/>.</summary>
    SpatialIndex? Index { get; }

    /// <summary>Component pins, so that drags keep wires attached.</summary>
    IPinResolver Pins { get; }

    IReadOnlySet<ObjectId> Selection { get; set; }

    /// <summary>Shows this sheet instead of <see cref="Sheet"/> until it is set back to null.</summary>
    Sheet? Preview { get; set; }

    SelectionBox? SelectionBox { get; set; }

    /// <summary>A pin or wire point the next click will connect to, drawn as a ring; null for none.</summary>
    GridPoint? Target { get; set; }

    /// <summary>Component definitions, for tools that edit parameters; null when there is no library.</summary>
    Melange.Library.IComponentCatalog? Library { get; }

    /// <summary>Where copy, cut and paste go.</summary>
    ISchematicClipboard Clipboard { get; }

    /// <summary>Asks for text next to the pointer; null when the person cancels.</summary>
    Task<string?> RequestTextAsync(TextRequest request);

    /// <summary>Sends an edit to the document; the canvas gets the new sheet back through its Sheet property.</summary>
    void Execute(SchematicEdit edit);

    /// <summary>The tool to switch to when this one is done (Esc in an idle tool).</summary>
    void EndTool();

    /// <summary>Asks to plot what an object carries: a net's voltage, a part's current (cross-probing).</summary>
    void Probe(ObjectId id)
    {
    }
}

/// <summary>
/// An editing mode of the schematic canvas, such as select, wire or place. A tool is a state machine with no
/// drawing of its own: it turns pointer and key events into a preview, a selection, or an edit for the host.
/// </summary>
public abstract class SchematicTool
{
    private ISchematicToolHost? _host;

    /// <summary>The name shown in the status bar.</summary>
    public abstract string Name { get; }

    /// <summary>What the mouse and keys do now, shown in the status bar.</summary>
    public string Hint
    {
        get;
        protected set
        {
            if (field != value)
            {
                field = value;
                HintChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    } = string.Empty;

    public event EventHandler? HintChanged;

    /// <summary>The host while the tool is active.</summary>
    protected ISchematicToolHost Host => _host ?? throw new InvalidOperationException($"The {Name} tool is not active.");

    protected bool IsActive => _host is not null;

    public void Activate(ISchematicToolHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        _host = host;
        OnActivated();
    }

    public void Deactivate()
    {
        if (_host is null)
        {
            return;
        }

        Cancel();
        OnDeactivated();
        _host = null;
    }

    protected virtual void OnActivated()
    {
    }

    protected virtual void OnDeactivated()
    {
    }

    public virtual void PointerPressed(ToolPointer pointer)
    {
    }

    public virtual void PointerMoved(ToolPointer pointer)
    {
    }

    public virtual void PointerReleased(ToolPointer pointer)
    {
    }

    /// <summary>A key went down; returns true when the tool used it.</summary>
    public virtual bool KeyDown(Key key, KeyModifiers modifiers) => false;

    /// <summary>Stops what the tool is in the middle of; returns false when there was nothing to stop.</summary>
    public virtual bool Cancel() => false;

    /// <summary>Esc: stop the current step, or, when there is none, leave the tool.</summary>
    public void Escape()
    {
        if (!Cancel())
        {
            Host.EndTool();
        }
    }
}
