using System.Numerics;

namespace Melange.Results.Decimation;

/// <summary>
/// The phase of a complex vector in degrees, without the jumps at ±180° that taking each point's angle gives: every
/// point is within 180° of the one before it in its step. A step starts between -180° and 180°. Points without a
/// phase (zero or not a number) are gaps.
/// </summary>
public static class ContinuousPhase
{
    /// <summary>The phase of <paramref name="vector"/>; it is worked out, for all points at once, on the first read.</summary>
    public static ResultVector Of(ResultVector vector, IReadOnlyList<StepRange> steps)
    {
        ArgumentNullException.ThrowIfNull(vector);
        ArgumentNullException.ThrowIfNull(steps);
        return new ResultVector(vector.Name, VectorKind.Other, new Storage(vector, steps), "°");
    }

    private static double[] Unwrap(ResultVector vector, IReadOnlyList<StepRange> steps)
    {
        var values = new Complex[vector.Length];
        vector.ReadComplex(0, values);
        var phase = new double[values.Length];
        Array.Fill(phase, double.NaN);
        foreach (var step in steps)
        {
            double? previous = null;
            for (var i = step.Start; i < step.Start + step.Count; i++)
            {
                if (values[i] == Complex.Zero || !Complex.IsFinite(values[i]))
                {
                    continue;
                }

                var angle = values[i].Phase * (180 / Math.PI);
                if (previous is { } p)
                {
                    angle += 360 * Math.Round((p - angle) / 360);
                }

                previous = phase[i] = angle;
            }
        }

        return phase;
    }

    // Not cached when it throws (the file was unreadable then), so a later read tries again.
    private sealed class Storage(ResultVector vector, IReadOnlyList<StepRange> steps) : IVectorStorage
    {
        private readonly Lazy<double[]> _phase = new(() => Unwrap(vector, steps), LazyThreadSafetyMode.PublicationOnly);

        public int Length => vector.Length;

        public bool IsComplex => false;

        public double GetReal(int index) => _phase.Value[index];

        public Complex GetComplex(int index) => _phase.Value[index];

        public void ReadReal(int start, Span<double> destination) => _phase.Value.AsSpan(start, destination.Length).CopyTo(destination);
    }
}
