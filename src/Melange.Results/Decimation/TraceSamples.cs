using System.Buffers;
using System.Numerics;

namespace Melange.Results.Decimation;

/// <summary>What is plotted of a vector: its value, or for complex vectors a real quantity derived from it.</summary>
public enum TraceQuantity
{
    /// <summary>The value itself (the real part of a complex vector).</summary>
    Real,

    /// <summary>|z|.</summary>
    Magnitude,

    /// <summary>20 log10 |z|.</summary>
    MagnitudeDb,

    /// <summary>The phase in degrees, from -180 to 180.</summary>
    PhaseDegrees,
}

/// <summary>
/// One plottable quantity of a vector against the plot's scale: the x and y values the decimator
/// reads, in bulk.
/// </summary>
public sealed class TraceSamples
{
    public TraceSamples(ResultVector scale, ResultVector vector, TraceQuantity quantity = TraceQuantity.Real)
    {
        ArgumentNullException.ThrowIfNull(scale);
        ArgumentNullException.ThrowIfNull(vector);
        if (scale.Length != vector.Length)
        {
            throw new ArgumentException($"{vector.Name} has {vector.Length} points but the scale {scale.Name} has {scale.Length}.", nameof(vector));
        }

        Scale = scale;
        Vector = vector;
        Quantity = quantity;
    }

    /// <summary>The x axis; for AC results its real part (the frequency).</summary>
    public ResultVector Scale { get; }

    public ResultVector Vector { get; }

    public TraceQuantity Quantity { get; }

    public int Length => Vector.Length;

    public double X(int index) => Scale[index];

    public void ReadX(int start, Span<double> destination) => Scale.ReadReal(start, destination);

    public double Y(int index)
    {
        Span<double> one = stackalloc double[1];
        ReadY(index, one);
        return one[0];
    }

    /// <summary>Reads the plotted quantity of <c>destination.Length</c> points from <paramref name="start"/>.</summary>
    public void ReadY(int start, Span<double> destination)
    {
        if (Quantity == TraceQuantity.Real)
        {
            Vector.ReadReal(start, destination);
            return;
        }

        var buffer = ArrayPool<Complex>.Shared.Rent(destination.Length);
        try
        {
            var values = buffer.AsSpan(0, destination.Length);
            Vector.ReadComplex(start, values);
            for (var i = 0; i < values.Length; i++)
            {
                destination[i] = Derive(values[i], Quantity);
            }
        }
        finally
        {
            ArrayPool<Complex>.Shared.Return(buffer);
        }
    }

    /// <summary>The plotted quantity of a value; NaN (a gap) where it is not finite, such as 0 in dB.</summary>
    public static double Derive(Complex value, TraceQuantity quantity)
    {
        var derived = quantity switch
        {
            TraceQuantity.Real => value.Real,
            TraceQuantity.Magnitude => value.Magnitude,
            TraceQuantity.MagnitudeDb => 20 * Math.Log10(value.Magnitude),
            TraceQuantity.PhaseDegrees => value.Phase * (180 / Math.PI),
            _ => throw new ArgumentOutOfRangeException(nameof(quantity), quantity, null),
        };
        return double.IsFinite(derived) ? derived : double.NaN;
    }
}
