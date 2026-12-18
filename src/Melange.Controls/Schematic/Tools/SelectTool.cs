using Avalonia.Input;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.Schematic.Editing;

namespace Melange.Controls.Schematic.Tools;

/// <summary>
/// The default tool. Click selects the topmost object (Shift adds, Ctrl toggles); dragging on empty sheet draws a
/// selection box (left to right selects what is inside, right to left what it touches). Dragging a selected object
/// moves the selection with its wires attached, as in Altium; M moves the selection free of its wires and G drags
/// it with them, following the pointer until the next click. Esc cancels the step, then clears the selection.
/// </summary>
public sealed class SelectTool : SchematicTool
{
    public const string IdleHint = "Click to select, drag to move with wires, drag on the sheet to box select. M moves free, G drags.";

    /// <summary>How far, in base units, the pointer moves before a press becomes a drag.</summary>
    public const int DragThreshold = 4;

    private State _state = State.Idle;
    private GridPoint _pressAt;
    private GridPoint _pressSnapped;
    private GridPoint _lastSnapped;
    private ToolPointer _press;
    private ObjectId? _pressedOn;
    private bool _keepWires;
    private SchematicEdit? _pending;

    public SelectTool()
    {
        Hint = IdleHint;
    }

    private enum State
    {
        Idle,

        /// <summary>The button is down on an object; it is not a drag yet.</summary>
        Pressed,

        /// <summary>The button is down on the sheet; it is not a box yet.</summary>
        PressedEmpty,
        Dragging,
        Boxing,

        /// <summary>After M or G: the selection follows the pointer until a click.</summary>
        Carrying,
    }

    public override string Name => "Select";

    /// <summary>The edit the current drag would make, or null.</summary>
    public SchematicEdit? PendingEdit => _pending;

    public override void PointerPressed(ToolPointer pointer)
    {
        if (Host.Sheet is null || Host.Index is null)
        {
            return;
        }

        if (_state == State.Carrying)
        {
            Commit();
            return;
        }

        _press = pointer;
        _pressAt = pointer.Position;
        _pressSnapped = pointer.Snapped;
        _lastSnapped = pointer.Snapped;
        var hits = Host.Index.HitTest(pointer.Position, pointer.Tolerance);
        _pressedOn = hits.Count > 0 ? hits[0] : null;
        if (_pressedOn is not { } hit)
        {
            _state = State.PressedEmpty;
            return;
        }

        var selection = Host.Selection;
        if (pointer.Control)
        {
            Host.Selection = Toggle(selection, [hit]);
            _state = State.Idle;
            return;
        }

        if (pointer.Shift)
        {
            Host.Selection = new HashSet<ObjectId>(selection) { hit };
        }
        else if (!selection.Contains(hit))
        {
            Host.Selection = new HashSet<ObjectId> { hit };
        }

        _state = State.Pressed;
    }

    public override void PointerMoved(ToolPointer pointer)
    {
        switch (_state)
        {
            case State.Pressed when Far(pointer):
                _keepWires = true;
                _state = State.Dragging;
                Hint = "Release to drop. Esc cancels.";
                Follow(pointer.Snapped);
                break;
            case State.PressedEmpty when Far(pointer):
                _state = State.Boxing;
                Hint = "Left to right selects what is inside, right to left what the box touches.";
                Box(pointer);
                break;
            case State.Dragging:
            case State.Carrying:
                Follow(pointer.Snapped);
                break;
            case State.Boxing:
                Box(pointer);
                break;
        }

        _lastSnapped = pointer.Snapped;
    }

