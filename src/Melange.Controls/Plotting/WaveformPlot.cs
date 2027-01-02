using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Melange.Controls.Export;
using Melange.Results.Decimation;

namespace Melange.Controls.Plotting;

/// <summary>
/// A waveform plot drawn directly on Avalonia's Skia canvas (docs/architecture/06-results.md).
/// Each frame decimates the visible part of every trace to a few points per pixel column, so the
/// cost does not depend on the number of samples.
/// </summary>
/// <remarks>
/// Mouse: wheel zooms around the pointer (Ctrl: x only, Shift: y only), left drag pans, right
/// drag or Ctrl + left drag zooms to a box, double click autoscales. Over the lanes only the x axis moves. Keys: Home autoscales.
/// </remarks>
public sealed class WaveformPlot : Control
{
    public static readonly StyledProperty<IReadOnlyList<PlotTrace>?> TracesProperty =
        AvaloniaProperty.Register<WaveformPlot, IReadOnlyList<PlotTrace>?>(nameof(Traces));

    /// <summary>Digital signals, drawn on a line each below the traces, with the same x axis.</summary>
    public static readonly StyledProperty<IReadOnlyList<PlotLane>?> LanesProperty =
        AvaloniaProperty.Register<WaveformPlot, IReadOnlyList<PlotLane>?>(nameof(Lanes));

