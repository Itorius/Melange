using System.Diagnostics;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.Library;
using Melange.Library.Symbols;
using TextAlignment = Melange.Library.Symbols.TextAlignment;
using Melange.Schematic;
using Melange.Schematic.Connectivity;
using Melange.Schematic.Editing;
using Melange.Controls.Schematic.Tools;
using Melange.Schematic.Spatial;

namespace Melange.Controls.Schematic;

/// <summary>
/// Draws one schematic sheet on an infinite canvas: grid, symbols, wires, junction dots, labels,
/// text and directives, with pan and zoom (docs/architecture/01-ui-framework.md). The whole visible
/// area is one custom Skia draw operation, as in <c>WaveformPlot</c>; there is no Avalonia
/// control per object. A <see cref="SpatialIndex"/> culls what is off screen and is kept in step
/// with each new <see cref="Sheet"/> snapshot. Colours come from the schematic theme tokens.
/// </summary>
public sealed class SchematicCanvas : Control
{
    public const int SnapStep = 16;

    public static readonly StyledProperty<Sheet?> SheetProperty =
        AvaloniaProperty.Register<SchematicCanvas, Sheet?>(nameof(Sheet));

    public static readonly StyledProperty<ISymbolCatalog?> LibraryProperty =
        AvaloniaProperty.Register<SchematicCanvas, ISymbolCatalog?>(nameof(Library));

