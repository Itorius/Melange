using System.Globalization;
using Melange.Core.Diagnostics;

namespace Melange.Analysis;

/// <summary>Which way a signal must cross a level to count.</summary>
public enum CrossingEdge
{
    /// <summary>Going up (<c>RISE</c>).</summary>
    Rise,

    /// <summary>Going down (<c>FALL</c>).</summary>
    Fall,

    /// <summary>Either way (<c>CROSS</c>).</summary>
    Cross,
}

/// <summary>
/// A moment in the results: when <paramref name="Vector"/> crosses <paramref name="Level"/> on the given edge
/// for the given time.
/// </summary>
/// <param name="Vector">The signal, for example <c>V(out)</c>; schematic net and part names may be used.</param>
/// <param name="Level">The level it crosses.</param>
/// <param name="Edge">Which way it must cross.</param>
/// <param name="Occurrence">Which crossing counts, from 1; null for the last one.</param>
public sealed record Crossing(string Vector, double Level, CrossingEdge Edge = CrossingEdge.Cross, int? Occurrence = 1)
{
    internal void Validate(DiagnosticCollector diagnostics, string what)
    {
        Measurement.ValidateVector(diagnostics, Vector, what);
        if (!double.IsFinite(Level))
        {
            diagnostics.Error(AnalysisCodes.MeasurementValue, $"{what} needs a finite level to cross.");
        }

        if (!Enum.IsDefined(Edge))
        {
            diagnostics.Error(AnalysisCodes.MeasurementValue, $"'{Edge}' is not a crossing edge.");
        }

        if (Occurrence is < 1)
        {
            diagnostics.Error(AnalysisCodes.MeasurementValue, $"{what} counts crossings from 1 (it is {Occurrence}).");
        }
    }
}

/// <summary>What a <see cref="RangeMeasurement"/> computes over its range.</summary>
public enum RangeStatistic
{
    /// <summary>Average (<c>AVG</c>).</summary>
    Average,

    /// <summary>Root mean square (<c>RMS</c>).</summary>
    Rms,

    /// <summary>Smallest value (<c>MIN</c>).</summary>
    Min,

    /// <summary>Largest value (<c>MAX</c>).</summary>
    Max,

    /// <summary>Largest minus smallest value (<c>PP</c>).</summary>
    PeakToPeak,

    /// <summary>Integral over the range (<c>INTEG</c>).</summary>
    Integral,
}

/// <summary>
/// A measurement of a profile (SPICE's <c>.meas</c>): a typed record that each netlist dialect prints in its own
/// syntax, as analyses are. The analysis it applies to is the profile's.
/// </summary>
public abstract record Measurement
{
    private protected Measurement(string name) => Name = name;

    /// <summary>The name the result is reported under, for example <c>vmax</c>.</summary>
    public string Name { get; init; }

    internal void Validate(DiagnosticCollector diagnostics, SimulationAnalysis? analysis)
    {
        if (string.IsNullOrWhiteSpace(Name) || !ParameterSweep.IsIdentifier(Name))
        {
            diagnostics.Error(AnalysisCodes.MeasurementName, $"'{Name}' is not a measurement name; use letters, digits and underscores, starting with a letter.");
        }

        var what = $"Measurement {Name}";
        if (analysis is OperatingPoint && this is not ValueAtMeasurement { At: null })
        {
            diagnostics.Error(AnalysisCodes.MeasurementAnalysis, $"{what} needs a sweep or a time axis, which an operating point does not have; measure a value instead.");
        }

        if (analysis is TransferFunction)
        {
            diagnostics.Error(AnalysisCodes.MeasurementAnalysis, $"{what} has nothing to measure: the results of a transfer function are its gain and resistances.");
            return;
        }

        if (analysis is SParameters)
        {
            diagnostics.Error(AnalysisCodes.MeasurementAnalysis, $"{what} cannot be taken from S-parameters. Plot them and use the cursors instead.");
            return;
        }

        ValidateSettings(diagnostics, analysis, what);
    }

    private protected abstract void ValidateSettings(DiagnosticCollector diagnostics, SimulationAnalysis? analysis, string what);

