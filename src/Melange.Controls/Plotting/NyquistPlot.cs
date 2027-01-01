using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Melange.Controls.Export;
using Melange.Results.Decimation;

namespace Melange.Controls.Plotting;

/// <summary>
/// The complex traces of an AC result as curves in the complex plane, with frequency running along them: a Nyquist plot
/// (docs/architecture/06-results.md). It takes the same traces as <see cref="WaveformPlot"/> and leaves out the real ones.
/// Both axes always have the same scale, so the circle of gain 1 is round.
/// </summary>
/// <remarks>
/// Mouse: wheel zooms around the pointer, left drag pans, right drag or Ctrl + left drag zooms to a box, double click
/// autoscales, and a cursor is dragged along its curve.
/// </remarks>
public sealed class NyquistPlot : Control
{
    public static readonly StyledProperty<IReadOnlyList<PlotTrace>?> TracesProperty =
        AvaloniaProperty.Register<NyquistPlot, IReadOnlyList<PlotTrace>?>(nameof(Traces));

    public static readonly StyledProperty<double> CriticalPointProperty =
        AvaloniaProperty.Register<NyquistPlot, double>(nameof(CriticalPoint), -1);

    public static readonly StyledProperty<SmithChart?> SmithProperty =
        AvaloniaProperty.Register<NyquistPlot, SmithChart?>(nameof(Smith));

    public static readonly StyledProperty<string?> MessageProperty =
        AvaloniaProperty.Register<NyquistPlot, string?>(nameof(Message));

    public static readonly StyledProperty<bool> ShowCursorsProperty =
        AvaloniaProperty.Register<NyquistPlot, bool>(nameof(ShowCursors));