    public static readonly StyledProperty<IReadOnlySet<ObjectId>> SelectionProperty =
        AvaloniaProperty.Register<SchematicCanvas, IReadOnlySet<ObjectId>>(nameof(Selection), new HashSet<ObjectId>(), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<IReadOnlySet<ObjectId>> HighlightProperty =
        AvaloniaProperty.Register<SchematicCanvas, IReadOnlySet<ObjectId>>(nameof(Highlight), new HashSet<ObjectId>());

    /// <summary>Parts with problems, badged on the canvas; the pointer on a badge shows what they are.</summary>
    public static readonly StyledProperty<IReadOnlyDictionary<ObjectId, ProblemMark>?> ProblemsProperty =
        AvaloniaProperty.Register<SchematicCanvas, IReadOnlyDictionary<ObjectId, ProblemMark>?>(nameof(Problems));

    public static readonly StyledProperty<bool> ShowFrameTimeProperty =
        AvaloniaProperty.Register<SchematicCanvas, bool>(nameof(ShowFrameTime));

    /// <summary>
    /// Whether the canvas is a small picture of a part, which cannot be zoomed: text that would be too small to read is
    /// drawn larger instead of left out, and unconnected pins are not marked.
    /// </summary>
    public static readonly StyledProperty<bool> IsPreviewProperty =
        AvaloniaProperty.Register<SchematicCanvas, bool>(nameof(IsPreview));

    public static readonly StyledProperty<SchematicTool?> ToolProperty =
        AvaloniaProperty.Register<SchematicCanvas, SchematicTool?>(nameof(Tool), defaultBindingMode: BindingMode.TwoWay);

    public static readonly DirectProperty<SchematicCanvas, string> ToolHintProperty =
        AvaloniaProperty.RegisterDirect<SchematicCanvas, string>(nameof(ToolHint), c => c.ToolHint);

    public static readonly DirectProperty<SchematicCanvas, SheetView> ViewProperty =
        AvaloniaProperty.RegisterDirect<SchematicCanvas, SheetView>(nameof(View), c => c.View, (c, v) => c.View = v);

    public static readonly DirectProperty<SchematicCanvas, GridPoint?> PointerPositionProperty =
        AvaloniaProperty.RegisterDirect<SchematicCanvas, GridPoint?>(nameof(PointerPosition), c => c.PointerPosition);

    private readonly SchematicPainter _painter = new();
    private readonly FrameStats _stats = new();
    private SpatialIndex? _index;
    private SheetMarkers _markers = SheetMarkers.Empty;
    private SheetBuses _buses = SheetBuses.Empty;
    private PartStack _stack = PartStack.Empty;
    private SchematicTheme? _theme;
    private SheetView _view = SheetView.Default;
    private GridPoint? _pointerPosition;
    private Point? _panFrom;
    private bool _spaceHeld;
    private bool _spacePanned;
    private Sheet? _preview;
    private SelectionBox? _selectionBox;
    private GridPoint? _target;
    private SchematicTool _activeTool;
    private string _toolHint = string.Empty;
    private readonly SymbolPins _pins;
    private readonly ToolHost _host;

    static SchematicCanvas()
    {
        FocusableProperty.OverrideDefaultValue<SchematicCanvas>(true);
        ClipToBoundsProperty.OverrideDefaultValue<SchematicCanvas>(true);
        AffectsRender<SchematicCanvas>(SheetProperty, LibraryProperty, SelectionProperty, HighlightProperty, ProblemsProperty, ShowFrameTimeProperty, IsPreviewProperty, ViewProperty);
    }

    public SchematicCanvas()
    {
        _pins = new SymbolPins(this);
        _host = new ToolHost(this);
        _activeTool = SelectTool;
        SelectTool.HintChanged += OnToolHintChanged;
        SelectTool.Activate(_host);
        _toolHint = SelectTool.Hint;
    }

    /// <summary>
    /// Raised when a tool makes an edit. The owner applies it to the document and passes the new sheet back
    /// through <see cref="Sheet"/>; the canvas never changes the document itself.
    /// </summary>
    public event EventHandler<SchematicEditEventArgs>? EditRequested;

    /// <summary>Raised when a tool probes an object (cross-probing): plot its net's voltage or its current.</summary>
    public event EventHandler<ObjectId>? ProbeRequested;

    /// <summary>The sheet shown; a new snapshot updates only what changed.</summary>
    public Sheet? Sheet
    {
        get => GetValue(SheetProperty);
        set => SetValue(SheetProperty, value);
    }

    /// <summary>Where symbols and definitions come from; components without a symbol are drawn as dashed boxes.</summary>
    public ISymbolCatalog? Library
    {
        get => GetValue(LibraryProperty);
        set => SetValue(LibraryProperty, value);
    }

    /// <summary>The selected objects, drawn in the selection colour; the select tool changes it.</summary>
    public IReadOnlyDictionary<ObjectId, ProblemMark>? Problems
    {
        get => GetValue(ProblemsProperty);
        set => SetValue(ProblemsProperty, value);
    }

    public IReadOnlySet<ObjectId> Selection
    {
        get => GetValue(SelectionProperty);
        set => SetValue(SelectionProperty, value);
    }

    /// <summary>Objects drawn in the highlight colour, such as the wires and labels of the selected net.</summary>
    public IReadOnlySet<ObjectId> Highlight
    {
        get => GetValue(HighlightProperty);
        set => SetValue(HighlightProperty, value);
    }

    /// <summary>Whether the canvas shows how long each frame took to prepare and paint (F12).</summary>
    public bool ShowFrameTime
    {
        get => GetValue(ShowFrameTimeProperty);
        set => SetValue(ShowFrameTimeProperty, value);
    }

    /// <summary>The active tool; null means <see cref="SelectTool"/>. Esc in an idle tool sets it back to null.</summary>
    public SchematicTool? Tool
    {
        get => GetValue(ToolProperty);
        set => SetValue(ToolProperty, value);
    }

    public bool IsPreview
    {
        get => GetValue(IsPreviewProperty);
        set => SetValue(IsPreviewProperty, value);
    }

    /// <summary>The tool used when <see cref="Tool"/> is null.</summary>
    public SelectTool SelectTool { get; } = new();

    /// <summary>W.</summary>
    public WireTool WireTool { get; } = new();

    /// <summary>L.</summary>
    public NetLabelTool NetLabelTool { get; } = new();

    /// <summary>U.</summary>
    public BusTapTool BusTapTool { get; } = new();

    /// <summary>H.</summary>
    public PortTool PortTool { get; } = new();

    /// <summary>P.</summary>
    public GroundTool GroundTool { get; } = new();

    /// <summary>Plots what is clicked (B); Alt+click in the select tool does the same.</summary>
    public ProbeTool ProbeTool { get; } = new();

    /// <summary>T.</summary>
    public TextTool TextTool { get; } = new();

    /// <summary>S.</summary>
    public DirectiveTool DirectiveTool { get; } = new();

    /// <summary>
    /// Asks for the text of a label, comment or directive. Null (the default) shows a small text box at the pointer.
    /// </summary>
    public Func<TextRequest, Task<string?>>? TextPrompt { get; set; }

    /// <summary>
    /// What a probe would plot of an object, for what the sheet alone does not tell: which nets and parts are digital. Null (the
    /// default, or for an object) leaves it at the voltage of a net and the current of a part.
    /// </summary>
    public Func<ObjectId, ProbeTarget?>? ProbeTargetOf { get; set; }

    /// <summary>Where copy, cut and paste go; by default a clipboard shared by every canvas in this process.</summary>
    public ISchematicClipboard Clipboard { get; set; } = SharedClipboard;

    private static readonly MemoryClipboard SharedClipboard = new();

    /// <summary>The connection point ringed under the pointer, if any.</summary>
    public GridPoint? Target => _target;

    /// <summary>The tool handling input now.</summary>
    public SchematicTool ActiveTool => _activeTool;

    /// <summary>What the mouse and keys do in the active tool, for the status bar.</summary>
    public string ToolHint
    {
        get => _toolHint;
        private set => SetAndRaise(ToolHintProperty, ref _toolHint, value);
    }

    /// <summary>The sheet as drawn: a tool's preview while it has one, otherwise <see cref="Sheet"/>.</summary>
    public Sheet? DisplayedSheet => _preview ?? Sheet;

    /// <summary>The selection rectangle being dragged out, if any.</summary>
    public SelectionBox? SelectionBox => _selectionBox;

    public SheetView View
    {
        get => _view;
        set => SetAndRaise(ViewProperty, ref _view, value);
    }

    /// <summary>The grid point under the pointer, snapped to the grid; null when the pointer is outside.</summary>
    public GridPoint? PointerPosition
    {
        get => _pointerPosition;
        private set => SetAndRaise(PointerPositionProperty, ref _pointerPosition, value);
    }

    /// <summary>The sheet colours for the current theme variant; looked up once per variant.</summary>
    public SchematicTheme Colours => _theme ??= SchematicTheme.Resolve(this, ActualThemeVariant);

    /// <summary>The spatial index of the current sheet, for hit testing by tools.</summary>
    public SpatialIndex? Index => _index;

    /// <summary>The bounds of everything on the sheet, or null when it is empty.</summary>
    public GridRect? SheetBounds
    {
        get
        {
            if (_index is null || _index.Count == 0)
            {
                return null;
            }

            GridRect? bounds = null;
            foreach (var id in _index.Sheet.Objects.Keys)
            {
                var shape = _index.ShapeOf(id)!.Value.Bounds;
                bounds = bounds is { } b ? b.Union(shape) : shape;
            }

            return bounds;
        }
    }

    /// <summary>
    /// Brings <paramref name="ids"/> into view: centred at the current zoom when they fit, otherwise zoomed out to fit.
    /// </summary>
    public void Reveal(IEnumerable<ObjectId> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (_index is null)
        {
            return;
        }

        GridRect? bounds = null;
        foreach (var id in ids)
        {
            if (_index.ShapeOf(id) is { } shape)
            {
                bounds = bounds is { } b ? b.Union(shape.Bounds) : shape.Bounds;
            }
        }

        if (bounds is not { } target)
        {
            return;
        }

        var size = Bounds.Size;
        var margin = 2 * SnapStep;
        if ((target.Width + (2 * margin)) * View.Zoom > size.Width || (target.Height + (2 * margin)) * View.Zoom > size.Height)
        {
            View = SheetView.Fit(target.Inflate(margin), size);
            return;
        }

        var centre = new Point((target.Min.X + target.Max.X) / 2.0, (target.Min.Y + target.Max.Y) / 2.0);
        View = View with { Origin = new Point(centre.X - (size.Width / 2 / View.Zoom), centre.Y - (size.Height / 2 / View.Zoom)) };
    }

    /// <summary>Redraws after the <see cref="Library"/> gained parts: components may now have a symbol, or pins.</summary>
    public void RefreshLibrary()
    {
        UpdateIndex(rebuild: true);
        InvalidateVisual();
    }

    /// <summary>Shows the whole sheet (the Home command).</summary>
    public void ZoomToFit()
    {
        // A preview uses all of its little room, but does not blow up small parts.
        View = SheetBounds is not { } bounds ? SheetView.Default
            : IsPreview ? SheetView.Fit(bounds.Inflate(SnapStep), Bounds.Size, margin: 0, maxZoom: 1.5)
            : SheetView.Fit(bounds.Inflate(SnapStep), Bounds.Size);
    }

    public override void Render(DrawingContext context)
    {
        var started = Stopwatch.GetTimestamp();
        var frame = BuildFrame(Bounds.Size);
        _stats.Prepared(Stopwatch.GetElapsedTime(started));
        if (ShowFrameTime)
        {
            frame = frame with { Stats = _stats.Text() };
        }

        context.Custom(new DrawOperation(new Rect(Bounds.Size), frame, _painter, _stats));
    }

    /// <summary>
    /// A sheet as a picture for a file, whole and with nothing on it that is only for editing: no grid, selection or markers.
    /// Always in the colours of the light theme. Null when the sheet is empty. For the UI thread.
    /// </summary>
    public static Export.Picture? PictureOf(Sheet sheet, ISymbolCatalog? library, string title)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        var canvas = new SchematicCanvas { Library = library, Sheet = sheet };
        canvas._theme = SchematicTheme.Light;
        if (canvas.SheetBounds is not { } bounds)
        {
            return null;
        }

        // At a zoom of 1 the parts are drawn as lines, which stay sharp at any size.
        canvas.View = new SheetView(new Point(bounds.Min.X, bounds.Min.Y), 1);
        var frame = canvas.BuildFrame(new Size(bounds.Width, bounds.Height)) with { GridStep = 0, Markers = [], CoveredMarkers = [], Badges = [] };
        using (var painter = new SchematicPainter { ForPicture = true })
        {
            var area = painter.BoundsOf(frame);
            area.Inflate(SnapStep, SnapStep);
            frame = frame with { Size = new Size(Math.Ceiling(area.Width), Math.Ceiling(area.Height)), View = new SheetView(new Point(area.Left, area.Top), 1) };
        }

        return new Export.Picture(title, frame.Size, surface =>
        {
            using var painter = new SchematicPainter { ForPicture = true };
            painter.Paint(surface, frame);
        });
    }

