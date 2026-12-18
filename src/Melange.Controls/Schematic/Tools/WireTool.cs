using Avalonia.Input;
using Melange.Core.Geometry;
using Melange.Schematic.Editing;

namespace Melange.Controls.Schematic.Tools;

/// <summary>
/// Draws wires (W). Click to start, click to add corners; a click on a pin, a wire or a label, a second click on the
/// same point, or Enter finishes. Between clicks the wire runs horizontal then vertical; <c>/</c> swaps that.
/// Backspace takes back the last corner and Esc drops the wire. A finished wire is one undo step, and a wire that
/// ends inside another splits it at a junction.
/// </summary>
public sealed class WireTool : SchematicTool
{
    public const string IdleHint = "Click to start a wire.";
    public const string DrawingHint = "Click for a corner; click a pin or wire, or twice, to finish. / turns the corner, Backspace takes one back, Esc drops the wire.";

    private readonly List<GridPoint> _points = [];
    private GridPoint _pointer;

    public WireTool()
    {
        Hint = IdleHint;
    }

    public override string Name => "Wire";

    /// <summary>True while the corner runs horizontal first, then vertical.</summary>
    public bool HorizontalFirst { get; private set; } = true;

    public bool IsDrawing => _points.Count > 0;

    public override void PointerMoved(ToolPointer pointer)
    {
        _pointer = pointer.Snapped;
        var kind = Connections.At(Host, _pointer);
        Host.Target = kind == ConnectionKind.None ? null : _pointer;
        UpdatePreview();
    }

    public override void PointerPressed(ToolPointer pointer)
    {
        if (Host.Sheet is null)
        {
            return;
        }

        _pointer = pointer.Snapped;
        if (!IsDrawing)
        {
            _points.Add(_pointer);
            Hint = DrawingHint;
            UpdatePreview();
            return;
        }

        if (_pointer == _points[^1])
        {
            Finish();
            return;
        }

        _points.AddRange(Route(_points[^1], _pointer));
        if (Connections.At(Host, _pointer) != ConnectionKind.None)
        {
            Finish();
        }
        else
        {
            UpdatePreview();
        }
    }

    public override bool KeyDown(Key key, KeyModifiers modifiers)
    {
        switch (key)
        {
            case Key.OemQuestion or Key.Divide:
                HorizontalFirst = !HorizontalFirst;
                UpdatePreview();
                return true;
            case Key.Back when IsDrawing:
                _points.RemoveAt(_points.Count - 1);
                if (!IsDrawing)
                {
                    Hint = IdleHint;
                }

                UpdatePreview();
                return true;
            case Key.Enter when IsDrawing:
                _points.AddRange(Route(_points[^1], _pointer));
                Finish();
                return true;
            default:
                return false;
        }
    }

    public override bool Cancel()
    {
        if (!IsDrawing)
        {
            Host.Target = null;
            return false;
        }

        Reset();
        return true;
    }

    protected override void OnDeactivated() => Host.Target = null;

    /// <summary>The points after <paramref name="from"/> on the way to <paramref name="to"/>: a corner when they are not in line.</summary>
    private IEnumerable<GridPoint> Route(GridPoint from, GridPoint to)
    {
        if (from == to)
        {
            yield break;
        }

        if (from.X != to.X && from.Y != to.Y)
        {
            yield return HorizontalFirst ? new GridPoint(to.X, from.Y) : new GridPoint(from.X, to.Y);
        }

        yield return to;
    }

    private void UpdatePreview()
    {
        if (!IsDrawing || Host.Sheet is not { } sheet)
        {
            Host.Preview = null;
            return;
        }

        var segments = Segments(_points.Concat(Route(_points[^1], _pointer)));
        Host.Preview = segments.Count == 0 ? null : PlaceWires.Plan(sheet, segments).ApplyTo(sheet);
    }

    private void Finish()
    {
        var segments = Segments(_points);
        var sheet = Host.Sheet;
        Reset();
        if (segments.Count > 0 && sheet is not null)
        {
            Host.Execute(PlaceWires.Plan(sheet, segments));
        }
    }

    /// <summary>The segments through the points, with repeated points and straight-through corners left out.</summary>
    internal static List<GridSegment> Segments(IEnumerable<GridPoint> points)
    {
        var path = new List<GridPoint>();
        foreach (var point in points)
        {
            if (path.Count > 0 && path[^1] == point)
            {
                continue;
            }

            if (path.Count >= 2 && InLine(path[^2], path[^1], point))
            {
                path[^1] = point;
                continue;
            }

            path.Add(point);
        }

        var segments = new List<GridSegment>();
        for (var i = 1; i < path.Count; i++)
        {
            segments.Add(new GridSegment(path[i - 1], path[i]));
        }

        return segments;
    }

    /// <summary>True when b lies between a and c on one horizontal or vertical line, going the same way.</summary>
    private static bool InLine(GridPoint a, GridPoint b, GridPoint c) =>
        (a.X == b.X && b.X == c.X && Math.Sign(b.Y - a.Y) == Math.Sign(c.Y - b.Y)) ||
        (a.Y == b.Y && b.Y == c.Y && Math.Sign(b.X - a.X) == Math.Sign(c.X - b.X));

    private void Reset()
    {
        _points.Clear();
        Host.Preview = null;
        Hint = IdleHint;
    }
}