    public override void PointerReleased(ToolPointer pointer)
    {
        switch (_state)
        {
            case State.Dragging:
                Follow(pointer.Snapped);
                Commit();
                break;
            case State.Boxing:
                FinishBox(pointer);
                break;
            case State.PressedEmpty:
                // A click on empty sheet clears the selection, unless Shift or Ctrl asks to add to it.
                if (!pointer.Shift && !pointer.Control)
                {
                    Host.Selection = new HashSet<ObjectId>();
                }

                _state = State.Idle;
                break;
            case State.Pressed:
                // A plain click on one of several selected objects selects just that one.
                if (!pointer.Shift && _pressedOn is { } hit && Host.Selection.Count > 1)
                {
                    Host.Selection = new HashSet<ObjectId> { hit };
                }

                _state = State.Idle;
                break;
        }
    }

    public override bool KeyDown(Key key, KeyModifiers modifiers)
    {
        if (modifiers != KeyModifiers.None || (key != Key.M && key != Key.G))
        {
            return false;
        }

        if (_state != State.Idle || Host.Sheet is null || Host.Selection.Count == 0)
        {
            return false;
        }

        _keepWires = key == Key.G;
        _pressSnapped = _lastSnapped;
        _state = State.Carrying;
        Hint = _keepWires ? "Dragging with wires: click to drop. Esc cancels." : "Moving free of wires: click to drop. Esc cancels.";
        Follow(_lastSnapped);
        return true;
    }

    public override bool Cancel()
    {
        if (_state is State.Dragging or State.Carrying or State.Boxing or State.Pressed or State.PressedEmpty)
        {
            Reset();
            return true;
        }

        if (Host.Selection.Count > 0)
        {
            Host.Selection = new HashSet<ObjectId>();
            return true;
        }

        return false;
    }

    private bool Far(ToolPointer pointer) =>
        Math.Max(Math.Abs(pointer.Position.X - _pressAt.X), Math.Abs(pointer.Position.Y - _pressAt.Y)) > Math.Max(DragThreshold, pointer.Tolerance);

    private void Follow(GridPoint snapped)
    {
        var sheet = Host.Sheet!;
        var ids = Host.Selection.Where(sheet.Objects.ContainsKey).ToList();
        if (ids.Count == 0)
        {
            Reset();
            return;
        }

        var delta = snapped - _pressSnapped;
        if (delta == GridPoint.Origin)
        {
            _pending = null;
            Host.Preview = null;
            return;
        }

        if (_keepWires)
        {
            var drag = DragObjects.Plan(sheet, ids, delta, Host.Pins);
            _pending = drag;
            Host.Preview = drag.ApplyTo(sheet);
        }
        else
        {
            var move = new MoveObjects(sheet.Id, [.. ids], delta);
            _pending = move;
            Host.Preview = sheet.With(ids.Select(id => sheet.Objects[id].Translate(delta)));
        }
    }

    private void Commit()
    {
        var edit = _pending;
        Reset();
        if (edit is not null)
        {
            Host.Execute(edit);
        }
    }

    private void Box(ToolPointer pointer)
    {
        Host.SelectionBox = new SelectionBox(new GridRect(_pressAt, pointer.Position), pointer.Position.X < _pressAt.X);
    }

    private void FinishBox(ToolPointer pointer)
    {
        var box = new SelectionBox(new GridRect(_pressAt, pointer.Position), pointer.Position.X < _pressAt.X);
        var found = box.Crossing ? Host.Index!.Touching(box.Rect) : Host.Index!.Inside(box.Rect);
        Host.Selection = pointer.Control ? Toggle(Host.Selection, found)
            : pointer.Shift || _press.Shift ? new HashSet<ObjectId>(Host.Selection.Concat(found))
            : new HashSet<ObjectId>(found);
        Reset();
    }

    private static HashSet<ObjectId> Toggle(IReadOnlySet<ObjectId> selection, IEnumerable<ObjectId> ids)
    {
        var result = new HashSet<ObjectId>(selection);
        result.SymmetricExceptWith(ids);
        return result;
    }

    private void Reset()
    {
        _state = State.Idle;
        _pending = null;
        _pressedOn = null;
        Host.Preview = null;
        Host.SelectionBox = null;
        Hint = IdleHint;
    }
}
