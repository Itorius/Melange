namespace Melange.Results.Digital;

/// <summary>One digital signal in one run, or several read together as a number: the times at which any of them changed.</summary>
public sealed class BusWave
{
    private readonly double[] _times;

    /// <param name="bits">The signals, the most significant one first.</param>
    /// <param name="format">How their value is written; null for one signal by itself.</param>
    public BusWave(IReadOnlyList<LogicWave> bits, BusFormat? format)
    {
        ArgumentNullException.ThrowIfNull(bits);
        if (bits.Count == 0 || (format is null && bits.Count != 1))
        {
            throw new ArgumentException("A bus has signals and a format, and a signal by itself has none.", nameof(bits));
        }

        Bits = bits;
        Format = format;
        _times = bits.Any(b => b.Count == 0) ? [] : Merge(bits);
    }

    public IReadOnlyList<LogicWave> Bits { get; }

    public BusFormat? Format { get; }

    public int Count => _times.Length;

    /// <summary>Where each value begins, rising; the first one is the start of the run.</summary>
    public ReadOnlySpan<double> Times => _times;

    /// <summary>The last value that began at <paramref name="x"/> or before, and the first one before the run; -1 when there is none.</summary>
    public int IndexAt(double x)
    {
        if (Count == 0)
        {
            return -1;
        }

        var at = Array.BinarySearch(_times, x);
        return at >= 0 ? at : Math.Max(~at - 1, 0);
    }

    /// <summary>The states of the signals during a value, the most significant one first.</summary>
    public LogicState[] StatesAt(int index)
    {
        var time = _times[index];
        return [.. Bits.Select(b => b.At(time)!.Value)];
    }

    /// <summary>A value as text.</summary>
    public string TextAt(int index) => Format is { } format ? format.Write(StatesAt(index)) : Bits[0].States[index].ToText();

    private static double[] Merge(IReadOnlyList<LogicWave> bits)
    {
        // Two at a time, and then the results two at a time, so that no time is copied more often than needed.
        var open = new Queue<double[]>(bits.Select(b => b.Times.ToArray()));
        while (open.Count > 1)
        {
            open.Enqueue(Merge(open.Dequeue(), open.Dequeue()));
        }

        return open.Dequeue();
    }

    private static double[] Merge(double[] a, double[] b)
    {
        var merged = new double[a.Length + b.Length];
        int i = 0, j = 0, n = 0;
        while (i < a.Length || j < b.Length)
        {
            var next = j == b.Length || (i < a.Length && a[i] <= b[j]) ? a[i] : b[j];
            merged[n++] = next;
            i += i < a.Length && a[i] == next ? 1 : 0;
            j += j < b.Length && b[j] == next ? 1 : 0;
        }

        return merged[..n];
    }
}
