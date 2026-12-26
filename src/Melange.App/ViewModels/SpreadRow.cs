using System.Globalization;
using Melange.Core.Units;
using Melange.Results;
using Melange.Results.Measurements;

namespace Melange.App.ViewModels;

/// <summary>A measurement over all runs of a tolerance analysis, as the table beside the plot shows it.</summary>
/// <param name="Name">The measurement's name.</param>
/// <param name="Nominal">Its value with the nominal parts.</param>
/// <param name="Lowest">The lowest value, and in which run.</param>
/// <param name="Highest">The highest value, and in which run.</param>
/// <param name="Mean">The average of the runs.</param>
/// <param name="Sigma">Their standard deviation.</param>
/// <param name="Failed">In how many runs it failed; empty for none.</param>
public sealed record SpreadRow(string Name, string Nominal, string Lowest, string Highest, string Mean, string Sigma, string Failed)
{
    public static IReadOnlyList<SpreadRow> From(IReadOnlyList<MeasuredValue> measurements)
    {
        ArgumentNullException.ThrowIfNull(measurements);
        var complex = measurements.Where(m => m.IsComplex).Select(m => m.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. MeasurementSpread.Of(measurements).Select(s =>
        {
            var isDb = complex.Contains(s.Name);
            string Text(double? value) => value is not { } v ? ResponseRow.None
                : isDb ? v.ToString("0.###", CultureInfo.CurrentCulture) + " dB"
                : EngineeringNotation.FormatDisplay(v, null, 5);
            string Run(MeasuredValue? m) => m is null ? ResponseRow.None : $"{Text(m.Value)} ({StepItemViewModel.RunName(m.Step ?? 0)})";
            return new SpreadRow(s.Name, Text(s.Nominal), Run(s.Lowest), Run(s.Highest), Text(s.Mean), Text(s.Deviation),
                s.Failed == 0 ? "" : $"failed in {s.Failed.ToString(CultureInfo.CurrentCulture)}");
        })];
    }
}
