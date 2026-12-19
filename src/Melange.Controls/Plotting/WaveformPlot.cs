using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Melange.Results.Decimation;

namespace Melange.Controls.Plotting;

/// <summary>
/// A waveform plot drawn directly on Avalonia's Skia canvas (docs/architecture/06-results.md).
/// Each frame decimates the visible part of every trace to a few points per pixel column, so the
/// cost does not depend on the number of samples.
/// </summary>
/// <remarks>
/// Mouse: wheel zooms around the pointer (Ctrl: x only, Shift: y only), left drag pans, right
/// drag or Ctrl + left drag zooms to a box, double click autoscales. Keys: Home autoscales.
/// </remarks>
public sealed class WaveformPlot : Control
{
    public static readonly StyledProperty<IReadOnlyList<PlotTrace>?> TracesProperty =
        AvaloniaProperty.Register<WaveformPlot, IReadOnlyList<PlotTrace>?>(nameof(Traces));

    public static readonly StyledProperty<AxisRange> XRangeProperty =
        AvaloniaProperty.Register<WaveformPlot, AxisRange>(nameof(XRange), new AxisRange(0, 1), defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    public static readonly StyledProperty<AxisRange> YRangeProperty =
        AvaloniaProperty.Register<WaveformPlot, AxisRange>(nameof(YRange), new AxisRange(0, 1), defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    /// <summary>The right y axis, for traces on <see cref="PlotAxis.Right"/> (the phase of AC results).</summary>
    public static readonly StyledProperty<AxisRange> Y2RangeProperty =
        AvaloniaProperty.Register<WaveformPlot, AxisRange>(nameof(Y2Range), new AxisRange(-180, 180), defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    public static readonly StyledProperty<bool> XLogarithmicProperty =
        AvaloniaProperty.Register<WaveformPlot, bool>(nameof(XLogarithmic));

    public static readonly StyledProperty<string> Y2UnitProperty =
        AvaloniaProperty.Register<WaveformPlot, string>(nameof(Y2Unit), "");

    public static readonly StyledProperty<string> XUnitProperty =
        AvaloniaProperty.Register<WaveformPlot, string>(nameof(XUnit), "");

    public static readonly StyledProperty<string> YUnitProperty =
        AvaloniaProperty.Register<WaveformPlot, string>(nameof(YUnit), "");

    /// <summary>Shown in the middle of the plot, for example while traces load.</summary>
    public static readonly StyledProperty<string?> MessageProperty =
        AvaloniaProperty.Register<WaveformPlot, string?>(nameof(Message));

    public static readonly StyledProperty<bool> ShowCursorsProperty =
        AvaloniaProperty.Register<WaveformPlot, bool>(nameof(ShowCursors), defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    public static readonly StyledProperty<double?> Cursor1Property =
        AvaloniaProperty.Register<WaveformPlot, double?>(nameof(Cursor1), defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    public static readonly StyledProperty<double?> Cursor2Property =
        AvaloniaProperty.Register<WaveformPlot, double?>(nameof(Cursor2), defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    /// <summary>The trace the cursors read and snap to; the first trace when unset or not plotted.</summary>
    public static readonly StyledProperty<PlotTrace?> CursorTraceProperty =
        AvaloniaProperty.Register<WaveformPlot, PlotTrace?>(nameof(CursorTrace));

    public static readonly DirectProperty<WaveformPlot, CursorReadout?> ReadoutProperty =
        AvaloniaProperty.RegisterDirect<WaveformPlot, CursorReadout?>(nameof(Readout), p => p.Readout);

    /// <summary>The trace under the pointer (within a few pixels of its line); null for none.</summary>
    public static readonly DirectProperty<WaveformPlot, PlotTrace?> HoveredTraceProperty =
        AvaloniaProperty.RegisterDirect<WaveformPlot, PlotTrace?>(nameof(HoveredTrace), p => p.HoveredTrace);

    /// <summary>Shows how long the last frame took to prepare and paint, and the frame rate (for checking performance).</summary>
    /// <summary>
    /// Whether the plot handles Home (autoscale) and C (cursors) itself. A host with its own
    /// rebindable shortcuts turns this off and runs the same actions from its commands.
    /// </summary>
    public static readonly StyledProperty<bool> HandlesShortcutKeysProperty =
        AvaloniaProperty.Register<WaveformPlot, bool>(nameof(HandlesShortcutKeys), true);

    public static readonly StyledProperty<bool> ShowFrameTimeProperty =
        AvaloniaProperty.Register<WaveformPlot, bool>(nameof(ShowFrameTime));

    // Room for tick labels around the plot area; fixed, so the plot does not jump while zooming.
    private static readonly Thickness Margins = new(72, 10, 18, 26);
    private static readonly Thickness MarginsWithRightAxis = new(72, 10, 64, 26);

    private const double ZoomStep = 1.2;
    private const double CursorGrab = 5;
    private const double YPadding = 0.05;

    private readonly Dictionary<PlotTrace, TracePoints> _points = [];
    private DragMode _drag;
    private Point _dragStart;
    private AxisRange _dragX, _dragY, _dragY2;
    private Rect? _zoomBox;
    private CursorReadout? _readout;
    private readonly FrameStats _stats = new();

    /// <summary>True once the user zoomed or panned; new traces then keep the view.</summary>
    private bool _viewIsUsers;

    static WaveformPlot()
    {
        AffectsRender<WaveformPlot>(ShowFrameTimeProperty, TracesProperty, XRangeProperty, YRangeProperty, Y2RangeProperty, XLogarithmicProperty, XUnitProperty, YUnitProperty, Y2UnitProperty, MessageProperty,
            ShowCursorsProperty, Cursor1Property, Cursor2Property, CursorTraceProperty);
        FocusableProperty.OverrideDefaultValue<WaveformPlot>(true);
        ClipToBoundsProperty.OverrideDefaultValue<WaveformPlot>(true);
    }

    private enum DragMode
    {
        None,
        Pan,
        Box,
        Cursor1,
        Cursor2,
    }

    public IReadOnlyList<PlotTrace>? Traces
    {
        get => GetValue(TracesProperty);
        set => SetValue(TracesProperty, value);
    }

    public AxisRange XRange
    {
        get => GetValue(XRangeProperty);
        set => SetValue(XRangeProperty, value);
    }

    public AxisRange YRange
    {
        get => GetValue(YRangeProperty);
        set => SetValue(YRangeProperty, value);
    }

    public AxisRange Y2Range
    {
        get => GetValue(Y2RangeProperty);
        set => SetValue(Y2RangeProperty, value);
    }

    /// <summary>A logarithmic x axis (decades); ignored while the x range is not positive.</summary>
    public bool XLogarithmic
    {
        get => GetValue(XLogarithmicProperty);
        set => SetValue(XLogarithmicProperty, value);
    }

    public bool ShowFrameTime
    {
        get => GetValue(ShowFrameTimeProperty);
        set => SetValue(ShowFrameTimeProperty, value);
    }

    public string Y2Unit
    {
        get => GetValue(Y2UnitProperty);
        set => SetValue(Y2UnitProperty, value);
    }

    public string XUnit
    {
        get => GetValue(XUnitProperty);
        set => SetValue(XUnitProperty, value);
    }

    public string YUnit
    {
        get => GetValue(YUnitProperty);
        set => SetValue(YUnitProperty, value);
    }

    public string? Message
    {
        get => GetValue(MessageProperty);
        set => SetValue(MessageProperty, value);
    }

    public bool ShowCursors
    {
        get => GetValue(ShowCursorsProperty);
        set => SetValue(ShowCursorsProperty, value);
    }

    /// <summary>The x of cursor 1, in data units; set when the cursors are first shown.</summary>
    public double? Cursor1
    {
        get => GetValue(Cursor1Property);
        set => SetValue(Cursor1Property, value);
    }

    public double? Cursor2
    {
        get => GetValue(Cursor2Property);
        set => SetValue(Cursor2Property, value);
    }

    public PlotTrace? CursorTrace
    {
        get => GetValue(CursorTraceProperty);
        set => SetValue(CursorTraceProperty, value);
    }

    /// <summary>The cursor values on the cursor trace; null while the cursors are hidden or nothing is plotted.</summary>
    public CursorReadout? Readout
    {
        get => _readout;
        private set => SetAndRaise(ReadoutProperty, ref _readout, value);
    }

    private PlotTrace? _hoveredTrace;

    public PlotTrace? HoveredTrace
    {
        get => _hoveredTrace;
        private set => SetAndRaise(HoveredTraceProperty, ref _hoveredTrace, value);
    }

    /// <summary>How near the pointer must be to a line to hover its trace, in pixels.</summary>
    private const double TraceGrab = 6;

    /// <summary>The trace whose line passes nearest <paramref name="position"/>, within a few pixels; null for none.</summary>
    public PlotTrace? TraceAt(Point position)
    {
        var area = PlotArea;
        if (Traces is not { Count: > 0 } traces || !area.Contains(position))
        {
            return null;
        }

        var x = XMap(area);
        var at = x.FromPixel(position.X);
        PlotTrace? best = null;
        var bestDistance = TraceGrab;
        foreach (var trace in traces)
        {
            var i = TraceLookup.NearestSample(trace.Source, trace.Start, trace.Count, at);
            if (i < 0)
            {
                continue;
            }

            var y = YMap(area, trace.Axis);
            var point = Pixel(i);
            var distance = Distance(position, point, point);
            if (i > trace.Start)
            {
                distance = Math.Min(distance, Distance(position, Pixel(i - 1), point));
            }

            if (i < trace.Start + trace.Count - 1)
            {
                distance = Math.Min(distance, Distance(position, point, Pixel(i + 1)));
            }

            if (distance <= bestDistance)
            {
                (best, bestDistance) = (trace, distance);
            }

            Point Pixel(int index) => new(x.ToPixel(trace.Source.X(index)), y.ToPixel(trace.Source.Y(index)));
        }

        return best;
    }

    /// <summary>The distance from <paramref name="p"/> to the segment <paramref name="a"/>-<paramref name="b"/>; infinite for NaN.</summary>
    private static double Distance(Point p, Point a, Point b)
    {
        var (dx, dy) = (b.X - a.X, b.Y - a.Y);
        var length = (dx * dx) + (dy * dy);
        var t = length == 0 ? 0 : Math.Clamp((((p.X - a.X) * dx) + ((p.Y - a.Y) * dy)) / length, 0, 1);
        var (cx, cy) = (a.X + (t * dx) - p.X, a.Y + (t * dy) - p.Y);
        var d = Math.Sqrt((cx * cx) + (cy * cy));
        return double.IsNaN(d) ? double.PositiveInfinity : d;
    }

    /// <summary>The trace the cursors use: <see cref="CursorTrace"/> if it is plotted, else the first.</summary>
    public PlotTrace? EffectiveCursorTrace =>
        Traces is not { Count: > 0 } traces ? null : CursorTrace is { } chosen && traces.Contains(chosen) ? chosen : traces[0];

    /// <summary>The rectangle the traces are drawn in, inside the axis labels.</summary>
    public Rect PlotArea => AreaFor(Bounds.Size);

    /// <summary>Whether any trace uses the right y axis.</summary>
    public bool HasRightAxis => Traces?.Any(t => t.Axis == PlotAxis.Right) == true;

    /// <summary>Fits the view to the traces: their whole x span, and the y span of what is visible.</summary>
    public void AutoScale()
    {
        _viewIsUsers = false;
        var traces = Traces ?? [];
        AxisRange? x = null;
        foreach (var trace in traces)
        {
            if (trace.XExtent() is { } extent)
            {
                x = x is { } r ? new AxisRange(Math.Min(r.Min, extent.Min), Math.Max(r.Max, extent.Max)) : extent;
            }
        }

        if (x is null)
        {
            return;
        }

        XRange = x.Value;
        AutoScaleY();
    }

    /// <summary>Fits the y axes to what is visible of the traces.</summary>
    public void AutoScaleY()
    {
        MinMax left = MinMax.Empty, right = MinMax.Empty;
        foreach (var trace in Traces ?? [])
        {
            if (trace.Axis == PlotAxis.Right)
            {
                right = right.Include(trace.YExtent(XRange));
            }
            else
            {
                left = left.Include(trace.YExtent(XRange));
            }
        }

        if (!left.IsEmpty && double.IsFinite(left.Min) && double.IsFinite(left.Max))
        {
            YRange = new AxisRange(left.Min, left.Max).Pad(YPadding);
        }

        if (!right.IsEmpty && double.IsFinite(right.Min) && double.IsFinite(right.Max))
        {
            Y2Range = new AxisRange(right.Min, right.Max).Pad(YPadding);
        }
    }

    public override void Render(DrawingContext context)
    {
        var started = Stopwatch.GetTimestamp();
        var frame = BuildFrame(Bounds.Size, TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);
        _stats.Prepared(Stopwatch.GetElapsedTime(started));
        if (ShowFrameTime)
        {
            frame = frame with { Stats = _stats.Text() };
        }

        context.Custom(new DrawOperation(new Rect(Bounds.Size), frame, _stats));
    }

    /// <summary>Decimates the traces for the current view and size: the frame the render thread paints.</summary>
    internal PlotFrame BuildFrame(Size size, double renderScaling)
    {
        var area = AreaFor(size);
        var theme = PlotColours;
        var xRange = XRange;
        var yRange = YRange;
        var x = XMap(area);
        var lines = new List<TraceLine>();
        if (area.Width > 1 && area.Height > 1)
        {
            // One column per physical pixel; on a log axis the columns are evenly spaced in decades.
            var columns = Math.Max(1, (int)Math.Round(area.Width * renderScaling));
            var edges = new double[columns + 1];
            for (var k = 0; k <= columns; k++)
            {
                edges[k] = k == 0 ? xRange.Min : k == columns ? xRange.Max : x.FromPixel(area.Left + (area.Width * k / columns));
            }

            var used = new HashSet<PlotTrace>();
            foreach (var trace in Traces ?? [])
            {
                used.Add(trace);
                if (!_points.TryGetValue(trace, out var points))
                {
                    _points[trace] = points = new TracePoints();
                }

                Decimator.Decimate(trace.Pyramid, trace.Start, trace.Count, edges, points);
                lines.Add(new TraceLine(ToPixels(points, x, YMap(area, trace.Axis)), points.Count * 2, trace.Color, trace.Thickness, trace.Dashed, points.IsRaw));
            }

            foreach (var stale in _points.Keys.Where(t => !used.Contains(t)).ToList())
            {
                _points.Remove(stale);
            }
        }

        var maxXLabels = Math.Clamp((int)(area.Width / 90), 2, 20);
        var maxYLabels = Math.Clamp((int)(area.Height / 40), 2, 20);
        var xTicks = x.IsLogarithmic
            ? Ticks.Logarithmic(xRange, maxXLabels)
            : LinearTicks(xRange, maxXLabels);
        var y2Ticks = HasRightAxis ? LinearTicks(Y2Range, maxYLabels) : null;
        return new PlotFrame(size, area, xRange, yRange, x.IsLogarithmic, xTicks, LinearTicks(yRange, maxYLabels),
            XUnit, YUnit, lines, theme, _zoomBox, Message, CursorMarks(area), HasRightAxis ? Y2Range : null, y2Ticks, Y2Unit);
    }

    private static IReadOnlyList<Tick> LinearTicks(AxisRange range, int maxLabels)
    {
        var step = Ticks.Step(range, maxLabels);
        return [.. Ticks.Linear(range, step).Select(v => new Tick(v, true, step))];
    }

    private Rect AreaFor(Size size) => new Rect(size).Deflate(HasRightAxis ? MarginsWithRightAxis : Margins);

    private AxisMapping XMap(Rect area) => new(XRange, area.Left, area.Right, XLogarithmic);

    private AxisMapping YMap(Rect area, PlotAxis axis = PlotAxis.Left) =>
        new(axis == PlotAxis.Right ? Y2Range : YRange, area.Bottom, area.Top);

    private List<CursorMark> CursorMarks(Rect area)
    {
        var marks = new List<CursorMark>();
        if (!ShowCursors || EffectiveCursorTrace is not { } trace)
        {
            return marks;
        }

        var x = XMap(area);
        var y = YMap(area, trace.Axis);
        foreach (var (value, label) in new[] { (Cursor1, "1"), (Cursor2, "2") })
        {
            if (value is { } cx && XRange.Contains(cx))
            {
                var cy = TraceLookup.ValueAt(trace.Source, trace.Start, trace.Count, cx) is { } v && y.Range.Contains(v) ? y.ToPixel(v) : double.NaN;
                marks.Add(new CursorMark(x.ToPixel(cx), cy, label, trace.Color));
            }
        }

        return marks;
    }

    /// <summary>The plot colours for the current theme variant; looked up once per variant.</summary>
    internal PlotTheme PlotColours => _theme ??= PlotTheme.Resolve(this, ActualThemeVariant);

    private PlotTheme? _theme;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ThemeVariantScope.ActualThemeVariantProperty)
        {
            _theme = null;
            InvalidateVisual();
        }
        if (change.Property == ShowCursorsProperty && ShowCursors && (Cursor1 is null || Cursor2 is null || !XRange.Contains(Cursor1.Value) || !XRange.Contains(Cursor2.Value)))
        {
            // Start at a third and two thirds of the view.
            var x = new AxisMapping(XRange, 0, 3, XLogarithmic);
            Cursor1 = Snap(x.FromPixel(1));
            Cursor2 = Snap(x.FromPixel(2));
        }

        if (change.Property == ShowCursorsProperty || change.Property == Cursor1Property || change.Property == Cursor2Property ||
            change.Property == CursorTraceProperty || change.Property == TracesProperty || change.Property == XUnitProperty ||
            change.Property == YUnitProperty || change.Property == Y2UnitProperty)
        {
            UpdateReadout();
        }

        if (change.Property == TracesProperty)
        {
            if (HoveredTrace is { } hovered && Traces?.Contains(hovered) != true)
            {
                HoveredTrace = null;
            }

            if (_viewIsUsers)
            {
                InvalidateVisual();
            }
            else
            {
                AutoScale();
            }
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var point = e.GetCurrentPoint(this);
        if (!PlotArea.Contains(point.Position))
        {
            return;
        }

        Focus();
        if (e.ClickCount == 2)
        {
            AutoScale();
            e.Handled = true;
            return;
        }

        if (point.Properties.IsLeftButtonPressed && CursorAt(point.Position) is { } cursor)
        {
            _drag = cursor;
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }

        var box = point.Properties.IsRightButtonPressed ||
            (point.Properties.IsLeftButtonPressed && e.KeyModifiers.HasFlag(KeyModifiers.Control));
        _drag = box ? DragMode.Box : point.Properties.IsLeftButtonPressed ? DragMode.Pan : DragMode.None;
        if (_drag != DragMode.None)
        {
            _dragStart = point.Position;
            (_dragX, _dragY, _dragY2) = (XRange, YRange, Y2Range);
            e.Pointer.Capture(this);
            e.Handled = true;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var position = e.GetPosition(this);
        switch (_drag)
        {
            case DragMode.Pan:
                var area = PlotArea;
                var dx = position.X - _dragStart.X;
                var dy = position.Y - _dragStart.Y;
                SetView(
                    new AxisMapping(_dragX, area.Left, area.Right, XLogarithmic).Pan(dx),
                    new AxisMapping(_dragY, area.Bottom, area.Top).Pan(dy),
                    new AxisMapping(_dragY2, area.Bottom, area.Top).Pan(dy));
                break;
            case DragMode.Box:
                _zoomBox = new Rect(_dragStart, position).Intersect(PlotArea);
                InvalidateVisual();
                break;
            case DragMode.Cursor1 or DragMode.Cursor2:
                var mapped = XMap(PlotArea);
                var at = Snap(mapped.FromPixel(Math.Clamp(position.X, PlotArea.Left, PlotArea.Right)));
                if (_drag == DragMode.Cursor1)
                {
                    Cursor1 = at;
                }
                else
                {
                    Cursor2 = at;
                }

                break;
            default:
                Cursor = CursorAt(position) is null ? Cursor.Default : new Cursor(StandardCursorType.SizeWestEast);
                HoveredTrace = TraceAt(position);
                break;
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        HoveredTrace = null;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_drag == DragMode.Box && _zoomBox is { } box && box.Width > 4 && box.Height > 4)
        {
            var area = PlotArea;
            var x = XMap(area);
            var y = YMap(area);
            var y2 = YMap(area, PlotAxis.Right);
            SetView(
                new AxisRange(x.FromPixel(box.Left), x.FromPixel(box.Right)),
                new AxisRange(y.FromPixel(box.Bottom), y.FromPixel(box.Top)),
                new AxisRange(y2.FromPixel(box.Bottom), y2.FromPixel(box.Top)));
        }

        _zoomBox = null;
        _drag = DragMode.None;
        e.Pointer.Capture(null);
        InvalidateVisual();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var area = PlotArea;
        var position = e.GetPosition(this);
        if (!area.Contains(position) || e.Delta.Y == 0)
        {
            return;
        }

        var factor = Math.Pow(ZoomStep, -e.Delta.Y);
        var onlyX = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var onlyY = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        SetView(
            onlyY ? XRange : XMap(area).Zoom(factor, position.X),
            onlyX ? YRange : YMap(area).Zoom(factor, position.Y),
            onlyX ? Y2Range : YMap(area, PlotAxis.Right).Zoom(factor, position.Y));
        e.Handled = true;
    }

    public bool HandlesShortcutKeys
    {
        get => GetValue(HandlesShortcutKeysProperty);
        set => SetValue(HandlesShortcutKeysProperty, value);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!HandlesShortcutKeys)
        {
            return;
        }

        if (e.Key == Key.Home)
        {
            AutoScale();
            e.Handled = true;
        }
        else if (e.Key == Key.C && e.KeyModifiers == KeyModifiers.None)
        {
            ShowCursors = !ShowCursors;
            e.Handled = true;
        }
    }

    /// <summary>Sets the view from a user action, within limits where the numbers still work.</summary>
    internal void SetView(AxisRange x, AxisRange y, AxisRange? y2 = null)
    {
        _viewIsUsers = true;
        if (IsUsable(x))
        {
            XRange = x;
        }

        if (IsUsable(y))
        {
            YRange = y;
        }

        if (y2 is { } right && IsUsable(right))
        {
            Y2Range = right;
        }
    }

    /// <summary>The x of the cursor trace's sample nearest <paramref name="x"/> (x itself without a trace).</summary>
    internal double Snap(double x)
    {
        if (EffectiveCursorTrace is not { } trace)
        {
            return x;
        }

        var i = TraceLookup.NearestSample(trace.Source, trace.Start, trace.Count, x);
        return i < 0 ? x : trace.Source.X(i);
    }

    private DragMode? CursorAt(Point position)
    {
        if (!ShowCursors)
        {
            return null;
        }

        var x = XMap(PlotArea);
        if (Cursor2 is { } c2 && Math.Abs(x.ToPixel(c2) - position.X) <= CursorGrab)
        {
            return DragMode.Cursor2;
        }

        return Cursor1 is { } c1 && Math.Abs(x.ToPixel(c1) - position.X) <= CursorGrab ? DragMode.Cursor1 : null;
    }

    private void UpdateReadout() =>
        Readout = ShowCursors && EffectiveCursorTrace is { } trace && Cursor1 is { } x1 && Cursor2 is { } x2
            ? CursorReadout.Compute(trace, x1, x2, XUnit, trace.Axis == PlotAxis.Right ? Y2Unit : YUnit, Y2Unit)
            : null;

    private static bool IsUsable(AxisRange range) =>
        range.Span > 1e-300 && range.Span > Math.Max(Math.Abs(range.Min), Math.Abs(range.Max)) * 1e-12 && range.Span < 1e300;

    private static float[] ToPixels(TracePoints points, AxisMapping x, AxisMapping y)
    {
        var xs = points.X;
        var ys = points.Y;
        var pixels = new float[xs.Length * 2];
        for (var i = 0; i < xs.Length; i++)
        {
            pixels[2 * i] = Clamp(x.ToPixel(xs[i]));
            pixels[(2 * i) + 1] = Clamp(y.ToPixel(ys[i]));
        }

        return pixels;

        // Far outside the view: keep the direction of the line but stay in float range.
        static float Clamp(double v) => double.IsNaN(v) ? float.NaN : (float)Math.Clamp(v, -1e6, 1e6);
    }

    private sealed class DrawOperation(Rect bounds, PlotFrame frame, FrameStats stats) : ICustomDrawOperation
    {
        public Rect Bounds => bounds;

        public bool HitTest(Point p) => bounds.Contains(p);

        public bool Equals(ICustomDrawOperation? other) => ReferenceEquals(this, other);

        public void Render(ImmediateDrawingContext context)
        {
            // Without Skia (a headless test with stub drawing) there is nothing to draw on.
            if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature)
            {
                return;
            }

            var started = Stopwatch.GetTimestamp();
            using var lease = feature.Lease();
            using var renderer = new SkiaTraceRenderer(lease.SkCanvas);
            PlotPainter.Paint(renderer, frame);
            stats.Painted(Stopwatch.GetElapsedTime(started));
        }

        public void Dispose()
        {
        }
    }
}
