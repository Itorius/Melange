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
    public bool Equals(PlotLayout? other) =>
        other is not null && Plot == other.Plot && XLogarithmic == other.XLogarithmic && Vectors.SequenceEqual(other.Vectors);

    public override int GetHashCode() => HashCode.Combine(Plot, XLogarithmic, Vectors.Length);
}
