using System.Diagnostics;
using Avalonia;
using Avalonia.Media;
using Melange.Controls.Plotting;
using Melange.Results.Digital;
using SkiaSharp;

namespace Melange.Benchmarks;

/// <summary>
/// A quick check of the work behind a plot frame with digital signals: eight that change many times, and a bus of all of them, over
/// a sequence of zoom and pan steps like a user's.
/// </summary>
internal static class LaneFrameCheck
{
    private const int Width = 1920;
    private const int Height = 1080;
    private const int Signals = 8;

    /// <summary>Frames that are not counted, while the code is compiled.</summary>
    private const int WarmUp = 40;

    public static int Run(int changes)
    {
        var random = new Random(1);
        var clock = Stopwatch.StartNew();
        var waves = Enumerable.Range(0, Signals).Select(_ =>
        {
            var wave = new LogicWave.Builder();
            var time = 0.0;
            for (var i = 0; i < changes; i++)
            {
                wave.Add(time, i % 997 == 0 ? LogicState.Unknown : (i & 1) == 0 ? LogicState.Low : LogicState.High);
                time += random.NextDouble() * 2 / changes;
            }

            return wave.Build();
        }).ToList();
        Console.WriteLine($"{Signals} signals with {waves.Min(w => w.Count):N0} changes or more: {clock.Elapsed.TotalMilliseconds:F0} ms");

        clock.Restart();
        var end = waves.Max(w => w.Times[^1]);
        var bus = new BusWave(waves, BusFormat.Hexadecimal);
        Console.WriteLine($"a bus of them, with {bus.Count:N0} changes: {clock.Elapsed.TotalMilliseconds:F0} ms");
        var lanes = waves.Select((w, i) => new PlotLane($"D(q{i})", Colors.Blue, new BusWave([w], null), end)).Append(new PlotLane("hex", Colors.Red, bus, end)).ToList();

        var area = new Rect(72, 10, Width - 90, 24 * lanes.Count);
        var view = new AxisRange(0, end);
        using var surface = SKSurface.Create(new SKImageInfo(Width, Height));
        var (draw, paint) = (new List<double>(), new List<double>());
        var parts = 0;
        for (var frame = -WarmUp; frame < 300; frame++)
        {
            if (frame == 0)
            {
                draw.Clear();
                paint.Clear();
            }

            // Zoom in until single changes show, pan, and zoom out again.
            view = frame switch
            {
                < 0 => view,
                < 120 => view.Zoom(0.9, end * 0.37),
                < 180 => view.Shift(view.Span / 40),
                _ => view.Zoom(1 / 0.9, end * 0.37),
            };
            clock.Restart();
            var x = new AxisMapping(view, area.Left, area.Right);
            var drawn = lanes.Select((l, i) => LaneDrawing.Draw(l, new Rect(area.X, area.Y + (24 * i), area.Width, 24), x, 1, Colors.Red)).ToList();
            draw.Add(clock.Elapsed.TotalMilliseconds);
            parts = Math.Max(parts, drawn.Max(d => d.Line.Length / 2));

            clock.Restart();
            var step = Ticks.Step(view, 20);
            var ticks = Ticks.Linear(view, step).Select(v => new Tick(v, true, step)).ToList();
            var whole = new PlotFrame(new Size(Width, Height), area.WithHeight(0), view, view, false, ticks, [], "s", "", [], PlotTheme.Dark, null, null, [], Lanes: new LanesFrame(area, drawn));
            using (var renderer = new SkiaTraceRenderer(surface.Canvas))
            {
                PlotPainter.Paint(renderer, whole);
            }

            surface.Canvas.Flush();
            paint.Add(clock.Elapsed.TotalMilliseconds);
        }

        Console.WriteLine($"Per frame, {lanes.Count} lanes, {draw.Count} frames, at most {parts:N0} points in a line:");
        Console.WriteLine($"  prepare: mean {draw.Average():F2} ms, max {draw.Max():F2} ms");
        Console.WriteLine($"  paint (CPU raster {Width}x{Height}): mean {paint.Average():F2} ms, max {paint.Max():F2} ms");
        Console.WriteLine($"  total: mean {draw.Zip(paint).Average(p => p.First + p.Second):F2} ms, max {draw.Zip(paint).Max(p => p.First + p.Second):F2} ms (16.7 ms = 60 fps)");
        return 0;
    }
}
