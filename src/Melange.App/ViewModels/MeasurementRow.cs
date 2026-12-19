using System.Globalization;
using Melange.Core.Units;
using Melange.Results;

namespace Melange.App.ViewModels;

/// <summary>One measurement of one step, as the table beside the plot shows it.</summary>
public sealed record MeasurementRow(string Name, string Step, string Value, string At, bool Failed)
{
    /// <summary>
    /// The rows for a run's measurements: by measurement, then by step. Steps are labelled with their parameter
    /// values (<c>Rv=500</c>) from <paramref name="plot"/>; where values were taken is in its x unit.
    /// </summary>
    public static IReadOnlyList<MeasurementRow> From(IReadOnlyList<MeasuredValue> measurements, Plot? plot)
    {
        ArgumentNullException.ThrowIfNull(measurements);
        var unit = plot?.Scale?.Unit ?? "";
        return [.. measurements
            .Select((m, order) => (m, order))
            .GroupBy(x => x.m.Name, StringComparer.OrdinalIgnoreCase)
            .SelectMany(g => g.OrderBy(x => x.m.Step ?? -1).ThenBy(x => x.order))
            .Select(x => Row(x.m, plot, unit))];
    }

    private static MeasurementRow Row(MeasuredValue measurement, Plot? plot, string unit)
    {
        var step = measurement.Step is not { } index ? ""
            : plot?.Steps.FirstOrDefault(s => s.Index == index) is { Parameters.Count: > 0 } range
                ? string.Join(", ", range.Parameters.Select(p => $"{p.Key}={EngineeringNotation.FormatDisplay(p.Value, null, 6)}"))
                : "Step " + (index + 1).ToString(CultureInfo.InvariantCulture);
        var value = measurement switch
        {
            { Value: not { } } => "Failed",
            { Phase: { } phase, Value: { } db } => $"{db.ToString("0.###", CultureInfo.CurrentCulture)} dB, {phase.ToString("0.#", CultureInfo.CurrentCulture)}°",
            { Value: { } real } => EngineeringNotation.FormatDisplay(real, null, 5),
        };
        var at = measurement.At is { } point ? $"at {EngineeringNotation.FormatDisplay(point, null, 5)}{unit}" : "";
        return new MeasurementRow(measurement.Name, step, value, at, measurement.Failed);
    }
}
