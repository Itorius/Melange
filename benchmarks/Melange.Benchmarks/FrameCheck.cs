using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Media;
using Melange.Controls.Plotting;
using Melange.Results.Decimation;
using SkiaSharp;

namespace Melange.Benchmarks;

/// <summary>
/// A quick check of the work behind one plot frame on a large file: decimating three traces for a
/// 1920 px wide plot and painting them (CPU raster, slower than the app's GPU canvas), over a
/// sequence of zoom and pan steps like a user's.
/// </summary>
internal static class FrameCheck
{
    private const int Width = 1920;
    private const int Height = 1080;

    public static int Run(int points)
    {
        var clock = Stopwatch.StartNew();
        var path = LargeFile.Path(points);
        Report("write (first run only) + locate", clock);

        clock.Restart();
        using var data = Melange.Results.LTspice.LTspiceRawReader.Open(path);
        var plot = data.Plots[0];
        Report($"open header ({points:N0} points, {data.DataReads} values read)", clock);

        clock.Restart();
        var pyramids = plot.Vectors.AsParallel().Select(v => MinMaxPyramid.Build(new TraceSamples(plot.Scale!, v))).ToList();
        Report($"build {pyramids.Count} pyramids in parallel ({pyramids.Sum(p => p.SizeInBytes) / 1024} KB)", clock);

        var traces = pyramids.Select((p, i) => new PlotTrace(p.Source.Vector.Name, Colors.Red, p)).ToList();
        var area = new Rect(0, 0, Width, Height).Deflate(new Thickness(72, 10, 18, 26));
        var columns = (int)area.Width;
        var end = plot.Scale![points - 1];
        var view = new AxisRange(0, end);
        var outputs = traces.Select(_ => new TracePoints()).ToList();
        using var surface = SKSurface.Create(new SKImageInfo(Width, Height));

        var decimate = new List<double>();
        var paint = new List<double>();
        var reads = new List<long>();
        for (var frame = 0; frame < 200; frame++)
        {
            // Zoom in for a while, pan, zoom back out.
            view = frame switch
            {
                < 60 => Zoom(view, 0.9, end * 0.37),
                < 140 => Shift(view, view.Span / 40),
                _ => Zoom(view, 1 / 0.9, end * 0.37),
            };
            if (view.Min < 0 || view.Max > end)
            {
                view = new AxisRange(0, end);
            }

            var before = data.DataReads;
            clock.Restart();
            var edges = new double[columns + 1];
            for (var k = 0; k <= columns; k++)
            {
                edges[k] = view.Min + (view.Span * k / columns);
            }

            var lines = new List<TraceLine>();
            var x = new AxisMapping(view, area.Left, area.Right);
            var y = new AxisMapping(new AxisRange(-0.5, 1.5), area.Bottom, area.Top);
            for (var t = 0; t < traces.Count; t++)
            {
                Decimator.Decimate(traces[t].Pyramid, 0, points, edges, outputs[t]);
                var pixels = new float[outputs[t].Count * 2];
                for (var i = 0; i < outputs[t].Count; i++)
                {
                    pixels[2 * i] = (float)x.ToPixel(outputs[t].X[i]);
                    pixels[(2 * i) + 1] = (float)y.ToPixel(outputs[t].Y[i]);
                }

                lines.Add(new TraceLine(pixels, pixels.Length, traces[t].Color, 1.5, false, outputs[t].IsRaw));
            }

            decimate.Add(clock.Elapsed.TotalMilliseconds);
            reads.Add(data.DataReads - before);

            clock.Restart();
            var step = Ticks.Step(view, 20);
            var xTicks = Ticks.Linear(view, step).Select(v => new Tick(v, true, step)).ToList();
            var yTicks = Ticks.Linear(y.Range, 0.2).Select(v => new Tick(v, true, 0.2)).ToList();
            var plotFrame = new PlotFrame(new Size(Width, Height), area, view, y.Range, false, xTicks, yTicks, "s", "V", lines, PlotTheme.Dark, null, null, []);
            using (var renderer = new SkiaTraceRenderer(surface.Canvas))
            {
                PlotPainter.Paint(renderer, plotFrame);
            }

            surface.Canvas.Flush();
            paint.Add(clock.Elapsed.TotalMilliseconds);
        }

        Console.WriteLine();
        Console.WriteLine($"Per frame, {traces.Count} traces, {columns} columns, 200 frames:");
        Console.WriteLine($"  decimate: mean {decimate.Average():F2} ms, max {decimate.Max():F2} ms, values read mean {reads.Average():F0}");
        Console.WriteLine($"  paint (CPU raster {Width}x{Height}): mean {paint.Average():F2} ms, max {paint.Max():F2} ms");
        Console.WriteLine($"  total: mean {decimate.Zip(paint).Average(p => p.First + p.Second):F2} ms (16.7 ms = 60 fps)");
        return 0;
    }

    private static AxisRange Zoom(AxisRange range, double factor, double anchor) => range.Zoom(factor, anchor);

    private static AxisRange Shift(AxisRange range, double delta) => range.Shift(delta);

    private static void Report(string what, Stopwatch clock) =>
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{what}: {clock.Elapsed.TotalMilliseconds:F1} ms"));
}
