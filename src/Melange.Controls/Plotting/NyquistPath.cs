using System.Numerics;
using Avalonia;

namespace Melange.Controls.Plotting;

/// <summary>
/// Turns the points of a complex curve into the lines that are seen. A loop gain can reach 100 000 while the view is a few
/// units around -1, so lines are cut at the edge of the view instead of being drawn to pixels that are far away.
/// </summary>
internal static class NyquistPath
{
    /// <summary>Points nearer than this to the one before, in pixels, are left out.</summary>
    private const double MinStep = 0.4;

    /// <summary>How far the lines go on outside the view, so that their ends are not seen.</summary>
    private const double Outside = 20;

    /// <summary>The visible parts of a curve, in pixels: x0, y0, x1, y1, ... with NaN between parts.</summary>
    /// <param name="values">The curve; values that are not finite are gaps.</param>
    /// <param name="mirrored">Whether to take the complex conjugate: the curve at negative frequencies.</param>
    /// <param name="x">The real axis.</param>
    /// <param name="y">The imaginary axis.</param>
    /// <param name="view">The visible rectangle.</param>
    public static float[] Of(ReadOnlySpan<Complex> values, bool mirrored, AxisMapping x, AxisMapping y, Rect view)
    {
        var clip = view.Inflate(Outside);
        var path = new List<float>();
        Point? last = null;
        for (var i = 0; i < values.Length; i++)
        {
            var value = values[i];
            if (!Complex.IsFinite(value))
            {
                last = null;
                continue;
            }

            var point = new Point(x.ToPixel(value.Real), y.ToPixel(mirrored ? -value.Imaginary : value.Imaginary));
            if (last is { } from)
            {
                var isEnd = i == values.Length - 1 || !Complex.IsFinite(values[i + 1]);
                if (!isEnd && Math.Abs(point.X - from.X) < MinStep && Math.Abs(point.Y - from.Y) < MinStep)
                {
                    continue;
                }

                if (Clip(from, point, clip) is var (a, b))
                {
                    Add(path, a, b);
                }
            }

            last = point;
        }

        return [.. path];
    }

    /// <summary>The circle around the origin with radius 1, as far as it is near the view.</summary>
    public static float[] UnitCircle(AxisMapping x, AxisMapping y, Rect view)
    {
        // Enough corners that the lines between them stay within a quarter of a pixel of the circle.
        var radius = Math.Abs(x.ToPixel(1) - x.ToPixel(0));
        if (radius < 3)
        {
            return [];
        }

        var corners = (int)Math.Clamp(Math.Ceiling(2 * Math.PI / Math.Sqrt(2 / radius)), 64, 20_000);
        var circle = new Complex[corners + 1];
        for (var i = 0; i <= corners; i++)
        {
            circle[i] = Complex.FromPolarCoordinates(1, 2 * Math.PI * i / corners);
        }

        return Of(circle, false, x, y, view);
    }

    /// <summary>A triangle in the middle of what is seen of a path, pointing along it; null when little is seen.</summary>
    public static float[]? Arrow(ReadOnlySpan<float> path)
    {
        const double MinLength = 60, Length = 9, HalfWidth = 4.5;
        var total = 0.0;
        for (var i = 0; i + 3 < path.Length; i += 2)
        {
            total += Step(path, i);
        }

        if (total < MinLength)
        {
            return null;
        }

        var before = 0.0;
        for (var i = 0; i + 3 < path.Length; i += 2)
        {
            var step = Step(path, i);
            if (step > 0 && before + step >= total / 2)
            {
                var t = ((total / 2) - before) / step;
                double dx = (path[i + 2] - path[i]) / step, dy = (path[i + 3] - path[i + 1]) / step;
                double px = path[i] + (t * step * dx), py = path[i + 1] + (t * step * dy);
                return
                [
                    (float)(px + (dx * Length / 2)), (float)(py + (dy * Length / 2)),
                    (float)(px - (dx * Length / 2) - (dy * HalfWidth)), (float)(py - (dy * Length / 2) + (dx * HalfWidth)),
                    (float)(px - (dx * Length / 2) + (dy * HalfWidth)), (float)(py - (dy * Length / 2) - (dx * HalfWidth)),
                ];
            }

            before += step;
        }

        return null;

        // 0 across a gap.
        static double Step(ReadOnlySpan<float> path, int i)
        {
            double dx = path[i + 2] - path[i], dy = path[i + 3] - path[i + 1];
            var step = Math.Sqrt((dx * dx) + (dy * dy));
            return double.IsNaN(step) ? 0 : step;
        }
    }

    private static void Add(List<float> path, Point a, Point b)
    {
        float ax = (float)a.X, ay = (float)a.Y;
        if (path.Count == 0 || path[^2] != ax || path[^1] != ay)
        {
            if (path.Count > 0)
            {
                path.Add(float.NaN);
                path.Add(float.NaN);
            }

            path.Add(ax);
            path.Add(ay);
        }

        path.Add((float)b.X);
        path.Add((float)b.Y);
    }

    /// <summary>The part of a line inside a rectangle (Liang-Barsky); null when it does not touch it.</summary>
    internal static (Point From, Point To)? Clip(Point a, Point b, Rect clip)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y;
        double enter = 0, leave = 1;
        if (!Cut(-dx, a.X - clip.Left) || !Cut(dx, clip.Right - a.X) || !Cut(-dy, a.Y - clip.Top) || !Cut(dy, clip.Bottom - a.Y))
        {
            return null;
        }

        return (enter == 0 ? a : new Point(a.X + (enter * dx), a.Y + (enter * dy)), leave == 1 ? b : new Point(a.X + (leave * dx), a.Y + (leave * dy)));

        bool Cut(double towards, double room)
        {
            if (towards == 0)
            {
                return room >= 0;
            }

            var t = room / towards;
            if (towards < 0)
            {
                enter = Math.Max(enter, t);
            }
            else
            {
                leave = Math.Min(leave, t);
            }

            return enter <= leave;
        }
    }
}
