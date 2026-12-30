using System.Globalization;
using System.Text.RegularExpressions;
using Melange.Core.Diagnostics;

namespace Melange.Simulators.Ngspice;

/// <summary>What some versions of ngspice are known to do wrong without saying so.</summary>
internal static partial class NgspiceVersions
{
    /// <summary>
    /// A warning when <paramref name="version"/> gives wrong results for the netlist. ngspice 43 to 45 read the carrier frequency of
    /// SFFM as the signal frequency and the other way round (vsrcload.c); 42 and 46 have them as LTspice does.
    /// </summary>
    public static Diagnostic? ProblemWith(string? version, string netlist) =>
        SwapsFrequencies(version) && FrequencyModulation().IsMatch(netlist)
            ? Diagnostic.Warning(NgspiceCodes.VersionProblem, $"ngspice {version} swaps the two frequencies of an FM source (SFFM), so its waveform is wrong. ngspice 46 and later have this fixed.")
            : null;

    private static bool SwapsFrequencies(string? version) =>
        version is not null && int.TryParse(version.Split('.', '+', '-')[0], NumberStyles.None, CultureInfo.InvariantCulture, out var major) && major is >= 43 and <= 45;

    // Not in a comment line.
    [GeneratedRegex(@"^(?!\s*\*).*\bSFFM\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex FrequencyModulation();
}
