using System.Collections.Concurrent;
using Avalonia.Media;
using Melange.Core.Geometry;
using Melange.Library.Symbols;
using TextAlignment = Melange.Library.Symbols.TextAlignment;
using SkiaSharp;

namespace Melange.Controls.Schematic;

/// <summary>
/// Paints a <see cref="SchematicFrame"/> on a Skia canvas in one pass: grid, wires, symbols, text,
/// junctions and markers. Symbol graphics are recorded once per symbol, colour and stroke width
/// as an <see cref="SKPicture"/> and replayed at every instance with its orientation as a matrix.
/// </summary>
internal sealed class SchematicPainter : IDisposable
{
    private const int MaxPictures = 1024;

    private readonly ConcurrentDictionary<(SymbolDefinition Symbol, Color Color, float Stroke), SKPicture> _pictures = new();
    private readonly SKPaint _stroke = new() { Style = SKPaintStyle.Stroke, IsAntialias = true, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
    private readonly SKPaint _fill = new() { Style = SKPaintStyle.Fill, IsAntialias = true };
    private readonly SKFont _font = new() { Subpixel = true, Edging = SKFontEdging.Antialias };

    /// <summary>How many symbol pictures are cached; for tests.</summary>
    public int PictureCount => _pictures.Count;

    public void Paint(SKCanvas canvas, SchematicFrame frame)
    {
        var theme = frame.Theme;
        var view = frame.View;
        canvas.Clear(ToSkia(theme.Background));
        PaintGrid(canvas, frame);

        canvas.Save();
        canvas.Scale((float)view.Zoom);
        canvas.Translate((float)-view.Origin.X, (float)-view.Origin.Y);
        var pixel = (float)(1 / view.Zoom);

        _stroke.StrokeWidth = Math.Max((float)SchematicFrame.WireWidth, pixel);
        _stroke.PathEffect = null;
        foreach (var wire in frame.Wires)
        {
            _stroke.Color = ToSkia(wire.Color);
            canvas.DrawLine(wire.A.X, wire.A.Y, wire.B.X, wire.B.Y, _stroke);
        }

        // Quantised so zooming out does not record a new picture for every frame.
        var symbolStroke = MathF.Round(Math.Max((float)SchematicFrame.SymbolWidth, pixel) * 4) / 4;
        foreach (var symbol in frame.Symbols)
        {
            var picture = Picture(symbol.Symbol, symbol.Color, symbolStroke);
            var matrix = Matrix(symbol.Orientation, symbol.Position);
            canvas.DrawPicture(picture, in matrix);
        }

        _stroke.StrokeWidth = Math.Max((float)SchematicFrame.SymbolWidth, pixel);
        _stroke.PathEffect = SKPathEffect.CreateDash([6, 4], 0);
        foreach (var placeholder in frame.Placeholders)
        {
            _stroke.Color = ToSkia(placeholder.Color);
            canvas.DrawRect(ToSkia(placeholder.Bounds), _stroke);
        }

        foreach (var placeholder in frame.Placeholders)
        {
            _fill.Color = ToSkia(placeholder.Color);
            foreach (var pin in placeholder.Pins)
            {
                canvas.DrawRect(pin.X - 2.5f, pin.Y - 2.5f, 5, 5, _fill);
            }
        }

        _stroke.PathEffect = null;
        foreach (var text in frame.Texts)
        {
            DrawText(canvas, text);
        }

        _fill.Color = ToSkia(theme.Junction);
        var radius = Math.Max((float)SchematicFrame.JunctionRadius, 2 * pixel);
        foreach (var junction in frame.Junctions)
        {
            canvas.DrawCircle(junction.X, junction.Y, radius, _fill);
        }

        _stroke.Color = ToSkia(theme.Marker);
        _stroke.StrokeWidth = pixel * 1.5f;
        var size = Math.Max((float)SchematicFrame.MarkerSize, 3 * pixel);
        foreach (var marker in frame.Markers)
        {
            canvas.DrawRect(marker.X - size, marker.Y - size, 2 * size, 2 * size, _stroke);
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
    }

    public void Clear()
    {
        foreach (var picture in _pictures.Values)
        {
            picture.Dispose();
        }

        _pictures.Clear();
    }

    public void Dispose()
    {
        Clear();
        _stroke.Dispose();
        _fill.Dispose();
        _font.Dispose();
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

        return _pictures.GetOrAdd((symbol, color, stroke), key => Record(key.Symbol, key.Color, key.Stroke));
    }

    private static SKPicture Record(SymbolDefinition symbol, Color color, float stroke)
    {
        using var recorder = new SKPictureRecorder();
        var bounds = ToSkia(symbol.Bounds);
        bounds.Inflate(stroke * 2, stroke * 2);
        var canvas = recorder.BeginRecording(bounds);
        using var line = new SKPaint { Style = SKPaintStyle.Stroke, IsAntialias = true, StrokeWidth = stroke, Color = ToSkia(color), StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
        using var fill = new SKPaint { Style = SKPaintStyle.Fill, IsAntialias = true, Color = ToSkia(color) };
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

    private void DrawText(SKCanvas canvas, FrameText text)
    {
        if (text.Text.Length == 0)
        {
            return;
        }

        _font.Size = text.Size * 0.8f;
        _fill.Color = ToSkia(text.Color);
        var width = _font.MeasureText(text.Text);
        var metrics = _font.Metrics;
        float ascent = -metrics.Ascent, descent = metrics.Descent, capHeight = metrics.CapHeight > 0 ? metrics.CapHeight : ascent * 0.7f;
        var (dx, dy) = text.Alignment switch
        {
            TextAlignment.Left => (0f, capHeight / 2),
            TextAlignment.Right => (-width, capHeight / 2),
            TextAlignment.Top => (-width / 2, ascent),
            TextAlignment.Bottom => (-width / 2, -descent),
            _ => (-width / 2, capHeight / 2),
        };

        canvas.Save();
        canvas.Translate(text.Anchor.X, text.Anchor.Y);
        if (text.Vertical)
        {
            canvas.RotateDegrees(-90);
        }

        canvas.DrawText(text.Text, dx, dy, _font, _fill);
        canvas.Restore();
    }

    private static SKRect ToSkia(GridRect rect) => new(rect.Min.X, rect.Min.Y, rect.Max.X, rect.Max.Y);

    private static SKColor ToSkia(Color color) => new(color.R, color.G, color.B, color.A);
}
