using System.Globalization;
using Melange.Core.Units;
using Melange.Results;

namespace Melange.App.ViewModels;

/// <summary>One measurement of one step, as the table beside the plot shows it.</summary>
public sealed record MeasurementRow(string Name, string Step, string Value, string At, bool Failed)
{
    /// <summary>The value in the run compared with; empty when none is, or when that run did not measure it.</summary>
    public string Compared { get; init; } = "";

    /// <summary>How much this run's value is above the other's: in percent, or in dB for an AC value.</summary>
    public string Difference { get; init; } = "";

    /// <summary>The value in each of several runs compared with, in their order; empty for one or none.</summary>
    public IReadOnlyList<string> Others { get; init; } = [];

    /// <summary>
    /// The rows for a run's measurements: by measurement, then by step. Steps are labelled with their parameter
    /// values (<c>Rv=500</c>) from <paramref name="plot"/>; where values were taken is in its x unit.
    /// </summary>
    /// <param name="measurements">The run's measurements.</param>
    /// <param name="plot">The plot with the steps.</param>
    /// <param name="compared">The measurements of each run compared with, matched by name and step.</param>
    public static IReadOnlyList<MeasurementRow> From(IReadOnlyList<MeasuredValue> measurements, Plot? plot, params IReadOnlyList<IReadOnlyList<MeasuredValue>> compared)
    {
        ArgumentNullException.ThrowIfNull(measurements);
        var unit = plot?.Scale?.Unit ?? "";
        return [.. measurements
            .Select((m, order) => (m, order))
            .GroupBy(x => x.m.Name, StringComparer.OrdinalIgnoreCase)
            .SelectMany(g => g.OrderBy(x => x.m.Step ?? -1).ThenBy(x => x.order))
            .Select(x => Row(x.m, plot, unit, [.. compared.Select(run => run.FirstOrDefault(c => c.Step == x.m.Step && string.Equals(c.Name, x.m.Name, StringComparison.OrdinalIgnoreCase)))]))];
    }

    private static MeasurementRow Row(MeasuredValue measurement, Plot? plot, string unit, IReadOnlyList<MeasuredValue?> others)
    {
        var step = measurement.Step is not { } index ? ""
            : plot?.Steps.FirstOrDefault(s => s.Index == index) is { } range ? StepItemViewModel.LabelOf(range)
            : "Step " + (index + 1).ToString(CultureInfo.InvariantCulture);
        var at = measurement.At is { } point ? $"at {EngineeringNotation.FormatDisplay(point, null, 5)}{unit}" : "";
        var compared = others is [var only] ? only : null;
        return new MeasurementRow(measurement.Name, step, Format(measurement), at, measurement.Failed)
        {
            Compared = compared is null ? "" : Format(compared),
            Difference = compared is null ? "" : DifferenceOf(measurement, compared),
            Others = others.Count > 1 ? [.. others.Select(o => o is null ? "" : Format(o))] : [],
        };
    }

    private static string Format(MeasuredValue measurement) => measurement switch
    {
        { Value: not { } } => "Failed",
        { Phase: { } phase, Value: { } db } => $"{db.ToString("0.###", CultureInfo.CurrentCulture)} dB, {phase.ToString("0.#", CultureInfo.CurrentCulture)}°",
        { Value: { } real } => EngineeringNotation.FormatDisplay(real, null, 5),
    };

    private static string DifferenceOf(MeasuredValue measurement, MeasuredValue compared) => (measurement, compared) switch
    {
        ({ Value: { } a, IsComplex: true }, { Value: { } b, IsComplex: true }) => (a - b).ToString("+0.###;-0.###;0", CultureInfo.CurrentCulture) + " dB",
        ({ Value: { } a, IsComplex: false }, { Value: { } b, IsComplex: false }) when b != 0 => ((a - b) / Math.Abs(b) * 100).ToString("+0.##;-0.##;0", CultureInfo.CurrentCulture) + "%",
        _ => "",
    };
}
