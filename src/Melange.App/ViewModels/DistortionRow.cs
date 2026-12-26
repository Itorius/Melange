using System.Globalization;
using Melange.Core.Units;
using Melange.Results.Spectra;

namespace Melange.App.ViewModels;

/// <summary>The distortion of one step as shown under a spectrum; harmonics are relative to the fundamental.</summary>
/// <param name="Step">The step's label; empty when not stepped.</param>
/// <param name="Fundamental">Its frequency.</param>
/// <param name="Level">Its RMS value.</param>
/// <param name="Mean">The DC part.</param>
/// <param name="Thd">Total harmonic distortion, in percent and dB.</param>
/// <param name="Harmonics">The 2nd and later harmonics.</param>
public sealed record DistortionRow(string Step, string Fundamental, string Level, string Mean, string Thd, string Harmonics)
{
    public static DistortionRow Of(string step, Distortion? distortion, string unit)
    {
        if (distortion is null)
        {
            return new DistortionRow(step, "Not found", ResponseRow.None, ResponseRow.None, ResponseRow.None, "");
        }

        var first = distortion.Harmonics[0].Amplitude;
        var harmonics = distortion.Harmonics.Skip(1).ToList();
        return new DistortionRow(
            step,
            EngineeringNotation.FormatDisplay(distortion.Fundamental, null, 5) + "Hz",
            EngineeringNotation.FormatDisplay(first / Math.Sqrt(2), null, 4) + unit + " RMS",
            EngineeringNotation.FormatDisplay(distortion.Mean, null, 4) + unit,
            harmonics.Count == 0 ? ResponseRow.None : $"{Percent(distortion.Thd)} ({Decibels(distortion.Thd)})",
            string.Join("   ", harmonics.Select(h => $"{Ordinal(h.Order)}\u00A0{Percent(h.Amplitude / first)}")));
    }

    /// <summary>Three digits, and no more than four decimals.</summary>
    private static string Percent(double ratio)
    {
        var percent = ratio * 100;
        var digits = percent <= 0 ? 0 : Math.Clamp(2 - (int)Math.Floor(Math.Log10(percent)), 0, 4);
        return percent.ToString("F" + digits.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture) + "%";
    }

    private static string Decibels(double ratio) => ratio > 0 ? (20 * Math.Log10(ratio)).ToString("0.0", CultureInfo.InvariantCulture) + " dB" : ResponseRow.None;

    private static string Ordinal(int n) => n switch { 2 => "2nd", 3 => "3rd", _ => $"{n.ToString(CultureInfo.InvariantCulture)}th" };
}
