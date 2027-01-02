using System.Buffers;

namespace Melange.Results.Digital;

/// <summary>Values that are those of digital signals, with changes between the points of the plot.</summary>
public interface ILogicStorage : IVectorStorage
{
    /// <summary>The signals themselves; null when the values are shown as a voltage.</summary>
    LogicLane? Logic { get; }
}

/// <summary>
/// What a lane of a plot shows: a digital signal, a voltage taken as one (<c>logic(V(out), 2.5)</c>), or several of them as a number
/// (<c>hex(D(q1), D(q0))</c>).
/// </summary>
public sealed class LogicLane
{
    internal LogicLane(IReadOnlyList<LogicSource> bits, BusFormat? format)
    {
        Bits = bits;
        Format = format;
    }

    /// <summary>The signals, the most significant one first.</summary>
    internal IReadOnlyList<LogicSource> Bits { get; }

    /// <summary>How the number is written; null for one signal by itself.</summary>
    public BusFormat? Format { get; }

    /// <summary>The lane of a vector; null for one with values that are not logic.</summary>
    public static LogicLane? Of(ResultVector vector)
    {
        ArgumentNullException.ThrowIfNull(vector);
        return (vector.Storage as ILogicStorage)?.Logic;
    }

    /// <summary>
    /// The signals over a part of a plot. A voltage is read from start to end for this, so it takes as long as reading all of its points.
    /// </summary>
    /// <param name="scale">The x axis of the plot.</param>
    /// <param name="step">The points of a run, or of several that make one curve.</param>
    public BusWave Read(ResultVector scale, StepRange step)
    {
        ArgumentNullException.ThrowIfNull(scale);
        ArgumentNullException.ThrowIfNull(step);
        return new BusWave([.. Bits.Select(b => step.Count == 0 ? LogicWave.Empty : b.Read(scale, step))], Format);
    }
}

/// <summary>Where the states of one signal come from.</summary>
internal abstract class LogicSource
{
    public abstract LogicWave Read(ResultVector scale, StepRange step);
}

/// <summary>A net that the simulator kept as a digital signal.</summary>
internal sealed class DigitalSource(DigitalStorage storage) : LogicSource
{
    public override LogicWave Read(ResultVector scale, StepRange step) => storage.WaveOf(step) ?? Sampled(scale, step);

    /// <summary>Over the steps of an operating point, each of which is a run of its own with a single state.</summary>
    private LogicWave Sampled(ResultVector scale, StepRange step)
    {
        var wave = new LogicWave.Builder();
        var backwards = scale[step.Start] > scale[step.Start + step.Count - 1];
        for (var i = 0; i < step.Count; i++)
        {
            var at = step.Start + (backwards ? step.Count - 1 - i : i);
            wave.Add(scale[at], storage.StateAt(at) ?? LogicState.Unknown);
        }

        return wave.Build();
    }
}

/// <summary>A voltage, or anything else with values, that is high from a threshold on. Where it has no value it is unknown.</summary>
/// <param name="read">Reads the values from a point on.</param>
/// <param name="threshold">The lowest high value.</param>
internal sealed class ThresholdSource(ThresholdSource.Reader read, double threshold) : LogicSource
{
    private const int Chunk = 8192;

    public delegate void Reader(int start, Span<double> destination);

    public override LogicWave Read(ResultVector scale, StepRange step)
    {
        var xs = ArrayPool<double>.Shared.Rent(Chunk);
        var ys = ArrayPool<double>.Shared.Rent(Chunk);
        try
        {
            // A sweep can go down; a wave always goes up.
            var backwards = scale[step.Start] > scale[step.Start + step.Count - 1];
            var wave = new LogicWave.Builder();
            double beforeX = double.NaN, beforeY = double.NaN;
            var state = LogicState.Unknown;
            for (var done = 0; done < step.Count;)
            {
                var count = Math.Min(Chunk, step.Count - done);
                var start = step.Start + (backwards ? step.Count - done - count : done);
                var x = xs.AsSpan(0, count);
                var y = ys.AsSpan(0, count);
                scale.ReadReal(start, x);
                read(start, y);
                for (var k = 0; k < count; k++)
                {
                    var i = backwards ? count - 1 - k : k;
                    var next = double.IsNaN(y[i]) ? LogicState.Unknown : y[i] >= threshold ? LogicState.High : LogicState.Low;
                    if (done + k == 0)
                    {
                        wave.Add(x[i], next);
                    }
                    else if (next != state)
                    {
                        // Between the two points, where the line through them crosses the threshold.
                        var part = next == LogicState.Unknown || state == LogicState.Unknown ? 1 : (threshold - beforeY) / (y[i] - beforeY);
                        wave.Add(double.IsFinite(part) ? beforeX + (part * (x[i] - beforeX)) : x[i], next);
                    }

                    (beforeX, beforeY, state) = (x[i], y[i], next);
                }

                done += count;
            }

            return wave.Build();
        }
        finally
        {
            ArrayPool<double>.Shared.Return(xs);
            ArrayPool<double>.Shared.Return(ys);
        }
    }
}
