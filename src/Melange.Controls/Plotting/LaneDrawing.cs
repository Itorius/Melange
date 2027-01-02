using Avalonia;
using Avalonia.Media;
using Melange.Results.Digital;

namespace Melange.Controls.Plotting;

/// <summary>A stretch of a lane in pixels: one value, or so many changes that they cannot be told apart.</summary>
/// <param name="From">Its left end.</param>
/// <param name="To">Its right end.</param>
/// <param name="Value">The value, as an index in the wave; -1 for changes closer together than a pixel.</param>
internal readonly record struct LaneSegment(double From, double To, int Value);

/// <summary>A filled part of a lane.</summary>
internal readonly record struct LaneBlock(Rect Area, Color Color);

/// <summary>A value written in a lane, when there is room for it.</summary>
internal readonly record struct LaneText(Rect Room, string Text, bool IsUndefined);

/// <summary>A lane as it is painted, in pixels. Lines are x0, y0, x1, y1, ... with NaN between their parts.</summary>
/// <param name="Area">The lane's own rectangle.</param>
/// <param name="Label">Its name.</param>
/// <param name="Detail">The run it shows; empty for the only one.</param>
/// <param name="Color">The colour of its line.</param>
/// <param name="Line">The levels, or the outlines of the values of a bus.</param>
/// <param name="Undriven">Where nothing drives the signal: a dashed line at half the height.</param>
/// <param name="Undefined">The outlines and hatching of unknown states.</param>
/// <param name="Blocks">What is filled, behind the lines.</param>
/// <param name="Texts">The values of a bus.</param>
internal sealed record LaneFrame(Rect Area, string Label, string Detail, Color Color, float[] Line, float[] Undriven, float[] Undefined, IReadOnlyList<LaneBlock> Blocks, IReadOnlyList<LaneText> Texts);

/// <summary>The lanes of a plot and the rectangle around them.</summary>
internal sealed record LanesFrame(Rect Area, IReadOnlyList<LaneFrame> Lanes);

/// <summary>
/// Turns lanes into lines and rectangles. The work is a search for each pixel column at most, whatever the number of changes.
/// </summary>
internal static class LaneDrawing
{
    /// <summary>How strongly a high level and the values of a bus are filled.</summary>
    private const byte LevelAlpha = 36;

    /// <summary>How strongly changes are filled that are too close to be told apart.</summary>
    private const byte DenseAlpha = 150;

    /// <summary>The distance of the lines that mark an unknown state.</summary>
    private const double Hatch = 6;

    /// <summary>The narrowest value of a bus that can have a text.</summary>
    private const double MinTextWidth = 10;

    /// <summary>The stretches of a wave that are in view.</summary>
    /// <param name="wave">The values.</param>
    /// <param name="end">Where the last one ends.</param>
    /// <param name="x">The x axis.</param>
    /// <param name="column">The width of a pixel column.</param>
    public static List<LaneSegment> Segments(BusWave wave, double end, AxisMapping x, double column)
    {
        var segments = new List<LaneSegment>();
        if (wave.Count == 0)
        {
            return segments;
        }

        var (first, last) = (Math.Max(wave.Times[0], x.Range.Min), Math.Min(end, x.Range.Max));
        if (!(first < last))
        {
            return segments;
        }

        var times = wave.Times;
        var (at, stop) = (x.ToPixel(first), x.ToPixel(last));
        var i = wave.IndexAt(first);
        while (at < stop)
        {
            var next = EndOf(times, i);
            if (next - at >= column || next >= stop)
            {
                segments.Add(new LaneSegment(at, next, i));
                (at, i) = (next, i + 1);
                continue;
            }

            // Column by column until a value is wide enough again.
            var start = at;
            do
            {
                at += column;
                i = Math.Max(wave.IndexAt(x.FromPixel(at)), i + 1);
                next = EndOf(times, i);
            }
            while (at < stop && next - at < column && next < stop);
            at = Math.Min(at, stop);
            segments.Add(new LaneSegment(start, at, -1));
        }

        return segments;

        double EndOf(ReadOnlySpan<double> starts, int value) => value + 1 < starts.Length ? Math.Min(x.ToPixel(starts[value + 1]), stop) : stop;
    }