    public static readonly StyledProperty<double?> Cursor1Property =
        AvaloniaProperty.Register<NyquistPlot, double?>(nameof(Cursor1), defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    public static readonly StyledProperty<double?> Cursor2Property =
        AvaloniaProperty.Register<NyquistPlot, double?>(nameof(Cursor2), defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    public static readonly StyledProperty<PlotTrace?> CursorTraceProperty =
        AvaloniaProperty.Register<NyquistPlot, PlotTrace?>(nameof(CursorTrace));

    public static readonly DirectProperty<NyquistPlot, IReadOnlyList<ReadoutRow>> ReadoutProperty =
        AvaloniaProperty.RegisterDirect<NyquistPlot, IReadOnlyList<ReadoutRow>>(nameof(Readout), p => p.Readout);

    public static readonly DirectProperty<NyquistPlot, PlotTrace?> HoveredTraceProperty =
        AvaloniaProperty.RegisterDirect<NyquistPlot, PlotTrace?>(nameof(HoveredTrace), p => p.HoveredTrace);

    /// <summary>How strongly the curve at negative frequencies is drawn.</summary>
    private const double MirrorStrength = 0.45;

    /// <summary>How strongly the runs of a tolerance analysis are drawn behind the nominal one.</summary>
    private const double RunStrength = 0.3;

    /// <summary>Curves that stay smaller than this are no loop gains near -1: fitting the view does not make room for that point.</summary>
    private const double SmallCurve = 0.2;

    private const double FitPadding = 1.1;

    /// <summary>The same for a Smith chart, which has labels around it.</summary>
    private const double SmithPadding = 1.18;

    private List<Curve>? _curves;
    private Bounds2? _extent;
    private View? _view;
    private bool _isAtCriticalPoint;
    private DragMode _drag;
    private Point _dragStart;
    private View _dragView;
    private Rect? _zoomBox;
    private Hover? _hover;
    private PlotTheme? _theme;
    private PlotTrace? _hoveredTrace;
    private PlotTrace? _chosenTrace;
    private IReadOnlyList<ReadoutRow> _readout = [];
    private readonly FrameStats _stats = new();

    static NyquistPlot()
    {
        AffectsRender<NyquistPlot>(TracesProperty, CriticalPointProperty, SmithProperty, MessageProperty, ShowCursorsProperty, Cursor1Property, Cursor2Property, CursorTraceProperty);
        FocusableProperty.OverrideDefaultValue<NyquistPlot>(true);
        ClipToBoundsProperty.OverrideDefaultValue<NyquistPlot>(true);
    }

    private enum DragMode
    {
        None,
        Pan,
        Box,
        Cursor1,
        Cursor2,
    }

    /// <summary>One line: a trace, or a run of its band, which is drawn thin.</summary>
    private sealed record Curve(PlotTrace Trace, Complex[] Values, bool IsRun);

    /// <summary>What is seen: the value in the middle, and the size of a pixel on both axes.</summary>
    private readonly record struct View(double Re, double Im, double PerPixel);

    private readonly record struct Bounds2(double MinRe, double MaxRe, double MaxIm);

    private readonly record struct Hover(PlotTrace Trace, int Index, bool Mirrored);

    /// <summary>The same traces a <see cref="WaveformPlot"/> takes.</summary>
    public IReadOnlyList<PlotTrace>? Traces
    {
        get => GetValue(TracesProperty);
        set => SetValue(TracesProperty, value);
    }

    /// <summary>The point on the real axis that is marked: -1, or 1 for a loop gain measured with its sign turned around.</summary>
    public double CriticalPoint
    {
        get => GetValue(CriticalPointProperty);
        set => SetValue(CriticalPointProperty, value);
    }

    /// <summary>
    /// Set to draw a Smith chart: the grid of impedances instead of a square one, no critical point, no negative frequencies, and only
    /// traces without a unit, since reflections have none.
    /// </summary>
    public SmithChart? Smith
    {
        get => GetValue(SmithProperty);
        set => SetValue(SmithProperty, value);
    }

    /// <summary>Shown in the middle of the plot, for example while traces load.</summary>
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

    /// <summary>The frequency of cursor 1.</summary>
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

    /// <summary>The trace the cursors are on, or the phase that belongs to it; the first complex one when unset or not plotted.</summary>
    public PlotTrace? CursorTrace
    {
        get => GetValue(CursorTraceProperty);
        set => SetValue(CursorTraceProperty, value);
    }

    /// <summary>The values at the cursors; empty while they are hidden or nothing is plotted.</summary>
    public IReadOnlyList<ReadoutRow> Readout
    {
        get => _readout;
        private set => SetAndRaise(ReadoutProperty, ref _readout, value);
    }

    /// <summary>The trace under the pointer; null for none.</summary>
    public PlotTrace? HoveredTrace
    {
        get => _hoveredTrace;
        private set => SetAndRaise(HoveredTraceProperty, ref _hoveredTrace, value);
    }

    /// <summary>The rectangle the curves are drawn in.</summary>
    public Rect PlotArea => AreaFor(Bounds.Size);

    /// <summary>The visible part of the real axis.</summary>
    public AxisRange RealRange => RangesOf(ViewFor(PlotArea), PlotArea).Re;

    /// <summary>The visible part of the imaginary axis.</summary>
    public AxisRange ImaginaryRange => RangesOf(ViewFor(PlotArea), PlotArea).Im;

    /// <summary>The trace the cursors are on; null when no complex trace is plotted.</summary>
    public PlotTrace? EffectiveCursorTrace
    {
        get
        {
            var traces = Traces ?? [];
            var chosen = WaveformPlot.Same(traces, _chosenTrace);
            chosen = chosen is null || IsCurve(chosen) ? chosen : traces.FirstOrDefault(t => ReferenceEquals(t.Paired, chosen));
            return chosen ?? traces.FirstOrDefault(IsCurve);
        }
    }

    /// <summary>Fits the view to all curves.</summary>
    public void AutoScale()
    {
        (_view, _isAtCriticalPoint) = (null, false);
        InvalidateVisual();
    }

    /// <summary>Shows the circle of gain 1 and the critical point, which a large loop gain hides when all of it is shown.</summary>
    public void ZoomToCriticalPoint()
    {
        (_view, _isAtCriticalPoint) = (null, true);
        InvalidateVisual();
    }

    public override void Render(DrawingContext context) =>
        context.Custom(new WaveformPlot.DrawOperation(new Rect(Bounds.Size), BuildFrame(Bounds.Size), _stats));

    /// <summary>
    /// The plot as it is now as a picture for a file, with its title and legend above it and always in the colours of the
    /// light theme. For the UI thread.
    /// </summary>
    /// <param name="title">Shown at the top.</param>
    /// <param name="legend">The traces' names and colours.</param>
    /// <param name="notes">Lines of text below the legend.</param>
    public Picture ToPicture(string title, IReadOnlyList<PlotLegendEntry> legend, IReadOnlyList<string> notes)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(legend);
        ArgumentNullException.ThrowIfNull(notes);
        var (shown, hover) = (_theme, _hover);
        try
        {
            (_theme, _hover) = (PlotTheme.Light, null);
            var size = new Size(Math.Max(Bounds.Width, WaveformPlot.MinPictureSize.Width), Math.Max(Bounds.Height, WaveformPlot.MinPictureSize.Height));
            var frame = BuildFrame(size) with { ZoomBox = null, Message = null };
            if (Readout.Count > 0 && EffectiveCursorTrace is { } trace)
            {
                notes = [.. notes, $"{trace.Label}: {string.Join(";  ", Readout.Select(r => $"{r.Label} {r.Value}"))}"];
            }

            return PlotPicture.Of(frame, title, legend, notes);
        }
        finally
        {
            (_theme, _hover) = (shown, hover);
        }
    }

    /// <summary>What is painted for the current view at a size.</summary>
    internal PlotFrame BuildFrame(Size size)
    {
        var area = AreaFor(size);
        var view = ViewFor(area);
        var (re, im) = RangesOf(view, area);
        var x = new AxisMapping(re, area.Left, area.Right);
        var y = new AxisMapping(im, area.Bottom, area.Top);
        var lines = new List<TraceLine>();
        var arrows = new List<(float[], Color)>();
        if (area.Width > 1 && area.Height > 1)
        {
            // The runs behind the curves they belong to, and those behind the ones to be on top.
            foreach (var curve in Curves.OrderBy(c => c.IsRun ? 0 : c.Trace.OnTop ? 2 : 1))
            {
                var trace = curve.Trace;
                var color = curve.IsRun ? Faded(trace.Color, RunStrength) : trace.Color;
                var thickness = curve.IsRun ? 1 : trace.Thickness;
                if (Smith is null)
                {
                    Add(NyquistPath.Of(curve.Values, true, x, y, area), Faded(color, MirrorStrength), 1);
                }

                var path = NyquistPath.Of(curve.Values, false, x, y, area);
                Add(path, color, thickness);
                if (thickness > 1 && !trace.Dashed && NyquistPath.Arrow(path) is { } arrow)
                {
                    arrows.Add((arrow, color));
                }

                void Add(float[] points, Color lineColor, double lineThickness)
                {
                    if (points.Length > 0)
                    {
                        lines.Add(new TraceLine(points, points.Length, lineColor, lineThickness, trace.Dashed));
                    }
                }
            }
        }

        // One step for both axes, so the grid is square.
        var step = Math.Max(Ticks.Step(re, Math.Clamp((int)(area.Width / 60), 2, 20)), Ticks.Step(im, Math.Clamp((int)(area.Height / 30), 2, 20)));
        var unit = UnitOfCurves();
        var critical = new Point(x.ToPixel(CriticalPoint), y.ToPixel(0));
        var marks = new NyquistMarks(
            area.Width > 1 && area.Height > 1 ? NyquistPath.UnitCircle(x, y, area) : [],
            Smith is null && area.Contains(critical) ? critical : null, CriticalPoint > 0 ? "+1" : "-1", arrows, PointMarks(x, y, area),
            Smith is null ? null : SmithGrid.Of(x, y, area));
        return new PlotFrame(size, area, re, im, false, TicksOf(re), TicksOf(im), unit, unit, lines, PlotColours, _zoomBox,
            Message ?? (Traces is { Count: > 0 } && Curves.Count == 0 ? Smith is null ? "Only complex signals, such as V(out), have a Nyquist plot." : "A Smith chart shows reflections, such as S11." : null), [], Nyquist: marks);

        IReadOnlyList<Tick> TicksOf(AxisRange range) => Smith is not null ? [] : [.. Ticks.Linear(range, step).Select(v => new Tick(v, true, step))];
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ThemeVariantScope.ActualThemeVariantProperty)
        {
            _theme = null;
            InvalidateVisual();
        }

        if (change.Property == TracesProperty || change.Property == SmithProperty)
        {
            (_curves, _extent, _hover) = (null, null, null);
            HoveredTrace = Traces is { } now ? WaveformPlot.Same(now, HoveredTrace) : null;
        }

        if (change.Property == CursorTraceProperty && CursorTrace is { } trace)
        {
            _chosenTrace = trace;
        }

        if (change.Property == TracesProperty || change.Property == CursorTraceProperty || change.Property == ShowCursorsProperty || change.Property == SmithProperty ||
            change.Property == Cursor1Property || change.Property == Cursor2Property || change.Property == IsVisibleProperty)
        {
            Readout = ReadCursors();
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
        e.Handled = true;
        if (e.ClickCount == 2)
        {
            AutoScale();
            return;
        }

        var left = point.Properties.IsLeftButtonPressed;
        _drag = point.Properties.IsRightButtonPressed || (left && e.KeyModifiers.HasFlag(KeyModifiers.Control)) ? DragMode.Box
            : left ? CursorAt(point.Position) ?? DragMode.Pan
            : DragMode.None;
        if (_drag != DragMode.None)
        {
            (_dragStart, _dragView) = (point.Position, ViewFor(PlotArea));
            SetHover(null);
            e.Pointer.Capture(this);
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var position = e.GetPosition(this);
        switch (_drag)
        {
            case DragMode.Pan:
                var by = position - _dragStart;
                SetView(_dragView with { Re = _dragView.Re - (by.X * _dragView.PerPixel), Im = _dragView.Im + (by.Y * _dragView.PerPixel) });
                break;
            case DragMode.Box:
                _zoomBox = new Rect(_dragStart, position).Normalize().Intersect(PlotArea);
                InvalidateVisual();
                break;
            case DragMode.Cursor1 or DragMode.Cursor2:
                if (EffectiveCursorTrace is { } trace && Curves.Find(c => ReferenceEquals(c.Trace, trace) && !c.IsRun) is { } curve &&
                    Nearest(curve, position, double.PositiveInfinity) is { } nearest)
                {
                    SetCurrentValue(_drag == DragMode.Cursor1 ? Cursor1Property : Cursor2Property, trace.Source.X(trace.Start + nearest.Index));
                }

                break;
            default:
                Cursor = CursorAt(position) is null ? Avalonia.Input.Cursor.Default : new Cursor(StandardCursorType.Hand);
                SetHover(HoverAt(position));
                break;
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        SetHover(null);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_drag == DragMode.Box && _zoomBox is { Width: > 4, Height: > 4 } box)
        {
            var area = PlotArea;
            var view = At(box.Center);
            SetView(view with { PerPixel = view.PerPixel * Math.Max(box.Width / area.Width, box.Height / area.Height) });
        }

        _zoomBox = null;
        _drag = DragMode.None;
        e.Pointer.Capture(null);
        InvalidateVisual();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var position = e.GetPosition(this);
        if (!PlotArea.Contains(position) || e.Delta.Y == 0)
        {
            return;
        }

        // The value under the pointer stays there.
        var view = ViewFor(PlotArea);
        var anchor = At(position);
        var factor = Math.Pow(WaveformPlot.ZoomStep, -e.Delta.Y);
        SetView(new View(anchor.Re + ((view.Re - anchor.Re) * factor), anchor.Im + ((view.Im - anchor.Im) * factor), view.PerPixel * factor));
        e.Handled = true;
    }

    private bool IsCurve(PlotTrace trace) => trace.Source.Vector.IsComplex && (Smith is null || trace.Source.Vector.Unit.Length == 0);

    private static Rect AreaFor(Size size) => new Rect(size).Deflate(WaveformPlot.Margins);

    private static Color Faded(Color color, double strength) => Color.FromArgb((byte)(color.A * strength), color.R, color.G, color.B);

    private PlotTheme PlotColours => _theme ??= PlotTheme.Resolve(this, ActualThemeVariant);

    /// <summary>The values of the complex traces, read when they are first needed: not while another view of the traces is shown.</summary>
    private List<Curve> Curves
    {
        get
        {
            if (_curves is not null)
            {
                return _curves;
            }

            var curves = new List<Curve>();
            foreach (var trace in (Traces ?? []).Where(IsCurve))
            {
                foreach (var (start, count) in trace.Band.Where(b => b.Start != trace.Start))
                {
                    curves.Add(new Curve(trace, Read(trace, start, count), true));
                }

                curves.Add(new Curve(trace, Read(trace, trace.Start, trace.Count), false));
            }

            return _curves = curves;

            static Complex[] Read(PlotTrace trace, int start, int count)
            {
                var values = new Complex[count];
                trace.Source.Vector.ReadComplex(start, values);
                return values;
            }
        }
    }

    /// <summary>The unit of the curves when they share one, else none.</summary>
    private string UnitOfCurves() => Curves.Select(c => c.Trace.Source.Vector.Unit).Distinct().Take(2).ToList() is [var unit] ? unit : "";

    /// <summary>The user's view, or the one that shows everything or the critical point at this size.</summary>
    private View ViewFor(Rect area)
    {
        if (_view is { } chosen)
        {
            return chosen;
        }

        if (_isAtCriticalPoint)
        {
            return new View(CriticalPoint / 2, 0, Math.Max(4 / Math.Max(1, area.Width), 3 / Math.Max(1, area.Height)));
        }

        var (min, max, high) = _extent ??= ExtentOf(Curves);
        var size = Math.Max(Math.Abs(min), Math.Max(Math.Abs(max), high));
        if (Smith is not null)
        {
            // All of the chart, and more only for an active circuit, which reflects more than it gets.
            (min, max, high) = (Math.Min(min, -1), Math.Max(max, 1), Math.Max(high, 1));
        }
        else if (size == 0 || size >= SmallCurve)
        {
            (min, max) = (Math.Min(min, Math.Min(CriticalPoint, 0)), Math.Max(max, Math.Max(CriticalPoint, 0)));
            high = size == 0 ? 1 : high;
        }

        var perPixel = Math.Max((max - min) / Math.Max(1, area.Width), 2 * high / Math.Max(1, area.Height)) * (Smith is null ? FitPadding : SmithPadding);
        return new View((min + max) / 2, 0, double.IsFinite(perPixel) && perPixel > 0 ? perPixel : 1e-2);
    }

    private static Bounds2 ExtentOf(List<Curve> curves)
    {
        double min = 0, max = 0, high = 0;
        foreach (var value in curves.SelectMany(c => c.Values).Where(Complex.IsFinite))
        {
            min = Math.Min(min, value.Real);
            max = Math.Max(max, value.Real);
            high = Math.Max(high, Math.Abs(value.Imaginary));
        }

        return new Bounds2(min, max, high);
    }

    private static (AxisRange Re, AxisRange Im) RangesOf(View view, Rect area)
    {
        double w = Math.Max(1, area.Width) * view.PerPixel / 2, h = Math.Max(1, area.Height) * view.PerPixel / 2;
        return (new AxisRange(view.Re - w, view.Re + w), new AxisRange(view.Im - h, view.Im + h));
    }

    /// <summary>The value at a pixel, with the scale of the current view.</summary>
    private View At(Point position)
    {
        var area = PlotArea;
        var view = ViewFor(area);
        return view with { Re = view.Re + ((position.X - area.Center.X) * view.PerPixel), Im = view.Im - ((position.Y - area.Center.Y) * view.PerPixel) };
    }

    /// <summary>Sets the view from a user action, within limits where the numbers still work.</summary>
    private void SetView(View view)
    {
        if (view.PerPixel is > 1e-300 and < 1e290 && view.PerPixel > Math.Max(Math.Abs(view.Re), Math.Abs(view.Im)) * 1e-14)
        {
            _view = view;
            InvalidateVisual();
        }
    }

    private (AxisMapping X, AxisMapping Y) Maps()
    {
        var area = PlotArea;
        var (re, im) = RangesOf(ViewFor(area), area);
        return (new AxisMapping(re, area.Left, area.Right), new AxisMapping(im, area.Bottom, area.Top));
    }

    /// <summary>The sample of a curve nearest to a pixel, on the curve itself or its mirror image; null when none is within <paramref name="reach"/> pixels.</summary>
    private Hover? Nearest(Curve curve, Point position, double reach)
    {
        var (x, y) = Maps();
        Hover? best = null;
        var values = curve.Values;
        foreach (var mirrored in Smith is null ? new[] { false, true } : [false])
        {
            Point? last = null;
            for (var i = 0; i < values.Length; i++)
            {
                if (!Complex.IsFinite(values[i]))
                {
                    last = null;
                    continue;
                }

                var point = new Point(x.ToPixel(values[i].Real), y.ToPixel(mirrored ? -values[i].Imaginary : values[i].Imaginary));
                var before = last ?? point;
                var distance = WaveformPlot.Distance(position, before, point);
                if (distance < reach)
                {
                    reach = distance;
                    var index = last is not null && Point.Distance(position, before) < Point.Distance(position, point) ? i - 1 : i;
                    best = new Hover(curve.Trace, index, mirrored);
                }

                last = point;
            }
        }

        return best;
    }

    private Hover? HoverAt(Point position)
    {
        if (!PlotArea.Contains(position))
        {
            return null;
        }

        foreach (var curve in Curves.Where(c => !c.IsRun).Reverse())
        {
            if (Nearest(curve, position, WaveformPlot.TraceGrab) is { } hover)
            {
                return hover;
            }
        }

        return null;
    }

    private void SetHover(Hover? hover)
    {
        if (hover != _hover)
        {
            _hover = hover;
            HoveredTrace = hover?.Trace;
            InvalidateVisual();
        }
    }

    private DragMode? CursorAt(Point position)
    {
        if (!ShowCursors || EffectiveCursorTrace is not { } trace)
        {
            return null;
        }

        var (x, y) = Maps();
        return IsNear(Cursor2) ? DragMode.Cursor2 : IsNear(Cursor1) ? DragMode.Cursor1 : null;

        bool IsNear(double? frequency) => frequency is { } f && ValueAt(trace, f) is { } value &&
            Point.Distance(position, new Point(x.ToPixel(value.Real), y.ToPixel(value.Imaginary))) <= WaveformPlot.CursorGrab + 3;
    }

    /// <summary>The value at a frequency, on the line between the samples around it; null outside the sweep.</summary>
    private Complex? ValueAt(PlotTrace trace, double frequency)
    {
        var source = trace.Source;
        var i = TraceLookup.NearestSample(source, trace.Start, trace.Count, frequency);
        if (i < 0 || Curves.Find(c => ReferenceEquals(c.Trace, trace) && !c.IsRun) is not { } curve)
        {
            return null;
        }

        var here = source.X(i);
        var value = curve.Values[i - trace.Start];
        if (here != frequency)
        {
            // The sample on the other side of the frequency.
            var other = new[] { i - 1, i + 1 }.FirstOrDefault(k => k >= trace.Start && k < trace.Start + trace.Count && (source.X(k) - frequency) * (here - frequency) < 0, -1);
            if (other < 0)
            {
                return null;
            }

            value += (curve.Values[other - trace.Start] - value) * ((frequency - here) / (source.X(other) - here));
        }

        return Complex.IsFinite(value) ? value : null;
    }

    private List<PointMark> PointMarks(AxisMapping x, AxisMapping y, Rect area)
    {
        var marks = new List<PointMark>();
        if (_hover is { } hover && Curves.Find(c => ReferenceEquals(c.Trace, hover.Trace) && !c.IsRun) is { } curve)
        {
            var value = curve.Values[hover.Index];
            var frequency = hover.Trace.Source.X(hover.Trace.Start + hover.Index);
            var label = CursorReadout.Format(hover.Mirrored ? -frequency : frequency, hover.Trace.Source.Scale.Unit);
            Add(hover.Mirrored ? Complex.Conjugate(value) : value, ImpedanceAt(hover.Trace, value) is { } z ? $"{label}: {SmithChart.Text(z)}" : label, hover.Trace.Color, false);
        }

        if (ShowCursors && EffectiveCursorTrace is { } trace)
        {
            foreach (var (frequency, label) in new[] { (Cursor1, "1"), (Cursor2, "2") })
            {
                if (frequency is { } f && ValueAt(trace, f) is { } value)
                {
                    Add(value, label, trace.Color, true);
                }
            }
        }

        return marks;

        void Add(Complex value, string label, Color color, bool isCursor)
        {
            var at = new Point(x.ToPixel(value.Real), y.ToPixel(value.Imaginary));
            if (area.Contains(at))
            {
                marks.Add(new PointMark(at, label, color, isCursor));
            }
        }
    }

    /// <summary>The impedance that a value on a Smith chart means; null when it is not a reflection.</summary>
    private Complex? ImpedanceAt(PlotTrace trace, Complex value) =>
        Smith?.ReferenceOf(trace.Name) is { } reference ? SmithChart.ImpedanceOf(value, reference) : null;

    private IReadOnlyList<ReadoutRow> ReadCursors()
    {
        // Another view of the traces may be shown; reading the values would be for nothing.
        if (!IsVisible || !ShowCursors || EffectiveCursorTrace is not { } trace)
        {
            return [];
        }

        var unit = trace.Source.Vector.Unit;
        return [.. Of(Cursor1, "1"), .. Of(Cursor2, "2")];

        IEnumerable<ReadoutRow> Of(double? frequency, string name)
        {
            if (frequency is not { } f)
            {
                yield break;
            }

            var value = ValueAt(trace, f);
            yield return new($"Cursor {name}", CursorReadout.Format(f, trace.Source.Scale.Unit));
            yield return new($"Re, Im at {name}", $"{CursorReadout.Format(value?.Real, unit)}, {CursorReadout.Format(value?.Imaginary, unit)}");

            if (value is { } reflection && ImpedanceAt(trace, reflection) is { } z)
            {
                yield return new($"Impedance at {name}", SmithChart.Text(z));
                yield return new($"SWR at {name}", reflection.Magnitude < 1 ? CursorReadout.Format((1 + reflection.Magnitude) / (1 - reflection.Magnitude), "") : "—");
            }

            // The phase as the Bode plot shows it: continuous, so it may be below -180°.
            var phase = trace.Paired is { } paired ? TraceLookup.ValueAt(paired.Source, paired.Start, paired.Count, f) : value?.Phase * (180 / Math.PI);
            yield return new($"Gain, phase at {name}", $"{CursorReadout.Format(value is { } v ? 20 * Math.Log10(v.Magnitude) : null, "dB")}, {CursorReadout.Format(phase, "°")}");
        }
    }
}
