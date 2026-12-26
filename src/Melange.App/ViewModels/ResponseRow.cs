using Melange.Core.Units;
using Melange.Results.Measurements;

namespace Melange.App.ViewModels;

/// <summary>What one step of a Bode plot measures, as shown under the plot; a number that does not exist is a dash.</summary>
public sealed record ResponseRow(string Step, string Bandwidth, string UnityGain, string PhaseMargin, string GainMargin)
{
    public const string None = "—";

    public static ResponseRow Of(string step, FrequencyResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        var bandwidth = (response.LowerCutoff, response.UpperCutoff) switch
        {
            ({ } low, { } high) => $"{Format(high - low, "Hz")} ({Format(low, "Hz")} to {Format(high, "Hz")})",
            ({ } low, null) => "from " + Format(low, "Hz"),
            var (_, high) => Format(high, "Hz"),
        };
        return new ResponseRow(step, bandwidth, Format(response.UnityGain, "Hz"),
            Margin(response.PhaseMargin, "°", response.UnityGain), Margin(response.GainMargin, "dB", response.PhaseCrossover));
    }

    private static string Margin(double? value, string unit, double? at) => value is null ? None : $"{Plain(value.Value)}{unit} at {Format(at, "Hz")}";

    // Degrees and decibels read as plain numbers: 0.05°, not 50m°.
    private static string Plain(double value) => value.ToString("0.0#", System.Globalization.CultureInfo.InvariantCulture);

    private static string Format(double? value, string unit) => value is { } v ? EngineeringNotation.FormatDisplay(v, null, 4) + unit : None;
}
