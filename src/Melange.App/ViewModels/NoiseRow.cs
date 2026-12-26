using System.Globalization;
using Melange.Core.Units;
using Melange.Results;
using Melange.Results.Measurements;

namespace Melange.App.ViewModels;

/// <summary>The noise of one step as shown under a noise plot.</summary>
/// <param name="Step">The step's label; empty when not stepped.</param>
/// <param name="Band">The frequencies it is summed over.</param>
/// <param name="Output">The total at the output.</param>
/// <param name="Input">The total referred to the input.</param>
/// <param name="Shares">The parts that add most, with their share of the output's noise power.</param>
public sealed record NoiseRow(string Step, string Band, string Output, string Input, string Shares)
{
    private const int MaxShares = 8;

    public static NoiseRow Of(string step, NoiseSummary noise, Func<ResultVector, string> nameOf)
    {
        ArgumentNullException.ThrowIfNull(noise);
        var shown = noise.Shares.Take(MaxShares).Where(s => s.Share >= 0.0005).ToList();
        var rest = noise.Shares.Skip(shown.Count).Sum(s => s.Share);
        var names = shown.Select(s => $"{PartOf(nameOf(s.Vector))}\u00A0{Percent(s.Share)}");
        return new NoiseRow(
            step,
            $"{Format(noise.Start)}Hz to {Format(noise.Stop)}Hz",
            Format(noise.Output) + "V RMS",
            noise.Input is { } input ? $"{Format(input)}{noise.InputUnit} RMS" : ResponseRow.None,
            string.Join("   ", rest >= 0.0005 ? names.Append($"others\u00A0{Percent(rest)}") : names));
    }

    /// <summary><c>V(R1)</c> is what R1 adds.</summary>
    private static string PartOf(string name) => name.StartsWith("V(", StringComparison.OrdinalIgnoreCase) && name.EndsWith(')') ? name[2..^1] : name;

    private static string Format(double value) => EngineeringNotation.FormatDisplay(value, null, 4);

    private static string Percent(double share) => (share * 100).ToString("0.0", CultureInfo.InvariantCulture) + "%";
}