    /// <summary>What the render thread will paint for the current sheet, view and size.</summary>
    internal SchematicFrame BuildFrame(Size size)
    {
        var theme = Colours;
        var view = View;
        var wires = new List<FrameWire>();
        var symbols = new List<FrameSymbol>();
        var placeholders = new List<FramePlaceholder>();
        var texts = new List<FrameText>();
        var coveredPins = new Dictionary<GridPoint, int>();
        if (_index is null)
        {
            return new SchematicFrame(size, view, theme, SchematicFrame.GridStepFor(view.Zoom, SnapStep), wires, symbols, placeholders, texts, [], []) { SelectionBox = _selectionBox, Target = _target };
        }

        var selection = Selection;
        var highlight = Highlight;
        var sheet = _index.Sheet;

        // Text can stick out of an object's bounds a little; take a margin so it is not cut off at the edge.
        var visible = view.Visible(size).Inflate(8 * SnapStep);
        foreach (var id in _index.Visible(visible))
        {
            var selected = selection.Contains(id);
            var lit = highlight.Contains(id);
            switch (sheet.Objects[id])
            {
                case Wire wire:
                    wires.Add(new FrameWire(wire.A, wire.B, selected ? theme.Selection : lit ? theme.Highlight : theme.Wire, _buses.IsBus(id)));
                    break;
                case BusTap tap:
                    wires.Add(new FrameWire(tap.BusEnd, tap.NetEnd, selected ? theme.Selection : lit ? theme.Highlight : theme.Wire, tap.Nets?.Contains(':', StringComparison.Ordinal) == true));
                    if (tap.Nets is not null)
                    {
                        var (beside, way) = SheetWords.PlaceOf(tap, sheet);
                        texts.Add(new FrameText(beside, tap.Nets, way, false, SymbolText.DefaultSize, selected ? theme.Selection : lit ? theme.Highlight : theme.Label));
                    }

                    break;
                case ComponentInstance component:
                    AddComponent(component, selected, lit, theme, symbols, placeholders, texts, coveredPins);
                    break;
                case NetLabel label:
                    var (at, side) = SheetWords.PlaceOf(label);
                    texts.Add(new FrameText(at, label.Name, side, label.Vertical, SymbolText.DefaultSize, selected ? theme.Selection : lit ? theme.Highlight : theme.Label));
                    break;
                case Port port:
                    var portColour = selected ? theme.Selection : lit ? theme.Highlight : theme.Label;
                    var (offset, alignment) = PortSymbols.NameOf(port.Direction);
                    var (portLayer, portCovered) = _stack[id];
                    symbols.Add(new FrameSymbol(PortSymbols.For(port.Direction), port.Anchor, Orientation.R0, portColour, portLayer));
                    texts.Add(new FrameText(port.Anchor + offset, port.Name, alignment, false, SymbolText.DefaultSize, portColour, Layer: portCovered ? portLayer : null));
                    break;
                case TextItem text:
                    AddLines(text.Anchor, text.Text, selected ? theme.Selection : theme.Text);
                    break;
                case Directive directive:
                    AddLines(directive.Anchor, directive.Text, selected ? theme.Selection : theme.Directive);
                    break;
            }
        }

        var dots = sheet.Couplings.SelectMany(c => c.Inductors).Distinct()
            .Select(id => sheet.Find(id) as ComponentInstance)
            .Where(c => c is not null && visible.Contains(c.Position))
            .Select(c => CouplingDot(c!) is { } at ? new FrameDot(at, selection.Contains(c!.Id) ? theme.Selection : highlight.Contains(c.Id) ? theme.Highlight : theme.Body) : null)
            .OfType<FrameDot>().ToList();

        var badges = new List<FrameBadge>();
        foreach (var (corner, problem) in ProblemBadges(sheet))
        {
            if (visible.Contains(corner))
            {
                badges.Add(new FrameBadge(corner, problem.IsError ? theme.Marker : theme.Highlight));
            }
        }

        var junctions = _markers.Junctions.Where(visible.Contains).ToList();
        var markers = IsPreview ? [] : _markers.DanglingEnds.Concat(_markers.UnconnectedPins).Where(visible.Contains).ToList();
        var coveredMarkers = new List<FrameCoveredMarker>();
        if (coveredPins.Count > 0)
        {
            // An unconnected pin is alone on its point, so the point tells whose marker it is.
            var unconnected = _markers.UnconnectedPins.ToHashSet();
            coveredMarkers.AddRange(markers.Where(m => coveredPins.ContainsKey(m) && unconnected.Contains(m)).Select(m => new FrameCoveredMarker(m, coveredPins[m])));
            markers.RemoveAll(m => coveredPins.ContainsKey(m) && unconnected.Contains(m));
        }

        return new SchematicFrame(size, view, theme, SchematicFrame.GridStepFor(view.Zoom, SnapStep), wires, symbols, placeholders, texts, junctions, markers)
        {
            CoveredMarkers = coveredMarkers,
            SelectionBox = _selectionBox,
            Target = _target,
            Badges = badges,
            Dots = dots,
            MinTextHeight = IsPreview ? SchematicFrame.PreviewTextPixels : 0,
        };

        // An imported comment can have several lines; the anchor is at the first.
        void AddLines(GridPoint anchor, string text, Color color)
        {
            foreach (var line in SheetWords.Lines(text))
            {
                texts.Add(new FrameText(anchor, line, TextAlignment.Left, false, SymbolText.DefaultSize, color));
                anchor += new GridPoint(0, SchematicFrame.LineHeight);
            }
        }
    }

