using System.Diagnostics;
using System.Globalization;
using Avalonia;
using BenchmarkDotNet.Attributes;
using Melange.Controls.Schematic;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.Library.Sources;
using Melange.Schematic;
using SkiaSharp;

namespace Melange.Benchmarks;

/// <summary>A large sheet for the schematic canvas: 2,000 parts in a 50 by 40 grid and 5,000 wires between them.</summary>
internal static class LargeSheet
{
    public const int Columns = 50;
    public const int Rows = 40;
    public const int PitchX = 128;
    public const int PitchY = 160;

    private static readonly string[] Parts = ["resistor", "capacitor", "inductor", "diode", "npn", "nmos", "voltage", "ground"];

    public static Sheet Create()
    {
        var objects = new List<SheetObject>(7_000);
        for (var row = 0; row < Rows; row++)
        {
            for (var column = 0; column < Columns; column++)
            {
                var x = column * PitchX;
                var y = row * PitchY;
                var kind = Parts[((row * Columns) + column) % Parts.Length];
                objects.Add(new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse("melange-basic:" + kind), $"U{(row * Columns) + column + 1}", new GridPoint(x, y))
                {
                    Properties = PropertyBag.Create(("value", "1k")),
                });

                // Two wires per part (an L to the right neighbour), and every other part one down to the next row.
                objects.Add(new Wire(ObjectId.NewId(), new GridPoint(x, y + 64), new GridPoint(x, y + 96)));
                objects.Add(new Wire(ObjectId.NewId(), new GridPoint(x, y + 96), new GridPoint(x + PitchX, y + 96)));
                if (((row * Columns) + column) % 2 == 0)
                {
                    objects.Add(new Wire(ObjectId.NewId(), new GridPoint(x + 32, y + 96), new GridPoint(x + 32, y + PitchY)));
                }
            }
        }

        return new Sheet(ObjectId.NewId(), "Large").With(objects);
    }
}

/// <summary>Preparing (culling, text, markers) and painting frames of <see cref="LargeSheet"/>, all of it on screen.</summary>
[MemoryDiagnoser]
public class SchematicBenchmarks
{
    private const int Width = 1920;
    private const int Height = 1080;

    private SchematicCanvas _canvas = null!;
    private SKSurface _surface = null!;
    private Melange.Controls.Schematic.SchematicFrameRenderer _renderer = null!;

    [Params(false, true)]
    public bool ZoomedIn { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _canvas = SchematicFrameCheck.CreateCanvas();
        if (ZoomedIn)
        {
            _canvas.View = new SheetView(new Point(1600, 1600), 1);
        }

        _surface = SKSurface.Create(new SKImageInfo(Width, Height));
        _renderer = new Melange.Controls.Schematic.SchematicFrameRenderer();
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _surface.Dispose();
        _renderer.Dispose();
    }

    [Benchmark]
    public void PrepareAndPaint() => _renderer.Render(_canvas, new Size(Width, Height), _surface.Canvas);
}

/// <summary>
/// A quick check of schematic frame times on <see cref="LargeSheet"/>: a sequence of pans and zooms like a
/// user's, each frame prepared and painted (CPU raster, slower than the app's GPU canvas).
/// </summary>
internal static class SchematicFrameCheck
{
    private const int Width = 1920;
    private const int Height = 1080;

    public static SchematicCanvas CreateCanvas()
    {
        var canvas = new SchematicCanvas { Library = LibraryCatalog.CreateBasic(), Sheet = LargeSheet.Create() };
        canvas.View = SheetView.Fit(canvas.SheetBounds!.Value, new Size(Width, Height));
        return canvas;
    }

    public static int Run()
    {
        var clock = Stopwatch.StartNew();
        var canvas = CreateCanvas();
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"build sheet and index ({canvas.Sheet!.Objects.Count:N0} objects): {clock.Elapsed.TotalMilliseconds:F1} ms"));

        using var surface = SKSurface.Create(new SKImageInfo(Width, Height));
        using var renderer = new Melange.Controls.Schematic.SchematicFrameRenderer();
        var fit = canvas.View;
        var prepare = new List<double>();
        var paint = new List<double>();
        var centre = new Point(Width / 2.0, Height / 2.0);
        for (var frame = 0; frame < 240; frame++)
        {
            // Whole sheet, zoom in towards the middle, pan across, zoom back out.
            canvas.View = frame switch
            {
                0 => fit,
                < 60 => canvas.View.ZoomAround(centre, 1.05),
                < 180 => canvas.View.Pan(new Vector(-12, -4)),
                _ => canvas.View.ZoomAround(centre, 1 / 1.05),
            };

            var (prepared, painted) = renderer.Render(canvas, new Size(Width, Height), surface.Canvas);
            prepare.Add(prepared.TotalMilliseconds);
            paint.Add(painted.TotalMilliseconds);
        }

        Console.WriteLine();
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Per frame, {Width}x{Height}, 240 frames (zoom in, pan, zoom out):"));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  prepare: mean {prepare.Average():F2} ms, max {prepare.Max():F2} ms"));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  paint (CPU raster): mean {paint.Average():F2} ms, max {paint.Max():F2} ms"));
        var total = prepare.Zip(paint, (a, b) => a + b).ToList();
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  total: mean {total.Average():F2} ms, p95 {total.Order().ElementAt(total.Count * 95 / 100):F2} ms, max {total.Max():F2} ms (16.7 ms = 60 fps)"));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  zoom in {total.Skip(1).Take(59).Average():F2} ms, pan {total.Skip(60).Take(120).Average():F2} ms, zoom out {total.Skip(180).Average():F2} ms (means)"));
        canvas.View = fit;
        var whole = Enumerable.Range(0, 10).Select(_ => renderer.Render(canvas, new Size(Width, Height), surface.Canvas)).Select(t => (t.Prepare + t.Paint).TotalMilliseconds).ToList();
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  whole sheet: first (cold) {total[0]:F2} ms, then mean {whole.Average():F2} ms"));
        return 0;
    }
}
