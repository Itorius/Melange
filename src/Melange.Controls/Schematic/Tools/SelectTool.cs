using Avalonia.Input;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.Schematic;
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
    public const string IdleHint = "Click to select, drag to move with wires, drag on the sheet to box select. M moves free, G drags. R rotates, X and Y mirror, Del deletes, Ctrl+D duplicates, V edits the value.";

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
    private Orientation _turn = Orientation.R0;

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

    /// <summary>Whether nothing is being dragged, moved or boxed.</summary>
    public bool IsIdle => _state == State.Idle;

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
        if (pointer.Alt)
        {
            // Alt+click probes, as in LTspice: the net's voltage or the part's current is plotted. The selection stays.
            if (_pressedOn is { } probed)
            {
                Host.Probe(probed);
            }

            _state = State.Idle;
            return;
        }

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
                HoldByOrigin(_pressedOn);
                _turn = Orientation.R0;
                _state = State.Dragging;
                Hint = "Release to drop. R rotates, X and Y mirror, Esc cancels.";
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
        if (Host.Sheet is not { } sheet)
        {
            return false;
        }

        var control = modifiers.HasFlag(KeyModifiers.Control) || modifiers.HasFlag(KeyModifiers.Meta);
        var plain = modifiers == KeyModifiers.None;
        var turn = Turn(key, modifiers);
        var moving = _state is State.Dragging or State.Carrying;

        if (moving && turn is { } spin)
        {
            _turn = _turn.Then(spin);
            Follow(_lastSnapped);
            return true;
        }

        if (_state != State.Idle)
        {
            return false;
        }

        var selected = Host.Selection.Where(sheet.Objects.ContainsKey).ToList();
        if (control && key == Key.V)
        {
            _ = PasteAsync();
            return true;
        }

        if (control && key == Key.A)
        {
            Host.Selection = sheet.Objects.Keys.ToHashSet();
            return true;
        }

        if (selected.Count == 0)
        {
            return false;
        }

        switch (key)
        {
            case Key.M or Key.G when plain:
                _keepWires = key == Key.G;
                _pressSnapped = _lastSnapped;
                HoldByOrigin(selected.Count == 1 ? selected[0] : null);
                _turn = Orientation.R0;
                _state = State.Carrying;
                Hint = (_keepWires ? "Dragging with wires" : "Moving free of wires") + ": click to drop. R rotates, X and Y mirror, Esc cancels.";
                Follow(_lastSnapped);
                return true;
            case Key.Delete or Key.Back when plain:
                Host.Selection = new HashSet<ObjectId>();
                Host.Execute(new RemoveObjects(sheet.Id, [.. selected]));
                return true;
            case Key.D when control:
                Place(sheet, SchematicClip.Of(sheet, sheet.Objects.Keys.Where(selected.Contains)), new GridPoint(DuplicateOffset, DuplicateOffset), "Duplicate");
                return true;
            case Key.V when plain && selected.Count == 1 && sheet.Objects[selected[0]] is ComponentInstance component:
                _ = EditValueAsync(sheet, component);
                return true;
            case Key.C or Key.X when control:
                _ = CopyAsync(sheet, selected, cut: key == Key.X);
                return true;
        }

        if (turn is { } change)
        {
            Host.Execute(new TransformObjects(sheet.Id, [.. selected], change, PivotOf(sheet, selected)));
            return true;
        }

        return false;
    }

    /// <summary>How far, in base units, a duplicate lands from the original.</summary>
    public const int DuplicateOffset = 32;

    /// <summary>R and Space turn counter-clockwise, Shift+R clockwise; X mirrors left to right and Y top to bottom.</summary>
    private static Orientation? Turn(Key key, KeyModifiers modifiers) => (key, modifiers) switch
    {
        (Key.R or Key.Space, KeyModifiers.None) => Orientation.R270,
        (Key.R, KeyModifiers.Shift) => Orientation.R90,
        (Key.X, KeyModifiers.None) => Orientation.M0,
        (Key.Y, KeyModifiers.None) => Orientation.M180,
        _ => null,
    };

    /// <summary>A single part turns about its origin and a single label or text about its anchor; anything else about the middle
    /// of what is selected, on the grid. The words of a label do not turn, so only its anchor counts.</summary>
    private GridPoint PivotOf(Sheet sheet, IReadOnlyList<ObjectId> ids)
    {
        if (ids.Count == 1 && sheet.Objects[ids[0]] is ComponentInstance component)
        {
            return component.Position;
        }

        GridRect? bounds = null;
        foreach (var id in ids)
        {
            if (Host.Index?.ShapeOf(id) is { } shape)
            {
                var box = shape.Anchor is { } anchor ? new GridRect(anchor, anchor) : shape.Bounds;
                bounds = bounds is { } b ? b.Union(box) : box;
            }
        }

        if (bounds is not { } r)
        {
            return ObjectCopies.Corner(ids.Select(id => sheet.Objects[id])) ?? GridPoint.Origin;
        }

        static int Snap(int v) => (int)Math.Round(v / (double)SchematicCanvas.SnapStep) * SchematicCanvas.SnapStep;
        return new GridPoint(Snap((r.Min.X + r.Max.X) / 2), Snap((r.Min.Y + r.Max.Y) / 2));
    }

    /// <summary>V: asks for the part's value (or model, for a part without a value) next to the pointer.</summary>
    private async Task EditValueAsync(Sheet sheet, ComponentInstance component)
    {
        var definition = Host.Library?.Find(component.Definition.ToString());
        var name = definition is not null && definition.FindParameter("value") is null && definition.FindParameter("model") is not null ? "model" : "value";
        var current = component.Properties.TryGetValue(name, out var value) ? value : definition?.FindParameter(name)?.Default ?? "";
        var shown = definition?.FindParameter(name)?.NameInText ?? name;
        var text = (await Host.RequestTextAsync(new TextRequest($"{component.Designator} {shown}", current)))?.Trim();
        if (text is null || text == current || !IsActive || !ReferenceEquals(Host.Sheet, sheet))
        {
            return;
        }

        Host.Execute(new SetProperty(sheet.Id, component.Id, name, text.Length == 0 ? null : text) { NameInText = shown });
    }

    private async Task CopyAsync(Sheet sheet, IReadOnlyList<ObjectId> ids, bool cut)
    {
        await Host.Clipboard.SetAsync(SchematicClip.Of(sheet, ids));
        if (cut && IsActive && ReferenceEquals(Host.Sheet, sheet))
        {
            Host.Selection = new HashSet<ObjectId>();
            Host.Execute(new CompositeEdit($"Cut {(ids.Count == 1 ? "1 item" : $"{ids.Count} items")}", [new RemoveObjects(sheet.Id, [.. ids])]));
        }
    }

    /// <summary>Pastes with the clipboard's top-left corner at the pointer; the pasted objects become the selection.</summary>
    private async Task PasteAsync()
    {
        var clip = await Host.Clipboard.GetAsync();
        if (clip is not { Objects.Count: > 0 } || !IsActive || Host.Sheet is not { } sheet)
        {
            return;
        }

        var corner = ObjectCopies.Corner(clip.Objects) ?? GridPoint.Origin;
        Place(sheet, clip, _lastSnapped - corner, "Paste");
    }

    private void Place(Sheet sheet, SchematicClip clip, GridPoint offset, string verb)
    {
        var copies = ObjectCopies.Make(clip.Objects, offset, sheet.Components.Select(c => c.Designator));
        var label = copies.Length == 1 ? $"{verb} {copies[0].Describe()}" : $"{verb} {copies.Length} items";
        Host.Execute(new CompositeEdit(label, [new AddObjects(sheet.Id, copies), .. clip.Couplings.Count > 0 ? [new AddCouplings(sheet.Id, ObjectCopies.Couplings(clip, copies))] : Array.Empty<SchematicEdit>()]));
        Host.Selection = copies.Select(c => c.Id).ToHashSet();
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

    /// <summary>
    /// A net label is dragged by its origin wherever its name was pressed: the point that goes on the wire is at the pointer.
    /// </summary>
    private void HoldByOrigin(ObjectId? held)
    {
        if (held is { } id && Host.Sheet?.Find(id) is NetLabel label)
        {
            _pressSnapped = label.Anchor;
        }
    }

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
        if (delta == GridPoint.Origin && _turn == Orientation.R0)
        {
            _pending = null;
            Host.Preview = null;
            return;
        }

        SchematicEdit edit;
        Sheet preview;
        if (_keepWires)
        {
            var drag = DragObjects.Plan(sheet, ids, delta, Host.Pins);
            edit = drag;
            preview = drag.ApplyTo(sheet);
        }
        else
        {
            edit = new MoveObjects(sheet.Id, [.. ids], delta);
            preview = sheet.With(ids.Select(id => sheet.Objects[id].Translate(delta)));
        }

        if (_turn != Orientation.R0)
        {
            // Turned while moving: about the pointer, after the move, as one step.
            var turn = new TransformObjects(sheet.Id, [.. ids], _turn, snapped);
            edit = new CompositeEdit(edit.Label, [edit, turn]);
            preview = turn.ApplyTo(preview);
        }

        _pending = edit;
        Host.Preview = preview;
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
        _turn = Orientation.R0;
        Host.Preview = null;
        Host.SelectionBox = null;
        Hint = IdleHint;
    }
}