    /// <summary>How far the dot of a coupled inductor is from its first pin, along the part and beside it.</summary>
    private const int DotDistance = 10;

    /// <summary>
    /// Where a coupled inductor gets its dot: beside its first pin in SPICE order, on the left when that pin is on top. Null when its
    /// symbol has a dot there already, as LTspice's <c>ind2</c>, or no pins to go by.
    /// </summary>
    private GridPoint? CouplingDot(ComponentInstance component)
    {
        var reference = component.Definition.ToString();
        if (Library?.Find(reference) is not { Pins: [var first, var second, ..] })
        {
            return null;
        }

        var symbol = Library.FindSymbol(reference);
        var from = symbol?.FindPin(first.Name)?.Position ?? first.Position;
        var to = symbol?.FindPin(second.Name)?.Position ?? second.Position;
        if (symbol?.Graphics.OfType<SymbolEllipse>().Any(e => Math.Abs(e.A.X - e.B.X) <= SnapStep && Math.Abs(e.A.Y - e.B.Y) <= SnapStep) == true)
        {
            return null;
        }

        var (x, y) = (Math.Sign(to.X - from.X), Math.Sign(to.Y - from.Y));
        return component.Orientation.Apply(from + new GridPoint((x - y) * DotDistance, (y + x) * DotDistance)) + component.Position;
    }