    public static readonly StyledProperty<AxisRange> XRangeProperty =
        AvaloniaProperty.Register<WaveformPlot, AxisRange>(nameof(XRange), new AxisRange(0, 1), defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    public static readonly StyledProperty<AxisRange> YRangeProperty =
        AvaloniaProperty.Register<WaveformPlot, AxisRange>(nameof(YRange), new AxisRange(0, 1), defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    /// <summary>The right y axis, for traces on <see cref="PlotAxis.Right"/> (the phase of AC results).</summary>
    public static readonly StyledProperty<AxisRange> Y2RangeProperty =
        AvaloniaProperty.Register<WaveformPlot, AxisRange>(nameof(Y2Range), new AxisRange(-180, 180), defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    /// <summary>The y axis of the plot below, for traces on <see cref="PlotAxis.Below"/>.</summary>
    public static readonly StyledProperty<AxisRange> Y3RangeProperty =
        AvaloniaProperty.Register<WaveformPlot, AxisRange>(nameof(Y3Range), new AxisRange(0, 1), defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    public static readonly StyledProperty<string> Y3UnitProperty =
        AvaloniaProperty.Register<WaveformPlot, string>(nameof(Y3Unit), "");

    /// <summary>
    /// Draws the traces of the right axis in a pane of their own below the others, with the same x axis: a Bode plot's
    /// magnitude over its phase. Has no effect while no trace is on the right axis.
    /// </summary>
    public static readonly StyledProperty<bool> StackedAxesProperty =
        AvaloniaProperty.Register<WaveformPlot, bool>(nameof(StackedAxes));

    public static readonly StyledProperty<bool> XLogarithmicProperty =
        AvaloniaProperty.Register<WaveformPlot, bool>(nameof(XLogarithmic));

    /// <summary>
    /// The x range the traces will have once they are complete, while they still grow: fitting the view shows all of it, so
    /// the curves run into a plot that stands still. Null when the traces are complete.
    /// </summary>
    public static readonly StyledProperty<AxisRange?> ExpectedXRangeProperty =
        AvaloniaProperty.Register<WaveformPlot, AxisRange?>(nameof(ExpectedXRange));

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

    /// <summary>The lane under the pointer; null for none.</summary>
    public static readonly DirectProperty<WaveformPlot, PlotLane?> HoveredLaneProperty =
        AvaloniaProperty.RegisterDirect<WaveformPlot, PlotLane?>(nameof(HoveredLane), p => p.HoveredLane);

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
    internal static readonly Thickness Margins = new(72, 10, 18, 26);
    private static readonly Thickness MarginsWithRightAxis = new(72, 10, 64, 26);

    /// <summary>Between the two panes of stacked axes.</summary>
    private const double PaneGap = 10;

    /// <summary>The part of the height that the plot of a third unit gets.</summary>
    private const double BelowShare = 0.36;

    /// <summary>The upper pane's part of the height of stacked axes.</summary>
    private const double UpperShare = 0.58;

    /// <summary>The height of a lane, and of one in a plot with nothing else, when there is room.</summary>
    private const double LaneHeight = 24;
    private const double LaneHeightAlone = 44;

    /// <summary>The part of the height that lanes leave to the traces at least.</summary>
    private const double LanesShare = 0.5;

    /// <summary>How far a cursor is pulled to a change of the lane it is moved over, in pixels.</summary>
    private const double LaneGrab = 8;

    internal const double ZoomStep = 1.2;
    internal const double CursorGrab = 5;
    private const double YPadding = 0.05;

    private readonly Dictionary<PlotTrace, TracePoints> _points = [];
    private readonly Dictionary<PlotTrace, ((AxisRange X, bool Logarithmic, int Columns) View, Envelope Envelope)> _envelopes = [];

    /// <summary>How strongly a band is filled; the grid and other traces stay visible through it.</summary>
    private const byte BandAlpha = 60;
    private DragMode _drag;
    private PlotPane _dragPane;
    private Point _dragStart;
    private AxisRange _dragX, _dragY, _dragY2, _dragY3;
    private Rect? _zoomBox;
    private CursorReadout? _readout;
    private readonly FrameStats _stats = new();

    /// <summary>True once the user zoomed or panned; new traces then keep the view.</summary>
    private bool _viewIsUsers;

    static WaveformPlot()
    {
        AffectsRender<WaveformPlot>(ShowFrameTimeProperty, TracesProperty, LanesProperty, XRangeProperty, YRangeProperty, Y2RangeProperty, Y3RangeProperty, Y3UnitProperty, StackedAxesProperty, XLogarithmicProperty, XUnitProperty, YUnitProperty, Y2UnitProperty, MessageProperty,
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

    public IReadOnlyList<PlotLane>? Lanes
    {
        get => GetValue(LanesProperty);
        set => SetValue(LanesProperty, value);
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

    public AxisRange Y3Range
    {
        get => GetValue(Y3RangeProperty);
        set => SetValue(Y3RangeProperty, value);
    }

    public string Y3Unit
    {
        get => GetValue(Y3UnitProperty);
        set => SetValue(Y3UnitProperty, value);
    }

    public bool StackedAxes
    {
        get => GetValue(StackedAxesProperty);
        set => SetValue(StackedAxesProperty, value);
    }

    /// <summary>A logarithmic x axis (decades); ignored while the x range is not positive.</summary>
    public bool XLogarithmic
    {
        get => GetValue(XLogarithmicProperty);
        set => SetValue(XLogarithmicProperty, value);
    }

    public AxisRange? ExpectedXRange
    {
        get => GetValue(ExpectedXRangeProperty);
        set => SetValue(ExpectedXRangeProperty, value);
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

    private PlotLane? _hoveredLane;

    public PlotLane? HoveredLane
    {
        get => _hoveredLane;
        private set => SetAndRaise(HoveredLaneProperty, ref _hoveredLane, value);
    }

    /// <summary>The lane at a point; null for none.</summary>
    public PlotLane? LaneAt(Point position) => LanesArea is { } area && area.Contains(position) && Lanes is { Count: > 0 } lanes
        ? lanes[Math.Clamp((int)((position.Y - area.Top) / area.Height * lanes.Count), 0, lanes.Count - 1)]
        : null;

    /// <summary>How near the pointer must be to a line to hover its trace, in pixels.</summary>
    internal const double TraceGrab = 6;

    /// <summary>The trace whose line passes nearest <paramref name="position"/>, within a few pixels; null for none.</summary>
    public PlotTrace? TraceAt(Point position)
    {
        var area = PlotArea;
        if (Traces is not { Count: > 0 } traces || PaneAt(position) is not { } pane)
        {
            return null;
        }

        var x = XMap(area);
        var at = x.FromPixel(position.X);
        PlotTrace? best = null;
        var bestDistance = TraceGrab;
        foreach (var trace in traces.Where(t => PaneOf(t.Axis) == pane))
        {
            var i = TraceLookup.NearestSample(trace.Source, trace.Start, trace.Count, at);
            if (i < 0)
            {
                continue;
            }

            var y = YMap(PaneFor(trace.Axis), trace.Axis);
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
    internal static double Distance(Point p, Point a, Point b)
    {
        var (dx, dy) = (b.X - a.X, b.Y - a.Y);
        var length = (dx * dx) + (dy * dy);
        var t = length == 0 ? 0 : Math.Clamp((((p.X - a.X) * dx) + ((p.Y - a.Y) * dy)) / length, 0, 1);
        var (cx, cy) = (a.X + (t * dx) - p.X, a.Y + (t * dy) - p.Y);
        var d = Math.Sqrt((cx * cx) + (cy * cy));
        return double.IsNaN(d) ? double.PositiveInfinity : d;
    }

    /// <summary>The trace the cursors use: <see cref="CursorTrace"/> or the one that took its place, if it is plotted, else the first.</summary>
    public PlotTrace? EffectiveCursorTrace =>
        Traces is not { Count: > 0 } traces ? null : Same(traces, _chosenTrace) ?? traces[0];

    // The last trace that was chosen; a list bound to CursorTrace lets go of it when the traces are replaced.
    private PlotTrace? _chosenTrace;

    /// <summary>The trace, or the one with its name in a list that replaced the list it was in; null when it is gone.</summary>
    internal static PlotTrace? Same(IReadOnlyList<PlotTrace> traces, PlotTrace? trace) =>
        trace is null ? null : traces.Contains(trace) ? trace : traces.FirstOrDefault(t => t.Name == trace.Name && t.Label == trace.Label);

    /// <summary>The rectangle the traces are drawn in, inside the axis labels; the upper pane of stacked axes.</summary>
    public Rect PlotArea => PanesFor(Bounds.Size).Upper;

    /// <summary>The pane of the right axis' traces when they have their own below the others, else null.</summary>
    public Rect? LowerPlotArea => PanesFor(Bounds.Size).Lower;

    /// <summary>The pane of the traces on <see cref="PlotAxis.Below"/>; null when there are none.</summary>
    public Rect? BelowPlotArea => PanesFor(Bounds.Size).Below;

    /// <summary>The rectangle around the lanes; null when there are none.</summary>
    public Rect? LanesArea => PanesFor(Bounds.Size).Lanes;

    /// <summary>Whether any trace is in the plot below.</summary>
    public bool HasBelow => Traces?.Any(t => t.Axis == PlotAxis.Below) == true;

    /// <summary>Whether two panes are shown: stacked axes were asked for and there is something for the lower one.</summary>
    public bool IsStacked => StackedAxes && HasRightAxis;

    /// <summary>Whether any trace uses the right y axis.</summary>
    public bool HasRightAxis => Traces?.Any(t => t.Axis == PlotAxis.Right) == true;

    /// <summary>Fits the view to the traces: their whole x span, and the y span of what is visible.</summary>
    public void AutoScale()
    {
        _viewIsUsers = false;
        var traces = Traces ?? [];
        AxisRange? x = null;
        foreach (var extent in traces.Select(t => t.XExtent()).Concat((Lanes ?? []).Select(l => l.XExtent())).OfType<AxisRange>())
        {
            x = x is { } r ? new AxisRange(Math.Min(r.Min, extent.Min), Math.Max(r.Max, extent.Max)) : extent;
        }

        // The lanes of a run that goes on are empty, and show where it ends all the same.
        x ??= Lanes is { Count: > 0 } ? ExpectedXRange : null;
        if (x is null)
        {
            return;
        }

        XRange = ExpectedXRange is { } all ? new AxisRange(Math.Min(x.Value.Min, all.Min), Math.Max(x.Value.Max, all.Max)) : x.Value;
        AutoScaleY();
    }

    /// <summary>Fits the y axes to what is visible of the traces.</summary>
    public void AutoScaleY()
    {
        YRange = Fit(PlotAxis.Left) ?? YRange;
        Y2Range = Fit(PlotAxis.Right) ?? Y2Range;
        Y3Range = Fit(PlotAxis.Below) ?? Y3Range;

        AxisRange? Fit(PlotAxis axis)
        {
            var extent = MinMax.Empty;
            foreach (var trace in (Traces ?? []).Where(t => t.Axis == axis))
            {
                extent = extent.Include(trace.YExtent(XRange));
            }

            return !extent.IsEmpty && double.IsFinite(extent.Min) && double.IsFinite(extent.Max) ? new AxisRange(extent.Min, extent.Max).Pad(YPadding) : null;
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

    /// <summary>
    /// The plot as it is now (view, cursors, panes) as a picture for a file, with its title and legend above it and always in
    /// the colours of the light theme. For the UI thread.
    /// </summary>
    /// <param name="title">Shown at the top.</param>
    /// <param name="legend">The traces' names and colours, which the plot itself does not show.</param>
    /// <param name="notes">Lines of text below the legend.</param>
    public Picture ToPicture(string title, IReadOnlyList<PlotLegendEntry> legend, IReadOnlyList<string> notes)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(legend);
        ArgumentNullException.ThrowIfNull(notes);
        var shown = _theme;
        try
        {
            _theme = PlotTheme.Light;
            var size = new Size(Math.Max(Bounds.Width, MinPictureSize.Width), Math.Max(Bounds.Height, MinPictureSize.Height));
            var frame = BuildFrame(size, PictureScaling) with { ZoomBox = null, Message = null };
            if (ShowCursors && Readout is { } readout)
            {
                notes = [.. notes, $"{(readout.HasTrace ? readout.TraceName : "Cursors")}: {string.Join(";  ", readout.Rows.Select(r => $"{r.Label} {r.Value}"))}"];
            }

            return PlotPicture.Of(frame, title, legend, notes);
        }
        finally
        {
            _theme = shown;
        }
    }

    internal static readonly Size MinPictureSize = new(640, 400);

    /// <summary>Traces are decimated to this many columns per pixel in a picture, which is often shown larger than on screen.</summary>
    internal const double PictureScaling = 2;

    /// <summary>Decimates the traces for the current view and size: the frame the render thread paints.</summary>
    internal PlotFrame BuildFrame(Size size, double renderScaling)
    {
        var panes = PanesFor(size);
        var (area, lower, below, laneArea) = panes;
        var theme = PlotColours;
        var xRange = XRange;
        var yRange = YRange;
        var x = XMap(area);
        var lines = new List<TraceLine>();
        var bands = new List<BandArea>();
        LanesFrame? lanes = null;
        if (laneArea is { } around && Lanes is { Count: > 0 } shownLanes)
        {
            var height = around.Height / shownLanes.Count;
            lanes = new LanesFrame(around, area.Width > 1
                ? [.. shownLanes.Select((l, i) => LaneDrawing.Draw(l, new Rect(around.X, around.Y + (i * height), around.Width, height), x, 1 / renderScaling, theme.Unknown))]
                : []);
        }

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
            foreach (var trace in (Traces ?? []).OrderBy(t => t.OnTop))
            {
                used.Add(trace);
                if (!_points.TryGetValue(trace, out var points))
                {
                    _points[trace] = points = new TracePoints();
                }

                if (trace.Band.Count > 0)
                {
                    bands.AddRange(BandAreas(EnvelopeOf(trace, x, area, edges), area, YMap(panes.Of(trace.Axis), trace.Axis),
                        Color.FromArgb(BandAlpha, trace.Color.R, trace.Color.G, trace.Color.B), PaneOf(trace.Axis)));
                }

                Decimator.Decimate(trace.Pyramid, trace.Start, trace.Count, edges, points);
                lines.Add(new TraceLine(ToPixels(points, x, YMap(panes.Of(trace.Axis), trace.Axis)), points.Count * 2, trace.Color, trace.Thickness, trace.Dashed && lower is null, points.IsRaw, PaneOf(trace.Axis)));
            }

            foreach (var stale in _points.Keys.Where(t => !used.Contains(t)).ToList())
            {
                _points.Remove(stale);
                _envelopes.Remove(stale);
            }
        }

        var maxXLabels = Math.Clamp((int)(area.Width / 90), 2, 20);
        var maxYLabels = Math.Clamp((int)(area.Height / 40), 2, 20);
        var maxY2Labels = Math.Clamp((int)((lower ?? area).Height / 40), 2, 20);
        var xTicks = x.IsLogarithmic
            ? Ticks.Logarithmic(xRange, maxXLabels)
            : LinearTicks(xRange, maxXLabels);
        var y2Ticks = HasRightAxis ? LinearTicks(Y2Range, maxY2Labels) : null;
        return new PlotFrame(size, area, xRange, yRange, x.IsLogarithmic, xTicks, LinearTicks(yRange, maxYLabels),
            XUnit, YUnit, lines, theme, _zoomBox, Message, CursorMarks(panes), HasRightAxis ? Y2Range : null, y2Ticks, Y2Unit, LowerArea: lower, Bands: bands,
            Below: below is { } third ? new PaneFrame(third, Y3Range, LinearTicks(Y3Range, Math.Clamp((int)(third.Height / 40), 2, 20)), Y3Unit) : null,
            Lanes: lanes);
    }

    /// <summary>The band of a trace's runs per pixel column; kept until the x axis changes, because it goes through every run.</summary>
    private Envelope EnvelopeOf(PlotTrace trace, AxisMapping x, Rect area, double[] edges)
    {
        var columns = edges.Length - 1;
        var view = (XRange, XLogarithmic, columns);
        if (_envelopes.TryGetValue(trace, out var kept) && kept.View == view)
        {
            return kept.Envelope;
        }

        var envelope = new Envelope(columns);
        var points = new TracePoints();
        foreach (var (start, count) in trace.Band)
        {
            Decimator.Decimate(trace.Pyramid, start, count, edges, points);
            envelope.Add(points, value => (x.ToPixel(value) - area.Left) / area.Width * columns);
        }

        _envelopes[trace] = (view, envelope);
        return envelope;
    }

    /// <summary>The band as polygons: one, or more when the runs have gaps.</summary>
    private static IEnumerable<BandArea> BandAreas(Envelope envelope, Rect area, AxisMapping y, Color color, PlotPane pane)
    {
        var width = area.Width / envelope.Columns;
        for (var k = 0; k < envelope.Columns; k++)
        {
            var first = k;
            while (k < envelope.Columns && envelope.Low[k] <= envelope.High[k])
            {
                k++;
            }

            if (k == first)
            {
                continue;
            }

            // Along the top to the right, and back along the bottom; the outer columns reach their outer edges.
            var corners = new List<float>((k - first + 2) * 4);
            Add(first, envelope.High, 0);
            for (var c = first; c < k; c++)
            {
                Add(c, envelope.High, 0.5);
            }

            Add(k - 1, envelope.High, 1);
            Add(k - 1, envelope.Low, 1);
            for (var c = k - 1; c >= first; c--)
            {
                Add(c, envelope.Low, 0.5);
            }

            Add(first, envelope.Low, 0);
            yield return new BandArea([.. corners], color, pane);

            void Add(int column, ReadOnlySpan<double> values, double part)
            {
                corners.Add((float)(area.Left + ((column + part) * width)));
                corners.Add((float)Math.Clamp(y.ToPixel(values[column]), -1e6, 1e6));
            }
        }
    }

    private static IReadOnlyList<Tick> LinearTicks(AxisRange range, int maxLabels)
    {
        var step = Ticks.Step(range, maxLabels);
        return [.. Ticks.Linear(range, step).Select(v => new Tick(v, true, step))];
    }

    /// <summary>The panes a plot is divided in, from top to bottom.</summary>
    private readonly record struct Panes(Rect Upper, Rect? Lower, Rect? Below, Rect? Lanes)
    {
        /// <summary>The rectangle an axis' traces are drawn in.</summary>
        public Rect Of(PlotAxis axis) => axis switch
        {
            PlotAxis.Right => Lower ?? Upper,
            PlotAxis.Below => Below ?? Upper,
            _ => Upper,
        };
    }

    private Panes PanesFor(Size size)
    {
        var all = new Rect(size).Deflate(HasRightAxis && !IsStacked ? MarginsWithRightAxis : Margins);
        Rect? below = null;
        Rect? lanes = null;
        if (Lanes is { Count: > 0 } shown)
        {
            if (Traces is not { Count: > 0 })
            {
                // The plot of the traces has no height then, but still tells where the x axis starts and ends.
                return new Panes(all.WithHeight(0), null, null, all.WithHeight(Math.Min(all.Height, shown.Count * LaneHeightAlone)));
            }

            var height = Math.Round(Math.Min(shown.Count * LaneHeight, (all.Height - PaneGap) * LanesShare));
            if (height > 0)
            {
                lanes = new Rect(all.X, all.Bottom - height, all.Width, height);
                all = all.WithHeight(all.Height - height - PaneGap);
            }
        }

        if (HasBelow)
        {
            (all, below) = Split(all, 1 - BelowShare);
        }

        if (!IsStacked)
        {
            return new Panes(all, null, below, lanes);
        }

        var (upper, lower) = Split(all, UpperShare);
        return new Panes(upper, lower, below, lanes);

        static (Rect, Rect) Split(Rect area, double share)
        {
            var height = Math.Max(0, Math.Round((area.Height - PaneGap) * share));
            return (area.WithHeight(height), new Rect(area.X, area.Y + height + PaneGap, area.Width, Math.Max(0, area.Height - height - PaneGap)));
        }
    }

    /// <summary>The rectangle an axis' traces are drawn in.</summary>
    private Rect PaneFor(PlotAxis axis) => PanesFor(Bounds.Size).Of(axis);

    /// <summary>The pane an axis' traces are in.</summary>
    private PlotPane PaneOf(PlotAxis axis) =>
        axis == PlotAxis.Below ? PlotPane.Below : axis == PlotAxis.Right && IsStacked ? PlotPane.Lower : PlotPane.Main;

    /// <summary>The pane under a point; null outside.</summary>
    private PlotPane? PaneAt(Point position)
    {
        var panes = PanesFor(Bounds.Size);
        return panes.Upper.Contains(position) ? PlotPane.Main
            : panes.Lower?.Contains(position) == true ? PlotPane.Lower
            : panes.Below?.Contains(position) == true ? PlotPane.Below
            : panes.Lanes?.Contains(position) == true ? PlotPane.Lanes
            : null;
    }

    private AxisMapping XMap(Rect area) => new(XRange, area.Left, area.Right, XLogarithmic);

    private AxisMapping YMap(Rect area, PlotAxis axis = PlotAxis.Left) =>
        new(axis switch { PlotAxis.Right => Y2Range, PlotAxis.Below => Y3Range, _ => YRange }, area.Bottom, area.Top);

    private List<CursorMark> CursorMarks(Panes panes)
    {
        var marks = new List<CursorMark>();
        var trace = EffectiveCursorTrace;
        if (!ShowCursors || (trace is null && panes.Lanes is null))
        {
            return marks;
        }

        var x = XMap(panes.Upper);
        foreach (var (value, label) in new[] { (Cursor1, "1"), (Cursor2, "2") })
        {
            if (value is { } cx && XRange.Contains(cx))
            {
                // In a pane of its own the paired trace (the phase) has a marker too.
                marks.Add(new CursorMark(x.ToPixel(cx), MarkerIn(PlotPane.Main, cx), label, trace?.Color ?? default, MarkerIn(PlotPane.Lower, cx), MarkerIn(PlotPane.Below, cx)));
            }
        }

        return marks;

        double MarkerIn(PlotPane pane, double cx) =>
            trace is null ? double.NaN
            : PaneOf(trace.Axis) == pane ? MarkerOf(trace, cx)
            : trace.Paired is { } paired && PaneOf(paired.Axis) == pane ? MarkerOf(paired, cx)
            : double.NaN;

        double MarkerOf(PlotTrace t, double cx)
        {
            var y = YMap(panes.Of(t.Axis), t.Axis);
            return TraceLookup.ValueAt(t.Source, t.Start, t.Count, cx) is { } v && y.Range.Contains(v) ? y.ToPixel(v) : double.NaN;
        }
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

        if (change.Property == CursorTraceProperty && CursorTrace is { } chosen)
        {
            _chosenTrace = chosen;
        }

        if (change.Property == ShowCursorsProperty || change.Property == Cursor1Property || change.Property == Cursor2Property ||
            change.Property == CursorTraceProperty || change.Property == TracesProperty || change.Property == LanesProperty || change.Property == XUnitProperty ||
            change.Property == YUnitProperty || change.Property == Y2UnitProperty || change.Property == Y3UnitProperty)
        {
            UpdateReadout();
        }

        if (change.Property == LanesProperty)
        {
            HoveredLane = HoveredLane is { } lane ? Lanes?.FirstOrDefault(l => l.Name == lane.Name && l.Detail == lane.Detail) : null;
        }

        if (change.Property == TracesProperty || change.Property == LanesProperty)
        {
            if (HoveredTrace is { } hovered && Traces?.Contains(hovered) != true)
            {
                HoveredTrace = Traces is { } now ? Same(now, hovered) : null;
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
        else if (change.Property == ExpectedXRangeProperty && !_viewIsUsers)
        {
            AutoScale();
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var point = e.GetCurrentPoint(this);
        if (PaneAt(point.Position) is not { } pane)
        {
            return;
        }

        _dragPane = pane;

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
            (_dragX, _dragY, _dragY2, _dragY3) = (XRange, YRange, Y2Range, Y3Range);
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
                    Moves(PlotAxis.Left) ? new AxisMapping(_dragY, area.Bottom, area.Top).Pan(dy) : _dragY,
                    Moves(PlotAxis.Right) ? new AxisMapping(_dragY2, PaneFor(PlotAxis.Right).Bottom, PaneFor(PlotAxis.Right).Top).Pan(dy) : _dragY2,
                    Moves(PlotAxis.Below) ? new AxisMapping(_dragY3, PaneFor(PlotAxis.Below).Bottom, PaneFor(PlotAxis.Below).Top).Pan(dy) : _dragY3);
                break;
            case DragMode.Box:
                _zoomBox = _dragPane == PlotPane.Lanes && LanesArea is { } lanes
                    ? new Rect(_dragStart, position).Intersect(lanes).WithY(lanes.Y).WithHeight(lanes.Height)
                    : new Rect(_dragStart, position).Intersect(PaneFor(_dragPane switch { PlotPane.Lower => PlotAxis.Right, PlotPane.Below => PlotAxis.Below, _ => PlotAxis.Left }));
                InvalidateVisual();
                break;
            case DragMode.Cursor1 or DragMode.Cursor2:
                var mapped = XMap(PlotArea);
                var over = mapped.FromPixel(Math.Clamp(position.X, PlotArea.Left, PlotArea.Right));
                var at = LaneAt(position) is { } under ? SnapTo(under, over, mapped) : Snap(over);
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
                HoveredLane = LaneAt(position);
                break;
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        HoveredTrace = null;
        HoveredLane = null;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_drag == DragMode.Box && _zoomBox is { } box && box.Width > 4 && box.Height > 4)
        {
            var area = PlotArea;
            var x = XMap(area);
            var y = YMap(area);
            var y2 = YMap(PaneFor(PlotAxis.Right), PlotAxis.Right);
            var y3 = YMap(PaneFor(PlotAxis.Below), PlotAxis.Below);
            SetView(
                new AxisRange(x.FromPixel(box.Left), x.FromPixel(box.Right)),
                Moves(PlotAxis.Left) ? new AxisRange(y.FromPixel(box.Bottom), y.FromPixel(box.Top)) : YRange,
                Moves(PlotAxis.Right) ? new AxisRange(y2.FromPixel(box.Bottom), y2.FromPixel(box.Top)) : Y2Range,
                Moves(PlotAxis.Below) ? new AxisRange(y3.FromPixel(box.Bottom), y3.FromPixel(box.Top)) : Y3Range);
        }

        _zoomBox = null;
        _drag = DragMode.None;
        e.Pointer.Capture(null);
        InvalidateVisual();
    }

    /// <summary>Whether a gesture that started in the current pane changes an axis: those of that pane.</summary>
    private bool Moves(PlotAxis axis) => PaneOf(axis) == _dragPane;

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var area = PlotArea;
        var position = e.GetPosition(this);
        if (PaneAt(position) is not { } pane || e.Delta.Y == 0)
        {
            return;
        }

        _dragPane = pane;

        var factor = Math.Pow(ZoomStep, -e.Delta.Y);
        var onlyX = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var onlyY = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        SetView(
            onlyY ? XRange : XMap(area).Zoom(factor, position.X),
            onlyX || !Moves(PlotAxis.Left) ? YRange : YMap(area).Zoom(factor, position.Y),
            onlyX || !Moves(PlotAxis.Right) ? Y2Range : YMap(PaneFor(PlotAxis.Right), PlotAxis.Right).Zoom(factor, position.Y),
            onlyX || !Moves(PlotAxis.Below) ? Y3Range : YMap(PaneFor(PlotAxis.Below), PlotAxis.Below).Zoom(factor, position.Y));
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
    internal void SetView(AxisRange x, AxisRange y, AxisRange? y2 = null, AxisRange? y3 = null)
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

        if (y3 is { } below && IsUsable(below))
        {
            Y3Range = below;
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

    /// <summary>The change of a lane nearest <paramref name="x"/>, within a few pixels; else <paramref name="x"/> itself.</summary>
    private static double SnapTo(PlotLane lane, double x, AxisMapping map)
    {
        var wave = lane.Wave;
        var best = x;
        var distance = LaneGrab;
        var at = wave.IndexAt(x);
        for (var i = Math.Max(at, 1); i <= at + 1 && i < wave.Count; i++)
        {
            var away = Math.Abs(map.ToPixel(wave.Times[i]) - map.ToPixel(x));
            if (away <= distance)
            {
                (best, distance) = (wave.Times[i], away);
            }
        }

        return best;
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

    private void UpdateReadout()
    {
        var lanes = Lanes ?? [];
        if (!ShowCursors || Cursor1 is not { } x1 || Cursor2 is not { } x2 || (EffectiveCursorTrace is null && lanes.Count == 0))
        {
            Readout = null;
            return;
        }

        var readout = EffectiveCursorTrace is { } trace
            ? CursorReadout.Compute(trace, x1, x2, XUnit, trace.Axis switch { PlotAxis.Right => Y2Unit, PlotAxis.Below => Y3Unit, _ => YUnit }, Y2Unit)
            : CursorReadout.Positions(x1, x2, XUnit);
        Readout = readout with { Lanes = [.. lanes.Select(l => (l.ToString(), l.TextAt(x1), l.TextAt(x2)))] };
    }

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

    /// <summary>Paints a frame on Avalonia's Skia canvas.</summary>
    internal sealed class DrawOperation(Rect bounds, PlotFrame frame, FrameStats stats) : ICustomDrawOperation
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
