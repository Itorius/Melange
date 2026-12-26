namespace Melange.Results.Measurements;

/// <summary>One measurement over all runs of a tolerance analysis. For AC values, all numbers are magnitudes in dB.</summary>
/// <param name="Name">The measurement's name.</param>
/// <param name="Nominal">Its value with the nominal parts; null when it failed there.</param>
/// <param name="Lowest">The run with the lowest value.</param>
/// <param name="Highest">The run with the highest value.</param>
/// <param name="Mean">The average of the runs besides the nominal one.</param>
/// <param name="Deviation">Their standard deviation (of a sample); null with fewer than two.</param>
/// <param name="Count">How many of those runs have a value.</param>
/// <param name="Failed">How many runs it failed in, such as a crossing that never came.</param>
public sealed record MeasurementSpread(string Name, double? Nominal, MeasuredValue? Lowest, MeasuredValue? Highest, double? Mean, double? Deviation, int Count, int Failed)
{
    /// <summary>The spread of each measurement, in the order they were made; step 0 is the nominal run.</summary>
    public static IReadOnlyList<MeasurementSpread> Of(IEnumerable<MeasuredValue> measurements)
    {
        ArgumentNullException.ThrowIfNull(measurements);
        return [.. measurements.GroupBy(m => m.Name, StringComparer.OrdinalIgnoreCase).Select(g => Of(g.Key, [.. g]))];
    }

    private static MeasurementSpread Of(string name, List<MeasuredValue> values)
    {
        var good = values.Where(v => v.Value is { } x && double.IsFinite(x)).ToList();
        var varied = good.Where(v => v.Step is > 0).Select(v => v.Value!.Value).ToList();
        var mean = varied.Count == 0 ? (double?)null : varied.Average();
        return new MeasurementSpread(
            name,
            good.FirstOrDefault(v => v.Step is null or 0)?.Value,
            good.MinBy(v => v.Value),
            good.MaxBy(v => v.Value),
            mean,
            varied.Count < 2 ? null : Math.Sqrt(varied.Sum(v => (v - mean!.Value) * (v - mean.Value)) / (varied.Count - 1)),
            varied.Count,
            values.Count - good.Count);
    }
}