    private void AddComponent(ComponentInstance component, bool selected, bool lit, SchematicTheme theme, List<FrameSymbol> symbols, List<FramePlaceholder> placeholders, List<FrameText> texts, Dictionary<GridPoint, int> coveredPins)
    {
        var (layer, covered) = _stack[component.Id];
        int? textLayer = covered ? layer : null;
        if (covered && _pins.Resolve(component) is { } resolved)
        {
            foreach (var pin in resolved.Pins)
            {
                coveredPins[component.Orientation.Apply(pin.Offset) + component.Position] = layer;
            }
        }

        // A lit part is one whose current is pointed at in the results.
        var colour = selected ? theme.Selection : lit ? theme.Highlight : theme.Body;
        var reference = component.Definition.ToString();
        if (Library?.FindSymbol(reference) is not { } symbol)
        {
            var pins = Library?.Find(reference)?.Pins.Select(p => component.Orientation.Apply(p.Position) + component.Position).ToList() ?? [];
            placeholders.Add(new FramePlaceholder(_index!.ShapeOf(component.Id)!.Value.Bounds, colour, pins, layer));
            texts.Add(new FrameText(component.Position + new GridPoint(SnapStep + 4, 0), component.Designator, TextAlignment.Left, false, SymbolText.DefaultSize, selected ? theme.Selection : theme.Text, Layer: textLayer));
            return;
        }

        symbols.Add(new FrameSymbol(symbol, component.Position, component.Orientation, colour, layer));
        var definition = Library.Find(reference);
        foreach (var primitive in symbol.Graphics)
        {
            var (anchor, text, alignment, vertical, size) = primitive switch
            {
                SymbolField f => (f.Anchor, FieldText(component, definition, f.Field), f.Alignment, f.Vertical, f.Size),
                SymbolText t => (t.Anchor, t.Text, t.Alignment, t.Vertical, t.Size),
                _ => (default, null, default, false, 0),
            };

            if (string.IsNullOrEmpty(text))
            {
                continue;
            }

            var (turned, nowVertical) = TextPlacement.Resolve(alignment, vertical, component.Orientation);
            var textColour = selected ? theme.Selection : primitive is SymbolField ? theme.Text : colour;
            texts.Add(new FrameText(component.Orientation.Apply(anchor) + component.Position, text, turned, nowVertical, size, textColour, primitive is SymbolText { Overline: true }, textLayer));
        }
    }

