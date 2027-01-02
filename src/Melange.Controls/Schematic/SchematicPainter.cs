using System.Collections.Concurrent;
using Avalonia.Media;
using Melange.Core.Geometry;
using Melange.Library.Symbols;
using TextAlignment = Melange.Library.Symbols.TextAlignment;
using SkiaSharp;

namespace Melange.Controls.Schematic;

/// <summary>
/// Paints a <see cref="SchematicFrame"/> on a Skia canvas in one pass: grid, parts, wires, text,
/// junctions and markers. Parts that overlap are painted in layers, each with its text and markers.
/// Symbol graphics are recorded once per symbol, colour and stroke width as an <see cref="SKPicture"/>
/// and replayed at every instance with its orientation as a matrix.
/// </summary>
internal sealed class SchematicPainter : IDisposable
{
    private const int MaxPictures = 1024;
    private const int MaxSprites = 4096;

    private readonly ConcurrentDictionary<(SymbolDefinition Symbol, Color Color, float Stroke), SKPicture> _pictures = new();
    private readonly ConcurrentDictionary<(SymbolDefinition Symbol, Color Color, float Stroke, Orientation Orientation, float Scale), Sprite> _sprites = new();
    private readonly SKPaint _stroke = new() { Style = SKPaintStyle.Stroke, IsAntialias = true, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
    private readonly SKPaint _fill = new() { Style = SKPaintStyle.Fill, IsAntialias = true };
    private readonly SKFont _font = new() { Subpixel = true, Edging = SKFontEdging.Antialias };

    /// <summary>
    /// Paints for a file rather than the screen: letters are placed exactly, and junctions are circles, because an SVG has
    /// no round points.
    /// </summary>
    public bool ForPicture
    {
        get;
        init
        {
            field = value;
            _font.LinearMetrics = value;
            _font.Hinting = value ? SKFontHinting.None : _font.Hinting;
        }
    }

    /// <summary>How many symbol pictures are cached; for tests.</summary>
    public int PictureCount => _pictures.Count;

    public void Paint(SKCanvas canvas, SchematicFrame frame)
    {
        var theme = frame.Theme;
        var view = frame.View;
        var lastZoom = _lastZoom;
        _lastZoom = view.Zoom;
        if (_background != theme.Background)
        {
            // Pictures and sprites have the background in them, as the fill of the symbol's body.
            Clear();
            _background = theme.Background;
        }

        canvas.Clear(ToSkia(theme.Background));
        PaintGrid(canvas, frame);

        canvas.Save();
        canvas.Scale((float)view.Zoom);
        canvas.Translate((float)-view.Origin.X, (float)-view.Origin.Y);
        var pixel = (float)(1 / view.Zoom);

        // Quantised so zooming out does not record a new picture for every frame.
        var symbolStroke = MathF.Round(Math.Max((float)SchematicFrame.SymbolWidth, pixel) * 4) / 4;
        var layerCount = frame.LayerCount;
        if (layerCount == 1)
        {
            PaintParts(canvas, frame, frame.Symbols, frame.Placeholders, symbolStroke, lastZoom);
        }
        else
        {
            var symbols = frame.Symbols.ToLookup(s => s.Layer);
            var placeholders = frame.Placeholders.ToLookup(p => p.Layer);
            var texts = frame.Texts.Where(t => t.Layer is not null).ToLookup(t => t.Layer);
            var markers = frame.CoveredMarkers.ToLookup(m => m.Layer, m => m.At);
            for (var layer = 0; layer < layerCount; layer++)
            {
                PaintParts(canvas, frame, [.. symbols[layer]], [.. placeholders[layer]], symbolStroke, lastZoom);
                PaintTexts(canvas, frame, texts[layer]);
                PaintMarkers(canvas, frame, [.. markers[layer]]);
            }
        }

        // Wires, junctions and markers are drawn in batches, one call per colour: thousands of them on a large sheet.
        // Wires go over the parts, whose bodies are filled, so that a wire across a part cannot hide behind it.
        // A wire no wider than a pixel is drawn as a hairline, which looks the same and costs a third as much. A bus stays wider.
        _stroke.PathEffect = null;
        foreach (var group in frame.Wires.GroupBy(w => (w.Color, w.IsBus)))
        {
            _stroke.StrokeWidth = group.Key.IsBus ? Math.Max((float)SchematicFrame.BusWidth, 3 * pixel)
                : SchematicFrame.WireWidth * view.Zoom <= 1 ? 0 : Math.Max((float)SchematicFrame.WireWidth, pixel);
            var points = new SKPoint[group.Count() * 2];
            var i = 0;
            foreach (var wire in group)
            {
                points[i++] = new SKPoint(wire.A.X, wire.A.Y);
                points[i++] = new SKPoint(wire.B.X, wire.B.Y);
            }

            _stroke.Color = ToSkia(group.Key.Color);
            canvas.DrawPoints(SKPointMode.Lines, points, _stroke);
        }

        PaintTexts(canvas, frame, frame.Texts.Where(t => t.Layer is null));

        foreach (var dot in frame.Dots)
        {
            _fill.Color = ToSkia(dot.Color);
            canvas.DrawCircle(dot.At.X, dot.At.Y, Math.Max((float)SchematicFrame.DotRadius, pixel), _fill);
        }

        var radius = Math.Max((float)SchematicFrame.JunctionRadius, 2 * pixel);

        if (ForPicture)
        {
            _fill.Color = ToSkia(theme.Junction);
            foreach (var junction in frame.Junctions)
            {
                canvas.DrawCircle(junction.X, junction.Y, radius, _fill);
            }
        }
        else
        {
            PaintJunctions(canvas, frame, radius);
        }

        PaintMarkers(canvas, frame, frame.Markers);

        // Problem badges: a filled disc with an exclamation mark, over the part's top right corner.
        var badgeRadius = Math.Max((float)SchematicFrame.BadgeRadius, (float)SchematicFrame.MinBadgePixels * pixel);
        foreach (var badge in frame.Badges)
        {
            _fill.Color = ToSkia(badge.Color);
            canvas.DrawCircle(badge.At.X, badge.At.Y, badgeRadius, _fill);
            _stroke.Color = ToSkia(theme.Background);
            _stroke.StrokeWidth = badgeRadius * 0.28f;
            _stroke.StrokeCap = SKStrokeCap.Round;
            canvas.DrawLine(badge.At.X, badge.At.Y - (badgeRadius * 0.5f), badge.At.X, badge.At.Y + (badgeRadius * 0.1f), _stroke);
            canvas.DrawPoint(badge.At.X, badge.At.Y + (badgeRadius * 0.5f), _stroke);
            _stroke.StrokeCap = SKStrokeCap.Butt;
        }

        if (frame.Target is { } target)
        {
            _stroke.Color = ToSkia(theme.Highlight);
            _stroke.StrokeWidth = 2 * pixel;
            canvas.DrawCircle(target.X, target.Y, Math.Max((float)SchematicFrame.TargetRadius, 5 * pixel), _stroke);
        }

        if (frame.SelectionBox is { } box)
        {
            // Left to right (inside) is solid; right to left (touching) is dashed, as in AutoCAD and KiCad.
            var rect = ToSkia(box.Rect);
            _fill.Color = ToSkia(theme.Selection).WithAlpha(box.Crossing ? (byte)0x1A : (byte)0x26);
            canvas.DrawRect(rect, _fill);
            _stroke.Color = ToSkia(theme.Selection);
            _stroke.StrokeWidth = pixel;
            _stroke.PathEffect = box.Crossing ? SKPathEffect.CreateDash([6 * pixel, 4 * pixel], 0) : null;
            canvas.DrawRect(rect, _stroke);
            _stroke.PathEffect = null;
        }

        canvas.Restore();

        if (frame.Stats is { } stats)
        {
            _font.Size = 12;
            _fill.Color = ToSkia(theme.Text);
            canvas.DrawText(stats, 8, 8 + _font.Size, SKTextAlign.Left, _font, _fill);
        }
    }

    private void PaintJunctions(SKCanvas canvas, SchematicFrame frame, float radius)
    {
        // Round points: one call, and cheaper than a path of circles. Five pixels across or less, a square
        // looks the same and is several times cheaper.
        var dots = new SKPoint[frame.Junctions.Count];
        for (var i = 0; i < dots.Length; i++)
        {
            dots[i] = new SKPoint(frame.Junctions[i].X, frame.Junctions[i].Y);
        }

        _stroke.Color = ToSkia(frame.Theme.Junction);
        _stroke.StrokeWidth = 2 * radius;
        _stroke.StrokeCap = radius * frame.View.Zoom <= 2.5 ? SKStrokeCap.Square : SKStrokeCap.Round;
        canvas.DrawPoints(SKPointMode.Points, dots, _stroke);
        _stroke.StrokeCap = SKStrokeCap.Round;
    }

    /// <summary>The bodies of the parts of one layer: symbols, and boxes for missing ones.</summary>
    private void PaintParts(SKCanvas canvas, SchematicFrame frame, IReadOnlyList<FrameSymbol> symbols, IReadOnlyList<FramePlaceholder> placeholders, float symbolStroke, double lastZoom)
    {
        var theme = frame.Theme;
        var view = frame.View;
        var pixel = (float)(1 / view.Zoom);
        if (view.Zoom <= SchematicFrame.MaxSpriteZoom)
        {
            // Zoomed out, each symbol is a small image drawn once per orientation and zoom step, then copied:
            // far cheaper than stroking every symbol's paths again.
            // While the zoom changes, sprites come in steps and are filtered to size. Once it holds still for a
            // second frame, they are drawn at exactly this zoom and copied pixel for pixel, which is cheaper.
            var still = view.Zoom == lastZoom;
            PaintSprites(canvas, symbols, frame.Symbols, symbolStroke, still ? (float)view.Zoom : SpriteScale(view.Zoom), still ? ExactSampling : SpriteSampling);
        }
        else
        {
            foreach (var symbol in symbols)
            {
                var picture = Picture(symbol.Symbol, symbol.Color, symbolStroke);
                var matrix = Matrix(symbol.Orientation, symbol.Position);
                canvas.DrawPicture(picture, in matrix);
            }
        }

        _stroke.StrokeWidth = Math.Max((float)SchematicFrame.SymbolWidth, pixel);
        _stroke.PathEffect = SKPathEffect.CreateDash([6, 4], 0);
        foreach (var placeholder in placeholders)
        {
            _fill.Color = ToSkia(theme.Background);
            canvas.DrawRect(ToSkia(placeholder.Bounds), _fill);
            _stroke.Color = ToSkia(placeholder.Color);
            canvas.DrawRect(ToSkia(placeholder.Bounds), _stroke);
        }

        foreach (var placeholder in placeholders)
        {
            _fill.Color = ToSkia(placeholder.Color);
            foreach (var pin in placeholder.Pins)
            {
                canvas.DrawRect(pin.X - 2.5f, pin.Y - 2.5f, 5, 5, _fill);
            }
        }

        _stroke.PathEffect = null;
    }

    /// <summary>Text too small to read is left out, as in KiCad; it costs more to draw than anything else.</summary>
    private void PaintTexts(SKCanvas canvas, SchematicFrame frame, IEnumerable<FrameText> texts)
    {
        foreach (var text in texts)
        {
            var height = Math.Max(text.Size, frame.MinTextHeight / frame.View.Zoom);
            if (height * frame.View.Zoom >= SchematicFrame.MinTextPixels)
            {
                DrawText(canvas, text, (float)height);
            }
        }
    }

    private void PaintMarkers(SKCanvas canvas, SchematicFrame frame, IReadOnlyList<GridPoint> markers)
    {
        if (markers.Count == 0)
        {
            return;
        }

        var pixel = (float)(1 / frame.View.Zoom);

        // Zoomed out, markers are one-pixel hairlines: as clear at that size, and far cheaper by the thousand.
        // They are squares, so without antialiasing they only snap to whole pixels, for a little less again.
        var hairline = frame.View.Zoom <= SchematicFrame.MaxSpriteZoom;
        _stroke.Color = ToSkia(frame.Theme.Marker);
        _stroke.StrokeWidth = hairline ? 0 : pixel * 1.5f;
        _stroke.IsAntialias = !hairline;
        var size = Math.Max((float)SchematicFrame.MarkerSize, 3 * pixel);
        var edges = new SKPoint[markers.Count * 8];
        var e = 0;
        foreach (var marker in markers)
        {
            SKPoint a = new(marker.X - size, marker.Y - size), b = new(marker.X + size, marker.Y - size), c = new(marker.X + size, marker.Y + size), d = new(marker.X - size, marker.Y + size);
            (edges[e], edges[e + 1], edges[e + 2], edges[e + 3], edges[e + 4], edges[e + 5], edges[e + 6], edges[e + 7]) = (a, b, b, c, c, d, d, a);
            e += 8;
        }

        canvas.DrawPoints(SKPointMode.Lines, edges, _stroke);
        _stroke.IsAntialias = true;
    }

    public void Clear()
    {
        foreach (var picture in _pictures.Values)
        {
            picture.Dispose();
        }

        _pictures.Clear();
        ClearSprites();
    }

    private void ClearAtlas()
    {
        _atlas?.Image.Dispose();
        _atlas = null;
    }

    private void ClearSprites()
    {
        ClearAtlas();
        foreach (var sprite in _sprites.Values)
        {
            sprite.Image.Dispose();
        }

        _sprites.Clear();
    }

    /// <summary>How many symbol sprites are cached; for tests.</summary>
    public int SpriteCount => _sprites.Count;

    private static readonly SKSamplingOptions SpriteSampling = new(SKFilterMode.Linear, SKMipmapMode.None);
    private static readonly SKSamplingOptions ExactSampling = new(SKFilterMode.Nearest, SKMipmapMode.None);
    private double _lastZoom = double.NaN;
    private Color _background;

    /// <summary>The scale sprites are drawn at for <paramref name="zoom"/>: the next quarter power of two up, so a sprite is never enlarged.</summary>
    internal static float SpriteScale(double zoom) => (float)Math.Pow(2, Math.Ceiling(Math.Log2(zoom) * 4) / 4);

    private Sprite SpriteFor(SymbolDefinition symbol, Color color, float stroke, Orientation orientation, float scale)
    {
        if (_sprites.Count > MaxSprites)
        {
            ClearSprites();
        }

        return _sprites.GetOrAdd((symbol, color, stroke, orientation, scale), key =>
        {
            var picture = Picture(key.Symbol, key.Color, key.Stroke);
            var bounds = ToSkia(key.Symbol.BoundsAt(GridPoint.Origin, key.Orientation));
            bounds.Inflate(key.Stroke * 2, key.Stroke * 2);
            var width = Math.Max(1, (int)Math.Ceiling(bounds.Width * key.Scale));
            var height = Math.Max(1, (int)Math.Ceiling(bounds.Height * key.Scale));
            using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
            surface.Canvas.Clear(SKColors.Transparent);
            surface.Canvas.Scale(key.Scale);
            surface.Canvas.Translate(-bounds.Left, -bounds.Top);
            var matrix = Matrix(key.Orientation, GridPoint.Origin);
            surface.Canvas.DrawPicture(picture, in matrix);
            var image = surface.Snapshot();

            // The image covers whole pixels; the sheet rectangle it is drawn into is grown to match.
            return new Sprite(image, new SKRect(bounds.Left, bounds.Top, bounds.Left + (width / key.Scale), bounds.Top + (height / key.Scale)));
        });
    }

    private sealed record Sprite(SKImage Image, SKRect Bounds);

    /// <summary>The sprites of one zoom step packed into one image, so all symbols are drawn in one call.</summary>
    private sealed record SpriteAtlas(float Scale, SKImage Image, Dictionary<(SymbolDefinition, Color, float, Orientation), (SKRect Source, SKRect Bounds)> Entries);

    private const int AtlasWidth = 2048;
    private const int MaxAtlasHeight = 4096;

    private SpriteAtlas? _atlas;
    private readonly SKPaint _atlasPaint = new();

    // Paints the symbols of one layer; the atlas is made for all symbols of the frame, so that its layers share it.
    private void PaintSprites(SKCanvas canvas, IReadOnlyList<FrameSymbol> symbols, IReadOnlyList<FrameSymbol> all, float stroke, float scale, SKSamplingOptions sampling)
    {
        var atlas = _atlas;
        if (atlas is null || atlas.Scale != scale || all.Any(s => !atlas.Entries.ContainsKey((s.Symbol, s.Color, stroke, s.Orientation))))
        {
            var keys = all.Select(s => (s.Symbol, s.Color, stroke, s.Orientation)).ToHashSet();
            if (atlas is not null && atlas.Scale == scale)
            {
                keys.UnionWith(atlas.Entries.Keys);
            }

            atlas?.Image.Dispose();
            atlas = _atlas = BuildAtlas(keys, scale);
        }

        if (atlas is null)
        {
            // Too many kinds of symbol for one atlas: draw each sprite on its own.
            foreach (var symbol in symbols)
            {
                var sprite = SpriteFor(symbol.Symbol, symbol.Color, stroke, symbol.Orientation, scale);
                var at = sprite.Bounds;
                at.Offset(symbol.Position.X, symbol.Position.Y);
                canvas.DrawImage(sprite.Image, at, sampling);
            }

            return;
        }

        var sources = new SKRect[symbols.Count];
        var transforms = new SKRotationScaleMatrix[symbols.Count];
        for (var i = 0; i < symbols.Count; i++)
        {
            var symbol = symbols[i];
            var (source, bounds) = atlas.Entries[(symbol.Symbol, symbol.Color, stroke, symbol.Orientation)];
            sources[i] = source;
            transforms[i] = new SKRotationScaleMatrix(1 / scale, 0, symbol.Position.X + bounds.Left, symbol.Position.Y + bounds.Top);
        }

        canvas.DrawAtlas(atlas.Image, sources, transforms, sampling, _atlasPaint);
    }

    private SpriteAtlas? BuildAtlas(IReadOnlyCollection<(SymbolDefinition Symbol, Color Color, float Stroke, Orientation Orientation)> keys, float scale)
    {
        // Shelf packing, tallest first; a pixel of space around each sprite keeps filtering from bleeding.
        var sprites = keys.Select(k => (Key: k, Sprite: SpriteFor(k.Symbol, k.Color, k.Stroke, k.Orientation, scale)))
            .OrderByDescending(s => s.Sprite.Image.Height)
            .ToList();
        var places = new List<(int X, int Y)>(sprites.Count);
        int x = 1, y = 1, row = 0;
        foreach (var (_, sprite) in sprites)
        {
            if (sprite.Image.Width + 2 > AtlasWidth)
            {
                return null;
            }

            if (x + sprite.Image.Width + 1 > AtlasWidth)
            {
                x = 1;
                y += row + 2;
                row = 0;
            }

            places.Add((x, y));
            x += sprite.Image.Width + 2;
            row = Math.Max(row, sprite.Image.Height);
        }

        var height = y + row + 1;
        if (height > MaxAtlasHeight)
        {
            return null;
        }

        using var surface = SKSurface.Create(new SKImageInfo(AtlasWidth, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        surface.Canvas.Clear(SKColors.Transparent);
        var entries = new Dictionary<(SymbolDefinition, Color, float, Orientation), (SKRect, SKRect)>(sprites.Count);
        for (var i = 0; i < sprites.Count; i++)
        {
            var (key, sprite) = sprites[i];
            var (px, py) = places[i];
            surface.Canvas.DrawImage(sprite.Image, px, py);
            entries[key] = (SKRect.Create(px, py, sprite.Image.Width, sprite.Image.Height), sprite.Bounds);
        }

        return new SpriteAtlas(scale, surface.Snapshot(), entries);
    }

    public void Dispose()
    {
        Clear();
        _stroke.Dispose();
        _fill.Dispose();
        _font.Dispose();
        _atlasPaint.Dispose();
    }

    /// <summary>The matrix that places symbol coordinates at <paramref name="position"/> with <paramref name="orientation"/>.</summary>
    internal static SKMatrix Matrix(Orientation orientation, GridPoint position)
    {
        var x = orientation.Apply(new GridPoint(1, 0));
        var y = orientation.Apply(new GridPoint(0, 1));
        return new SKMatrix(x.X, y.X, position.X, x.Y, y.Y, position.Y, 0, 0, 1);
    }

    private void PaintGrid(SKCanvas canvas, SchematicFrame frame)
    {
        var step = frame.GridStep;
        if (step <= 0)
        {
            return;
        }

        var view = frame.View;
        var visible = view.Visible(frame.Size);
        long firstX = FloorTo(visible.Min.X, step), firstY = FloorTo(visible.Min.Y, step);
        var columns = ((visible.Max.X - firstX) / step) + 1;
        var rows = ((visible.Max.Y - firstY) / step) + 1;
        if (columns <= 0 || rows <= 0 || columns * rows > 200_000)
        {
            return;
        }

        var points = new SKPoint[columns * rows];
        var i = 0;
        for (var row = 0L; row < rows; row++)
        {
            for (var column = 0L; column < columns; column++)
            {
                var screen = view.ToScreen(new Avalonia.Point(firstX + (column * step), firstY + (row * step)));
                points[i++] = new SKPoint((float)Math.Round(screen.X), (float)Math.Round(screen.Y));
            }
        }

        using var paint = new SKPaint { Color = ToSkia(frame.Theme.Grid), StrokeWidth = 1.5f, StrokeCap = SKStrokeCap.Square, IsAntialias = false };
        canvas.DrawPoints(SKPointMode.Points, points, paint);
    }

    private static long FloorTo(int value, int step) => (long)Math.Floor((double)value / step) * step;

    private SKPicture Picture(SymbolDefinition symbol, Color color, float stroke)
    {
        if (_pictures.Count > MaxPictures)
        {
            Clear();
        }

        return _pictures.GetOrAdd((symbol, color, stroke), key => Record(key.Symbol, key.Color, key.Stroke, _background));
    }

    private static SKPicture Record(SymbolDefinition symbol, Color color, float stroke, Color background)
    {
        using var recorder = new SKPictureRecorder();
        var bounds = ToSkia(symbol.Bounds);
        bounds.Inflate(stroke * 2, stroke * 2);
        var canvas = recorder.BeginRecording(bounds);
        using var line = new SKPaint { Style = SKPaintStyle.Stroke, IsAntialias = true, StrokeWidth = stroke, Color = ToSkia(color), StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
        using var fill = new SKPaint { Style = SKPaintStyle.Fill, IsAntialias = true, Color = ToSkia(color) };
        using (var body = BodyPath(symbol))
        using (var inside = new SKPaint { Style = SKPaintStyle.Fill, IsAntialias = true, Color = ToSkia(background) })
        {
            canvas.DrawPath(body, inside);
        }

        foreach (var primitive in symbol.Graphics)
        {
            switch (primitive)
            {
                case SymbolLine l:
                    line.PathEffect = Dash(l.Style, stroke);
                    canvas.DrawLine(l.A.X, l.A.Y, l.B.X, l.B.Y, line);
                    break;
                case SymbolRect r:
                    line.PathEffect = Dash(r.Style, stroke);
                    canvas.DrawRect(ToSkia(new GridRect(r.A, r.B)), r.Filled ? fill : line);
                    break;
                case SymbolEllipse e:
                    line.PathEffect = Dash(e.Style, stroke);
                    canvas.DrawOval(ToSkia(new GridRect(e.A, e.B)), e.Filled ? fill : line);
                    break;
                case SymbolArc a:
                    line.PathEffect = Dash(a.Style, stroke);
                    using (var path = ArcPath(a))
                    {
                        canvas.DrawPath(path, line);
                    }

                    break;
                case SymbolPolygon p:
                    line.PathEffect = Dash(p.Style, stroke);
                    using (var path = new SKPath())
                    {
                        path.AddPoly([.. p.Points.Select(q => new SKPoint(q.X, q.Y))], p.Closed);
                        canvas.DrawPath(path, p.Filled ? fill : line);
                    }

                    break;

                // Text and fields are drawn per instance, upright.
            }
        }

        foreach (var pin in symbol.Pins)
        {
            // A short tick shows where a pin is even when the graphics do not reach it.
            canvas.DrawPoint(pin.Position.X, pin.Position.Y, line);
        }

        return recorder.EndRecording();
    }

    /// <summary>
    /// Everything the symbol's outlines enclose. Many symbols, above all LTspice's, draw their body with separate lines
    /// and arcs, so the area is found from the strokes together: their outer edges, with the holes filled in.
    /// </summary>
    internal static SKPath BodyPath(SymbolDefinition symbol)
    {
        using var strokes = new SKPath();
        foreach (var primitive in symbol.Graphics)
        {
            switch (primitive)
            {
                case SymbolLine l:
                    strokes.MoveTo(l.A.X, l.A.Y);
                    strokes.LineTo(l.B.X, l.B.Y);
                    break;
                case SymbolRect r:
                    strokes.AddRect(ToSkia(new GridRect(r.A, r.B)));
                    break;
                case SymbolEllipse e:
                    strokes.AddOval(ToSkia(new GridRect(e.A, e.B)));
                    break;
                case SymbolArc a:
                    using (var arc = ArcPath(a))
                    {
                        strokes.AddPath(arc);
                    }

                    break;
                case SymbolPolygon p:
                    strokes.AddPoly([.. p.Points.Select(q => new SKPoint(q.X, q.Y))], p.Closed);
                    break;
            }
        }

        // Narrower than the lines drawn over it, so that no edge of the fill shows.
        using var pen = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = 1, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
        using var outline = pen.GetFillPath(strokes);
        var body = new SKPath();
        if (outline is null)
        {
            return body;
        }

        // Simplified, the outline is separate loops: outer edges and holes. A hole joined to its outer edge fills it.
        using var loops = outline.Simplify() ?? new SKPath(outline);
        using var measure = new SKPathMeasure(loops, forceClosed: false);
        do
        {
            using var loop = new SKPath();
            if (measure.Length > 0 && measure.GetSegment(0, measure.Length, loop, startWithMoveTo: true))
            {
                loop.Close();
                using var joined = body.Op(loop, SKPathOp.Union);
                if (joined is not null)
                {
                    body.Dispose();
                    body = new SKPath(joined);
                }
            }
        }
        while (measure.NextContour());

        return body;
    }

    /// <summary>The arc runs counter-clockwise on screen from the start direction to the end direction.</summary>
    internal static SKPath ArcPath(SymbolArc arc)
    {
        var box = ToSkia(new GridRect(arc.A, arc.B));
        double cx = box.MidX, cy = box.MidY;
        var start = Math.Atan2(arc.Start.Y - cy, arc.Start.X - cx) * 180 / Math.PI;
        var end = Math.Atan2(arc.End.Y - cy, arc.End.X - cx) * 180 / Math.PI;

        // Skia's angles grow clockwise on screen, so counter-clockwise is a negative sweep.
        var sweep = -(((start - end) % 360) + 360) % 360;
        if (sweep == 0)
        {
            sweep = -360;
        }

        var path = new SKPath();
        path.AddArc(box, (float)start, (float)sweep);
        return path;
    }

    private static SKPathEffect? Dash(LineStyle style, float stroke)
    {
        var d = Math.Max(stroke, 1) * 3;
        var g = Math.Max(stroke, 1) * 2;
        var o = Math.Max(stroke, 1);
        return style switch
        {
            LineStyle.Dash => SKPathEffect.CreateDash([d, g], 0),
            LineStyle.Dot => SKPathEffect.CreateDash([o * 0.01f, g], 0),
            LineStyle.DashDot => SKPathEffect.CreateDash([d, g, o * 0.01f, g], 0),
            LineStyle.DashDotDot => SKPathEffect.CreateDash([d, g, o * 0.01f, g, o * 0.01f, g], 0),
            _ => null,
        };
    }

    private void DrawText(SKCanvas canvas, FrameText text, float height)
    {
        if (text.Text.Length == 0)
        {
            return;
        }

        _fill.Color = ToSkia(text.Color);
        var (dx, dy, width, capHeight) = Place(text, height);

        canvas.Save();
        canvas.Translate(text.Anchor.X, text.Anchor.Y);
        if (text.Vertical)
        {
            canvas.RotateDegrees(-90);
        }

        canvas.DrawText(text.Text, dx, dy, _font, _fill);
        if (text.Overline)
        {
            var thickness = _font.Size / 14;
            canvas.DrawRect(dx, dy - capHeight - 2.5f * thickness, width, thickness, _fill);
        }

        canvas.Restore();
    }

    /// <summary>The font size for a text of height 1.</summary>
    internal const float FontScale = 0.8f;

    /// <summary>How tall capitals are; some fonts do not say.</summary>
    internal static float CapHeightOf(SKFontMetrics metrics) => metrics.CapHeight > 0 ? metrics.CapHeight : -metrics.Ascent * 0.7f;

    /// <summary>Sets the font for a text, and gives where it starts relative to its anchor before it is turned.</summary>
    private (float X, float Y, float Width, float CapHeight) Place(FrameText text, float height)
    {
        _font.Size = height * FontScale;
        var width = _font.MeasureText(text.Text);
        var metrics = _font.Metrics;
        float ascent = -metrics.Ascent, descent = metrics.Descent, capHeight = CapHeightOf(metrics);
        var (x, y) = text.Alignment switch
        {
            TextAlignment.Left => (0f, capHeight / 2),
            TextAlignment.Right => (-width, capHeight / 2),
            TextAlignment.Top => (-width / 2, ascent),
            TextAlignment.Bottom => (-width / 2, -descent),
            _ => (-width / 2, capHeight / 2),
        };
        return (x, y, width, capHeight);
    }

    /// <summary>What the drawing covers of the sheet, text included.</summary>
    public SKRect BoundsOf(SchematicFrame frame)
    {
        var all = SKRect.Empty;
        var any = false;
        foreach (var wire in frame.Wires)
        {
            Add(ToSkia(new GridRect(wire.A, wire.B)));
        }

        foreach (var symbol in frame.Symbols)
        {
            Add(ToSkia(symbol.Symbol.BoundsAt(symbol.Position, symbol.Orientation)));
        }

        foreach (var placeholder in frame.Placeholders)
        {
            Add(ToSkia(placeholder.Bounds));
        }

        foreach (var text in frame.Texts.Where(t => t.Text.Length > 0))
        {
            var (x, y, width, _) = Place(text, text.Size);
            var box = new SKRect(x, y + _font.Metrics.Ascent, x + width, y + _font.Metrics.Descent);
            if (text.Vertical)
            {
                // Turned to the left: x to the right becomes up.
                box = new SKRect(box.Top, -box.Right, box.Bottom, -box.Left);
            }

            box.Offset(text.Anchor.X, text.Anchor.Y);
            Add(box);
        }

        return all;

        void Add(SKRect box)
        {
            all = any ? new SKRect(Math.Min(all.Left, box.Left), Math.Min(all.Top, box.Top), Math.Max(all.Right, box.Right), Math.Max(all.Bottom, box.Bottom)) : box;
            any = true;
        }
    }

    private static SKRect ToSkia(GridRect rect) => new(rect.Min.X, rect.Min.Y, rect.Max.X, rect.Max.Y);

    private static SKColor ToSkia(Color color) => new(color.R, color.G, color.B, color.A);
}
