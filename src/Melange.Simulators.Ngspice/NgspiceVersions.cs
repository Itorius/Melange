using System.Globalization;
using System.Text.RegularExpressions;
using Melange.Core.Diagnostics;
using Melange.Netlist;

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

    /// <summary>Why <paramref name="version"/> cannot run the netlist at all; null when it can, or the version is not known.</summary>
    public static string? Refusal(string? version, string netlist) =>
        MajorOf(version) < FirstWithConverters && LogicElements.HasConverters(netlist)
            ? $"The circuit has an ADC or a DAC, which needs ngspice {FirstWithConverters} or later, and this is ngspice {version}."
            : MajorOf(version) < FirstWithCode && netlist.Contains(".model " + CodeBlockUses.ModelPrefix, StringComparison.OrdinalIgnoreCase)
            ? $"The circuit has code blocks, which need ngspice {FirstWithCode} or later, and this is ngspice {version}."
            : MajorOf(version) < FirstWithArguments && CodeBlockUses.HasArguments(netlist)
            ? $"A parameter of a code block is an expression, which needs ngspice {FirstWithArguments} or later, and this is ngspice {version}. Give it a number instead."
            : null;

    private const int FirstWithCode = 42;
    private const int FirstWithArguments = 44;

    /// <summary>The first version whose converters take several bits. An earlier one would take the highest bit only and say nothing.</summary>
    private const int FirstWithConverters = 47;

    private static bool SwapsFrequencies(string? version) => MajorOf(version) is >= 43 and <= 45;

    /// <summary>
    /// Why a version cannot load a compiled model, in words that end a sentence; null when it can, or the version is not known. Each OSDI version came with
    /// one of ngspice, which still loads models of the earlier ones.
    /// </summary>
    public static string? ProblemWithOsdi(string? version, Version osdi)
    {
        if (MajorOf(version) is not { } major)
        {
            return null;
        }

        var (needed, newest) = (osdi.Major, osdi.Minor) switch
        {
            (0, 3) => (39, ""),
            (0, 4) => (44, "0.3"),
            (0, 5) => (48, major >= 44 ? "0.4" : "0.3"),
            _ => (int.MaxValue, "another version"),
        };
        return major >= needed ? null
            : needed == int.MaxValue ? $"is compiled for OSDI {osdi.ToString(2)}, which Melange does not know"
            : $"is compiled for OSDI {osdi.ToString(2)}, which needs ngspice {needed} or later, and this is ngspice {version}"
                + (newest.Length == 0 ? "" : $". Use a newer ngspice, or an OpenVAF that compiles for OSDI {newest}");
    }

    private static int? MajorOf(string? version) =>
        version is not null && int.TryParse(version.Split('.', '+', '-')[0], NumberStyles.None, CultureInfo.InvariantCulture, out var major) ? major : null;

    // Not in a comment line.
    [GeneratedRegex(@"^(?!\s*\*).*\bSFFM\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex FrequencyModulation();
}
