using System.Collections.Immutable;

namespace Melange.IO;

/// <summary>
/// How a profile's results were last looked at (M4): which analysis was shown, which vectors were plotted and how,
/// so a re-run or a reopened project shows the same traces. View state: a part of it that cannot be read is dropped.
/// </summary>
/// <param name="Plot">The analysis shown, by name (such as "Transient Analysis"); null for the first.</param>
/// <param name="Vectors">The plotted vectors, by name, in the order they were added.</param>
/// <param name="XLogarithmic">Whether the x axis is logarithmic.</param>
public sealed record PlotLayout(string? Plot, ImmutableArray<string> Vectors, bool XLogarithmic = false)
{
    /// <summary>
    /// The trace expressions the user added, as written, in order; the plotted ones are in <see cref="Vectors"/> too
    /// (by their text).
    /// </summary>
    public ImmutableArray<string> Expressions { get; init; } = [];

    /// <summary>Whether AC results show magnitude over phase in two panes, rather than in one with two axes.</summary>
    public bool StackedAxes { get; init; } = true;

    /// <summary>Whether AC results are drawn in the complex plane, as a Nyquist plot.</summary>
    public bool Nyquist { get; init; }

    /// <summary>How the spectrum of a transient result is taken when that is what was shown; null for the waveforms.</summary>
    public SpectrumLayout? Spectrum { get; init; }

    public bool Equals(PlotLayout? other) =>
        other is not null && Plot == other.Plot && XLogarithmic == other.XLogarithmic && StackedAxes == other.StackedAxes && Nyquist == other.Nyquist && Vectors.SequenceEqual(other.Vectors) &&
        Expressions.SequenceEqual(other.Expressions) && Spectrum == other.Spectrum;

    public override int GetHashCode() => HashCode.Combine(Plot, XLogarithmic, Vectors.Length, Expressions.Length);
}

/// <summary>The settings of a spectrum: the window's name, the time range in seconds and the fundamental in Hz; null for what Melange picks.</summary>
public sealed record SpectrumLayout(string Window, double? Start = null, double? Stop = null, double? Fundamental = null);
