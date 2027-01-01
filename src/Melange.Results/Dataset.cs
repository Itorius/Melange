using System.Collections.Concurrent;
using System.Numerics;
using Melange.Results.Digital;

namespace Melange.Results;

public enum AnalysisKind
{
    Unknown,
    Transient,
    Ac,
    Dc,
    OperatingPoint,
    Noise,
    TransferFunction,
    SParameters,

    /// <summary>Worked out from a transient result (<see cref="Spectra.SpectrumPlot"/>), not read from a file.</summary>
    Spectrum,
}

public enum VectorKind
{
    Other,
    Voltage,
    Current,
    Time,
    Frequency,

    /// <summary>A digital signal: 0, 1, or no value while it is unknown or nothing drives it.</summary>
    Digital,
}

/// <summary>
/// The values of one vector. Reads are lazy: data is fetched from the file only when asked for.
/// Real vectors return their value from <see cref="GetComplex"/> with a zero imaginary part.
/// </summary>
public interface IVectorStorage
{
    int Length { get; }

    bool IsComplex { get; }

    double GetReal(int index);

    Complex GetComplex(int index);

    /// <summary>
    /// Copies the real parts of <c>destination.Length</c> values from <paramref name="start"/>.
    /// Storages override this with a faster bulk read; plotting reads millions of values this way.
    /// </summary>
    void ReadReal(int start, Span<double> destination)
    {
        CheckRange(this, start, destination.Length);
        for (var i = 0; i < destination.Length; i++)
        {
            destination[i] = GetReal(start + i);
        }
    }

    /// <summary>Copies <c>destination.Length</c> values from <paramref name="start"/>.</summary>
    void ReadComplex(int start, Span<Complex> destination) => ReadComplexByValue(this, start, destination);

    /// <summary>The value-by-value fallback of <see cref="ReadComplex"/>.</summary>
    protected static void ReadComplexByValue(IVectorStorage storage, int start, Span<Complex> destination)
    {
        ArgumentNullException.ThrowIfNull(storage);
        CheckRange(storage, start, destination.Length);
        for (var i = 0; i < destination.Length; i++)
        {
            destination[i] = storage.GetComplex(start + i);
        }
    }

    private static void CheckRange(IVectorStorage storage, int start, int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(start, storage.Length - count);
    }
}

/// <summary>One named result vector, such as <c>V(out)</c> or <c>time</c>.</summary>
/// <param name="name">The vector's name.</param>
/// <param name="kind">What it measures.</param>
/// <param name="storage">Its values.</param>
/// <param name="unit">The unit symbol when it is not the one of <paramref name="kind"/> (an expression in W, say).</param>
public sealed class ResultVector(string name, VectorKind kind, IVectorStorage storage, string? unit = null)
{
    public string Name { get; } = name;

    public VectorKind Kind { get; } = kind;

    /// <summary>The unit symbol: V, A, s, Hz, that of an expression (W, Ω, dB, ...), or empty.</summary>
    public string Unit => unit ?? Kind switch
    {
        VectorKind.Voltage => "V",
        VectorKind.Current => "A",
        VectorKind.Time => "s",
        VectorKind.Frequency => "Hz",
        _ => "",
    };

    public IVectorStorage Storage { get; } = storage;

    public int Length => Storage.Length;

    public bool IsComplex => Storage.IsComplex;

    public double this[int index] => Storage.GetReal(index);

    public Complex GetComplex(int index) => Storage.GetComplex(index);

    /// <inheritdoc cref="IVectorStorage.ReadReal"/>
    public void ReadReal(int start, Span<double> destination) => Storage.ReadReal(start, destination);

    /// <inheritdoc cref="IVectorStorage.ReadComplex"/>
    public void ReadComplex(int start, Span<Complex> destination) => Storage.ReadComplex(start, destination);

    /// <summary>Copies the real values of <paramref name="count"/> points from <paramref name="start"/>.</summary>
    public double[] ToArray(int start = 0, int? count = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(start, Length);
        var n = count ?? Length - start;
        ArgumentOutOfRangeException.ThrowIfNegative(n, nameof(count));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(n, Length - start, nameof(count));
        var values = new double[n];
        Storage.ReadReal(start, values);
        return values;
    }

    public override string ToString() => Name;
}

/// <summary>One run of a stepped analysis: its points and the parameter values it used.</summary>
public sealed record StepRange(int Index, int Start, int Count, IReadOnlyDictionary<string, double> Parameters);

/// <summary>The results of one analysis.</summary>
public sealed class Plot(string name, AnalysisKind kind, ResultVector? scale, IReadOnlyList<ResultVector> vectors, IReadOnlyList<StepRange> steps, bool isComplex, bool isLogScale = false, int? settledCount = null)
{
    private readonly ConcurrentDictionary<string, ResultVector?> _digital = new(StringComparer.OrdinalIgnoreCase);