    private static string? FieldText(ComponentInstance component, ComponentDefinition? definition, string field) =>
        field.Equals(SymbolField.Designator, StringComparison.OrdinalIgnoreCase)
            ? component.Designator
            : component.Properties.TryGetValue(field, out var value) && !string.IsNullOrWhiteSpace(value)
                ? value
                : definition?.FindParameter(field)?.Default;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ThemeVariantScope.ActualThemeVariantProperty)
        {
            _theme = null;
            InvalidateVisual();
        }
        else if (change.Property == SheetProperty)
        {
            UpdateIndex(rebuild: false);
        }
        else if (change.Property == LibraryProperty)
        {
            UpdateIndex(rebuild: true);
        }
        else if (change.Property == ToolProperty)
        {
            ActivateTool(change.GetNewValue<SchematicTool?>() ?? SelectTool);
        }
    }

    private void ActivateTool(SchematicTool tool)
    {
        if (ReferenceEquals(tool, _activeTool))
        {
            return;
        }

        _activeTool.HintChanged -= OnToolHintChanged;
        _activeTool.Deactivate();
        _activeTool = tool;
        tool.HintChanged += OnToolHintChanged;
        tool.Activate(_host);
        ToolHint = tool.Hint;
        if (!CanShowProblems)
        {
            ShowProblemAt(null);
        }

        ShowProbeTarget(alt: false);
    }

    private void OnToolHintChanged(object? sender, EventArgs e) => ToolHint = _activeTool.Hint;

    private void SetPreview(Sheet? preview)
    {
        if (ReferenceEquals(preview, _preview))
        {
            return;
        }

        _preview = preview;
        UpdateIndex(rebuild: false);
        InvalidateVisual();
    }

    private void UpdateIndex(bool rebuild)
    {
        var sheet = DisplayedSheet;
        if (sheet is null)
        {
            _index = null;
            _markers = SheetMarkers.Empty;
            _buses = SheetBuses.Empty;
            _stack = PartStack.Empty;
            return;
        }

        if (_index is null || rebuild)
        {
            _index = new SpatialIndex(sheet, new SheetGeometry(ComponentBounds, SheetWords.BoundsOf));
        }
        else
        {
            _index.Update(sheet);
        }

        _markers = SheetMarkers.Compute(sheet, _pins);
        _buses = SheetBuses.Compute(sheet, _pins);

        // In drawing order, as the index gives what is visible: components under ports, older ones under newer.
        _stack = PartStack.Compute([.. sheet.Objects.Values
            .Where(o => o is ComponentInstance or Port)
            .OrderBy(o => o is Port)
            .ThenBy(o => o.Id)
            .Select(o => (o.Id, _index.ShapeOf(o.Id)!.Value.Bounds))]);
    }

    /// <summary>The symbol's bounds; without a symbol, a box around the definition's pins (the placeholder).</summary>
    private GridRect? ComponentBounds(ComponentInstance component)
    {
        var reference = component.Definition.ToString();
        if (Library?.FindSymbol(reference) is { } symbol)
        {
            return symbol.BoundsAt(component.Position, component.Orientation);
        }

        if (Library?.Find(reference) is not { Pins.Length: > 0 } definition)
        {
            return null;
        }

        var bounds = new GridRect(component.Position, component.Position);
        foreach (var pin in definition.Pins)
        {
            var point = component.Orientation.Apply(pin.Position) + component.Position;
            bounds = bounds.Union(new GridRect(point, point));
        }

        return bounds.Inflate(SnapStep / 2);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var position = e.GetPosition(this);
        View = View.ZoomAround(position, Math.Pow(1.2, e.Delta.Y));
        ShowProblemAt(position);
        PointerPosition = View.Snap(position, SnapStep);
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        var point = e.GetCurrentPoint(this);
        if (point.Properties.IsMiddleButtonPressed || (_spaceHeld && point.Properties.IsLeftButtonPressed))
        {
            _spacePanned |= _spaceHeld;
            _panFrom = point.Position;
            e.Pointer.Capture(this);
            e.Handled = true;
        }
        else if (point.Properties.IsLeftButtonPressed)
        {
            e.Pointer.Capture(this);
            _activeTool.PointerPressed(ToolPointerAt(point.Position, e.KeyModifiers));
            e.Handled = true;
        }
    }

    /// <summary>A screen point as the tools see it: in sheet units, with a hit tolerance of a few pixels.</summary>
    internal ToolPointer ToolPointerAt(Point screen, KeyModifiers modifiers)
    {
        var view = View;
        var sheet = view.ToSheet(screen);
        return new ToolPointer(
            new GridPoint((int)Math.Round(sheet.X), (int)Math.Round(sheet.Y)),
            view.Snap(screen, SnapStep),
            modifiers,
            Math.Max(1, (int)Math.Ceiling(HitTolerancePixels / view.Zoom)));
    }

    /// <summary>How close, in pixels, the pointer must be to an object to hit it.</summary>
    public const double HitTolerancePixels = 4;

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var position = e.GetPosition(this);
        PointerPosition = View.Snap(position, SnapStep);
        if (_panFrom is { } from)
        {
            View = View.Pan(position - from);
            _panFrom = position;
            e.Handled = true;
        }
        else
        {
            _activeTool.PointerMoved(ToolPointerAt(position, e.KeyModifiers));
            ShowProblemAt(position);
        }

        _pointerAt = position;
        ShowProbeTarget(e.KeyModifiers.HasFlag(KeyModifiers.Alt));
    }

    /// <summary>The badges of <see cref="Problems"/> on a sheet: each at the top right corner of its part.</summary>
    private IEnumerable<(GridPoint At, ProblemMark Problem)> ProblemBadges(Sheet sheet)
    {
        foreach (var (id, problem) in Problems ?? new Dictionary<ObjectId, ProblemMark>())
        {
            if (sheet.Find(id) is ComponentInstance component && ComponentBounds(component) is { } bounds)
            {
                yield return (new GridPoint(bounds.Max.X, bounds.Min.Y), problem);
            }
        }
    }

    /// <summary>What the badges and the square markers under a screen point report, a line each; null where there is none.</summary>
    internal string? ProblemAt(Point screen)
    {
        if (DisplayedSheet is not { } sheet)
        {
            return null;
        }

        var view = View;
        var badgeReach = Math.Max(SchematicFrame.BadgeRadius * view.Zoom, SchematicFrame.MinBadgePixels) + 2;
        var markerReach = (SchematicFrame.MarkerSize * view.Zoom) + HitTolerancePixels;
        bool IsNear(GridPoint at, double reach) => Point.Distance(view.ToScreen(at), screen) <= reach;

        var lines = ProblemBadges(sheet).Where(b => IsNear(b.At, badgeReach)).SelectMany(b => b.Problem.Messages).ToList();
        if (lines.Count == 0)
        {
            if (_markers.UnconnectedPins.Any(p => IsNear(p, markerReach)))
            {
                lines.Add("This pin is not connected.");
            }
            else if (_markers.DanglingEnds.Any(p => IsNear(p, markerReach)))
            {
                lines.Add("This wire end is not connected.");
            }
        }

        return lines.Count == 0 ? null : string.Join('\n', lines.Distinct());
    }

    private string? _shownProblem;

    /// <summary>
    /// Whether a popup may say what is wrong under the pointer. Not while something is placed, drawn or dragged: its own
    /// loose end is right under the pointer then, and the popup would be in the way until it is connected.
    /// </summary>
    private bool CanShowProblems => _activeTool switch
    {
        PlacementTool or Tools.WireTool => false,
        Tools.SelectTool select => select.IsIdle,
        _ => true,
    };

    /// <summary>Shows what is wrong at a screen point, or nothing.</summary>
    private void ShowProblemAt(Point? screen)
    {
        var problem = screen is { } point && CanShowProblems ? ProblemAt(point) : null;
        if (problem == _shownProblem)
        {
            return;
        }

        // Closed and opened again, so that it moves to the marker the pointer is on now.
        _shownProblem = problem;
        ToolTip.SetIsOpen(this, false);
        ToolTip.SetTip(this, problem);
        if (problem is not null)
        {
            ToolTip.SetIsOpen(this, true);
        }
    }

    private Point? _pointerAt;
    private ProbeTarget _probeTarget;

    /// <summary>What a click would plot now, which the pointer shows; none while not probing.</summary>
    public ProbeTarget ProbeTarget => _probeTarget;

    /// <summary>Shows what a probe would measure under the pointer: with the probe tool, while picking, or while Alt is held in the select tool.</summary>
    private void ShowProbeTarget(bool alt)
    {
        var probing = !IsPreview && _panFrom is null && (_activeTool is Tools.ProbeTool or Tools.PickTool || (alt && _activeTool is SelectTool { IsIdle: true }));
        var target = !probing || _pointerAt is not { } at ? ProbeTarget.None : TargetAt(at);
        if (target == _probeTarget)
        {
            return;
        }

        _probeTarget = target;
        Cursor = ProbeCursors.For(target, TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);
    }

    private ProbeTarget TargetAt(Point screen)
    {
        var pointer = ToolPointerAt(screen, KeyModifiers.None);
        var hits = _index?.HitTest(pointer.Position, pointer.Tolerance) ?? [];
        if (_activeTool is PickTool pick)
        {
            return pick.Choose(hits).Target;
        }

        var hit = hits.Count > 0 ? Sheet?.Find(hits[0]) : null;
        if (hit is not null && ProbeTargetOf?.Invoke(hits[0]) is { } known)
        {
            return known;
        }

        return hit switch
        {
            Wire or NetLabel or Port or BusTap => ProbeTarget.Voltage,
            ComponentInstance part when Library?.Find(part.Definition.ToString())?.Kind != ComponentKind.Ground => ProbeTarget.Current,
            _ => ProbeTarget.Nothing,
        };
    }

    /// <summary>
    /// Does what a key does on the sheet, for a menu or a button: the tool in use gets it first (turning the part being
    /// placed, say), and otherwise the select tool.
    /// </summary>
    public bool PressToolKey(Key key, KeyModifiers modifiers)
    {
        if (_activeTool.KeyDown(key, modifiers))
        {
            return true;
        }

        if (_activeTool is Tools.SelectTool)
        {
            return false;
        }

        SetCurrentValue(ToolProperty, null);
        return _activeTool.KeyDown(key, modifiers);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_panFrom is not null)
        {
            _panFrom = null;
            e.Pointer.Capture(null);
            e.Handled = true;
        }
        else if (e.InitialPressMouseButton == MouseButton.Left)
        {
            e.Pointer.Capture(null);
            _activeTool.PointerReleased(ToolPointerAt(e.GetPosition(this), e.KeyModifiers));
            e.Handled = true;
        }
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _panFrom = null;
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        PointerPosition = null;
        _pointerAt = null;
        ShowProblemAt(null);
        ShowProbeTarget(alt: false);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key is Key.LeftAlt or Key.RightAlt)
        {
            ShowProbeTarget(alt: true);
        }

        if (e.Key == Key.Space)
        {
            // Space+drag pans; Space pressed and let go without a drag goes to the tool (rotate).
            if (!_spaceHeld)
            {
                _spacePanned = false;
            }

            _spaceHeld = true;
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
        {
            _activeTool.Escape();
            e.Handled = true;
        }
        else if (!e.Handled && _activeTool.KeyDown(e.Key, e.KeyModifiers))
        {
            e.Handled = true;
        }
        else if (!e.Handled && e.KeyModifiers == KeyModifiers.None && ToolForKey(e.Key) is { } tool)
        {
            SetCurrentValue(ToolProperty, tool);
            e.Handled = true;
        }
    }

    /// <summary>The tool a single key switches to (W, L, U, H, P, T, S, and B to probe), as in KiCad and LTspice.</summary>
    private SchematicTool? ToolForKey(Key key) => key switch
    {
        Key.W => WireTool,
        Key.L => NetLabelTool,
        Key.U => BusTapTool,
        Key.H => PortTool,
        Key.P => GroundTool,
        Key.T => TextTool,
        Key.S => DirectiveTool,
        Key.B => ProbeTool,
        _ => null,
    };

    private Task<string?> ShowTextPrompt(TextRequest request)
    {
        var result = new TaskCompletionSource<string?>();
        var box = new TextBox
        {
            Text = request.Initial,
            AcceptsReturn = request.Multiline,
            MinWidth = 220,
        };
        if (request.Multiline)
        {
            box.MinHeight = 64; // one line keeps the theme's height
        }

        var hint = request.Multiline ? "Ctrl+Enter to place, Esc to cancel" : "Enter to place, Esc to cancel";
        var flyout = new Flyout
        {
            Placement = PlacementMode.Pointer,
            Content = new StackPanel
            {
                Spacing = 4,
                Orientation = Avalonia.Layout.Orientation.Vertical,
                Children = { new TextBlock { Text = request.Title }, box, new TextBlock { Text = hint, Opacity = 0.7 } },
            },
        };

        // Before the box itself, which takes Enter for a new line, with Ctrl too.
        box.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter && (!request.Multiline || e.KeyModifiers.HasFlag(KeyModifiers.Control)))
            {
                result.TrySetResult(box.Text);
                flyout.Hide();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                flyout.Hide();
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
        flyout.Opened += (_, _) =>
        {
            box.Focus();
            box.SelectAll();
        };
        flyout.Closed += (_, _) =>
        {
            result.TrySetResult(null);
            Focus();
        };
        flyout.ShowAt(this, showAtPointer: true);
        return result.Task;
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (e.Key is Key.LeftAlt or Key.RightAlt)
        {
            ShowProbeTarget(alt: false);
        }

        if (e.Key == Key.Space)
        {
            _spaceHeld = false;
            if (!_spacePanned)
            {
                _activeTool.KeyDown(Key.Space, e.KeyModifiers);
            }

            e.Handled = true;
        }
    }

    /// <summary>What tools see of the canvas.</summary>
    private sealed class ToolHost(SchematicCanvas canvas) : ISchematicToolHost
    {
        public Sheet? Sheet => canvas.Sheet;

        public SpatialIndex? Index => canvas._index;

        public IPinResolver Pins => canvas._pins;

        public IReadOnlySet<ObjectId> Selection
        {
            get => canvas.Selection;
            set => canvas.SetCurrentValue(SelectionProperty, value);
        }

        public Sheet? Preview
        {
            get => canvas._preview;
            set => canvas.SetPreview(value);
        }

        public SelectionBox? SelectionBox
        {
            get => canvas._selectionBox;
            set
            {
                if (canvas._selectionBox != value)
                {
                    canvas._selectionBox = value;
                    canvas.InvalidateVisual();
                }
            }
        }

        public GridPoint? Target
        {
            get => canvas._target;
            set
            {
                if (canvas._target != value)
                {
                    canvas._target = value;
                    canvas.InvalidateVisual();
                }
            }
        }

        public ISchematicClipboard Clipboard => canvas.Clipboard;

        public IComponentCatalog? Library => canvas.Library;

        public Task<string?> RequestTextAsync(TextRequest request) => (canvas.TextPrompt ?? canvas.ShowTextPrompt)(request);

        public void Execute(SchematicEdit edit) => canvas.EditRequested?.Invoke(canvas, new SchematicEditEventArgs(edit));

        public void Probe(ObjectId id) => canvas.ProbeRequested?.Invoke(canvas, id);

        public void EndTool() => canvas.SetCurrentValue(ToolProperty, null);
    }

    /// <summary>
    /// Pins from the symbols, for junction dots, unconnected-pin markers and tools; a component without a symbol
    /// uses its definition's pins, so wires still connect to its placeholder. So does a part whose definition says which pins are buses: a
    /// block, and one with a bus as wide as its values say.
    /// </summary>
    private sealed class SymbolPins(SchematicCanvas canvas) : IPinResolver
    {
        private readonly ConditionalWeakTable<SymbolDefinition, ResolvedPins> _cache = new();

        public ResolvedPins? Resolve(ComponentInstance component)
        {
            var reference = component.Definition.ToString();
            var definition = canvas.Library?.Find(reference);
            if (component.Definition.SheetId is null && definition?.Variant is null && canvas.Library?.FindSymbol(reference) is { } symbol)
            {
                return _cache.GetValue(symbol, s => new ResolvedPins([.. s.Pins.Select(p => new ResolvedPin(p.Name, p.Position))]));
            }

            return (definition?.Variant?.Invoke(component.Properties) ?? definition) is { } own
                ? new ResolvedPins([.. own.Pins.Select(p => new ResolvedPin(p.Name, p.Position, p.Bus))])
                : null;
        }
    }

    private sealed class DrawOperation(Rect bounds, SchematicFrame frame, SchematicPainter painter, FrameStats stats) : ICustomDrawOperation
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
            painter.Paint(lease.SkCanvas, frame);
            stats.Painted(Stopwatch.GetElapsedTime(started));
        }

        public void Dispose()
        {
        }
    }
}

/// <summary>An edit a tool asks the document owner to make.</summary>
public sealed class SchematicEditEventArgs(SchematicEdit edit) : EventArgs
{
    public SchematicEdit Edit { get; } = edit;
}
