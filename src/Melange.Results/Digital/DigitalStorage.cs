using System.Numerics;

namespace Melange.Results.Digital;

/// <summary>
/// A digital signal at the points of a plot, so that it can be used like any other vector. Between those points it has changes that
/// this does not show; what needs them takes them from <see cref="Signal"/>.
/// </summary>
/// <param name="signal">The signal.</param>
/// <param name="scale">The axis of the plot; null for an operating point.</param>
/// <param name="steps">The runs of the plot.</param>
/// <param name="length">How many points the plot has.</param>
/// <param name="high">What a high level is: 1, or a voltage.</param>
/// <param name="isVoltage">Whether the values are to be taken as a voltage and not as states.</param>
public sealed class DigitalStorage(DigitalSignal signal, ResultVector? scale, IReadOnlyList<StepRange> steps, int length, double high, bool isVoltage) : ILogicStorage
{
    public DigitalSignal Signal => signal;

    public LogicLane? Logic => isVoltage ? null : field ??= new LogicLane([new DigitalSource(this)], null);

    /// <summary>What a high level is: 1, or a voltage.</summary>
    public double High => high;

    public int Length => length;

    public bool IsComplex => false;

    /// <summary>The state at a point; null when the signal has none there.</summary>
    public LogicState? StateAt(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, length);

        // An operating point has no axis, or that of the value that is stepped.
        var wave = signal.Runs[RunAt(index)];
        return wave.Count == 1 || scale is null ? wave.At(double.NegativeInfinity) : wave.At(scale[index]);
    }

    public double GetReal(int index) => StateAt(index) is { } state ? state.ToNumber() * high : double.NaN;

    public Complex GetComplex(int index) => GetReal(index);

    public void ReadReal(int start, Span<double> destination)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(start, length - destination.Length);
        if (destination.IsEmpty)
        {
            return;
        }

        scale?.ReadReal(start, destination);
        for (var run = RunAt(start); !destination.IsEmpty; run++)
        {
            var count = Math.Min(steps[run].Start + steps[run].Count - start, destination.Length);
            Read(signal.Runs[run], destination[..count]);
            destination = destination[count..];
            start += count;
        }
    }

    public void ReadComplex(int start, Span<Complex> destination)
    {
        var values = new double[destination.Length];
        ReadReal(start, values);
        for (var i = 0; i < values.Length; i++)
        {
            destination[i] = values[i];
        }
    }

    /// <summary>Puts the values in the place of the points they are at.</summary>
    private void Read(LogicWave wave, Span<double> points)
    {
        var times = wave.Times;
        var states = wave.States;
        var at = 0;
        for (var i = 0; i < points.Length; i++)
        {
            var x = scale is null || wave.Count <= 1 ? double.NegativeInfinity : points[i];
            if (wave.Count == 0)
            {
                points[i] = double.NaN;
                continue;
            }

            if (i == 0 || times[at] > x)
            {
                at = wave.IndexAt(x);
            }

            while (at + 1 < times.Length && times[at + 1] <= x)
            {
                at++;
            }

            points[i] = states[at].ToNumber() * high;
        }
    }

    /// <summary>The signal during some points of the plot; null when they are of more than one run.</summary>
    internal LogicWave? WaveOf(StepRange points) => RunAt(points.Start) is var run && run == RunAt(points.Start + points.Count - 1) ? signal.Runs[run] : null;

    /// <summary>The run a point is in. One without points has none.</summary>
    private int RunAt(int point)
    {
        int low = 0, high = steps.Count - 1;
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            (low, high) = steps[middle].Start <= point ? (middle, high) : (low, middle - 1);
        }

        return low;
    }
}