    public string Name { get; } = name;

    public AnalysisKind Kind { get; } = kind;

    /// <summary>The x axis (time, frequency, sweep value), or null for an operating point.</summary>
    public ResultVector? Scale { get; } = scale;

    /// <summary>The result vectors, not including the scale.</summary>
    public IReadOnlyList<ResultVector> Vectors { get; } = vectors;

    /// <summary>The signals that have times of their own instead of a value at each point; empty for most circuits.</summary>
    public IReadOnlyList<DigitalSignal> Digital { get; init; } = [];

    /// <summary>One entry per run; a single entry covering all points when the analysis was not stepped.</summary>
    public IReadOnlyList<StepRange> Steps { get; } = steps;

    public bool IsComplex { get; } = isComplex;

    /// <summary>Whether the simulator swept the scale logarithmically (an AC sweep by decade or octave).</summary>
    public bool IsLogScale { get; } = isLogScale;

    public bool IsStepped => Steps.Count > 1;

    /// <summary>
    /// How many of the first points stay as they are in later plots of the same run; the ones after them may still change
    /// or go. All of them when the run is over.
    /// </summary>
    public int SettledCount => settledCount ?? PointCount;

    public int PointCount => Scale?.Length ?? (Vectors.Count > 0 ? Vectors[0].Length : Steps.Sum(s => s.Count));

    /// <summary>
    /// A vector by name, ignoring case (<c>v(out)</c> finds <c>V(out)</c>). A digital signal is there as <c>D(clk)</c>, which is 0 or 1,
    /// and as the voltage <c>V(clk)</c> that it stands for, so that what was made for a simulator without digital signals still works.
    /// </summary>
    public ResultVector? Find(string name) =>
        Scale is not null && string.Equals(Scale.Name, name, StringComparison.OrdinalIgnoreCase)
            ? Scale
            : Vectors.FirstOrDefault(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase))
            ?? (Digital.Count == 0 || name is null ? null : _digital.GetOrAdd(name, VectorOfDigital));

    private ResultVector? VectorOfDigital(string name)
    {
        if (name.Length < 4 || name[1] != '(' || name[^1] != ')' || name[0] is not ('D' or 'd' or 'V' or 'v') ||
            Digital.FirstOrDefault(s => s.Net.AsSpan().Equals(name.AsSpan(2, name.Length - 3).Trim(), StringComparison.OrdinalIgnoreCase)) is not { } signal)
        {
            return null;
        }

        var isVoltage = name[0] is 'V' or 'v';
        return new ResultVector(
            isVoltage ? $"V({signal.Net})" : signal.Name,
            isVoltage ? VectorKind.Voltage : VectorKind.Digital,
            new DigitalStorage(signal, Scale, Steps, PointCount, isVoltage ? signal.HighLevel : 1, isVoltage));
    }
}

/// <summary>
/// One result source, usually a raw file. Disposing it releases the file. Only the header is
/// read when it is opened; <see cref="DataReads"/> counts the values read since.
/// </summary>
public sealed class Dataset(string path, string title, IReadOnlyList<Plot> plots, Func<long>? dataReads = null, IDisposable? resource = null) : IDisposable
{
    public string Path { get; } = path;

    public string Title { get; } = title;

    public IReadOnlyList<Plot> Plots { get; } = plots;

    /// <summary>Values read from the file so far (for checking that opening stays lazy).</summary>
    public long DataReads => dataReads?.Invoke() ?? 0;

    /// <summary>The run's measurements (<c>.meas</c>), in the order the simulator reported them; empty when none.</summary>
    public IReadOnlyList<MeasuredValue> Measurements { get; init; } = [];

    /// <summary>The impedances of the RF ports in ohms, in the order of their numbers; empty when not known.</summary>
    public IReadOnlyList<double> PortImpedances { get; init; } = [];

    public void Dispose() => resource?.Dispose();
}

/// <summary>The result of one measurement (<c>.meas</c>), for one step of a stepped run.</summary>
/// <param name="Name">The measurement's name.</param>
/// <param name="Step">The step's index (from 0) in a stepped run; null when not stepped.</param>
/// <param name="Value">The value; for a complex (AC) value its magnitude in dB. Null when the measurement failed.</param>
/// <param name="At">Where it was taken (the crossing found, or the point asked for); null when not reported.</param>
/// <param name="Phase">For a complex value, its phase in degrees; null for a real value.</param>
public sealed record MeasuredValue(string Name, int? Step, double? Value, double? At = null, double? Phase = null)
{
    public bool Failed => Value is null;

    public bool IsComplex => Phase is not null;
}

/// <summary>A result file could not be read.</summary>
public sealed class RawFormatException : Exception
{
    public RawFormatException()
    {
    }

    public RawFormatException(string message)
        : base(message)
    {
    }

    public RawFormatException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