    public static LaneFrame Draw(PlotLane lane, Rect area, AxisMapping x, double column, Color unknown)
    {
        var wave = lane.Wave;
        var gap = Math.Min(3, area.Height / 8);
        var (top, bottom) = (area.Top + gap, area.Bottom - gap);
        var middle = (top + bottom) / 2;
        List<float> line = [], undriven = [], undefined = [];
        var blocks = new List<LaneBlock>();
        var texts = new List<LaneText>();
        var joined = false;
        foreach (var (from, to, value) in Segments(wave, lane.End, x, column))
        {
            var whole = new Rect(from, top, to - from, bottom - top);
            if (value < 0)
            {
                Break();
                blocks.Add(new LaneBlock(whole, Faint(lane.Color, DenseAlpha)));
                continue;
            }

            if (wave.Format is not { } format)
            {
                switch (wave.Bits[0].States[value])
                {
                    case LogicState.Unknown:
                        Break();
                        Unknown(whole, hatched: true);
                        break;
                    case LogicState.HighImpedance:
                        Break();
                        Add(undriven, from, middle, to, middle);
                        Add(undriven, double.NaN, double.NaN);
                        break;
                    case var state:
                        // One line through the levels, so that the edges between them are drawn too.
                        var level = state == LogicState.High ? top : bottom;
                        Add(line, from, level, to, level);
                        joined = true;
                        if (state == LogicState.High)
                        {
                            blocks.Add(new LaneBlock(whole, Faint(lane.Color, LevelAlpha)));
                        }

                        break;
                }

                continue;
            }

            var states = wave.StatesAt(value);
            var problem = BusFormats.Undefined(states);
            if (problem == LogicState.HighImpedance)
            {
                Add(undriven, from, middle, to, middle);
                Add(undriven, double.NaN, double.NaN);
                continue;
            }

            // Hatched where nothing is known at all; else the text shows the digits that are.
            var hatched = problem is not null && states.All(s => s == LogicState.Unknown);
            if (problem is not null)
            {
                Unknown(whole, hatched);
            }
            else
            {
                blocks.Add(new LaneBlock(whole, Faint(lane.Color, LevelAlpha)));
            }

            // Pointed ends, so that one value is told from the next.
            var point = Math.Min(3, (to - from) / 2);
            var outline = problem is null ? line : undefined;
            Add(outline, from, middle, from + point, top, to - point, top, to, middle, to - point, bottom, from + point, bottom, from, middle);
            Add(outline, double.NaN, double.NaN);
            if (!hatched && to - from >= MinTextWidth)
            {
                texts.Add(new LaneText(whole, format.Write(states), problem is not null));
            }
        }

        return new LaneFrame(area, lane.Label, lane.Detail, lane.Color, [.. line], [.. undriven], [.. undefined], blocks, texts);

        void Break()
        {
            if (joined)
            {
                Add(line, double.NaN, double.NaN);
                joined = false;
            }
        }

        void Unknown(Rect block, bool hatched)
        {
            blocks.Add(new LaneBlock(block, Faint(unknown, LevelAlpha)));
            if (wave.Format is null)
            {
                Add(undefined, block.Left, top, block.Right, top);
                Add(undefined, double.NaN, double.NaN);
                Add(undefined, block.Left, bottom, block.Right, bottom);
                Add(undefined, double.NaN, double.NaN);
            }

            if (!hatched)
            {
                return;
            }

            // Lines at 45 degrees that end at the sides of the block.
            for (var start = block.Left - block.Height + Hatch; start < block.Right; start += Hatch)
            {
                var (left, right) = (Math.Max(start, block.Left), Math.Min(start + block.Height, block.Right));
                Add(undefined, left, bottom - (left - start), right, bottom - (right - start));
                Add(undefined, double.NaN, double.NaN);
            }
        }
    }

    private static void Add(List<float> points, params ReadOnlySpan<double> values)
    {
        foreach (var value in values)
        {
            points.Add((float)value);
        }
    }

    private static Color Faint(Color color, byte alpha) => Color.FromArgb((byte)(color.A * alpha / 255), color.R, color.G, color.B);
}
