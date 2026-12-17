using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Styling;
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

    // Room for tick labels around the plot area; fixed, so the plot does not jump while zooming.
    private static readonly Thickness Margins = new(72, 10, 18, 26);

    private const double ZoomStep = 1.2;
    private const double CursorGrab = 5;
    private const double YPadding = 0.05;

    private readonly Dictionary<PlotTrace, TracePoints> _points = [];
    private DragMode _drag;
    private Point _dragStart;
    private AxisRange _dragX, _dragY;
    private Rect? _zoomBox;
    private CursorReadout? _readout;

    /// <summary>True once the user zoomed or panned; new traces then keep the view.</summary>
    private bool _viewIsUsers;

    static WaveformPlot()
    {
        AffectsRender<WaveformPlot>(TracesProperty, XRangeProperty, YRangeProperty, XUnitProperty, YUnitProperty, MessageProperty,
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

    /// <summary>The trace the cursors use: <see cref="CursorTrace"/> if it is plotted, else the first.</summary>
    public PlotTrace? EffectiveCursorTrace =>
        Traces is not { Count: > 0 } traces ? null : CursorTrace is { } chosen && traces.Contains(chosen) ? chosen : traces[0];

    /// <summary>The rectangle the traces are drawn in, inside the axis labels.</summary>
    public Rect PlotArea => new Rect(Bounds.Size).Deflate(Margins);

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

    /// <summary>Fits the y axis to what is visible of the traces.</summary>
    public void AutoScaleY()
    {
        var y = MinMax.Empty;
        foreach (var trace in Traces ?? [])
        {
            y = y.Include(trace.YExtent(XRange));
        }

        if (!y.IsEmpty && double.IsFinite(y.Min) && double.IsFinite(y.Max))
        {
            YRange = new AxisRange(y.Min, y.Max).Pad(YPadding);
        }
    }

    public override void Render(DrawingContext context)
    {
        var frame = BuildFrame(Bounds.Size, TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);
        context.Custom(new DrawOperation(new Rect(Bounds.Size), frame));
    }

    /// <summary>Decimates the traces for the current view and size: the frame the render thread paints.</summary>
    internal PlotFrame BuildFrame(Size size, double renderScaling)
    {
        var area = new Rect(size).Deflate(Margins);
        var theme = ActualThemeVariant == ThemeVariant.Dark ? PlotTheme.Dark : PlotTheme.Light;
        var xRange = XRange;
        var yRange = YRange;
        var lines = new List<TraceLine>();
        if (area.Width > 1 && area.Height > 1)
        {
            // One column per physical pixel.
            var columns = Math.Max(1, (int)Math.Round(area.Width * renderScaling));
            var edges = new double[columns + 1];
            for (var k = 0; k <= columns; k++)
            {
                edges[k] = xRange.Min + (xRange.Span * k / columns);
            }

            var x = new AxisMapping(xRange, area.Left, area.Right);
            var y = new AxisMapping(yRange, area.Bottom, area.Top);
            var used = new HashSet<PlotTrace>();
            foreach (var trace in Traces ?? [])
            {
                used.Add(trace);
                if (!_points.TryGetValue(trace, out var points))
                {
                    _points[trace] = points = new TracePoints();
                }

                Decimator.Decimate(trace.Pyramid, trace.Start, trace.Count, edges, points);
                lines.Add(new TraceLine(ToPixels(points, x, y), points.Count * 2, trace.Color, trace.Thickness, trace.Dashed));
            }

            foreach (var stale in _points.Keys.Where(t => !used.Contains(t)).ToList())
            {
                _points.Remove(stale);
            }
        }

        return new PlotFrame(size, area, xRange, yRange,
            Ticks.Step(xRange, Math.Clamp((int)(area.Width / 90), 2, 20)),
            Ticks.Step(yRange, Math.Clamp((int)(area.Height / 40), 2, 20)),
            XUnit, YUnit, lines, theme, _zoomBox, Message, CursorMarks(area));
    }

    private List<CursorMark> CursorMarks(Rect area)
    {
        var marks = new List<CursorMark>();
        if (!ShowCursors || EffectiveCursorTrace is not { } trace)
        {
            return marks;
        }

        var x = new AxisMapping(XRange, area.Left, area.Right);
        var y = new AxisMapping(YRange, area.Bottom, area.Top);
        foreach (var (value, label) in new[] { (Cursor1, "1"), (Cursor2, "2") })
        {
            if (value is { } cx && XRange.Contains(cx))
            {
                var cy = TraceLookup.ValueAt(trace.Source, trace.Start, trace.Count, cx) is { } v && YRange.Contains(v) ? y.ToPixel(v) : double.NaN;
                marks.Add(new CursorMark(x.ToPixel(cx), cy, label, trace.Color));
            }
        }

        return marks;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ShowCursorsProperty && ShowCursors && (Cursor1 is null || Cursor2 is null || !XRange.Contains(Cursor1.Value) || !XRange.Contains(Cursor2.Value)))
        {
            // Start at a third and two thirds of the view.
            Cursor1 = Snap(XRange.Min + (XRange.Span / 3));
            Cursor2 = Snap(XRange.Min + (XRange.Span * 2 / 3));
        }

        if (change.Property == ShowCursorsProperty || change.Property == Cursor1Property || change.Property == Cursor2Property ||
            change.Property == CursorTraceProperty || change.Property == TracesProperty || change.Property == XUnitProperty || change.Property == YUnitProperty)
        {
            UpdateReadout();
        }

        if (change.Property == TracesProperty)
        {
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
            (_dragX, _dragY) = (XRange, YRange);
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
                var dx = (position.X - _dragStart.X) * _dragX.Span / area.Width;
                var dy = (position.Y - _dragStart.Y) * _dragY.Span / area.Height;
                SetView(_dragX.Shift(-dx), _dragY.Shift(dy));
                break;
            case DragMode.Box:
                _zoomBox = new Rect(_dragStart, position).Intersect(PlotArea);
                InvalidateVisual();
                break;
            case DragMode.Cursor1 or DragMode.Cursor2:
                var mapped = new AxisMapping(XRange, PlotArea.Left, PlotArea.Right);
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
                break;
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_drag == DragMode.Box && _zoomBox is { } box && box.Width > 4 && box.Height > 4)
        {
            var area = PlotArea;
            var x = new AxisMapping(XRange, area.Left, area.Right);
            var y = new AxisMapping(YRange, area.Bottom, area.Top);
            SetView(new AxisRange(x.FromPixel(box.Left), x.FromPixel(box.Right)), new AxisRange(y.FromPixel(box.Bottom), y.FromPixel(box.Top)));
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
        var x = new AxisMapping(XRange, area.Left, area.Right);
        var y = new AxisMapping(YRange, area.Bottom, area.Top);
        var onlyX = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var onlyY = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        SetView(
            onlyY ? XRange : XRange.Zoom(factor, x.FromPixel(position.X)),
            onlyX ? YRange : YRange.Zoom(factor, y.FromPixel(position.Y)));
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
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
    internal void SetView(AxisRange x, AxisRange y)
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

        var x = new AxisMapping(XRange, PlotArea.Left, PlotArea.Right);
        if (Cursor2 is { } c2 && Math.Abs(x.ToPixel(c2) - position.X) <= CursorGrab)
        {
            return DragMode.Cursor2;
        }

        return Cursor1 is { } c1 && Math.Abs(x.ToPixel(c1) - position.X) <= CursorGrab ? DragMode.Cursor1 : null;
    }

    private void UpdateReadout() =>
        Readout = ShowCursors && EffectiveCursorTrace is { } trace && Cursor1 is { } x1 && Cursor2 is { } x2
            ? CursorReadout.Compute(trace, x1, x2, XUnit, YUnit)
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

    private sealed class DrawOperation(Rect bounds, PlotFrame frame) : ICustomDrawOperation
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

            using var lease = feature.Lease();
            using var renderer = new SkiaTraceRenderer(lease.SkCanvas);
            PlotPainter.Paint(renderer, frame);
        }

        public void Dispose()
        {
        }
    }
}