    internal static void ValidateVector(DiagnosticCollector diagnostics, string vector, string what)
    {
        if (string.IsNullOrWhiteSpace(vector) || vector.Any(char.IsWhiteSpace))
        {
            diagnostics.Error(AnalysisCodes.MeasurementVector, $"{what} needs a signal such as V(out) or I(R1), without spaces (it is '{vector}').");
        }
    }

    private protected static string Format(double value) => value.ToString("G6", CultureInfo.InvariantCulture);
}

/// <summary>A statistic of a signal over the whole run, or between <see cref="From"/> and <see cref="To"/>.</summary>
/// <param name="Name">The result's name.</param>
/// <param name="Statistic">What to compute.</param>
/// <param name="Vector">The signal, for example <c>V(out)</c>.</param>
/// <param name="From">Start of the range (time, frequency or sweep value), or null for the start of the run.</param>
/// <param name="To">End of the range, or null for the end of the run.</param>
public sealed record RangeMeasurement(string Name, RangeStatistic Statistic, string Vector, double? From = null, double? To = null) : Measurement(Name)
{
    private protected override void ValidateSettings(DiagnosticCollector diagnostics, SimulationAnalysis? analysis, string what)
    {
        if (!Enum.IsDefined(Statistic))
        {
            diagnostics.Error(AnalysisCodes.MeasurementValue, $"'{Statistic}' is not a statistic.");
        }

        ValidateVector(diagnostics, Vector, what);
        if (From is { } from && !double.IsFinite(from) || To is { } to && !double.IsFinite(to))
        {
            diagnostics.Error(AnalysisCodes.MeasurementValue, $"{what} needs a finite range.");
        }
        else if (From is { } start && To is { } end && !(end > start))
        {
            diagnostics.Error(AnalysisCodes.MeasurementValue, $"{what} must end after it starts (from {Format(start)} to {Format(end)}).");
        }
    }
}

/// <summary>The value of a signal at one point; at no point for an operating point, which has only one.</summary>
/// <param name="Name">The result's name.</param>
/// <param name="Vector">The signal, for example <c>V(out)</c>.</param>
/// <param name="At">The time, frequency or sweep value; null only for an operating point.</param>
public sealed record ValueAtMeasurement(string Name, string Vector, double? At = null) : Measurement(Name)
{
    private protected override void ValidateSettings(DiagnosticCollector diagnostics, SimulationAnalysis? analysis, string what)
    {
        ValidateVector(diagnostics, Vector, what);
        if (At is null && analysis is not (null or OperatingPoint))
        {
            diagnostics.Error(AnalysisCodes.MeasurementValue, $"{what} needs the point to measure at.");
        }
        else if (At is { } at && !double.IsFinite(at))
        {
            diagnostics.Error(AnalysisCodes.MeasurementValue, $"{what} needs a finite point to measure at.");
        }
    }
}

/// <summary>The value of a signal at the moment another signal (or itself) crosses a level.</summary>
/// <param name="Name">The result's name.</param>
/// <param name="Vector">The signal to read, for example <c>V(out)</c>.</param>
/// <param name="When">The moment to read it.</param>
public sealed record ValueWhenMeasurement(string Name, string Vector, Crossing When) : Measurement(Name)
{
    private protected override void ValidateSettings(DiagnosticCollector diagnostics, SimulationAnalysis? analysis, string what)
    {
        ValidateVector(diagnostics, Vector, what);
        When.Validate(diagnostics, what);
    }
}

/// <summary>
/// The time (or frequency, or sweep value) between two crossings, such as a rise time or a propagation delay.
/// </summary>
/// <param name="Name">The result's name.</param>
/// <param name="Trigger">Where the interval starts (<c>TRIG</c>).</param>
/// <param name="Target">Where it ends (<c>TARG</c>).</param>
public sealed record IntervalMeasurement(string Name, Crossing Trigger, Crossing Target) : Measurement(Name)
{
    private protected override void ValidateSettings(DiagnosticCollector diagnostics, SimulationAnalysis? analysis, string what)
    {
        Trigger.Validate(diagnostics, what);
        Target.Validate(diagnostics, what);
    }
}
